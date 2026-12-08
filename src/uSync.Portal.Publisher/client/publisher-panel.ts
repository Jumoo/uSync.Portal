// Lit and the portal helpers come from the portal itself (see app/src/sdk.ts), never bundled here.
import { LitElement, api, confirmAction, css, describeError, html, nothing, notify, panelStyles, type Site } from '@usync/portal';

import { followPipeline } from './pipeline.js';

interface PublisherServer {
  alias: string;
  name: string;
  url: string;
  enabled: boolean;
  pullEnabled: boolean;
}

type Part = 'settings' | 'content' | 'media';
type Scope = Part | 'all';
type Direction = 'push' | 'pull';

const GROUPS: { scope: Scope; name: string; detail: string }[] = [
  { scope: 'settings', name: 'Settings', detail: 'Document types, data types, templates, languages, dictionary' },
  { scope: 'content', name: 'Content', detail: 'Every page' },
  { scope: 'media', name: 'Media', detail: 'Every media item and its files' },
  { scope: 'all', name: 'All', detail: 'Settings, then media, then content' },
];

// "All" is three Publisher runs, in dependency order: content needs its types,
// and media should be there before the content that points at it.
const PARTS: Record<Scope, Part[]> = {
  settings: ['settings'],
  content: ['content'],
  media: ['media'],
  all: ['settings', 'media', 'content'],
};

const scopeLabel = (scope: Scope) => (scope === 'all' ? 'settings, media and content' : scope);

export class PublisherPanelElement extends LitElement {
  static properties = {
    site: { attribute: false },
    allSites: { attribute: false },
    _servers: { state: true },
    _error: { state: true },
    _running: { state: true },
    _progress: { state: true },
    _linking: { state: true },
  };

  declare site: Site;
  declare allSites: Site[];
  declare _servers?: PublisherServer[];
  declare _error?: string;
  /** `${alias}:${scope}:${direction}` of the run going, so its button spins */
  declare _running?: string;
  declare _progress: Record<string, string>;
  declare _linking?: string;

  constructor() {
    super();
    this._progress = {};
  }

  connectedCallback() {
    super.connectedCallback();
    this.#load();
  }

