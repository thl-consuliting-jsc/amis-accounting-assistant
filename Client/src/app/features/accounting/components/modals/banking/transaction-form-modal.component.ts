import { CommonModule } from '@angular/common';
import { Component, effect, inject, input, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { NgIcon } from '@ng-icons/core';
import { phosphorX } from '@ng-icons/phosphor-icons/regular';
import { AccountingService } from '../../../services/accounting.service';
import { BankTransaction } from '../../../models/accounting.model';

@Component({
  selector: 'app-transaction-form-modal',
  standalone: true,
  imports: [CommonModule, FormsModule, NgIcon],
  templateUrl: './transaction-form-modal.component.html',
  styleUrl: './transaction-form-modal.component.scss'
})
export class TransactionFormModalComponent {
  private readonly svc = inject(AccountingService);

  public readonly isOpen = input<boolean>(false);
  public readonly transaction = input<Partial<BankTransaction> | null>(null);

  public readonly close = output<void>();
  public readonly saved = output<void>();

  public readonly isSaving = signal<boolean>(false);

  public transactionFormData: Partial<BankTransaction> = {
    id: 0,
    transactionDate: new Date().toISOString().substring(0, 10),
    direction: 'IN',
    amount: 0,
    voucherNo: '',
    description: '',
    partnerCode: '',
    partnerName: '',
    debitAccount: '1121',
    creditAccount: '511'
  };

  protected readonly closeIcon = phosphorX;

  constructor() {
    effect(() => {
      const tx = this.transaction();
      if (tx) {
        this.transactionFormData = { ...tx };
      } else {
        this.transactionFormData = {
          id: 0,
          transactionDate: new Date().toISOString().substring(0, 10),
          direction: 'IN',
          amount: 0,
          voucherNo: '',
          description: '',
          partnerCode: '',
          partnerName: '',
          debitAccount: '1121',
          creditAccount: '511'
        };
      }
    });
  }

  public saveTransaction(): void {
    if (!this.transactionFormData.amount) {
      alert('Vui lòng nhập số tiền giao dịch');
      return;
    }
    this.isSaving.set(true);
    this.svc.saveTransaction(this.transactionFormData).subscribe({
      next: () => {
        this.isSaving.set(false);
        this.saved.emit();
        this.close.emit();
      },
      error: (err: any) => {
        this.isSaving.set(false);
        alert('Lỗi khi lưu giao dịch: ' + (err?.error?.message || err?.message || err));
      }
    });
  }
}
