import { useEffect, useRef } from 'react';
import Pagination from 'tdesign-react/es/pagination';
import ConfigProvider from 'tdesign-react/es/config-provider';
import zhCN from 'tdesign-react/es/locale/zh_CN';
import { PAGE_SIZE_OPTIONS } from './pagination';

export function TablePagination({ current, pageSize, total, start, end, onChange }: {
  current: number; pageSize: number; total: number; start: number; end: number; onChange: (page: number, size: number) => void;
}) {
  const root = useRef<HTMLElement>(null);
  useEffect(() => {
    const container = root.current;
    if (!container) return;
    function decorate() {
      // TDesign 1.18 renders pager controls as div/li. Keep its visuals and add native-equivalent keyboard semantics.
      const buttons = container?.querySelectorAll<HTMLElement>('.t-pagination__btn');
      buttons?.forEach((element, index) => { element.setAttribute('aria-label', ['第一页', '上一页', '下一页', '最后一页'][index] ?? '翻页'); });
      container?.querySelectorAll<HTMLElement>('.t-pagination__number').forEach((element) => {
        const page = Number(element.textContent);
        element.setAttribute('aria-label', page > 0 ? `第 ${page} 页` : '查看更多页码');
        if (element.classList.contains('t-is-current')) element.setAttribute('aria-current', 'page'); else element.removeAttribute('aria-current');
      });
      container?.querySelectorAll<HTMLElement>('.t-pagination__btn, .t-pagination__number').forEach((element) => {
        const disabled = element.classList.contains('t-is-disabled');
        element.setAttribute('role', 'button'); element.setAttribute('aria-disabled', String(disabled)); element.tabIndex = disabled ? -1 : 0;
      });
      container?.querySelector('.t-pagination__jump input')?.setAttribute('aria-label', '跳转页码');
      container?.querySelector('.t-pagination__select input')?.setAttribute('aria-label', '每页显示条数');
    }
    decorate();
    const observer = new MutationObserver(decorate);
    observer.observe(container, { childList: true, subtree: true, attributes: true, attributeFilter: ['class'] });
    return () => observer.disconnect();
  }, [current, pageSize, total]);
  return <nav ref={root} className="platform-pagination" aria-label="表格分页" onKeyDown={(event) => {
    const target = (event.target as HTMLElement).closest<HTMLElement>('.t-pagination__btn, .t-pagination__number');
    if (target && ['Enter', ' '].includes(event.key)) { event.preventDefault(); if (target.getAttribute('aria-disabled') !== 'true') target.click(); }
  }}><ConfigProvider globalConfig={zhCN}>
    <Pagination current={current} pageSize={pageSize} total={total} pageSizeOptions={[...PAGE_SIZE_OPTIONS]} showJumper showFirstAndLastPageBtn foldedMaxPageBtn={5} maxPageBtn={7} totalContent={<span aria-live="polite">共 {total} 条<span className="platform-pagination__range">（{start}–{end}）</span></span>} onChange={({ current: next, pageSize: nextSize }) => onChange(nextSize === pageSize ? next : 1, nextSize)} />
  </ConfigProvider></nav>;
}
