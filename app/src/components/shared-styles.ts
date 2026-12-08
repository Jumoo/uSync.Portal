import { css } from 'lit';

export const panelStyles = css`
  :host {
    display: block;
  }
  .row {
    display: flex;
    align-items: center;
    gap: var(--uui-size-space-3);
    flex-wrap: wrap;
    margin: var(--uui-size-space-3) 0;
  }
  .muted {
    color: var(--uui-color-text-alt);
  }
  .error {
    color: var(--uui-color-danger-standalone);
  }
  .empty {
    color: var(--uui-color-text-alt);
    font-style: italic;
  }
  uui-table {
    font-size: 13px;
  }
  uui-table-cell.num {
    text-align: right;
    font-variant-numeric: tabular-nums;
  }
  uui-loader-bar {
    margin: var(--uui-size-space-3) 0;
  }
  a {
    color: var(--uui-color-interactive);
  }
`;
