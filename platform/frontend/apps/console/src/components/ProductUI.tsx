import { TablePagination as TablePager } from './TablePagination';
import { cloneElement, isValidElement, useEffect, useId, useMemo, useRef, useState, type FormEvent, type ReactNode } from 'react';
import { AlertCircle, ChevronRight, Inbox, Search, X } from 'lucide-react';
import { Button, Card, StatusBadge, type StatusTone } from '@iot-platform/ui';
import type { DataRow } from '../app/PlatformContext';
import { DEFAULT_PAGE_SIZE, paginate, paginationRange } from './pagination';
import './product-ui.css';

export function PageHeader({ title, description, actions }: { title: string; description: string; actions?: ReactNode }) {
  return (
    <header className="page-header">
      <div className="page-header__copy"><h1 title={description}>{title}</h1></div>
      {actions ? <div className="page-header__actions">{actions}</div> : null}
    </header>
  );
}

export function MetricCard({ label, value, note, tone = 'neutral', icon, accent, unit }: {
  label: string; value: ReactNode; note?: ReactNode; tone?: StatusTone; icon?: ReactNode;
  accent?: 'blue' | 'teal' | 'violet' | 'amber' | 'slate'; unit?: string;
}) {
  return (
    <Card className={`metric-card ${icon ? 'metric-card--with-icon' : ''}`} accent={accent ?? (tone === 'healthy' ? 'teal' : tone === 'warning' || tone === 'danger' ? 'amber' : 'blue')}>
      <div className="metric-card__content">
      {icon ? <span className="metric-card__icon" aria-hidden="true">{icon}</span> : null}
      <div className="metric-card__copy"><div className="metric-card__top"><span>{label}</span></div>
      <div className="metric-card__value" data-tone={tone}>{value}{unit ? <small>{unit}</small> : null}</div>
      {note ? <p>{note}</p> : null}
      </div></div>
    </Card>
  );
}

export interface TableColumn<T extends DataRow = DataRow> {
  key: string;
  label: string;
  width?: string;
  render?: (row: T) => ReactNode;
}

export interface TablePagination {
  page: number;
  pageSize: number;
  total: number;
  onChange: (page: number, pageSize: number) => void;
}

export function DataTable<T extends DataRow>({ rows, columns, rowKey = 'id', onRowClick, rowActionLabel = '操作', empty = '暂无数据', pageSize = DEFAULT_PAGE_SIZE, pagination, showPagination = true, headerStyle = 'soft', emptyHeader = false }: {
  rows: T[];
  columns: readonly TableColumn<T>[];
  rowKey?: string;
  onRowClick?: (row: T) => void;
  rowActionLabel?: string;
  empty?: string;
  pageSize?: number;
  pagination?: TablePagination;
  showPagination?: boolean;
  headerStyle?: 'soft' | 'accent';
  emptyHeader?: boolean;
}) {
  const [page, setPage] = useState(1);
  const [currentPageSize, setCurrentPageSize] = useState(pageSize);
  const total = pagination?.total ?? rows.length;
  const size = pagination?.pageSize ?? currentPageSize;
  const { currentPage, start, end } = paginationRange(pagination?.page ?? page, total, size);
  useEffect(() => { if (!pagination) setPage(currentPage); }, [currentPage, pagination]);
  useEffect(() => setCurrentPageSize(pageSize), [pageSize]);
  if (total === 0 && !emptyHeader) return <EmptyState label={empty} />;
  const visibleRows = !showPagination || pagination ? rows : paginate(rows, currentPage, size);
  function changePage(next: number, nextSize = size) {
    if (pagination) pagination.onChange(next, nextSize);
    else { setPage(next); setCurrentPageSize(nextSize); }
  }
  return (
    <div className="data-table-region" data-header-style={headerStyle}>
      <div className="data-table-wrap">
        <table className="data-table">
          <colgroup>{columns.map((column) => <col key={column.key} style={column.width ? { width: column.width } : undefined} />)}{onRowClick ? <col className="data-table__action-column" /> : null}</colgroup>
          <thead><tr>{columns.map((column) => <th scope="col" key={column.key}>{column.label}</th>)}{onRowClick ? <th scope="col" className="data-table__action-heading">{rowActionLabel}</th> : null}</tr></thead>
          <tbody>{visibleRows.map((row, index) => (
            <tr key={formatValue(row[rowKey] ?? ((currentPage - 1) * currentPageSize + index))}>
              {columns.map((column) => {
                const rendered = column.render?.(row) ?? formatValue(row[column.key]);
                return <td key={column.key} title={typeof rendered === 'string' ? rendered : undefined}>{rendered}</td>;
              })}
              {onRowClick ? <td className="data-table__row-action"><button type="button" onClick={() => onRowClick(row)}>{rowActionLabel}<ChevronRight aria-hidden="true" /></button></td> : null}
            </tr>
          ))}{!visibleRows.length ? <tr><td className="data-table__empty" colSpan={columns.length + (onRowClick ? 1 : 0)}><EmptyState label={empty} /></td></tr> : null}</tbody>
        </table>
      </div>
      {showPagination && total > 0 ? <TablePager current={currentPage} pageSize={size} total={total} start={start} end={end} onChange={changePage} /> : null}
    </div>
  );
}

