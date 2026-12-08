// Toasts and confirm dialogs, using UUI's containers in index.html.

type Color = 'default' | 'positive' | 'warning' | 'danger';

export function notify(headline: string, message = '', color: Color = 'default') {
  const container = document.querySelector('uui-toast-notification-container');
  if (!container) return;

  const toast = document.createElement('uui-toast-notification');
  toast.setAttribute('color', color);
  const layout = document.createElement('uui-toast-notification-layout');
  layout.setAttribute('headline', headline);
  layout.textContent = message;
  toast.append(layout);
  container.append(toast);
}

export function confirmAction(options: {
  headline: string;
  message: string;
  confirmLabel: string;
  color?: 'positive' | 'danger' | 'default';
}): Promise<boolean> {
  const container = document.querySelector('uui-modal-container');
  if (!container) return Promise.resolve(window.confirm(options.message));

  return new Promise((resolve) => {
    let answered = false;
    const answer = (value: boolean) => {
      if (answered) return;
      answered = true;
      resolve(value);
      (dialog as any).close?.();
    };

    const dialog = document.createElement('uui-modal-dialog');
    const layout = document.createElement('uui-dialog-layout');
    layout.setAttribute('headline', options.headline);

    const text = document.createElement('p');
    text.textContent = options.message;
    layout.append(text);

    const cancel = document.createElement('uui-button');
    cancel.setAttribute('slot', 'actions');
    cancel.setAttribute('label', 'Cancel');
    cancel.textContent = 'Cancel';
    cancel.addEventListener('click', () => answer(false));

    const ok = document.createElement('uui-button');
    ok.setAttribute('slot', 'actions');
    ok.setAttribute('look', 'primary');
    ok.setAttribute('color', options.color ?? 'positive');
    ok.setAttribute('label', options.confirmLabel);
    ok.textContent = options.confirmLabel;
    ok.addEventListener('click', () => answer(true));

    layout.append(cancel, ok);
    dialog.append(layout);

    dialog.addEventListener('uui:modal-close', () => answer(false));
    dialog.addEventListener('uui:modal-close-end', () => dialog.remove());
    container.append(dialog);
  });
}
