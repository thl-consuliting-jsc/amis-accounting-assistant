import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { httpErrorMessage } from '../../shared/http-error-message';
import { ZipEntry, zip } from '../../shared/zip';
import { DriveUploadManagerService } from './drive-upload-manager.service';

export interface BulkFile {
  /** Tên tệp trong gói. Trùng tên thì tự thêm (2), (3). */
  name: string;
  get: () => Observable<Blob>;
}

/** Đuôi tệp đúng theo loại máy chủ trả về, vì tệp tờ khai có khi là PDF, có khi là XML. */
const EXTENSIONS: Record<string, string> = {
  'application/pdf': '.pdf', 'application/xml': '.xml', 'text/xml': '.xml', 'application/vnd.ms-excel': '.xls',
  'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet': '.xlsx'
};

/** Tải nhiều tệp đã tích trong bảng về một gói .zip. Chạy trong khung thông báo chung: có tiến độ, dừng được, chuyển tab vẫn chạy. */
@Injectable({ providedIn: 'root' })
export class BulkDownloadService {
  private readonly uploads = inject(DriveUploadManagerService);

  /** `lanes` là số tệp lấy cùng lúc. Để 1 khi máy chủ phải dựng từng tệp. */
  start(taxCode: string, label: string, packageName: string, files: BulkFile[], lanes = 3): void {
    if (!files.length) return;
    this.uploads.runManagedBatch('DOWNLOAD', taxCode, label, files.length, async ctx => {
      const got: Array<ZipEntry | undefined> = [];
      const missed: string[] = [];
      let next = 0, done = 0;
      const lane = async () => {
        while (next < files.length && !ctx.isCancelled()) {
          const i = next++, file = files[i];
          try {
            const blob = await ctx.run(file.get());
            const type = blob.type.split(';')[0];
            const name = EXTENSIONS[type] ? file.name.replace(/\.(pdf|xml|xlsx?)$/i, '') + EXTENSIONS[type] : file.name;
            got[i] = { name: name.replace(/[\\/:*?"<>|\x00-\x1f]/g, '-'), data: new Uint8Array(await blob.arrayBuffer()) };
          } catch (e: any) {
            if (ctx.isCancelled()) return;
            missed.push(`${file.name}: ${e?.status === 404 ? 'chưa có tệp trên máy chủ' : await httpErrorMessage(e, 'không tải được')}`);
          }
          ctx.updateMessage(`Đang tải ${++done}/${files.length} tệp…`);
        }
      };
      await Promise.all(Array.from({ length: Math.min(lanes, files.length) }, lane));
      const entries = this.unique(got.filter(x => !!x));
      if (ctx.isCancelled() || !entries.length)
        return { status: 'ERROR', message: `Không tải được tệp nào trong ${files.length} tệp đã chọn.`, detail: missed.join('\n') };

      if (files.length === 1) this.save(new Blob([entries[0].data]), entries[0].name);
      else {
        if (missed.length) entries.push({ name: 'KHONG_TAI_DUOC.txt', data: new TextEncoder().encode('\ufeff' + missed.join('\r\n')) });
        this.save(zip(entries), packageName + '.zip');
      }
      return missed.length
        ? { status: 'PARTIAL', message: `Đã tải ${files.length - missed.length}/${files.length} tệp, ${missed.length} tệp không tải được.`, detail: missed.join('\n') }
        : { status: 'SUCCESS', message: `Đã tải ${files.length} tệp về máy.` };
    }, { cancellable: true });
  }

  private unique(entries: ZipEntry[]): ZipEntry[] {
    const used = new Set<string>();
    return entries.map(x => {
      const dot = x.name.lastIndexOf('.'), cut = dot > 0 ? dot : x.name.length;
      let name = x.name;
      for (let n = 2; used.has(name.toLowerCase()); n++) name = `${x.name.slice(0, cut)} (${n})${x.name.slice(cut)}`;
      used.add(name.toLowerCase());
      return { ...x, name };
    });
  }

  private save(blob: Blob, name: string): void {
    const link = document.createElement('a');
    link.href = URL.createObjectURL(blob);
    link.download = name;
    link.click();
    setTimeout(() => URL.revokeObjectURL(link.href), 30_000);
  }
}
