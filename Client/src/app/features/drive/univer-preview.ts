import ExcelJS from 'exceljs';
import {
  BorderStyleTypes as Line, CellValueType, HorizontalAlign, VerticalAlign, WrapStrategy,
  createUniver, greenTheme, LocaleType, type ICellData, type IStyleData, type IWorksheetData
} from '@univerjs/presets';
import { CalculationMode, UniverSheetsCorePreset } from '@univerjs/preset-sheets-core';
import viVN from '@univerjs/preset-sheets-core/locales/vi-VN';

const lines: Record<ExcelJS.BorderStyle, Line> = {
  thin: Line.THIN, medium: Line.MEDIUM, thick: Line.THICK, double: Line.DOUBLE,
  dotted: Line.DOTTED, dashed: Line.DASHED, hair: Line.HAIR, dashDot: Line.DASH_DOT,
  dashDotDot: Line.DASH_DOT_DOT, mediumDashed: Line.MEDIUM_DASHED,
  mediumDashDot: Line.MEDIUM_DASH_DOT, mediumDashDotDot: Line.MEDIUM_DASH_DOT_DOT,
  slantDashDot: Line.SLANT_DASH_DOT
};

function palette(book: ExcelJS.Workbook) {
  const xml = (book.model.themes as unknown as Record<string, string>)?.['theme1'];
  if (typeof xml !== 'string') return [];
  const doc = new DOMParser().parseFromString(xml, 'application/xml');
  const scheme = doc.getElementsByTagNameNS('*', 'clrScheme')[0];
  return ['lt1','dk1','lt2','dk2','accent1','accent2','accent3','accent4','accent5','accent6','hlink','folHlink'].map(key => {
    const el = scheme?.getElementsByTagNameNS('*', key)[0]?.firstElementChild;
    return el?.getAttribute('lastClr') ?? el?.getAttribute('val') ?? '';
  });
}

function styleOf(style: Partial<ExcelJS.Style>, theme: string[]): IStyleData {
  const color = (value?: Partial<ExcelJS.Color> & { tint?: number }) => {
    const hex = value?.argb?.slice(-6) ?? theme[value?.theme ?? -1];
    if (!hex || !/^[a-f0-9]{6}$/i.test(hex)) return undefined;
    const tint = value?.tint ?? 0;
    return { rgb: '#' + hex.replace(/../g, part => {
      const n = parseInt(part, 16);
      return Math.round(tint < 0 ? n * (1 + tint) : n + (255 - n) * tint).toString(16).padStart(2, '0');
    }) };
  };
  const { font, fill, alignment: a, border, numFmt } = style;
  const out: IStyleData = {};
  if (font) {
    out.ff = font.name;
    out.fs = font.size;
    out.cl = color(font.color);
    if (font.bold) out.bl = 1;
    if (font.italic) out.it = 1;
    if (font.underline) out.ul = { s: 1 };
    // Imported font strike flags have rendered ordinary bank statements with
    // crossed-out text in the read-only preview. Leave this decoration out.
  }
  if (fill?.type === 'pattern' && fill.pattern !== 'none') out.bg = color(fill.fgColor);
  if (a) {
    if (a.horizontal === 'center' || a.horizontal === 'centerContinuous') out.ht = HorizontalAlign.CENTER;
    if (a.horizontal === 'left') out.ht = HorizontalAlign.LEFT;
    if (a.horizontal === 'right') out.ht = HorizontalAlign.RIGHT;
    out.vt = a.vertical === 'top' ? VerticalAlign.TOP : a.vertical === 'middle' ? VerticalAlign.MIDDLE : VerticalAlign.BOTTOM;
    out.tb = a.wrapText ? WrapStrategy.WRAP : WrapStrategy.OVERFLOW;
    if (a.shrinkToFit) out.stf = 1;
    if (a.textRotation) out.tr = a.textRotation === 'vertical' ? { a: 0, v: 1 } : { a: a.textRotation, v: 0 };
  }
  for (const [side, key] of [['left','l'],['right','r'],['top','t'],['bottom','b']] as const) {
    const edge = border?.[side];
    if (edge?.style) (out.bd ??= {})[key] = { s: lines[edge.style], cl: color(edge.color) ?? { rgb: '#000000' } };
  }
  if (numFmt && numFmt !== 'General') out.n = { pattern: numFmt };
  return out;
}

