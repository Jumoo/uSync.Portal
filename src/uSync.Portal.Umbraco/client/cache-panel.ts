// Lit and the portal helpers come from the portal itself (see app/src/sdk.ts), never bundled here.
import { api, confirmAction, describeError, html, LitElement, nothing, notify, panelStyles, sleep, type Site } from '@usync/portal';

export class CachePanelElement extends LitElement {
  static properties = {
    site: { attribute: false },
    _state: { state: true },
  };

  declare site: Site;
  declare _state: 'idle' | 'rebuilding' | 'done' | 'failed';

  constructor() {
    super();
    this._state = 'idle';
  }

  async #rebuild() {
    const ok = await confirmAction({
      headline: 'Rebuild published cache',
      message: `Rebuild the published cache on ${this.site.name}? The site keeps serving while it runs.`,
      confirmLabel: 'Rebuild',
    });
    if (!ok) return;

    this._state = 'rebuilding';
    const result = await api(`sites/${this.site.id}/cache/rebuild`, { method: 'POST' });
    if (!result.ok) {
      this._state = 'failed';
      notify('Cache rebuild failed', describeError(result), 'danger');
      return;
    }

    for (let i = 0; i < 90; i++) {
      await sleep(2000);
      const status = await api<{ isRebuilding: boolean }>(`sites/${this.site.id}/cache/status`);
      if (status.ok && !status.body.isRebuilding) break;
    }
    this._state = 'done';
    notify('Published cache rebuilt', this.site.name, 'positive');
  }

  render() {
    const busy = this._state === 'rebuilding';
    return html`
      <uui-box headline="Cache">
        <uui-button slot="header-actions" look="primary" label="Rebuild published cache"
          .state=${busy ? 'waiting' : this._state === 'done' ? 'success' : this._state === 'failed' ? 'failed' : undefined}
          ?disabled=${busy} @click=${() => this.#rebuild()}>Rebuild published cache</uui-button>
        <p class="muted">Rebuilds the published content cache from the database. Use it when the front end shows stale content.</p>
        ${busy ? html`<uui-loader-bar></uui-loader-bar>` : nothing}
      </uui-box>
    `;
  }

  static styles = panelStyles;
}

customElements.define('uds-cache-panel', CachePanelElement);
