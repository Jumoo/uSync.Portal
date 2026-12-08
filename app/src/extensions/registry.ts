import { api, type Site } from '../api.js';
import type { SiteState } from '../site-state.js';

/**
 * Extensions, Umbraco-style: everything the portal can show is described by a manifest, and
 * the host (the site card, for now) asks the registry what's there instead of knowing the list.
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
  conditions?: {
    /** only for sites that list this feature in sites.json */
    feature?: string;
  };
}

export type Manifest = ManifestSiteView;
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

/** Does this view apply to this site? */
export function siteViewApplies(view: ManifestSiteView, site: Site) {
  const feature = view.conditions?.feature;
  return !feature || site.features.includes(feature);
}

/** A manifest as a component ships it: JSON, with `js` (relative to the file) for the module. */
type ManifestJson = Omit<ManifestSiteView, 'element'> & { js: string };

interface ManifestFile {
  name?: string;
  extensions: ManifestJson[];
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
        const response = await fetch(url);
        if (!response.ok) throw new Error(`${response.status}`);
        const file = (await response.json()) as ManifestFile;
        const base = new URL(url, location.href);
        extensions.registerMany(
          file.extensions.map(({ js, ...m }) => {
            const module = new URL(js, base).href;
            return { ...m, element: () => import(/* @vite-ignore */ module) };
          }),
        );
      } catch (e) {
        console.warn(`uSync.Portal: could not load extensions from ${url}`, e);
      }
    }),
  );
}

const loaded = new Map<string, Promise<void>>();

/** Loads a view's module once, and waits until its element is defined. */
export function loadElement(view: ManifestSiteView) {
  let done = loaded.get(view.alias);
  if (!done) {
    done = view.element().then(() => customElements.whenDefined(view.elementName)).then(() => undefined);
    // a failed load can be retried by opening the tab again.
    done.catch(() => loaded.delete(view.alias));
    loaded.set(view.alias, done);
  }
  return done;
}
