/**
 * What component packages build against: `import { LitElement, html, api } from '@usync/portal'`.
 *
 * The build puts this module at a fixed URL, /sdk/portal.js, and component builds rewrite
 * '@usync/portal' to that URL (see src/*\/client/vite.config.ts). So a component's views share
 * the portal's own copy of Lit and its helpers instead of bundling their own. UUI elements are
 * registered by the portal; components just use the tags.
 */
export * from 'lit';
export { keyed } from 'lit/directives/keyed.js';

export { api, describeError, sleep, has, isType, shortSha, safeHref, type ApiResult, type PartResult, type Site, type SiteStatus, type StatusFact } from './api.js';
export { notify, confirmAction } from './ui.js';
export { panelStyles } from './components/shared-styles.js';
export { extensions, type Manifest, type ManifestInfoSection, type ManifestOverviewColumn, type ManifestSiteView, type SiteViewContext } from './extensions/registry.js';
export { siteStates, statusLevel, shortVersion, type SiteState } from './site-state.js';
