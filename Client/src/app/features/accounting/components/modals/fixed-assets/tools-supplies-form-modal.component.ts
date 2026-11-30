import { CommonModule } from '@angular/common';
import { Component, effect, inject, input, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { NgIcon } from '@ng-icons/core';
import { phosphorX } from '@ng-icons/phosphor-icons/regular';
import { AccountingService } from '../../../services/accounting.service';
import { CcdcItem } from '../../../models/accounting.model';

@Component({
  selector: 'app-tools-supplies-form-modal',
  standalone: true,
  imports: [CommonModule, FormsModule, NgIcon],
  templateUrl: './tools-supplies-form-modal.component.html',
  styleUrl: './tools-supplies-form-modal.component.scss'
})
export class ToolsSuppliesFormModalComponent {
  public readonly svc = inject(AccountingService);

  public readonly isOpen = input<boolean>(false);
  public readonly itemData = input<Partial<CcdcItem> | null>(null);

  public readonly close = output<void>();
  public readonly saved = output<CcdcItem>();

  public readonly isSaving = signal<boolean>(false);

  public ccdcFormData: Partial<CcdcItem> = {
    code: '',
    name: '',
    originalPrice: 0,
    allocationPeriods: 12,
    invoiceRef: '',
    unit: 'Cái'
  };

  protected readonly closeIcon = phosphorX;

  constructor() {
    effect(() => {
      const data = this.itemData();
      if (data) {
        this.ccdcFormData = { ...data };
      } else {
        this.ccdcFormData = {
          code: '',
          name: '',
          originalPrice: 0,
          allocationPeriods: 12,
          invoiceRef: '',
          unit: 'Cái'
        };
      }
    });
  }

  public saveCcdc(): void {
    const item = { ...this.ccdcFormData };
    if (!item.code?.trim() || !item.name?.trim()) {
      alert('Vui lòng nhập Mã CCDC và Tên CCDC.');
      return;
    }

    this.isSaving.set(true);
    this.svc.saveCcdc(item).subscribe({
      next: (res: any) => {
        this.isSaving.set(false);
        this.saved.emit(res);
        this.close.emit();
      },
      error: (err: any) => {
        this.isSaving.set(false);
        alert('Lỗi lưu CCDC: ' + (err?.error?.message || err?.message || 'Không thể lưu'));
      }
    });
  }
}
