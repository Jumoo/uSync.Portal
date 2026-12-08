// Lit and the portal helpers come from the portal itself (see app/src/sdk.ts), never bundled here.
import { LitElement, api, confirmAction, css, describeError, html, nothing, notify, panelStyles, sleep, type Site } from '@usync/portal';

interface IisState {
  site: string;
  siteState: string;
  appPool?: string | null;
  poolState?: string | null;
  poolShared: boolean;
  bindings: string[];
}

type Action = 'start' | 'stop' | 'recycle';

const stateColor = (state?: string | null) =>
  state === 'Started' ? 'positive' : state === 'Stopped' ? 'danger' : state === 'Unknown' ? 'default' : 'warning';

const settling = (s: IisState) => [s.siteState, s.poolState].some((x) => x === 'Starting' || x === 'Stopping');

/** The site in IIS: is it running, and Start, Stop and Recycle. */
export class IisPanelElement extends LitElement {
  static properties = {
    site: { attribute: false },
    _state: { state: true },
    _error: { state: true },
    _busy: { state: true },
  };

  declare site: Site;
  declare _state?: IisState;
  declare _error?: string;
  declare _busy?: Action;

  connectedCallback() {
    super.connectedCallback();
    this.#load();
  }

  async #load() {
    const result = await api<IisState>(`sites/${this.site.id}/iis`);
    if (result.ok) {
      this._state = result.body;
      this._error = undefined;
    } else {
      this._error = describeError(result);
    }
    return this._state;
  }

  async #run(action: Action) {
    const s = this._state!;
    if (action !== 'start') {
      const ok = await confirmAction({
        headline: `${action === 'stop' ? 'Stop' : 'Recycle'} ${this.site.name}`,
        message:
          action === 'stop'
            ? `This stops the IIS site ${s.site}${s.appPool && !s.poolShared ? ` and its app pool ${s.appPool}` : ''}. The site is down until you start it.`
            : `This recycles the app pool ${s.appPool}: Umbraco restarts, and the site is slow for a moment.`,
        confirmLabel: action === 'stop' ? 'Stop' : 'Recycle',
        color: 'danger',
      });
      if (!ok) return;
    }

    this._busy = action;
    const result = await api<IisState>(`sites/${this.site.id}/iis/${action}`, { method: 'POST' });
    if (!result.ok) {
      this._busy = undefined;
      notify(`Could not ${action} the site`, describeError(result), 'danger');
      return;
    }
    this._state = result.body;

    // IIS answers before the change is done ("Stopping"); follow it for a few seconds.
    for (let i = 0; i < 10 && this._state && settling(this._state); i++) {
      await sleep(1000);
      await this.#load();
    }
    this._busy = undefined;
    notify(`IIS ${action}`, `${this.site.name}: site ${this._state?.siteState}${this._state?.poolState ? `, pool ${this._state.poolState}` : ''}`, 'positive');
    // let the card re-check the site's status.
    this.dispatchEvent(new CustomEvent('site-changed', { bubbles: true, composed: true }));
  }

  #renderState(s: IisState) {
    return html`
      <dl class="state">
        <dt>Site</dt>
        <dd><strong>${s.site}</strong> <uui-tag look="primary" color=${stateColor(s.siteState)}>${s.siteState}</uui-tag></dd>
        <dt>App pool</dt>
        <dd>
          ${s.appPool
            ? html`${s.appPool} <uui-tag look="primary" color=${stateColor(s.poolState)}>${s.poolState}</uui-tag>
                ${s.poolShared ? html`<span class="muted">shared with other sites, so Stop leaves it running</span>` : nothing}`
            : html`<span class="muted">none</span>`}
        </dd>
        <dt>Bindings</dt>
        <dd>${s.bindings.map((b) => html`<code>${b}</code>`)}</dd>
      </dl>
    `;
  }

  render() {
    const s = this._state;
    const running = s?.siteState === 'Started' && (!s.appPool || s.poolState === 'Started');
    const stopped = s?.siteState === 'Stopped';
    return html`
      <uui-box headline="IIS">
        ${this._error ? html`<p class="error">${this._error}</p>` : nothing}
        ${s ? this.#renderState(s) : this._error ? nothing : html`<uui-loader-bar></uui-loader-bar>`}
        ${s
          ? html`<div class="row">
              <uui-button look="primary" color="positive" label="Start" ?disabled=${!!this._busy || running}
                .state=${this._busy === 'start' ? 'waiting' : undefined} @click=${() => this.#run('start')}>
                <uui-icon name="play"></uui-icon> Start
              </uui-button>
              <uui-button look="primary" color="danger" label="Stop" ?disabled=${!!this._busy || stopped}
                .state=${this._busy === 'stop' ? 'waiting' : undefined} @click=${() => this.#run('stop')}>
                <uui-icon name="pause"></uui-icon> Stop
              </uui-button>
              <uui-button look="secondary" label="Recycle" ?disabled=${!!this._busy || s.poolState !== 'Started'}
                .state=${this._busy === 'recycle' ? 'waiting' : undefined} @click=${() => this.#run('recycle')}>
                <uui-icon name="sync"></uui-icon> Recycle app pool
              </uui-button>
            </div>`
          : nothing}
      </uui-box>
    `;
  }

  static styles = [
    panelStyles,
    css`
      .state {
        display: grid;
        grid-template-columns: max-content 1fr;
        gap: var(--uui-size-space-2) var(--uui-size-space-5);
        margin: 0 0 var(--uui-size-space-4);
      }
      .state dt {
        color: var(--uui-color-text-alt);
      }
      .state dd {
        margin: 0;
        display: flex;
        flex-wrap: wrap;
        align-items: center;
        gap: var(--uui-size-space-2);
      }
      code {
        font-size: 12px;
      }
    `,
  ];
}

customElements.define('uds-iis-panel', IisPanelElement);
