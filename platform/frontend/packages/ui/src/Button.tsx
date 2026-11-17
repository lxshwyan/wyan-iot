import type { ButtonHTMLAttributes, PropsWithChildren } from 'react';
import './ui.css';

type ButtonProps = PropsWithChildren<
  ButtonHTMLAttributes<HTMLButtonElement> & {
    variant?: 'primary' | 'secondary' | 'danger' | 'ghost';
    size?: 'default' | 'small' | 'icon';
  }
>;

export function Button({ children, className = '', variant = 'primary', size = 'default', type = 'button', ...props }: ButtonProps) {
  return (
    <button type={type} className={`ui-button ui-button--${variant} ui-button--${size} ${className}`.trim()} {...props}>
      {children}
    </button>
  );
}
