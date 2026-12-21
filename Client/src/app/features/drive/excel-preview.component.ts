import { HttpClient } from '@angular/common/http';
import { Component, ElementRef, NgZone, effect, inject, input, output, signal, viewChild } from '@angular/core';
import type { XlsxViewer } from '@silurus/ooxml/xlsx';
import { forkJoin } from 'rxjs';

@Component({
  selector: 'app-excel-preview',
  standalone: true,
  styles: [`
    :host { position: absolute; inset: 0; background: white; }
    .workbook { width: 100%; height: 100%; overflow: hidden; }
    .status { position: absolute; inset: 0; display: grid; place-content: center; justify-items: center;
      gap: 12px; padding: 16px; font-size: 14px; color: #475569; text-align: center; background: white; }
    progress { accent-color: #0f766e; }
    button { border: 1px solid #0f766e; color: #0f766e; background: white; border-radius: 8px;
      padding: 7px 12px; cursor: pointer; }
  `],
  template: `
    <div #workbook class="workbook" [style.visibility]="state() === 'ready' ? 'visible' : 'hidden'"></div>
    @if (state() === 'loading') {
      <div class="status" role="status">
        <progress aria-label="Đang mở Excel"></progress>
        Đang mở Excel…
      </div>
    } @else if (state() === 'error') {
      <div class="status" role="alert">
        <span>Không thể mở bảng tính. Bạn có thể tải xuống để xem bằng Excel.</span>
        @if (!legacy()) {
          <button type="button" (click)="showBasic.emit()">Xem bảng dữ liệu rút gọn</button>
        }
      </div>
    }
  `
})
export class ExcelPreviewComponent {
  readonly url = input.required<string>();
  readonly legacy = input.required<boolean>();
  readonly showBasic = output<void>();
  readonly state = signal<'loading' | 'ready' | 'error'>('loading');

  private readonly host = viewChild.required<ElementRef<HTMLElement>>('workbook');
  private readonly http = inject(HttpClient);
  private readonly zone = inject(NgZone);

  constructor() {
    effect(onCleanup => {
      const container = this.host().nativeElement;
      const assets = new URL('assets/excel/', document.baseURI);
      let viewer: XlsxViewer | undefined;
      let disposed = false;
      this.state.set('loading');
      const fail = () => { if (!disposed) this.state.set('error'); };

      // Fetch the original through the authenticated client while loading the viewer.
      const request = forkJoin({
        bytes: this.http.get(this.url(), { responseType: 'arraybuffer' }),
        core: import('@silurus/ooxml/xlsx'),
        legacy: this.legacy() ? import('@silurus/ooxml-legacy-office/xls') : Promise.resolve(null)
      }).subscribe({
        next: ({ bytes, core, legacy }) => {
          this.zone.runOutsideAngular(async () => {
            try {
              viewer = new core.XlsxViewer(container, {
                wasmUrl: new URL('xlsx_parser_bg.wasm', assets).href,
                legacyXls: legacy?.createLegacyXls({
                  moduleUrl: new URL('legacy-xls-source-module.mjs', assets).href,
                  wasmUrl: new URL('legacy_xls_direct_bg.wasm', assets).href
                }),
                hiddenSheetMode: 'skip',
                enableHyperlinks: false,
                showZoomSlider: true,
                onError: fail
              });
              await viewer.load(bytes);
              if (!disposed && this.state() === 'loading') this.state.set('ready');
            } catch {
              fail();
            }
          });
        },
        error: fail
      });

      onCleanup(() => {
        disposed = true;
        request.unsubscribe();
        viewer?.destroy();
      });
    });
  }
}
