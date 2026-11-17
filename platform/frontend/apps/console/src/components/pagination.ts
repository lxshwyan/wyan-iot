export const DEFAULT_PAGE_SIZE = 10;
export const PAGE_SIZE_OPTIONS = [10, 15, 20, 50, 100] as const;

export type PaginationItem = number | 'ellipsis-start' | 'ellipsis-end';

export function clampPage(page: number, totalItems: number, pageSize: number): number {
  const pageCount = Math.max(1, Math.ceil(totalItems / Math.max(1, pageSize)));
  return Math.min(Math.max(1, Math.trunc(page) || 1), pageCount);
}

export function paginationRange(page: number, totalItems: number, pageSize: number) {
  const currentPage = clampPage(page, totalItems, pageSize);
  const pageCount = Math.max(1, Math.ceil(totalItems / Math.max(1, pageSize)));
  const start = totalItems === 0 ? 0 : (currentPage - 1) * pageSize + 1;
  const end = Math.min(totalItems, currentPage * pageSize);
  return { currentPage, pageCount, start, end };
}

export function paginationItems(page: number, pageCount: number): PaginationItem[] {
  const total = Math.max(1, Math.trunc(pageCount) || 1);
  const current = Math.min(Math.max(1, Math.trunc(page) || 1), total);
  if (total <= 7) return Array.from({ length: total }, (_, index) => index + 1);

  if (current <= 4) return [1, 2, 3, 4, 5, 'ellipsis-end', total];
  if (current >= total - 3) return [1, 'ellipsis-start', total - 4, total - 3, total - 2, total - 1, total];
  return [1, 'ellipsis-start', current - 1, current, current + 1, 'ellipsis-end', total];
}

export function paginate<T>(items: readonly T[], page: number, pageSize: number): T[] {
  const { currentPage } = paginationRange(page, items.length, pageSize);
  return items.slice((currentPage - 1) * pageSize, currentPage * pageSize);
}