  async #load() {
    const result = await api<PublisherServer[]>(`sites/${this.site.id}/publisher/servers`);
    if (result.ok) {
      this._servers = (result.body ?? []).filter((s) => s.enabled);
      this._error = undefined;
    } else {
      this._error = describeError(result);
    }
  }

  async #sync(server: PublisherServer, scope: Scope, direction: Direction) {
    const what = scopeLabel(scope);
    const label = direction === 'push'
      ? `Push ${what} from ${this.site.name} to ${server.name}`
      : `Pull ${what} from ${server.name} into ${this.site.name}`;

    const ok = await confirmAction({
      headline: direction === 'push' ? `Push ${what}` : `Pull ${what}`,
      message: `${label}?`,
      confirmLabel: direction === 'push' ? 'Push' : 'Pull',
    });
    if (!ok) return;

    this._running = `${server.alias}:${scope}:${direction}`;
    const parts = PARTS[scope];
    const results: string[] = [];
    let failed = false;

    for (const [i, part] of parts.entries()) {
      // prefix each step's progress with where we are in a multi-part run.
      const step = parts.length > 1 ? `${i + 1}/${parts.length} ${part}: ` : '';
      const result = await this.#run(server, direction, part, (p) => this.#setProgress(server.alias, step + p));
      results.push(step + result.label);
      if (result.failed) {
        failed = true;
        break;
      }
    }

    this._running = undefined;
    this.#setProgress(server.alias, results.join('\n'));
    notify(label, results.join(' · '), failed ? 'danger' : 'positive');
  }

  async #run(server: PublisherServer, direction: Direction, scope: Part, onProgress: (label: string) => void) {
    onProgress('starting…');
    const start = await api<{ dashboardStatusPath?: string }>(`sites/${this.site.id}/publisher/sync`, {
      method: 'POST',
      body: { server: server.alias, direction, scope },
    });

    if (!start.ok || !start.body?.dashboardStatusPath) {
      return { failed: true, label: start.ok ? 'No status to follow' : describeError(start) };
    }
    return followPipeline(this.site.id, start.body.dashboardStatusPath, onProgress);
  }

  async #link(other: Site) {
    this._linking = other.id;
    const result = await api(`sites/${this.site.id}/publisher/link`, { method: 'POST', body: { targetId: other.id } });
    this._linking = undefined;
    if (result.ok) {
      notify(`${other.name} added as a Publisher server`, this.site.name, 'positive');
      await this.#load();
    } else {
      notify('Could not add the server', describeError(result), 'danger');
    }
  }

  #setProgress(alias: string, text: string) {
    this._progress = { ...this._progress, [alias]: text };
  }

  #renderServer(server: PublisherServer) {
    const anyBusy = !!this._running;
    const button = (scope: Scope, direction: Direction, name: string) => {
      const key = `${server.alias}:${scope}:${direction}`;
      const push = direction === 'push';
      return html`<uui-button compact look=${push ? 'primary' : 'secondary'}
        label="${push ? 'Push' : 'Pull'} ${name.toLowerCase()} ${push ? 'to' : 'from'} ${server.name}"
        .state=${this._running === key ? 'waiting' : undefined} ?disabled=${anyBusy}
        @click=${() => this.#sync(server, scope, direction)}>${push ? 'Push' : 'Pull'}</uui-button>`;
    };

    return html`
      <section class="server">
        <div class="row">
          <uui-icon name="link"></uui-icon>
          <strong>${server.name}</strong>
          <span class="muted">${server.url}</span>
        </div>
        <uui-table aria-label="Sync with ${server.name}">
          ${GROUPS.map(
            (g) => html`<uui-table-row>
              <uui-table-cell class="name">${g.name}</uui-table-cell>
              <uui-table-cell class="muted">${g.detail}</uui-table-cell>
              <uui-table-cell class="actions">
                ${button(g.scope, 'push', g.name)}
                ${server.pullEnabled ? button(g.scope, 'pull', g.name) : nothing}
              </uui-table-cell>
            </uui-table-row>`,
          )}
        </uui-table>
        ${this._running?.startsWith(`${server.alias}:`) ? html`<uui-loader-bar></uui-loader-bar>` : nothing}
        ${this._progress[server.alias] ? html`<div class="muted progress">${this._progress[server.alias]}</div>` : nothing}
      </section>
    `;
  }

  #addMenu() {
    const linked = new Set((this._servers ?? []).map((s) => s.alias));
    const others = this.allSites.filter((s) => s.id !== this.site.id && !linked.has(s.id) && s.features.includes('publisher'));
    if (!others.length) return nothing;

    return html`
      <uui-button slot="header-actions" compact look="secondary" label="Add server" popovertarget="add-server">
        Add server <uui-symbol-expand></uui-symbol-expand>
      </uui-button>
      <uui-popover-container id="add-server" placement="bottom-end">
        <div class="menu">
          ${others.map(
            (o) => html`<uui-menu-item label=${o.name} .loading=${this._linking === o.id}
              @click-label=${() => this.#link(o)}></uui-menu-item>`,
          )}
        </div>
      </uui-popover-container>
    `;
  }

  #body() {
    if (this._error) return html`<p class="error">${this._error}</p>`;
    if (!this._servers) return html`<uui-loader-bar></uui-loader-bar>`;
    if (!this._servers.length) return html`<p class="empty">No Publisher servers set up on this site. Add one from the menu above.</p>`;
    return this._servers.map((s) => this.#renderServer(s));
  }

  render() {
    return html`<uui-box headline="Publisher">
      ${this.#addMenu()}
      ${this.#body()}
    </uui-box>`;
  }

  static styles = [
    panelStyles,
    css`
      :host {
        display: block;
      }
      .server + .server {
        margin-top: var(--uui-size-layout-1);
      }
      .name {
        width: 120px;
        font-weight: 700;
      }
      .actions {
        width: 1%;
        white-space: nowrap;
        text-align: right;
      }
      .menu {
        min-width: 220px;
        padding: var(--uui-size-space-2) 0;
        background: var(--uui-color-surface);
        border-radius: var(--uui-border-radius);
        box-shadow: var(--uui-shadow-depth-3);
      }
      .progress {
        font-size: 13px;
        white-space: pre-line;
      }
    `,
  ];
}

customElements.define('uds-publisher-panel', PublisherPanelElement);
