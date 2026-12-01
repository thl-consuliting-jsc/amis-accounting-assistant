import { CommonModule } from '@angular/common';
import { Component, ElementRef, ViewChild, inject, input, output, signal } from '@angular/core';
import { DomSanitizer, SafeHtml } from '@angular/platform-browser';
import { FdiEInvoiceService } from './fdi-einvoice.service';

@Component({
  selector: 'app-invoice-preview-modal', standalone: true, imports: [CommonModule],
  template: `
    <div class="shade" (click)="closed.emit()"><section class="dialog" role="dialog" aria-modal="true" aria-labelledby="preview-title" (click)="$event.stopPropagation()">
      <header><div><span class="eyebrow">XEM TRƯỚC BẢN IN</span><h2 id="preview-title">Hóa đơn {{invoiceNo()}}</h2></div><button class="close" (click)="closed.emit()" aria-label="Đóng">×</button></header>
      <nav><div class="switch"><button [class.active]="template() === 'fdi'" (click)="select('fdi')">Mẫu chuẩn FDI</button><button [class.active]="template() === 'gdt'" (click)="select('gdt')">Mẫu Web GDT</button></div><div class="actions"><button (click)="print()">In hóa đơn</button><button (click)="downloadPdf()" [disabled]="busy()">Tải PDF</button><button (click)="downloadXml()" [disabled]="busy()">Tải XML</button></div></nav>
      @if (message()) { <p class="message">{{message()}}</p> }
      <div class="paper">@if (html()) { <iframe #frame title="Bản in hóa đơn" sandbox="allow-same-origin" [srcdoc]="html()"></iframe> } @else { <div class="loading">Đang tải bản in…</div> }</div>
    </section></div>`,
  styles: [`
    .shade{position:fixed;inset:0;z-index:1100;background:rgba(12,36,49,.67);display:grid;place-items:center;padding:18px}.dialog{width:min(1100px,100%);height:min(94vh,1080px);background:#fff;border-radius:18px;display:flex;flex-direction:column;overflow:hidden;box-shadow:0 24px 80px #081f2d66;color:#17313c}header{display:flex;justify-content:space-between;align-items:center;padding:18px 24px;border-bottom:1px solid #e4edf0}h2{font-size:21px;margin:2px 0}.eyebrow{font-size:10px;color:#0b827f;font-weight:800;letter-spacing:.12em}.close{font-size:28px;border:0;background:none;color:#6e848b;cursor:pointer}nav{display:flex;justify-content:space-between;align-items:center;gap:12px;padding:12px 24px;flex-wrap:wrap;border-bottom:1px solid #e4edf0}.switch{display:flex;padding:3px;background:#edf5f5;border-radius:10px}.switch button{border:0;background:none;padding:8px 12px;color:#516d75;border-radius:8px}.switch button.active{background:#fff;color:#0c6871;box-shadow:0 1px 5px #21465321}.actions{display:flex;gap:7px;flex-wrap:wrap}.actions button{border:1px solid #c8dade;background:#fff;border-radius:8px;padding:8px 13px;color:#305766}.actions button:first-child{background:#0c7377;color:#fff;border-color:#0c7377}button{cursor:pointer;font:inherit;font-weight:700}.paper{background:#eaf0f2;padding:16px;min-height:0;flex:1;overflow:auto;display:flex;justify-content:center}.paper iframe{width:900px;max-width:100%;height:100%;min-height:500px;background:#fff;border:1px solid #d6e3e5;box-shadow:0 5px 24px #1735401c}.loading{padding:80px;color:#687f87}.message{margin:0;padding:8px 24px;background:#fff2e9;color:#a95130;font-size:12px}@media(max-width:600px){header,nav{padding:12px 16px}.paper{padding:6px}}
  `]
})
export class InvoicePreviewModalComponent {
  readonly invoiceId = input.required<number>(); readonly invoiceNo = input(''); readonly closed = output<void>();
  @ViewChild('frame') frame?: ElementRef<HTMLIFrameElement>;
  private readonly service = inject(FdiEInvoiceService); private readonly sanitizer = inject(DomSanitizer);
  readonly template = signal<'fdi' | 'gdt'>('fdi'); readonly html = signal<SafeHtml | null>(null);
  readonly busy = signal(false); readonly message = signal('');
  ngOnInit() { this.load(); }
  select(template: 'fdi' | 'gdt') { this.template.set(template); this.load(); }
  load() { this.html.set(null); this.message.set(''); this.service.html(this.invoiceId(), this.template()).subscribe({ next: value => this.html.set(this.sanitizer.bypassSecurityTrustHtml(value)), error: () => this.message.set('Không tải được bản in HTML.') }); }
  print() { this.frame?.nativeElement.contentWindow?.focus(); this.frame?.nativeElement.contentWindow?.print(); }
  downloadPdf() { this.busy.set(true); this.service.pdf(this.invoiceId(), this.template()).subscribe({ next: blob => { this.busy.set(false); this.service.download(blob, `HoaDon_${this.invoiceNo()}.pdf`); }, error: error => { this.busy.set(false); this.message.set(error?.error?.message || 'Không tạo được PDF. Có thể in và chọn Lưu thành PDF.'); } }); }
  downloadXml() { this.busy.set(true); this.service.xml(this.invoiceId()).subscribe({ next: blob => { this.busy.set(false); this.service.download(blob, `HoaDon_${this.invoiceNo()}.xml`); }, error: () => { this.busy.set(false); this.message.set('Hóa đơn này chưa có XML gốc trên server.'); } }); }
}