function address(ref: string) {
  const [, letters, number] = /^([A-Z]+)(\d+)$/.exec(ref)!;
  const col = [...letters].reduce((n, c) => n * 26 + c.charCodeAt(0) - 64, 0);
  return { row: Number(number) - 1, col: col - 1 };
}

function cellData(cell: ExcelJS.Cell): ICellData {
  if (cell.type === ExcelJS.ValueType.Merge) return {};
  const formula = cell.formula;
  const value = formula ? cell.result : cell.value;
  const data: ICellData = {};
  if (formula) data.f = '=' + formula;
  if (value instanceof Date) data.v = value.getTime() / 86400000 + 25569;
  else if (typeof value === 'number') data.v = value;
  else if (typeof value === 'boolean') { data.v = Number(value); data.t = CellValueType.BOOLEAN; }
  else if (value != null) {
    data.v = typeof value === 'object' && 'error' in value ? value.error : formula ? String(value) : cell.text;
    data.t = CellValueType.STRING;
  }
  return data;
}

export async function readWorkbook(bytes: ArrayBuffer, legacy: boolean) {
  if (legacy) {
    const xls = await import('@e965/xlsx');
    const old = xls.read(bytes, { cellStyles: true });
    bytes = xls.write(old, { type: 'array', bookType: 'xlsx' });
  }
  const book = new ExcelJS.Workbook();
  await book.xlsx.load(bytes);
  const theme = palette(book);
  const styles: Record<string, IStyleData> = {};
  const ids = new Map<Partial<ExcelJS.Style>, string>();
  const sheets: Record<string, Partial<IWorksheetData>> = {};
  const sheetOrder: string[] = [];
  const saved = book.worksheets[book.views?.[0]?.activeTab ?? 0];
  let active = '';
  for (const ws of book.worksheets) {
    if (ws.state === 'hidden' || ws.state === 'veryHidden') continue;
    const id = 'sheet' + ws.id;
    sheetOrder.push(id);
    if (ws === saved) active = id;
    const view = ws.views?.[0];
    const x = view?.state === 'frozen' ? view.xSplit ?? 0 : 0;
    const y = view?.state === 'frozen' ? view.ySplit ?? 0 : 0;
    const rows: IWorksheetData['rowData'] = {};
    const cols: IWorksheetData['columnData'] = {};
    const cells: IWorksheetData['cellData'] = {};
    const width = (n: number) => Math.max(1, Math.round(n * 7));
    ws.columns?.forEach((col, i) => {
      if (col.width || col.hidden) cols[i] = { w: width(col.width ?? 9), hd: col.hidden ? 1 : 0 };
    });
    // Iterate populated rows only. Keep styled empty cells and hidden (filtered) rows.
    // ExcelJS exposes sparse rows at runtime but omits them from WorksheetModel.
    const model = ws.model as ExcelJS.WorksheetModel & {
      rows: Array<{ number: number; cells: Array<{ address: string }> }>;
    };
    for (const row of model.rows) {
      const r = ws.getRow(row.number);
      const index = r.number - 1;
      if (r.height || r.hidden) rows[index] = { h: Math.round((r.height ?? 15) * 4 / 3), hd: r.hidden ? 1 : 0, ia: 0 };
      for (const model of row.cells) {
        const cell = ws.getCell(model.address);
        const data = cellData(cell);
        if (Object.keys(cell.style).length) {
          let key = ids.get(cell.style);
          if (!key) {
            key = 's' + ids.size;
            ids.set(cell.style, key);
            styles[key] = styleOf(cell.style, theme);
          }
          data.s = key;
        }
        (cells[index] ??= {})[Number(cell.col) - 1] = data;
      }
    }
    sheets[id] = {
      id, name: ws.name, rowCount: Math.max(100, ws.rowCount), columnCount: Math.max(26, ws.columnCount),
      defaultColumnWidth: width(ws.properties.defaultColWidth ?? 9),
      defaultRowHeight: Math.round((ws.properties.defaultRowHeight ?? 15) * 4 / 3),
      tabColor: ws.properties.tabColor?.argb ? '#' + ws.properties.tabColor.argb.slice(-6) : '',
      showGridlines: view?.showGridLines === false ? 0 : 1,
      zoomRatio: (view?.zoomScale ?? 100) / 100,
      freeze: { xSplit: x, ySplit: y, startColumn: x || -1, startRow: y || -1 },
      mergeData: model.merges.map(ref => {
        const [from, to] = ref.split(':').map(address);
        return { startRow: from.row, startColumn: from.col, endRow: to.row, endColumn: to.col };
      }),
      cellData: cells, rowData: rows, columnData: cols
    };
  }
  if (!sheetOrder.length) throw new Error('No visible worksheet');
  return { snapshot: { sheets, sheetOrder, styles }, active: active || sheetOrder[0] };
}

