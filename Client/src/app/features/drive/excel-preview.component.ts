import { HttpClient } from '@angular/common/http';
import { Component, ElementRef, NgZone, effect, inject, input, output, signal, viewChild } from '@angular/core';
import { forkJoin } from 'rxjs';

@Component({
  selector: 'app-excel-preview',
  standalone: true,
  styles: [`
    :host { position: absolute; inset: 0; display: flex; flex-direction: column; background: white; }
    .workbook { width: 100%; flex: 1; min-height: 0; overflow: hidden; }
    .formula { background: #f3f3f3; padding: 5px; display: flex; align-items: start; gap: 10px; }
    .formula output, .formula textarea { border: 1px solid #ccc; color: #172b32; background: white;
      padding: 4px 8px; font: 13px/18px 'Segoe UI', sans-serif; }
    .formula output { width: 76px; }
    .formula i { font: italic bold 16px/28px Georgia, serif; color: #606665; }
    .formula textarea { flex: 1; min-width: 0; min-height: 28px; max-height: 25vh; resize: vertical; }
    .status { position: absolute; inset: 0; display: grid; place-content: center; justify-items: center;
      gap: 12px; padding: 16px; font-size: 14px; color: #475569; text-align: center; background: white; }
    progress { accent-color: var(--ui-primary); }
    button { border: 1px solid var(--ui-primary); color: var(--ui-primary); background: white; border-radius: 8px;
      padding: 7px 12px; cursor: pointer; }
  `],
  template: `
    <div class="formula">
      <output aria-label="Địa chỉ ô">{{ selection().address }}</output>
      <i aria-hidden="true">fx</i>
      <textarea readonly rows="2" aria-label="Công thức hoặc giá trị" [value]="selection().value"></textarea>
    </div>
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
  readonly selection = signal({ address: '', value: '' });
  readonly state = signal<'loading' | 'ready' | 'error'>('loading');

  private readonly host = viewChild.required<ElementRef<HTMLElement>>('workbook');
  private readonly http = inject(HttpClient);
  private readonly zone = inject(NgZone);

  constructor() {
    effect(onCleanup => {
      const container = this.host().nativeElement;
      const legacy = this.legacy();
      let viewer: { dispose(): void } | undefined;
      let disposed = false;
      this.state.set('loading');
      this.selection.set({ address: '', value: '' });
      const fail = () => { if (!disposed) this.state.set('error'); };

      // Fetch the original through the authenticated client while loading the viewer.
      const request = forkJoin({
        bytes: this.http.get(this.url(), { responseType: 'arraybuffer' }),
        renderer: import('./univer-preview')
      }).subscribe({
        next: ({ bytes, renderer }) => {
          this.zone.runOutsideAngular(async () => {
            try {
              const data = await renderer.readWorkbook(bytes, legacy);
              if (disposed) return;
              viewer = renderer.mountWorkbook(container, data, selection =>
                this.zone.run(() => this.selection.set(selection)));
              this.state.set('ready');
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
        viewer?.dispose();
      });
    });
  }
}
