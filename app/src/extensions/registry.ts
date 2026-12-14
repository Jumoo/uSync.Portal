import { api, type Site } from '../api.js';
import type { SiteState } from '../site-state.js';

/**
 * Extensions, Umbraco-style: everything the portal can show is described by a manifest, and
 * the host (the site card, the Info view) asks the registry what's there instead of knowing the list.
 *
 * Today the built-ins register from extensions/manifests.ts. Manifests are plain objects on
 * purpose, so a later step can load more from the server (a JSON list with a module URL each)
 * and register them the same way.
 */
export interface ManifestBase {
  type: string;
  /** unique, e.g. "uds.siteView.logs"; registering the same alias again replaces it */
  alias: string;
  name: string;
  /** higher comes first, like the backoffice */
  weight?: number;
}

/** What every site view element is given. A view reads the parts it needs and ignores the rest. */
export interface SiteViewContext {
  site: Site;
  /** the shared state for this site: status, version, deploy state */
  state: SiteState;
  /** every site in sites.json, for views that link sites together */
  allSites: Site[];
  /** true after the Refresh button: skip caches */
  fresh: boolean;
}

/** Which sites an extension is for. Every condition given must match. */
export interface SiteConditions {
  /** only for sites that list this feature in sites.json */
  feature?: string;
  /** only for sites of this type (or one of these types): "umbraco", "http", ... */
  siteType?: string | string[];
}

/** A tab on the open site. */
export interface ManifestSiteView extends ManifestBase {
  type: 'siteView';
  /** loads the module that defines the element; called the first time the view is opened */
  element: () => Promise<unknown>;
  /** the custom element the module defines */
  elementName: string;
  meta: {
    label: string;
    /** a UUI icon name */
    icon: string;
    /** the view lays out its own uui-boxes; otherwise it goes in one box headed with the label */
    ownBox?: boolean;
  };
  conditions?: SiteConditions;
}

/**
 * A box in the Info view, after the site's own. The element gets the same context as a site view
 * (site, state, allSites, fresh) and fills one uui-box headed with the label.
 */
export interface ManifestInfoSection extends ManifestBase {
  type: 'infoSection';
  element: () => Promise<unknown>;
  elementName: string;
  meta: {
    label: string;
    /** the box runs the full width of the view */
    wide?: boolean;
  };
  conditions?: SiteConditions;
}

/**
 * A column in the landing page's table of sites, after the portal's own. The element is made
 * once per site row and given `site` and `state` (the site's shared status); it should render
 * something short. Sites the conditions don't match get an empty cell.
 */
export interface ManifestOverviewColumn extends ManifestBase {
  type: 'overviewColumn';
  element: () => Promise<unknown>;
  elementName: string;
  meta: {
    /** the column heading */
    label: string;
  };
  conditions?: SiteConditions;
}

export type Manifest = ManifestSiteView | ManifestInfoSection | ManifestOverviewColumn;
/** the manifests that put an element on the page */
export type ManifestWithElement = ManifestSiteView | ManifestInfoSection | ManifestOverviewColumn;
type ManifestOf<T extends Manifest['type']> = Extract<Manifest, { type: T }>;

/** Fires `change` when manifests are added or removed. */
class ExtensionRegistry extends EventTarget {
  #manifests = new Map<string, Manifest>();

  register(manifest: Manifest) {
    this.#manifests.set(manifest.alias, manifest);
    this.dispatchEvent(new Event('change'));
  }

  registerMany(manifests: Manifest[]) {
    for (const m of manifests) this.#manifests.set(m.alias, m);
    this.dispatchEvent(new Event('change'));
  }