export function TableToolbar({ search, onSearch, placeholder = '搜索名称或标识', actions }: {
  search: string; onSearch: (value: string) => void; placeholder?: string; actions?: ReactNode;
}) {
  return (
    <div className="table-toolbar">
      <label className="search-field"><Search aria-hidden="true" /><input type="search" aria-label={placeholder} value={search} onChange={(event) => onSearch(event.target.value)} placeholder={placeholder} /></label>
      {actions ? <div className="table-toolbar__actions">{actions}</div> : null}
    </div>
  );
}

export function useFilteredRows<T extends DataRow>(rows: T[], search: string, keys: readonly string[]): T[] {
  return useMemo(() => {
    const keyword = search.trim().toLocaleLowerCase();
    if (!keyword) return rows;
    return rows.filter((row) => keys.some((key) => formatValue(row[key]).toLocaleLowerCase().includes(keyword)));
  }, [rows, search, keys]);
}

export function EmptyState({ label, detail, tone = 'neutral', action }: {
  label: string; detail?: string; tone?: 'neutral' | 'danger'; action?: ReactNode;
}) {
  return (
    <div className={`empty-state empty-state--${tone}`}>
      {tone === 'danger' ? <AlertCircle aria-hidden="true" /> : <Inbox aria-hidden="true" />}
      <strong>{label}</strong>
      {detail ? <span>{detail}</span> : null}
      {action}
    </div>
  );
}

export function SkeletonTable({ rows = 6 }: { rows?: number }) {
  return <div className="skeleton-table" role="status" aria-live="polite" aria-label="加载中">{Array.from({ length: rows }, (_, index) => <span key={index} />)}</div>;
}

export function LoadingTable({ loading, error, children, onRetry }: { loading: boolean; error: string | null; children: ReactNode; onRetry?: () => void }) {
  if (loading) return <SkeletonTable />;
  if (error) return <EmptyState label="数据加载失败" detail={error} tone="danger" action={onRetry ? <Button variant="secondary" onClick={onRetry}>重新加载</Button> : undefined} />;
  return children;
}

export function Modal({ open, title, description, onClose, children, footer, wide = false }: {
  open: boolean; title: string; description?: string; onClose: () => void;
  children: ReactNode; footer?: ReactNode; wide?: boolean;
}) {
  const titleId = useId();
  const descriptionId = useId();
  const dialogRef = useRef<HTMLElement>(null);
  const onCloseRef = useRef(onClose);
  useEffect(() => { onCloseRef.current = onClose; }, [onClose]);
  useEffect(() => {
    if (!open) return undefined;
    const previousFocus = document.activeElement instanceof HTMLElement ? document.activeElement : null;
    const previousOverflow = document.body.style.overflow;
    document.body.style.overflow = 'hidden';
    if (!dialogRef.current?.contains(document.activeElement)) dialogRef.current?.focus({ preventScroll: true });
    const onKeyDown = (event: globalThis.KeyboardEvent) => {
      if (event.key === 'Escape') {
        onCloseRef.current();
        return;
      }
      if (event.key !== 'Tab' || !dialogRef.current) return;
      const focusable = Array.from(dialogRef.current.querySelectorAll<HTMLElement>(
        'a[href], button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])',
      )).filter((element) => !element.hidden && element.getAttribute('aria-hidden') !== 'true' && element.getClientRects().length > 0);
      if (focusable.length === 0) {
        event.preventDefault();
        dialogRef.current.focus({ preventScroll: true });
        return;
      }
      const first = focusable[0];
      const last = focusable[focusable.length - 1];
      const active = document.activeElement;
      if (event.shiftKey && (active === first || !dialogRef.current.contains(active))) {
        event.preventDefault();
        last?.focus();
      } else if (!event.shiftKey && active === last) {
        event.preventDefault();
        first?.focus();
      }
    };
    window.addEventListener('keydown', onKeyDown);
    return () => {
      window.removeEventListener('keydown', onKeyDown);
      document.body.style.overflow = previousOverflow;
      previousFocus?.focus({ preventScroll: true });
    };
  }, [open]);
  if (!open) return null;
  return (
    <div className="modal-backdrop" role="presentation" onMouseDown={(event) => { if (event.target === event.currentTarget) onClose(); }}>
      <section ref={dialogRef} className={`modal ${wide ? 'modal--wide' : ''}`} role="dialog" aria-modal="true" aria-labelledby={titleId} aria-describedby={description ? descriptionId : undefined} tabIndex={-1}>
        <header className="modal__header"><div><h2 id={titleId} title={title}>{title}</h2>{description ? <p id={descriptionId} title={description}>{description}</p> : null}</div><Button variant="ghost" size="icon" onClick={onClose} aria-label="关闭"><X /></Button></header>
        <div className="modal__body">{title.length > 80 || (description?.length ?? 0) > 120 ? <details className="modal__full-title"><summary>完整名称与信息</summary><p>{title}</p>{description ? <p>{description}</p> : null}</details> : null}{children}</div>
        {footer ? <footer className="modal__footer">{footer}</footer> : null}
      </section>
    </div>
  );
}

