import { CommonModule } from '@angular/common';
import { Component, effect, inject, input, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { NgIcon } from '@ng-icons/core';
import { phosphorCheckCircle, phosphorX } from '@ng-icons/phosphor-icons/regular';
import { AccountingService } from '../../../services/accounting.service';
import { CashFlowPlan } from '../../../models/accounting.model';

@Component({
  selector: 'app-cash-flow-form-modal',
  standalone: true,
  imports: [CommonModule, FormsModule, NgIcon],
  templateUrl: './cash-flow-form-modal.component.html',
  styleUrl: './cash-flow-form-modal.component.scss'
})
export class CashFlowFormModalComponent {
  public readonly svc = inject(AccountingService);

  public readonly isOpen = input<boolean>(false);
  public readonly month = input<number>(new Date().getMonth() + 1);
  public readonly year = input<number>(new Date().getFullYear());

  public readonly close = output<void>();
  public readonly saved = output<any>();

  public readonly isSaving = signal<boolean>(false);

  public cashFlowFormData: Partial<CashFlowPlan> = {
    title: '',
    flowType: 'EXPENSE',
    category: 'Phát sinh mới',
    estimatedAmount: 0,
    source: 'Phát sinh mới',
    note: ''
  };

  protected readonly checkCircleIcon = phosphorCheckCircle;
  protected readonly closeIcon = phosphorX;

  constructor() {
    effect(() => {
      if (this.isOpen()) {
        this.cashFlowFormData = {
          title: '',
          flowType: 'EXPENSE',
          category: 'Phát sinh mới',
          estimatedAmount: 0,
          source: 'Phát sinh mới',
          note: ''
        };
      }
    });
  }

  public saveCashFlowItem(): void {
    if (!this.cashFlowFormData.title?.trim() || !this.cashFlowFormData.estimatedAmount) {
      alert('Vui lòng nhập tên khoản thu/chi và số tiền dự kiến.');
      return;
    }

    const comp = this.svc.selectedCompany();
    if (!comp) return;

    this.isSaving.set(true);
    this.svc.saveCashFlowPlan(comp.id, {
      ...this.cashFlowFormData,
      month: this.month(),
      year: this.year()
    }).subscribe({
      next: (res) => {
        this.isSaving.set(false);
        this.saved.emit(res);
        this.close.emit();
      },
      error: (err) => {
        this.isSaving.set(false);
        alert('Lỗi lưu khoản dự kiến: ' + (err?.error?.message || err?.message || 'Có lỗi xảy ra'));
      }
    });
  }
}
