import type { JsonObject } from '../components/SchemaForm';

export interface ImportInput { name: string; externalId: string; productProfileId?: string | null; parentExternalId?: string | null; kind: string; connectionMode: string; transportConfig: JsonObject; deviceConfig: JsonObject; }
const headers: Record<string, string> = { '设备名称': 'name', '设备编号': 'externalId', '父设备编号': 'parentExternalId', '设备类型': 'kind', '接入方式': 'connectionMode', '传输配置': 'transportConfig', '设备配置': 'deviceConfig' };

export function parseCsv(text: string): string[][] {
  const rows: string[][] = []; let row: string[] = []; let cell = ''; let quoted = false; let endedQuote = false;
  for (let i = 0; i < text.length; i++) {
    const c = text[i]!;
    if (quoted) { if (c === '"' && text[i + 1] === '"') { cell += '"'; i++; } else if (c === '"') { quoted = false; endedQuote = true; } else cell += c; }
    else if (c === '"' && cell.length === 0 && !endedQuote) quoted = true;
    else if (c === ',') { row.push(cell); cell = ''; endedQuote = false; }
    else if (c === '\r' || c === '\n') { if (c === '\r' && text[i + 1] === '\n') i++; row.push(cell); if (row.some(value => value.trim())) rows.push(row); row = []; cell = ''; endedQuote = false; }
    else { if (endedQuote || c === '"') throw new Error('CSV引号格式无效，请使用下载的模板。'); cell += c; }
  }
  if (quoted) throw new Error('CSV中有未结束的引号。');
  row.push(cell); if (row.some(value => value.trim())) rows.push(row);
  return rows;
}

export function parseDeviceFile(text: string, filename: string, defaults: Pick<ImportInput, 'connectionMode' | 'transportConfig' | 'deviceConfig'>): ImportInput[] {
  let values: unknown;
  if (filename.toLowerCase().endsWith('.json')) { const parsed: unknown = JSON.parse(text.replace(/^\uFEFF/, '')); values = Array.isArray(parsed) ? parsed : (parsed as { rows?: unknown } | null)?.rows; }
  else {
    const csv = parseCsv(text.replace(/^\uFEFF/, '')); const columns = csv.shift()?.map(key => headers[key.trim()] ?? key.trim()) ?? [];
    if (!columns.includes('name') || !columns.includes('externalId') || new Set(columns).size !== columns.length) throw new Error('模板需包含不重复的设备名称、设备编号列。');
    if (columns.some(key => !['name', 'externalId', 'parentExternalId', 'kind', 'connectionMode', 'transportConfig', 'deviceConfig', 'productProfileId'].includes(key))) throw new Error('文件包含无法识别的列，请使用下载的模板。');
    values = csv.map((row, index) => { if (row.length !== columns.length) throw new Error(`第${index + 2}行列数与表头不同。`); return Object.fromEntries(columns.map((key, i) => [key, row[i]])); });
  }
  if (!Array.isArray(values) || values.length < 1 || values.length > 1000) throw new Error('每个文件需包含1到1000台设备。');
  return values.map((raw: unknown, index) => {
    if (!raw || typeof raw !== 'object' || Array.isArray(raw)) throw new Error(`第${index + 1}行不是设备对象。`);
    const row = raw as Record<string, unknown>;
    function string(key: string, fallback = '') { const value = row[key]; if (value === undefined || value === null || value === '') return fallback; if (typeof value !== 'string') throw new Error(`第${index + 1}行的${key}需为文本。`); return value.trim(); }
    function config(key: 'transportConfig' | 'deviceConfig') { let value = row[key]; if (value === undefined || value === null || value === '') return structuredClone(defaults[key]); if (typeof value === 'string') { try { value = JSON.parse(value); } catch { throw new Error(`第${index + 1}行的${key}不是有效JSON。`); } } if (!value || typeof value !== 'object' || Array.isArray(value)) throw new Error(`第${index + 1}行的${key}需为JSON对象。`); return value as JsonObject; }
    const parentExternalId = string('parentExternalId');
    return { name: string('name'), externalId: string('externalId'), ...(string('productProfileId') ? { productProfileId: string('productProfileId') } : {}), parentExternalId: parentExternalId || null,
      kind: string('kind', parentExternalId ? 'Child' : 'Device'), connectionMode: string('connectionMode', defaults.connectionMode), transportConfig: config('transportConfig'), deviceConfig: config('deviceConfig') };
  });
}