export function mountWorkbook(
  container: HTMLElement,
  data: Awaited<ReturnType<typeof readWorkbook>>,
  select: (cell: { address: string; value: string }) => void
) {
  const { univer, univerAPI } = createUniver({
    theme: greenTheme,
    locale: LocaleType.VI_VN, locales: { [LocaleType.VI_VN]: viVN },
    presets: [UniverSheetsCorePreset({
      container, header: false, toolbar: false, contextMenu: false, formulaBar: false,
      footer: { addSheetButtonConfig: { show: false } },
      sheets: { enableFillHandle: false, disableForceStringMark: true },
      formula: { initialFormulaComputing: CalculationMode.NO_CALCULATION }
    })]
  });
  try {
    const workbook = univerAPI.createWorkbook(data.snapshot);
    workbook.setEditable(false);
    const blockEdit = univerAPI.addEvent(univerAPI.Event.BeforeSheetEditStart, event => { event.cancel = true; });
    const readOnly = (event: KeyboardEvent) => {
      if (['Backspace', 'Delete', 'F2'].includes(event.key) ||
          ((event.ctrlKey || event.metaKey) && ['x', 'v', 'z', 'y'].includes(event.key.toLowerCase()))) {
        event.preventDefault();
        event.stopImmediatePropagation();
      }
    };
    container.addEventListener('keydown', readOnly, true);
    workbook.setActiveSheet(data.active);
    const update = (row: number, column: number) => {
      const cell = workbook.getActiveSheet().getRange(row, column);
      select({ address: cell.getA1Notation(), value: cell.getFormula() || cell.getDisplayValue() });
    };
    const click = univerAPI.addEvent(univerAPI.Event.CellClicked, ({ row, column }) => update(row, column));
    const selection = univerAPI.addEvent(univerAPI.Event.SelectionChanged, ({ selections }) => {
      const range = selections[0];
      if (range) update(range.startRow, range.startColumn);
    });
    const tabs = univerAPI.addEvent(univerAPI.Event.ActiveSheetChanged, () => {
      const cell = workbook.getActiveSheet().getActiveCell();
      update(cell?.getRow() ?? 0, cell?.getColumn() ?? 0);
    });
    update(0, 0);
    return { dispose() {
      container.removeEventListener('keydown', readOnly, true);
      blockEdit.dispose();
      click.dispose();
      selection.dispose();
      tabs.dispose();
      univer.dispose();
    } };
  } catch (error) {
    univer.dispose();
    throw error;
  }
}
