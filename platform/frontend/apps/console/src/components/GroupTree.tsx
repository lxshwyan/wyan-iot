import { useMemo, useRef, useState } from 'react';
import { ChevronDown, ChevronRight, Folder, FolderOpen, FolderTree, Search } from 'lucide-react';
import type { DataRow } from '../app/PlatformContext';
import { flattenDeviceGroups, resolveGroupDeviceIds } from './device-scope';

export function GroupTree({ groups, value, onChange, label = '设备分组' }: { groups: readonly DataRow[]; value: string; onChange: (id: string) => void; label?: string }) {
  const rows = useMemo(() => flattenDeviceGroups(groups), [groups]);
  const [mobileOpen, setMobileOpen] = useState(false);
  const [search, setSearch] = useState(''); const [collapsed, setCollapsed] = useState<Set<string>>(() => new Set()); const root = useRef<HTMLDivElement>(null);
  const byId = useMemo(() => new Map(rows.map((row) => [String(row.id), row])), [rows]);
  const parents = useMemo(() => new Set(groups.filter((row) => row.parentGroupId).map((row) => String(row.parentGroupId))), [groups]);
  const counts = useMemo(() => new Map(groups.map((row) => [String(row.id), resolveGroupDeviceIds(groups, String(row.id))?.size ?? 0])), [groups]);
  const visible = rows.filter((row) => {
    if (search.trim()) return String(row.__path).toLocaleLowerCase().includes(search.trim().toLocaleLowerCase()) || rows.some((child) => String(child.__path).startsWith(String(row.__path) + ' / ') && String(child.name).toLocaleLowerCase().includes(search.trim().toLocaleLowerCase()));
    const seen = new Set<string>(); let parent = String(row.parentGroupId ?? '');
    while (parent && !seen.has(parent)) { if (collapsed.has(parent)) return false; seen.add(parent); parent = String(byId.get(parent)?.parentGroupId ?? ''); }
    return true;
  });
  const focusableId = visible.some((row) => String(row.id) === value) ? value : String(visible[0]?.id ?? '');
  function toggle(id: string) { setCollapsed((current) => { const next = new Set(current); if (next.has(id)) next.delete(id); else next.add(id); return next; }); }
  return <aside className="group-navigator" data-open={mobileOpen}>
    <header><FolderTree /><strong>{label}</strong><button type="button" className="group-navigator__toggle" aria-label={`${mobileOpen ? '收起' : '展开'}${label}`} aria-expanded={mobileOpen} onClick={() => setMobileOpen(!mobileOpen)}><ChevronDown /></button></header>
    <div className="group-navigator__body">
    <label className="group-navigator__search"><Search /><input type="search" aria-label={`搜索${label}`} placeholder="搜索分组" value={search} onChange={(event) => setSearch(event.target.value)} /></label>
    <button type="button" className="group-navigator__all" data-selected={!value} onClick={() => onChange('')}><FolderTree />全部设备</button>
    <div ref={root} role="tree" aria-label={label} className="group-navigator__tree">
      {visible.map((row, index) => {
        const id = String(row.id); const hasChildren = parents.has(id); const expanded = Boolean(search) || !collapsed.has(id);
        return <div key={id} role="treeitem" aria-label={String(row.__displayName)} aria-level={Number(row.__depth) + 1} aria-selected={value === id} {...(hasChildren ? { 'aria-expanded': expanded } : {})} tabIndex={focusableId === id ? 0 : -1} data-selected={value === id} className="group-navigator__item" style={{ paddingLeft: `${.5 + Number(row.__depth) * 1.1}rem` }} onClick={() => onChange(id)} onKeyDown={(event) => {
          const elements = Array.from(root.current?.querySelectorAll<HTMLElement>('[role="treeitem"]') ?? []);
          if (['ArrowDown', 'ArrowUp', 'ArrowLeft', 'ArrowRight', 'Home', 'End', 'Enter', ' '].includes(event.key)) event.preventDefault();
          if (event.key === 'Enter' || event.key === ' ') onChange(id);
          if (event.key === 'ArrowDown') elements[Math.min(elements.length - 1, index + 1)]?.focus();
          if (event.key === 'ArrowUp') elements[Math.max(0, index - 1)]?.focus();
          if (event.key === 'Home') elements[0]?.focus(); if (event.key === 'End') elements.at(-1)?.focus();
          if (event.key === 'ArrowRight' && hasChildren) { if (!expanded) toggle(id); else elements[index + 1]?.focus(); }
          if (event.key === 'ArrowLeft') { if (hasChildren && expanded) toggle(id); else root.current?.querySelector<HTMLElement>(`[data-group-index="${rows.findIndex((item) => item.id === row.parentGroupId)}"]`)?.focus(); }
        }} data-group-index={rows.indexOf(row)}>
          {hasChildren ? <button type="button" tabIndex={-1} aria-label={`${expanded ? '收起' : '展开'}${String(row.name)}`} onClick={(event) => { event.stopPropagation(); toggle(id); }}>{expanded ? <ChevronDown /> : <ChevronRight />}</button> : <span className="group-navigator__spacer" />}
          {value === id ? <FolderOpen /> : <Folder />}<span title={String(row.__path)}>{String(row.__displayName)}</span><small>{counts.get(id)}</small>
        </div>;
      })}
      {!visible.length ? <p className="group-navigator__empty">{groups.length ? '没有匹配分组' : '尚无设备分组'}</p> : null}
    </div>
    </div>
  </aside>;
}
