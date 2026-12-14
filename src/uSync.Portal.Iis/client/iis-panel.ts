// Lit and the portal helpers come from the portal itself (see app/src/sdk.ts), never bundled here.
import { LitElement, api, confirmAction, css, describeError, html, nothing, notify, panelStyles, safeHref, sleep, type Site } from '@usync/portal';

interface IisPool {
  name: string;
  state: string;
  shared: boolean;
  runtimeVersion: string;
  pipelineMode: string;
  identity: string;
  startMode: string;
}

interface IisBinding {
  key: string;
  protocol: string;
  address: string;
  port?: number | null;
  host: string;
  thumbprint?: string | null;
  certificateStore?: string | null;
  sni: boolean;
}

interface IisState {
  site: string;
  siteId: number;
  siteState: string;
  physicalPath?: string | null;
  autoStart: boolean;
  pool?: IisPool | null;
  bindings: IisBinding[];
}

interface Certificate {
  thumbprint: string;
  subject: string;
  friendlyName?: string | null;
  dnsNames: string[];
  notAfter: string;
  store: string;
}

/** The binding form: an add, or an edit of the binding whose key is in `replace`. */
interface BindingForm {
  replace?: string;
  protocol: string;
  host: string;
  port: string;
  address: string;
  certificate: string; // "store|thumbprint"
}

type Action = 'start' | 'stop' | 'recycle';

const stateColor = (state?: string | null) =>
  state === 'Started' ? 'positive' : state === 'Stopped' ? 'danger' : state === 'Unknown' ? 'default' : 'warning';

const settling = (s: IisState) => [s.siteState, s.pool?.state].some((x) => x === 'Starting' || x === 'Stopping');

const defaultPort = (protocol: string) => (protocol === 'https' ? '443' : '80');

const isWeb = (b: IisBinding) => b.protocol === 'http' || b.protocol === 'https';

/** Where a binding answers: its host, or this machine when it has none. */
const browseUrl = (b: IisBinding) => {
  if (!isWeb(b)) return undefined;
  const host = b.host || (b.address === '*' ? 'localhost' : b.address);
  const standard = (b.protocol === 'http' && b.port === 80) || (b.protocol === 'https' && b.port === 443);
  return safeHref(`${b.protocol}://${host.replace(/^\*\./, 'www.')}${standard || !b.port ? '' : `:${b.port}`}/`);
};

/** The site in IIS: what it is, Start, Stop and Recycle, and its bindings. */
export class IisPanelElement extends LitElement {
  static properties = {
    site: { attribute: false },
    _state: { state: true },
    _error: { state: true },
    _busy: { state: true },
    _form: { state: true },
    _saving: { state: true },
    _certs: { state: true },
    _certsError: { state: true },
  };

  declare site: Site;
  declare _state?: IisState;
  declare _error?: string;
  declare _busy?: Action | string;
  declare _form?: BindingForm;
  declare _saving: boolean;
  declare _certs?: Certificate[];
  declare _certsError?: string;

  constructor() {
    super();
    this._saving = false;
  }

