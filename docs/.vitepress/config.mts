import { defineConfig } from 'vitepress';

// The docs site. `npm run docs:dev` to work on it, `npm run docs:build` to build it into
// docs/.vitepress/dist. GitHub Pages serves it at the root of https://portal.jumoo.co.uk. Set
// DOCS_BASE (e.g. /uSync.Portal/) only to serve it from a sub-path instead.
const base = process.env.DOCS_BASE ?? '/';

export default defineConfig({
  title: 'uSync.Portal',
  description: 'One dashboard for all your Umbraco sites.',
  lang: 'en-GB',
  base,
  cleanUrls: true,
  // the docs give local addresses (https://localhost:7080) to open, not pages on this site.
  ignoreDeadLinks: 'localhostLinks',
  lastUpdated: true,
  sitemap: { hostname: 'https://portal.jumoo.co.uk' },

  head: [
    ['link', { rel: 'icon', type: 'image/svg+xml', href: `${base}usync-badge.svg` }],
    ['link', { rel: 'preload', href: `${base}fonts/barlow-400-latin.woff2`, as: 'font', type: 'font/woff2', crossorigin: '' }],
    ['meta', { name: 'theme-color', content: '#1c4899' }],
    // The Jumoo brand is light by default whatever the OS prefers; dark mode is the visitor's
    // choice from the toggle. VitePress reads this key before the page paints.
    ['script', {}, "try{if(!localStorage.getItem('vitepress-theme-appearance'))localStorage.setItem('vitepress-theme-appearance','light')}catch(e){}"],
  ],

  themeConfig: {
    logo: { src: '/usync-badge.svg', alt: '' },
    siteTitle: 'uSync.Portal',

    nav: [
      { text: 'Guide', link: '/getting-started', activeMatch: '^/(getting-started|umbraco-sites|sites|features|deploys|alerts|sign-in|settings)' },
      { text: 'Hosting', link: '/hosting', activeMatch: '^/(hosting|docker|azure|security-model)' },
      { text: 'Extending', link: '/extending' },
      {
        text: 'More',
        items: [
          { text: 'Contributing', link: 'https://github.com/Jumoo/uSync.Portal/blob/main/CONTRIBUTING.md' },
          { text: 'Security policy', link: 'https://github.com/Jumoo/uSync.Portal/blob/main/SECURITY.md' },
          { text: 'Issues', link: 'https://github.com/Jumoo/uSync.Portal/issues' },
          { text: 'jumoo.co.uk', link: 'https://jumoo.co.uk' },
        ],
      },
    ],

    sidebar: [
      {
        text: 'Get started',
        items: [
          { text: 'Getting started', link: '/getting-started' },
          { text: 'Setting up an Umbraco site', link: '/umbraco-sites' },
        ],
      },
      {
        text: 'Configure',
        items: [
          { text: 'Sites', link: '/sites' },
          { text: 'Features', link: '/features' },
          { text: 'Deploys', link: '/deploys' },
          { text: 'Alerts', link: '/alerts' },
          { text: 'Sign-in', link: '/sign-in' },
          { text: 'Settings', link: '/settings' },
        ],
      },
      {
        text: 'Run',
        items: [
          { text: 'Hosting', link: '/hosting' },
          { text: 'Docker', link: '/docker' },
          { text: 'Azure App Service', link: '/azure' },
          { text: 'Security model', link: '/security-model' },
        ],
      },
      {
        text: 'Extend',
        items: [{ text: 'Writing components', link: '/extending' }],
      },
    ],

    outline: { level: [2, 3], label: 'On this page' },
    search: { provider: 'local' },
    socialLinks: [{ icon: 'github', link: 'https://github.com/Jumoo/uSync.Portal' }],
    editLink: {
      pattern: 'https://github.com/Jumoo/uSync.Portal/edit/main/docs/:path',
      text: 'Edit this page on GitHub',
    },
    docFooter: { prev: 'Previous', next: 'Next' },
    darkModeSwitchLabel: 'Appearance',
    footer: {
      message: 'uSync.Portal is experimental. Settings and packages may change before the first release.',
      copyright: 'Made by <a href="https://jumoo.co.uk">Jumoo</a>. Released under the <a href="https://github.com/Jumoo/uSync.Portal/blob/main/LICENSE">MPL-2.0</a> licence.',
    },
  },
});
