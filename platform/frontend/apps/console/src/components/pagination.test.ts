import { describe, expect, it } from 'vitest';
import { clampPage, paginate, paginationItems, paginationRange } from './pagination';

describe('pagination helpers', () => {
  it('uses stable ranges for the default ten-row page', () => {
    expect(paginationRange(1, 83, 10)).toEqual({ currentPage: 1, pageCount: 9, start: 1, end: 10 });
    expect(paginationRange(9, 83, 10)).toEqual({ currentPage: 9, pageCount: 9, start: 81, end: 83 });
  });

  it('clamps pages when filters or page size reduce the result set', () => {
    expect(clampPage(8, 12, 10)).toBe(2);
    expect(clampPage(0, 0, 10)).toBe(1);
    expect(paginate(Array.from({ length: 23 }, (_, index) => index + 1), 3, 10)).toEqual([21, 22, 23]);
  });

  it('creates compact page buttons for long result sets', () => {
    expect(paginationItems(1, 12)).toEqual([1, 2, 3, 4, 5, 'ellipsis-end', 12]);
    expect(paginationItems(6, 12)).toEqual([1, 'ellipsis-start', 5, 6, 7, 'ellipsis-end', 12]);
    expect(paginationItems(12, 12)).toEqual([1, 'ellipsis-start', 8, 9, 10, 11, 12]);
  });
});
