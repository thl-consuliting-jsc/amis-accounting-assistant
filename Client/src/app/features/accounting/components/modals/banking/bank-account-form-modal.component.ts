import { CommonModule } from '@angular/common';
import { Component, effect, inject, input, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { NgIcon } from '@ng-icons/core';
import { phosphorX } from '@ng-icons/phosphor-icons/regular';
import { AccountingService } from '../../../services/accounting.service';
import { BankAccount } from '../../../models/accounting.model';

@Component({
  selector: 'app-bank-account-form-modal',
  standalone: true,
  imports: [CommonModule, FormsModule, NgIcon],
  templateUrl: './bank-account-form-modal.component.html',
  styleUrl: './bank-account-form-modal.component.scss'
})
export class BankAccountFormModalComponent {
  private readonly svc = inject(AccountingService);

  public readonly isOpen = input<boolean>(false);
  public readonly account = input<Partial<BankAccount> | null>(null);

  public readonly close = output<void>();
  public readonly saved = output<void>();

  public readonly isSaving = signal<boolean>(false);

  public bankAccountFormData: Partial<BankAccount> = {
    id: 0,
    bankCode: 'MB',
    bankName: '',
    accountNumber: '',
    accountName: '',
    glAccount: '1121',
    initialBalance: 0,
    voucherPrefixReceipt: 'PTNH',
    voucherPrefixPayment: 'PCNH'
  };

  protected readonly closeIcon = phosphorX;

  constructor() {
    effect(() => {
      const a = this.account();
      if (a) {
        this.bankAccountFormData = { ...a };
      } else {
        this.bankAccountFormData = {
          id: 0,
          bankCode: 'MB',
          bankName: '',
          accountNumber: '',
          accountName: '',
          glAccount: '1121',
          initialBalance: 0,
          voucherPrefixReceipt: 'PTNH',
          voucherPrefixPayment: 'PCNH'
        };
      }
    });
  }

  public saveBankAccount(): void {
    if (!this.bankAccountFormData.accountNumber?.trim() || !this.bankAccountFormData.bankName?.trim()) {
      alert('Vui lòng nhập tên ngân hàng và số tài khoản');
      return;
    }
    this.isSaving.set(true);
    this.svc.saveBankAccount(this.bankAccountFormData).subscribe({
      next: () => {
        this.isSaving.set(false);
        this.saved.emit();
        this.close.emit();
      },
      error: (err: any) => {
        this.isSaving.set(false);
        alert('Lỗi khi lưu tài khoản ngân hàng: ' + (err?.error?.message || err?.message || err));
      }
    });
  }
}
