import { CommonModule } from '@angular/common';
import { Component, effect, inject, input, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { NgIcon } from '@ng-icons/core';
import { phosphorX } from '@ng-icons/phosphor-icons/regular';
import { AccountingService } from '../../../services/accounting.service';
import { Partner } from '../../../models/accounting.model';

@Component({
  selector: 'app-partner-form-modal',
  standalone: true,
  imports: [CommonModule, FormsModule, NgIcon],
  templateUrl: './partner-form-modal.component.html',
  styleUrl: './partner-form-modal.component.scss'
})
export class PartnerFormModalComponent {
  private readonly svc = inject(AccountingService);

  public readonly isOpen = input<boolean>(false);
  public readonly partner = input<Partial<Partner> | null>(null);

  public readonly close = output<void>();
  public readonly saved = output<void>();

  public readonly isSaving = signal<boolean>(false);

  public partnerFormData: Partial<Partner> = {
    id: 0,
    partnerCode: '',
    partnerName: '',
    taxCode: '',
    partnerType: 'KH',
    defaultDebitAccount: '131',
    defaultCreditAccount: '511'
  };

  protected readonly closeIcon = phosphorX;

  constructor() {
    effect(() => {
      const p = this.partner();
      if (p) {
        this.partnerFormData = { ...p };
      } else {
        this.partnerFormData = {
          id: 0,
          partnerCode: '',
          partnerName: '',
          taxCode: '',
          partnerType: 'KH',
          defaultDebitAccount: '131',
          defaultCreditAccount: '511'
        };
      }
    });
  }

  public savePartner(): void {
    if (!this.partnerFormData.partnerName?.trim() || !this.partnerFormData.partnerCode?.trim()) {
      alert('Vui lòng nhập mã và tên đối tượng');
      return;
    }
    this.isSaving.set(true);
    this.svc.savePartner(this.partnerFormData).subscribe({
      next: () => {
        this.isSaving.set(false);
        this.saved.emit();
        this.close.emit();
      },
      error: (err: any) => {
        this.isSaving.set(false);
        alert('Lỗi khi lưu đối tượng: ' + (err?.error?.message || err?.message || err));
      }
    });
  }
}
