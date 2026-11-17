import { useEffect, useId, useMemo, useRef, useState, type KeyboardEvent } from 'react';
import { Check, ChevronDown, Search } from 'lucide-react';

export interface SelectOption { value: string; label: string; description?: string; keywords?: string; disabled?: boolean; }
export function filterSelectOptions(options: readonly SelectOption[], query: string): SelectOption[] {
  const terms = query.trim().toLocaleLowerCase().split(/\s+/).filter(Boolean);
  return options.filter((option) => terms.every((term) => `${option.label} ${option.description ?? ''} ${option.keywords ?? ''}`.toLocaleLowerCase().includes(term)));
}

export function SearchableSelect({ label, value, options, onChange, placeholder = '请选择', disabled = false, emptyLabel = '没有匹配项', className = '' }: {
  label: string; value: string; options: readonly SelectOption[]; onChange: (value: string) => void;
  placeholder?: string; disabled?: boolean; emptyLabel?: string; className?: string;
}) {
  const id = useId(); const root = useRef<HTMLDivElement>(null); const trigger = useRef<HTMLButtonElement>(null); const input = useRef<HTMLInputElement>(null);
  const popup = useRef<HTMLDivElement>(null);
  const [open, setOpen] = useState(false); const [query, setQuery] = useState(''); const [active, setActive] = useState(0); const [limit, setLimit] = useState(100);
  const selected = options.find((option) => option.value === value);
  const filtered = useMemo(() => filterSelectOptions(options, query), [options, query]);
  const visible = filtered.slice(0, limit);
  useEffect(() => {
    if (!open) return;
    const panel = popup.current;
    panel?.showPopover?.();
    const position = () => {
      const rect = trigger.current?.getBoundingClientRect();
      if (!panel || !rect) return;
      const width = Math.min(Math.max(rect.width, 260), window.innerWidth - 24);
      const below = window.innerHeight - rect.bottom - 12;
      const above = rect.top - 12;
      const height = Math.min(360, Math.max(below, above));
      Object.assign(panel.style, { width: `${width}px`, maxHeight: `${height}px`, left: `${Math.max(12, Math.min(rect.left, window.innerWidth - width - 12))}px`, top: below >= Math.min(300, above) ? `${rect.bottom + 4}px` : `${Math.max(12, rect.top - Math.min(height, panel.scrollHeight) - 4)}px` });
    };
    position();
    input.current?.focus();
    const outside = (event: PointerEvent) => { if (!root.current?.contains(event.target as Node)) setOpen(false); };
    document.addEventListener('pointerdown', outside); window.addEventListener('resize', position); window.addEventListener('scroll', position, true);
    return () => { document.removeEventListener('pointerdown', outside); window.removeEventListener('resize', position); window.removeEventListener('scroll', position, true); };
  }, [open]);
  useEffect(() => { if (open) root.current?.querySelector<HTMLElement>(`[data-index="${active}"]`)?.scrollIntoView({ block: 'nearest' }); }, [active, open]);
  function choose(option: SelectOption) { if (option.disabled) return; onChange(option.value); setOpen(false); trigger.current?.focus(); }
  function keys(event: KeyboardEvent) {
    if (event.key === 'Escape') { event.preventDefault(); event.stopPropagation(); setOpen(false); trigger.current?.focus(); }
    if (event.key === 'Tab') { trigger.current?.focus(); setOpen(false); }
    if (event.target !== input.current) return;
    if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
      event.preventDefault();
      if (event.key === 'ArrowDown' && active === visible.length - 1 && filtered.length > visible.length) {
        setLimit((count) => count + 100); setActive((index) => index + 1);
      } else setActive((index) => visible.length ? (index + (event.key === 'ArrowDown' ? 1 : -1) + visible.length) % visible.length : 0);
    }
    if (event.key === 'Home') { event.preventDefault(); setActive(0); }
    if (event.key === 'Enter') { event.preventDefault(); const item = visible[active]; if (item) choose(item); }
  }
  return <div ref={root} className={`resource-select form-field ${className}`}>
    <span id={`${id}-label`}>{label}</span>
    <button ref={trigger} type="button" role="combobox" aria-labelledby={`${id}-label`} aria-expanded={open} aria-controls={`${id}-list`} aria-haspopup="listbox" disabled={disabled} className="resource-select__trigger" onClick={() => { setQuery(''); setActive(0); setLimit(100); setOpen(!open); }} onKeyDown={(event) => { if (event.key === 'ArrowDown' && !open) { event.preventDefault(); setOpen(true); } }}>
      <span data-placeholder={!selected}>{selected?.label ?? (value ? '所选项目已不可用' : placeholder)}</span><ChevronDown />
    </button>
    {open ? <div ref={popup} popover="manual" className="resource-select__popup" onKeyDown={keys}>
      <div className="resource-select__search"><Search /><input ref={input} type="search" aria-label={`搜索${label}`} role="searchbox" value={query} aria-controls={`${id}-list`} aria-activedescendant={visible[active] ? `${id}-option-${active}` : undefined} onChange={(event) => { setQuery(event.target.value); setActive(0); setLimit(100); }} /></div>
      <div id={`${id}-list`} role="listbox" aria-label={label} className="resource-select__options">
        {visible.map((option, index) => <button type="button" role="option" key={option.value} id={`${id}-option-${index}`} data-index={index} data-active={index === active} aria-selected={option.value === value} aria-disabled={option.disabled} tabIndex={-1} onPointerMove={() => setActive(index)} onClick={() => choose(option)}>
          <span><strong>{option.label}</strong>{option.description ? <small>{option.description}</small> : null}</span>{option.value === value ? <Check /> : null}
        </button>)}
        {!filtered.length ? <div className="resource-select__empty" role="status">{emptyLabel}</div> : null}
      </div>
      {filtered.length > visible.length ? <button type="button" className="resource-select__more" onClick={() => setLimit((count) => count + 100)}>显示更多（{visible.length}/{filtered.length}）</button> : null}
    </div> : null}
  </div>;
}
