import type { PropsWithChildren } from 'react';
import './ui.css';

export type StatusTone = 'healthy' | 'danger' | 'neutral' | 'warning' | 'info';

export function StatusBadge({ children, tone = 'neutral' }: PropsWithChildren<{ tone?: StatusTone }>) {
  return <span className={`ui-status ui-status--${tone}`}>{children}</span>;
}