export function FormField({ label, children, wide = false, hint }: { label: string; children: ReactNode; wide?: boolean; hint?: string }) {
  const id = useId();
  const control = isValidElement<Record<string, unknown>>(children) && typeof children.type === 'string' && ['input', 'select', 'textarea'].includes(children.type)
    ? cloneElement(children, { 'aria-labelledby': id, ...(hint ? { 'aria-describedby': `${id}-hint` } : {}) }) : children;
  return <label className={`form-field ${wide ? 'form-field--wide' : ''}`}><span id={id}>{label}</span>{control}{hint ? <small id={`${id}-hint`}>{hint}</small> : null}</label>;
}

export function SubmitForm({ onSubmit, children, className = '' }: { onSubmit: () => void | Promise<void>; children: ReactNode; className?: string }) {
  function submit(event: FormEvent) {
    event.preventDefault();
    void onSubmit();
  }
  return <form className={`form-grid ${className}`.trim()} onSubmit={submit}>{children}</form>;
}

export function Notice({ children, tone = 'info' }: { children: ReactNode; tone?: 'info' | 'warning' | 'danger' | 'success' }) {
  return <div className={`notice notice--${tone}`} role={tone === 'danger' ? 'alert' : 'status'} aria-live="polite">{children}</div>;
}

export function ConfirmAction({ children, title, description, confirmation, confirmLabel = '确认操作', pendingLabel = '处理中…', onConfirm, disabled = false, size = 'default', variant = 'danger' }: {
  children: ReactNode;
  title: string;
  description: string;
  confirmation?: string;
  confirmLabel?: string;
  pendingLabel?: string;
  onConfirm: () => void | Promise<void>;
  disabled?: boolean;
  size?: 'default' | 'small';
  variant?: 'primary' | 'danger';
}) {
  const [open, setOpen] = useState(false);
  const [pending, setPending] = useState(false);
  const dialogRef = useRef<HTMLDialogElement>(null);
  const titleId = useId();
  const descriptionId = useId();

  useEffect(() => {
    const dialog = dialogRef.current;
    if (!dialog) return;
    if (open && !dialog.open) dialog.showModal();
    if (!open && dialog.open) dialog.close();
  }, [open]);

  async function confirm() {
    setPending(true);
    try {
      await onConfirm();
      setOpen(false);
    } finally {
      setPending(false);
    }
  }

  return <>
    <Button variant={variant} size={size} disabled={disabled || pending} onClick={() => setOpen(true)}>{children}</Button>
    <dialog ref={dialogRef} className="confirm-dialog" aria-labelledby={titleId} aria-describedby={descriptionId} onCancel={(event) => { event.preventDefault(); if (!pending) setOpen(false); }} onClose={() => setOpen(false)}>
      <header><h2 id={titleId}>{title}</h2><p id={descriptionId}>{description}</p></header>
      {confirmation ? <Notice tone="warning">{confirmation}</Notice> : null}
      <footer><Button variant="secondary" disabled={pending} onClick={() => setOpen(false)}>取消</Button><Button variant={variant} disabled={pending} onClick={() => void confirm()}>{pending ? pendingLabel : confirmLabel}</Button></footer>
    </dialog>
  </>;
}

