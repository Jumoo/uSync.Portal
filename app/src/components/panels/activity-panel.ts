import { LitElement, html } from 'lit';

import type { Site } from '../../api.js';
import { panelStyles } from '../shared-styles.js';
import '../activity-list.js';

/** A site's Activity tab: what people have done to this site from the portal. */
export class ActivityPanelElement extends LitElement {
  static properties = {
    site: { attribute: false },
  };

  declare site: Site;

  render() {
    return html`<uui-box headline="Activity">
      <uui-button slot="header-actions" compact look="outline" label="Reload"
        @click=${() => this.renderRoot.querySelector<HTMLElement & { load(): void }>('uds-activity-list')?.load()}>
        <uui-icon name="sync"></uui-icon> Reload
      </uui-button>
      <uds-activity-list .site=${this.site.id}></uds-activity-list>
    </uui-box>`;
  }

  static styles = panelStyles;
}

customElements.define('uds-activity-panel', ActivityPanelElement);
