import { CommonModule } from '@angular/common';
import { Component, effect, inject, input, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { NgIcon } from '@ng-icons/core';
import { phosphorX } from '@ng-icons/phosphor-icons/regular';
import { AccountingService } from '../../../services/accounting.service';
import { Invoice } from '../../../models/accounting.model';

@Component({
  selector: 'app-invoice-form-modal',
  standalone: true,
  imports: [CommonModule, FormsModule, NgIcon],
  templateUrl: './invoice-form-modal.component.html',
  styleUrl: './invoice-form-modal.component.scss'
})
export class InvoiceFormModalComponent {
  public readonly svc = inject(AccountingService);

  public readonly isOpen = input<boolean>(false);
  public readonly invoiceData = input<Partial<Invoice> | null>(null);
  public readonly defaultType = input<'IN' | 'OUT'>('IN');

  public readonly close = output<void>();
  public readonly saved = output<Invoice>();

  public readonly isSaving = signal<boolean>(false);

  public invoiceFormData: Partial<Invoice> = {
    invoiceNo: '',
    invoiceDate: new Date().toISOString().substring(0, 10),
    partnerCode: '',
    partnerName: '',
    taxCode: '',
    preTaxAmount: 0,
    taxAmount: 0,
    totalAmount: 0,
    invoiceType: 'IN',
    debitAccount: '1561',
    creditAccount: '331',
    note: '',
    status: 'Approved'
  };

  protected readonly closeIcon = phosphorX;

  constructor() {
    effect(() => {
      const data = this.invoiceData();
      if (data) {
        this.invoiceFormData = { ...data };
      } else {
        const type = this.defaultType();
        this.invoiceFormData = {
          invoiceNo: '',
          invoiceDate: new Date().toISOString().substring(0, 10),
          partnerCode: '',
          partnerName: '',
          taxCode: '',
          preTaxAmount: 0,
          taxAmount: 0,
          totalAmount: 0,
          invoiceType: type,
          debitAccount: type === 'IN' ? '1561' : '131',
          creditAccount: type === 'IN' ? '331' : '511',
          note: '',
          status: 'Approved'
        };
      }
    });
  }

  public saveInvoice(): void {
    const inv = { ...this.invoiceFormData };
    if (!inv.invoiceNo?.trim() || !inv.partnerName?.trim()) {
      alert('Vui lòng nhập Số hóa đơn và Tên đối tác.');
      return;
    }

    inv.totalAmount = (Number(inv.preTaxAmount) || 0) + (Number(inv.taxAmount) || 0);
    this.isSaving.set(true);

    this.svc.saveInvoice(inv).subscribe({
      next: (res: any) => {
        this.isSaving.set(false);
        this.saved.emit(res);
        this.close.emit();
      },
      error: (err: any) => {
        this.isSaving.set(false);
        alert('Lỗi lưu hóa đơn: ' + (err?.error?.message || err?.message || 'Không thể lưu'));
      }
    });
  }
}