  unregister(alias: string) {
    if (this.#manifests.delete(alias)) this.dispatchEvent(new Event('change'));
  }

  get(alias: string) {
    return this.#manifests.get(alias);
  }

  /** every manifest of one type, highest weight first */
  byType<T extends Manifest['type']>(type: T): ManifestOf<T>[] {
    return [...this.#manifests.values()]
      .filter((m): m is ManifestOf<T> => m.type === type)
      .sort((a, b) => (b.weight ?? 0) - (a.weight ?? 0));
  }
}

export const extensions = new ExtensionRegistry();

/** Does this extension apply to this site? */
export function appliesTo(manifest: { conditions?: SiteConditions }, site: Site) {
  const { feature, siteType } = manifest.conditions ?? {};
  if (feature && !site.features.includes(feature)) return false;
  if (siteType) {
    const types = (Array.isArray(siteType) ? siteType : [siteType]).map((t) => t.toLowerCase());
    if (!types.includes(site.type.toLowerCase())) return false;
  }
  return true;
}

/** A manifest as a component ships it: JSON, with `js` (relative to the file) for the module. */
type ManifestJson = Omit<ManifestWithElement, 'element'> & { js: string };

interface ManifestFile {
  name?: string;
  extensions: ManifestJson[];
  /**
   * Icons the component brings, beyond UUI's essential set: icon name to an SVG file, relative
   * to the manifest. A view can then use the name as its `meta.icon`, e.g. an Umbraco icon name.
   */
  icons?: Record<string, string>;
}

/**
 * import() can't revalidate a module the browser cached, so ask for the module's current version
 * first (its ETag) and import that version's URL: a new build of a component loads its new view.
 */
async function importFresh(module: URL) {
  const url = new URL(module);
  try {
    const head = await fetch(url, { method: 'HEAD', cache: 'no-cache' });
    const version = head.headers.get('etag') ?? head.headers.get('last-modified');
    if (version) url.searchParams.set('v', version.replace(/\W/g, ''));
  } catch {
    // no version: import it as it is.
  }
  return import(/* @vite-ignore */ url.href);
}

/** Fetches a component's icons and adds them to the page's icon registry (see index.html). */
async function defineIcons(icons: Record<string, string>, base: URL) {
  const registry = (document.querySelector('uui-icon-registry-essential') as
    { registry?: { defineIcon(name: string, svg: string): void } } | null)?.registry;
  if (!registry) return;

  await Promise.all(
    Object.entries(icons).map(async ([name, file]) => {
      try {
        const response = await fetch(new URL(file, base), { cache: 'no-cache' });
        if (!response.ok) throw new Error(`${response.status}`);
        const svg = await response.text();
        if (!svg.trimStart().startsWith('<svg')) throw new Error('not an svg');
        registry.defineIcon(name, svg);
      } catch (e) {
        console.warn(`uSync.Portal: could not load icon ${name} from ${file}`, e);
      }
    }),
  );
}

/**
 * Registers the manifests components registered on the server (GET /api/extensions). Each is a
 * JSON file, usually in the component's own package at /_content/{package}/. A file that fails
 * to load is logged and skipped, so one broken component doesn't take the rest down.
 */
export async function loadServerExtensions() {
  const list = await api<{ manifests: string[] }>('extensions');
  if (!list.ok) return;
  await Promise.all(
    list.body.manifests.map(async (url) => {
      try {
        // component files are served without Cache-Control, so the browser would guess how long
        // to keep them: always revalidate, so an updated component shows at once.
        const response = await fetch(url, { cache: 'no-cache' });
        if (!response.ok) throw new Error(`${response.status}`);
        const file = (await response.json()) as ManifestFile;
        const base = new URL(url, location.href);
        if (file.icons) await defineIcons(file.icons, base);
        extensions.registerMany(
          file.extensions.map(({ js, ...m }) => {
            const module = new URL(js, base);
            return { ...m, element: () => importFresh(module) } as Manifest;
          }),
        );
      } catch (e) {
        console.warn(`uSync.Portal: could not load extensions from ${url}`, e);
      }
    }),
  );
}

const loaded = new Map<string, Promise<void>>();

/** Loads an extension's module once, and waits until its element is defined. */
export function loadElement(view: ManifestWithElement) {
  let done = loaded.get(view.alias);
  if (!done) {
    done = view.element().then(() => customElements.whenDefined(view.elementName)).then(() => undefined);
    // a failed load can be retried by opening the tab again.
    done.catch(() => loaded.delete(view.alias));
    loaded.set(view.alias, done);
  }
  return done;
}
