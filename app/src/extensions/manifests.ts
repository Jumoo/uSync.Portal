import type { Manifest } from './registry.js';

/**
 * The portal's own site views, for every site type. Each loads its element the first time it's
 * opened, so Vite builds every panel as its own chunk. Weight sets the tab order: higher first.
 * A site type's own views (Umbraco's logs, checks, indexes and cache) come from its component.
 */
export const manifests: Manifest[] = [
  {
    type: 'siteView',
    alias: 'uds.siteView.info',
    name: 'Site info',
    weight: 1000,
    element: () => import('../components/panels/info-panel.js'),
    elementName: 'uds-info-panel',
    meta: { label: 'Info', icon: 'info', ownBox: true },
  },
  {
    type: 'siteView',
    alias: 'uds.siteView.deploy',
    name: 'Git deploy',
    weight: 800,
    element: () => import('../components/panels/deploy-panel.js'),
    elementName: 'uds-deploy-panel',
    meta: { label: 'Deploy', icon: 'play', ownBox: true },
    conditions: { feature: 'deploy' },
  },
  {
    type: 'siteView',
    alias: 'uds.siteView.activity',
    name: 'Activity',
    weight: 100,
    element: () => import('../components/panels/activity-panel.js'),
    elementName: 'uds-activity-panel',
    meta: { label: 'Activity', icon: 'clipboard', ownBox: true },
  },
];
