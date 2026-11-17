import type { DataRow } from '../app/PlatformContext';
export interface ExportColumn { key: string; label: string; }
export function downloadJson(filename: string, value: unknown): void {
  const url = URL.createObjectURL(new Blob([JSON.stringify(value, null, 2)], { type: 'application/json' }));
  const anchor = document.createElement('a');
  anchor.href = url; anchor.download = filename.replace(/[\\/:*?"<>|]/g, '_') + '.json';
  anchor.click(); window.setTimeout(() => URL.revokeObjectURL(url), 1000);
}
export function csvText(rows: readonly DataRow[], columns: readonly ExportColumn[]): string {
  const cell = (value: unknown): string => {
    let text = value == null ? '' : typeof value === 'object' ? JSON.stringify(value) : String(value);
    if (typeof value === 'string' && /^(?:[\t\r\n]|\s*[=+\-@])/.test(text)) text = `'${text}`;
    return `"${text.replaceAll('"', '""')}"`;
  };
  return '\ufeff' + [columns.map((column) => cell(column.label)).join(','), ...rows.map((row) => columns.map((column) => cell(row[column.key])).join(','))].join('\r\n');
}
export function downloadData(filename: string, rows: readonly DataRow[], columns: readonly ExportColumn[]): void {
  const url = URL.createObjectURL(new Blob([csvText(rows, columns)], { type: 'text/csv;charset=utf-8' }));
  const anchor = document.createElement('a');
  anchor.href = url; anchor.download = filename.replace(/[\\/:*?"<>|]/g, '_') + '.csv';
  anchor.click(); window.setTimeout(() => URL.revokeObjectURL(url), 1000);
}
