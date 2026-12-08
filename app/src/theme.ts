// The UUI themes both set their variables on :root, so only one can be on the page at a
// time. Keep each as text and swap the contents of one <style> element.
import light from '@umbraco-ui/uui/themes/light.css?inline';
import dark from '@umbraco-ui/uui/themes/dark.css?inline';

export type Theme = 'light' | 'dark';

const storageKey = 'uds-theme';
const systemDark = matchMedia('(prefers-color-scheme: dark)');

const style = document.createElement('style');
style.id = 'uds-theme';
document.head.prepend(style);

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
  style.textContent = theme === 'dark' ? dark : light;
  document.documentElement.style.colorScheme = theme;
}

systemDark.addEventListener('change', apply);
apply();
