import { ChevronDown } from 'lucide-react';

/** Bounded resource labels remain readable with touch and keyboard. */
export function CompactText({ value, secondary = false }: { value: string; secondary?: boolean }) {
  const className = `compact-text${secondary ? ' compact-text--secondary' : ''}`;
  if (value.length <= 32) return <span className={className} title={value}>{value}</span>;
  return <details className={className}>
    <summary title={value}><span>{value}</span><ChevronDown aria-hidden="true" /></summary>
    <div>{value}</div>
  </details>;
}
