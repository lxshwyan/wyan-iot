import type { PropsWithChildren, ReactNode } from 'react';
import './ui.css';

export function Card({ children, title, description, actions, icon, accent, className = '' }: PropsWithChildren<{
  title?: string;
  description?: string;
  actions?: ReactNode;
  icon?: ReactNode;
  accent?: 'blue' | 'teal' | 'violet' | 'amber' | 'slate';
  className?: string;
}>) {
  return (
    <section className={`ui-card ${className}`.trim()} data-accent={accent}>
      {title || actions ? <header className="ui-card__header">
        <div className="ui-card__heading">
          {icon ? <span className="ui-card__heading-icon" aria-hidden="true">{icon}</span> : null}
          <div>
          {title ? <h2>{title}</h2> : null}
          {description ? <p>{description}</p> : null}
          </div>
        </div>
        {actions ? <div className="ui-card__actions">{actions}</div> : null}
      </header> : null}
      <div>{children}</div>
    </section>
  );
}
