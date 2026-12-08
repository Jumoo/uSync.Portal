// The UUI themes both set their variables on :root, so only one can be on the page at a
// time. Keep each as text and swap the rules of one constructed stylesheet: unlike a <style>
// element, it needs no 'unsafe-inline' in the Content-Security-Policy's style-src.
import light from '@umbraco-ui/uui/themes/light.css?inline';
import dark from '@umbraco-ui/uui/themes/dark.css?inline';

export type Theme = 'light' | 'dark';

const storageKey = 'uds-theme';
const systemDark = matchMedia('(prefers-color-scheme: dark)');

const sheet = new CSSStyleSheet();
// first, so the portal's own styles still come after it.
document.adoptedStyleSheets = [sheet, ...document.adoptedStyleSheets];

/** The theme in use: the one picked in the header, or the OS's until someone picks. */
export function getTheme(): Theme {
  const stored = localStorage.getItem(storageKey);
  if (stored === 'light' || stored === 'dark') return stored;
  return systemDark.matches ? 'dark' : 'light';
}

export function toggleTheme(): Theme {
  const next: Theme = getTheme() === 'dark' ? 'light' : 'dark';
  localStorage.setItem(storageKey, next);
  apply();
  return next;
}

function apply() {
  const theme = getTheme();
  sheet.replaceSync(theme === 'dark' ? dark : light);
  document.documentElement.style.colorScheme = theme;
}

systemDark.addEventListener('change', apply);
apply();