  connectedCallback() {
    super.connectedCallback();
    this.#load().then((s) => {
      if (s?.bindings.some((b) => b.protocol === 'https')) this.#loadCerts();
    });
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

  async #loadCerts() {
    if (this._certs) return;
    const result = await api<Certificate[]>(`sites/${this.site.id}/iis/certificates`);
    if (result.ok) {
      this._certs = result.body;
      this._certsError = undefined;
    } else {
      this._certsError = describeError(result);
    }
  }

  #changed() {
    // let the card re-check the site's status.
    this.dispatchEvent(new CustomEvent('site-changed', { bubbles: true, composed: true }));
  }

  async #run(action: Action) {
    const s = this._state!;
    if (action !== 'start') {
      const ok = await confirmAction({
        headline: `${action === 'stop' ? 'Stop' : 'Recycle'} ${this.site.name}`,
        message:
          action === 'stop'
            ? `This stops the IIS site ${s.site}${s.pool && !s.pool.shared ? ` and its app pool ${s.pool.name}` : ''}. The site is down until you start it.`
            : `This recycles the app pool ${s.pool?.name}: Umbraco restarts, and the site is slow for a moment.`,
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
    notify(`IIS ${action}`, `${this.site.name}: site ${this._state?.siteState}${this._state?.pool ? `, pool ${this._state.pool.state}` : ''}`, 'positive');
    this.#changed();
  }

  #openForm(binding?: IisBinding) {
    this._form = binding
      ? {
          replace: binding.key,
          protocol: binding.protocol,
          host: binding.host,
          port: String(binding.port ?? defaultPort(binding.protocol)),
          address: binding.address,
          certificate: binding.thumbprint ? `${binding.certificateStore ?? 'My'}|${binding.thumbprint}` : '',
        }
      : { protocol: 'http', host: '', port: '80', address: '*', certificate: '' };
    if (this._form.protocol === 'https') this.#loadCerts();
  }

  #setForm(change: Partial<BindingForm>) {
    const form = { ...this._form!, ...change };
    // a port still on the old protocol's default follows the protocol.
    if (change.protocol && this._form!.port === defaultPort(this._form!.protocol)) form.port = defaultPort(change.protocol);
    if (form.protocol === 'https') this.#loadCerts();
    this._form = form;
  }

  async #saveBinding(e: Event) {
    e.preventDefault();
    const f = this._form!;
    const [store, thumbprint] = f.certificate ? f.certificate.split('|') : [undefined, undefined];
    this._saving = true;
    const result = await api<IisState>(`sites/${this.site.id}/iis/bindings`, {
      method: 'POST',
      body: {
        replace: f.replace,
        binding: {
          protocol: f.protocol,
          host: f.host.trim(),
          port: Number(f.port),
          address: f.address.trim() || '*',
          thumbprint: f.protocol === 'https' ? thumbprint : undefined,
          certificateStore: f.protocol === 'https' ? store : undefined,
        },
      },
    });
    this._saving = false;
    if (!result.ok) {
      notify(f.replace ? 'Could not change the binding' : 'Could not add the binding', describeError(result), 'danger');
      return;
    }
    this._state = result.body;
    this._form = undefined;
    notify(f.replace ? 'Binding changed' : 'Binding added', `${this.site.name}: ${f.protocol}://${f.host || '*'}:${f.port}`, 'positive');
    this.#changed();
  }

  async #removeBinding(b: IisBinding) {
    const ok = await confirmAction({
      headline: `Remove binding`,
      message: `This removes ${b.protocol} ${b.host || 'any host'} on ${b.address}:${b.port} from the IIS site ${this._state?.site}. Requests to it stop reaching the site straight away.`,
      confirmLabel: 'Remove',
      color: 'danger',
    });
    if (!ok) return;

    this._busy = b.key;
    const result = await api<IisState>(`sites/${this.site.id}/iis/bindings/remove`, { method: 'POST', body: { key: b.key } });
    this._busy = undefined;
    if (!result.ok) {
      notify('Could not remove the binding', describeError(result), 'danger');
      return;
    }
    this._state = result.body;
    if (this._form?.replace === b.key) this._form = undefined;
    notify('Binding removed', `${this.site.name}: ${b.protocol}://${b.host || '*'}:${b.port}`, 'positive');
    this.#changed();
  }

  #renderInfo(s: IisState) {
    const p = s.pool;
    return html`
      <uui-box headline="IIS site">
        <dl>
          <dt>Site</dt>
          <dd><strong>${s.site}</strong> <span class="muted">· ID ${s.siteId}</span></dd>
          <dt>Path</dt>
          <dd>${s.physicalPath ? html`<code>${s.physicalPath}</code>` : html`<span class="muted">unknown</span>`}</dd>
          <dt>Starts with IIS</dt>
          <dd>${s.autoStart ? 'Yes' : 'No'}</dd>
          <dt>App pool</dt>
          <dd>${p ? html`<strong>${p.name}</strong>${p.shared ? html` <span class="muted">· shared with other sites</span>` : nothing}` : html`<span class="muted">none</span>`}</dd>
          ${p
            ? html`
                <dt>.NET CLR</dt>
                <dd>${p.runtimeVersion || 'No managed code'}</dd>
                <dt>Pipeline</dt>
                <dd>${p.pipelineMode}</dd>
                <dt>Identity</dt>
                <dd>${p.identity}</dd>
                <dt>Start mode</dt>
                <dd>${p.startMode}</dd>
              `
            : nothing}
        </dl>
      </uui-box>
    `;
  }

  #renderControl(s: IisState) {
    const p = s.pool;
    const running = s.siteState === 'Started' && (!p || p.state === 'Started');
    const stopped = s.siteState === 'Stopped';
    const busy = !!this._busy;
    const tile = (label: string, name: string, state: string) => html`
      <div class="tile state-${stateColor(state)}">
        <span class="tile-label">${label}</span>
        <span class="tile-name">${name}</span>
        <uui-tag look="primary" color=${stateColor(state)}>${state}</uui-tag>
      </div>
    `;
    const action = (a: Action, label: string, icon: string, description: unknown, disabled: boolean, look: string, color?: string) => html`
      <div class="action">
        <div>
          <strong>${label}</strong>
          <span class="muted">${description}</span>
        </div>
        <uui-button look=${look} color=${color ?? 'default'} label=${label} ?disabled=${disabled}
          .state=${this._busy === a ? 'waiting' : undefined} @click=${() => this.#run(a)}>
          <uui-icon name=${icon}></uui-icon> ${label}
        </uui-button>
      </div>
    `;
    return html`
      <uui-box headline="Control">
        <div class="control">
          <div class="tiles">
            ${tile('Site', s.site, s.siteState)}
            ${p ? tile('App pool', p.name, p.state) : nothing}
          </div>
          <div class="action-list">
            ${action('start', 'Start', 'play', 'Brings up the app pool, then the site.', busy || running, 'primary', 'positive')}
            ${action('stop', 'Stop', 'pause',
              p?.shared ? 'Stops the site. The app pool keeps running, because other sites use it.' : 'Takes down the site and its app pool.',
              busy || stopped, 'primary', 'danger')}
            ${p ? action('recycle', 'Recycle', 'sync', 'Restarts Umbraco in a fresh worker process, without stopping the site.', busy || p.state !== 'Started', 'secondary') : nothing}
          </div>
        </div>
      </uui-box>
    `;
  }

  #certificateLabel(b: IisBinding) {
    if (!b.thumbprint) return html`<span class="muted">none</span>`;
    const cert = this._certs?.find((c) => c.thumbprint === b.thumbprint);
    if (!cert) return html`<code title=${b.thumbprint}>${b.thumbprint.slice(0, 8)}…</code>`;
    const notAfter = new Date(cert.notAfter);
    const days = Math.floor((notAfter.getTime() - Date.now()) / 86_400_000);
    // the same steps as the portal's own certificate check: amber within 30 days, red within 7.
    const color = days < 7 ? 'danger' : days < 30 ? 'warning' : undefined;
    const when = `${days < 0 ? 'expired' : 'expires'} ${notAfter.toLocaleDateString()}`;
    return html`<span title=${`${cert.subject}\n${cert.thumbprint}`}>${cert.friendlyName ?? cert.subject}</span>
      ${color
        ? html`<uui-tag look="secondary" color=${color}>${days < 0 ? when : `${when}, in ${days} day${days === 1 ? '' : 's'}`}</uui-tag>`
        : html`<span class="muted">· ${when}</span>`}`;
  }

  #renderBindings(s: IisState) {
    const busy = !!this._busy || this._saving;
    return html`
      <uui-box headline="Bindings" class="wide">
        <uui-button slot="header-actions" look="secondary" label="Add binding" ?disabled=${busy || !!this._form}
          @click=${() => this.#openForm()}>
          <uui-icon name="add"></uui-icon> Add binding
        </uui-button>
        ${s.bindings.length
          ? html`<uui-table aria-label="Bindings">
              <uui-table-head>
                <uui-table-head-cell>Type</uui-table-head-cell>
                <uui-table-head-cell>Host name</uui-table-head-cell>
                <uui-table-head-cell>Port</uui-table-head-cell>
                <uui-table-head-cell>IP address</uui-table-head-cell>
                <uui-table-head-cell>Certificate</uui-table-head-cell>
                <uui-table-head-cell></uui-table-head-cell>
              </uui-table-head>
              ${s.bindings.map((b) => {
                const url = browseUrl(b);
                return html`<uui-table-row>
                  <uui-table-cell><uui-tag look="secondary" color=${b.protocol === 'https' ? 'positive' : 'default'}>${b.protocol}</uui-tag></uui-table-cell>
                  <uui-table-cell>
                    ${url ? html`<a href=${url} target="_blank" rel="noopener">${b.host || '(any)'}</a>` : b.host || html`<span class="muted">(any)</span>`}
                    ${b.sni ? html`<span class="muted">· SNI</span>` : nothing}
                  </uui-table-cell>
                  <uui-table-cell class="num">${b.port ?? ''}</uui-table-cell>
                  <uui-table-cell>${b.address === '*' ? html`<span class="muted">all unassigned</span>` : b.address}</uui-table-cell>
                  <uui-table-cell>${b.protocol === 'https' ? this.#certificateLabel(b) : html`<span class="muted">–</span>`}</uui-table-cell>
                  <uui-table-cell class="row-actions">
                    ${isWeb(b)
                      ? html`<uui-button compact look="secondary" label="Edit" ?disabled=${busy || !!this._form} @click=${() => this.#openForm(b)}>
                            <uui-icon name="edit"></uui-icon>
                          </uui-button>
                          <uui-button compact look="secondary" color="danger" label="Remove" ?disabled=${busy || !!this._form}
                            .state=${this._busy === b.key ? 'waiting' : undefined} @click=${() => this.#removeBinding(b)}>
                            <uui-icon name="delete"></uui-icon>
                          </uui-button>`
                      : nothing}
                  </uui-table-cell>
                </uui-table-row>`;
              })}
            </uui-table>`
          : html`<p class="empty">No bindings.</p>`}
        ${this._form ? this.#renderForm(this._form) : nothing}
      </uui-box>
    `;
  }

  #renderForm(f: BindingForm) {
    const https = f.protocol === 'https';
    const certOptions = [
      { name: this._certs ? (this._certs.length ? 'Choose a certificate' : 'No certificates with a private key') : 'Loading certificates…', value: '', selected: !f.certificate },
      ...(this._certs ?? []).map((c) => {
        const value = `${c.store}|${c.thumbprint}`;
        const expired = new Date(c.notAfter) < new Date();
        return {
          name: `${c.friendlyName ?? c.subject} (${c.store}, ${expired ? 'expired' : 'expires'} ${new Date(c.notAfter).toLocaleDateString()})`,
          value,
          selected: value === f.certificate,
        };
      }),
    ];
    const canSave = !!f.port && (!https || !!f.certificate);

    return html`
      <form class="binding-form" @submit=${this.#saveBinding}>
        <h4>${f.replace ? 'Edit binding' : 'Add binding'}</h4>
        <div class="fields">
          <label>
            <span>Type</span>
            <uui-select label="Type" .options=${['http', 'https'].map((p) => ({ name: p, value: p, selected: p === f.protocol }))}
              @change=${(e: Event) => this.#setForm({ protocol: (e.target as HTMLSelectElement).value })}></uui-select>
          </label>
          <label class="grow">
            <span>Host name</span>
            <uui-input label="Host name" placeholder="www.example.com, or empty for any" .value=${f.host}
              @input=${(e: Event) => this.#setForm({ host: (e.target as HTMLInputElement).value })}></uui-input>
          </label>
          <label>
            <span>Port</span>
            <uui-input label="Port" type="number" min="1" max="65535" .value=${f.port}
              @input=${(e: Event) => this.#setForm({ port: (e.target as HTMLInputElement).value })}></uui-input>
          </label>
          <label>
            <span>IP address</span>
            <uui-input label="IP address" placeholder="*" .value=${f.address === '*' ? '' : f.address}
              @input=${(e: Event) => this.#setForm({ address: (e.target as HTMLInputElement).value })}></uui-input>
          </label>
          ${https
            ? html`<label class="full">
                <span>Certificate</span>
                <uui-select label="Certificate" .options=${certOptions}
                  @change=${(e: Event) => this.#setForm({ certificate: (e.target as HTMLSelectElement).value })}></uui-select>
                ${this._certsError ? html`<span class="error">${this._certsError}</span>` : nothing}
                ${f.host ? html`<span class="muted">With a host name the binding uses SNI, so several https sites can share the port.</span>` : nothing}
              </label>`
            : nothing}
        </div>
        <div class="row">
          <uui-button type="submit" look="primary" color="positive" label=${f.replace ? 'Save binding' : 'Add binding'}
            ?disabled=${!canSave || this._saving} .state=${this._saving ? 'waiting' : undefined}>
            ${f.replace ? 'Save binding' : 'Add binding'}
          </uui-button>
          <uui-button look="secondary" label="Cancel" ?disabled=${this._saving} @click=${() => (this._form = undefined)}>Cancel</uui-button>
        </div>
      </form>
    `;
  }

  render() {
    const s = this._state;
    if (!s) {
      return html`<uui-box headline="IIS">
        ${this._error ? html`<p class="error">${this._error}</p>` : html`<uui-loader-bar></uui-loader-bar>`}
      </uui-box>`;
    }
    return html`
      ${this._error ? html`<p class="error">${this._error}</p>` : nothing}
      <div class="layout">
        ${this.#renderInfo(s)} ${this.#renderControl(s)} ${this.#renderBindings(s)}
      </div>
    `;
  }

  static styles = [
    panelStyles,
    css`
      .layout {
        display: grid;
        grid-template-columns: repeat(2, minmax(280px, 1fr));
        gap: var(--uui-size-layout-1);
        align-items: stretch;
      }
      .wide {
        grid-column: 1 / -1;
      }
      dl {
        display: grid;
        grid-template-columns: max-content 1fr;
        gap: var(--uui-size-space-2) var(--uui-size-space-5);
        margin: 0;
      }
      dt {
        color: var(--uui-color-text-alt);
      }
      dd {
        margin: 0;
        overflow-wrap: anywhere;
      }
      code {
        font-size: 12px;
      }
      .control {
        display: flex;
        flex-direction: column;
        gap: var(--uui-size-space-5);
      }
      .tiles {
        display: grid;
        grid-template-columns: repeat(auto-fit, minmax(150px, 1fr));
        gap: var(--uui-size-space-4);
      }
      .tile {
        display: flex;
        flex-direction: column;
        align-items: flex-start;
        gap: var(--uui-size-space-2);
        padding: var(--uui-size-space-4);
        border: 1px solid var(--uui-color-border);
        border-left: 4px solid var(--uui-color-border-emphasis);
        border-radius: var(--uui-border-radius);
        background: var(--uui-color-surface-alt);
        min-width: 0;
      }
      .tile.state-positive {
        border-left-color: var(--uui-color-positive);
      }
      .tile.state-danger {
        border-left-color: var(--uui-color-danger);
      }
      .tile.state-warning {
        border-left-color: var(--uui-color-warning);
      }
      .tile-label {
        font-size: 11px;
        text-transform: uppercase;
        letter-spacing: 0.05em;
        color: var(--uui-color-text-alt);
      }
      .tile-name {
        font-weight: 700;
        max-width: 100%;
        overflow: hidden;
        text-overflow: ellipsis;
        white-space: nowrap;
      }
      .action-list {
        display: flex;
        flex-direction: column;
      }
      .action {
        display: flex;
        align-items: center;
        justify-content: space-between;
        gap: var(--uui-size-space-5);
        padding: var(--uui-size-space-4) 0;
        border-top: 1px solid var(--uui-color-border);
      }
      .action > div {
        display: flex;
        flex-direction: column;
        gap: var(--uui-size-space-1);
      }
      .action .muted {
        font-size: 12px;
      }
      .action uui-button {
        flex: none;
        min-width: 120px;
      }
      uui-table-cell.row-actions {
        text-align: right;
        white-space: nowrap;
      }
      .binding-form {
        margin-top: var(--uui-size-space-5);
        padding-top: var(--uui-size-space-4);
        border-top: 1px solid var(--uui-color-border);
      }
      .binding-form h4 {
        margin: 0 0 var(--uui-size-space-3);
      }
      .fields {
        display: flex;
        flex-wrap: wrap;
        gap: var(--uui-size-space-4);
      }
      .fields label {
        display: flex;
        flex-direction: column;
        gap: var(--uui-size-space-1);
        font-size: 12px;
      }
      .fields label > span:first-child {
        color: var(--uui-color-text-alt);
        font-weight: 700;
      }
      .fields .grow {
        flex: 1 1 240px;
      }
      .fields .full {
        flex: 1 1 100%;
      }
      @media (max-width: 900px) {
        .layout {
          grid-template-columns: 1fr;
        }
      }
    `,
  ];
}

customElements.define('uds-iis-panel', IisPanelElement);