export function StatusText({ status, label }: { status: unknown; label?: string }) {
  const value = formatValue(status);
  const normalized = value.toLocaleLowerCase();
  const tone = statusTone(normalized);
  return <StatusBadge tone={tone}>{label ?? statusLabel(value)}</StatusBadge>;
}

export function AlarmStatus({ status }: { status: unknown }) {
  const value = formatValue(status);
  const label = ({ Active: '活动', Acknowledged: '已确认', Recovered: '已恢复', Closed: '已关闭' } as Record<string, string>)[value] ?? value;
  const tone = value === 'Active' || value === 'Acknowledged' ? 'warning' : statusTone(value);
  return <StatusBadge tone={tone}>{label}</StatusBadge>;
}

export function statusTone(value: string): StatusTone {
  const status = value.toLowerCase();
  if (['failed', 'offline', 'critical', 'urgent', 'rejected', 'revoked', 'decommissioned', 'denied', 'missing', 'faulted', 'requiredmissing', 'bad', 'timedout', 'expired'].includes(status)) return 'danger';
  if (['completedwithfailures', 'warning', 'high', 'pending', 'provisioning', 'dispatching', 'running', 'inprogress', 'escalating', 'unread', 'draft', 'capacityreached', 'uncertain', 'pendingverification'].includes(status)) return 'warning';
  if (['read', 'active', 'online', 'healthy', 'ready', 'published', 'succeeded', 'completed', 'delivered', 'allowed', 'available', 'connected', 'ingressmanaged', 'good', 'recovered', 'closed'].includes(status)) return 'healthy';
  return 'neutral';
}

export function formatValue(value: unknown): string {
  if (value === null || value === undefined || value === '') return '暂无';
  if (Array.isArray(value)) return value.map(formatValue).join('、');
  if (typeof value === 'object') return JSON.stringify(value);
  return String(value);
}

export function formatTelemetryValue(value: unknown): string {
  if (typeof value !== 'number' || !Number.isFinite(value)) return formatValue(value);
  const magnitude = Math.abs(value);
  return new Intl.NumberFormat('zh-CN', {
    maximumSignificantDigits: 6,
    notation: magnitude >= 1e9 || magnitude > 0 && magnitude < .001 ? 'scientific' : 'standard',
  }).format(value);
}

export function formatDate(value: unknown): string {
  if (!value) return '暂无';
  const date = new Date(String(value));
  return Number.isNaN(date.getTime()) ? formatValue(value) : date.toLocaleString('zh-CN', { hour12: false });
}

export function deviceKindLabel(value: unknown): string {
  return ({ Device: '直连设备', Gateway: '网关', Child: '子设备' } as Record<string, string>)[String(value)] ?? formatValue(value);
}

function statusLabel(status: string): string {
  const labels: Record<string, string> = {
    Active: '启用', Disabled: '停用', Provisioning: '待激活', Decommissioned: '已退役', Revoked: '已吊销',
    Online: '在线', Offline: '离线', Unknown: '未知', Published: '已发布', Draft: '草稿',
    Deprecated: '已废弃', Open: '待处理', Acknowledged: '已确认', Recovered: '已恢复', Closed: '已关闭',
    Succeeded: '成功', Failed: '失败', Rejected: '拒绝', TimedOut: '超时', Expired: '过期', Cancelled: '已取消',
    Accepted: '已受理', Dispatching: '发送中', Running: '执行中', Completed: '已完成', CompletedWithFailures: '部分失败',
    Ready: '就绪', Healthy: '正常', Denied: '拒绝', Allowed: '允许', Delivered: '已送达', Pending: '等待中',
    Missing: '未安装', Available: '已安装', Faulted: '故障', Connected: '已连接', IngressManaged: '接入层托管', RequiredMissing: '缺少网关', NotRequired: '暂不需要',
    Good: '正常', Uncertain: '不确定', Bad: '异常', Device: '设备上报', Driver: '驱动采集',
    Stopped: '已停止', CapacityReached: '达到容量上限', Escalating: '升级中', Exhausted: '升级已完成',
    InProgress: '处理中', PendingVerification: '待复核', Read: '已读', Unread: '未读',
    Critical: '严重', Warning: '警告', Info: '信息', Urgent: '紧急', High: '高', Normal: '普通', Low: '低',
  };
  return labels[status] ?? status;
}
