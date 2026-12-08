import type { Manifest } from './registry.js';

/**
 * The portal's own site views. Each loads its element the first time it's opened, so Vite
 * builds every panel as its own chunk. Weight sets the tab order: higher first.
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
    alias: 'uds.siteView.publisher',
    name: 'uSync Publisher',
    weight: 900,
    element: () => import('../components/panels/publisher-panel.js'),
    elementName: 'uds-publisher-panel',
    meta: { label: 'Publisher', icon: 'sync', ownBox: true },
    conditions: { feature: 'publisher' },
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
    alias: 'uds.siteView.logs',
    name: 'Log viewer',
    weight: 700,
    element: () => import('../components/panels/logs-panel.js'),
    elementName: 'uds-logs-panel',
    meta: { label: 'Logs', icon: 'clipboard' },
    conditions: { feature: 'logs' },
  },
  {
    type: 'siteView',
    alias: 'uds.siteView.checks',
    name: 'Health checks',
    weight: 600,
    element: () => import('../components/panels/health-panel.js'),
    elementName: 'uds-health-panel',
    meta: { label: 'Checks', icon: 'check', ownBox: true },
    conditions: { feature: 'health' },
  },
  {
    type: 'siteView',
    alias: 'uds.siteView.indexes',
    name: 'Examine indexes',
    weight: 500,
    element: () => import('../components/panels/index-panel.js'),
    elementName: 'uds-index-panel',
    meta: { label: 'Indexes', icon: 'search' },
    conditions: { feature: 'indexes' },
  },
  {
    type: 'siteView',
    alias: 'uds.siteView.cache',
    name: 'Published cache',
    weight: 400,
    element: () => import('../components/panels/cache-panel.js'),
    elementName: 'uds-cache-panel',
    meta: { label: 'Cache', icon: 'document' },
    conditions: { feature: 'cache' },
  },
];
