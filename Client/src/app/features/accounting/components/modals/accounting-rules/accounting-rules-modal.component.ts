import { CommonModule } from '@angular/common';
import { Component, computed, inject, input, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { NgIcon } from '@ng-icons/core';
import {
  phosphorPlus,
  phosphorPencilSimple,
  phosphorTrash,
  phosphorMagnifyingGlass,
  phosphorX
} from '@ng-icons/phosphor-icons/regular';
import { AccountingService } from '../../../services/accounting.service';
import { AccountingRule } from '../../../models/accounting.model';

@Component({
  selector: 'app-accounting-rules-modal',
  standalone: true,
  imports: [CommonModule, FormsModule, NgIcon],
  templateUrl: './accounting-rules-modal.component.html',
  styleUrl: './accounting-rules-modal.component.scss'
})
export class AccountingRulesModalComponent {
  public readonly svc = inject(AccountingService);

  public readonly isOpen = input<boolean>(false);
  public readonly close = output<void>();

  public readonly ruleSearchTerm = signal<string>('');
  public readonly isEditRuleSubModalOpen = signal<boolean>(false);
  public readonly isSaving = signal<boolean>(false);

  public ruleFormData: Partial<AccountingRule> = {
    id: 0,
    ruleName: '',
    transactionDirection: 'ALL',
    keywords: '',
    debitAccount: '',
    creditAccount: '',
    partnerCode: '',
    priority: 10,
    isActive: true
  };

  public readonly filteredRules = computed(() => {
    const list = this.svc.rules();
    const q = this.ruleSearchTerm().toLowerCase().trim();
    if (!q) return list;
    return list.filter(r =>
      r.ruleName.toLowerCase().includes(q) ||
      r.keywords.toLowerCase().includes(q) ||
      r.debitAccount.toLowerCase().includes(q) ||
      r.creditAccount.toLowerCase().includes(q) ||
      (r.partnerCode && r.partnerCode.toLowerCase().includes(q))
    );
  });

  protected readonly plusIcon = phosphorPlus;
  protected readonly editIcon = phosphorPencilSimple;
  protected readonly trashIcon = phosphorTrash;
  protected readonly searchIcon = phosphorMagnifyingGlass;
  protected readonly closeIcon = phosphorX;

  public openCreateRule(): void {
    this.ruleFormData = {
      id: 0,
      ruleName: '',
      transactionDirection: 'ALL',
      keywords: '',
      debitAccount: '',
      creditAccount: '',
      partnerCode: '',
      priority: 10,
      isActive: true
    };
    this.isEditRuleSubModalOpen.set(true);
  }

  public openEditRule(r: AccountingRule): void {
    this.ruleFormData = { ...r };
    this.isEditRuleSubModalOpen.set(true);
  }

  public saveRule(): void {
    if (!this.ruleFormData.ruleName?.trim()) {
      alert('Vui lòng nhập tên quy tắc');
      return;
    }
    this.isSaving.set(true);
    this.svc.saveRule(this.ruleFormData).subscribe({
      next: () => {
        this.isSaving.set(false);
        this.isEditRuleSubModalOpen.set(false);
      },
      error: (err: any) => {
        this.isSaving.set(false);
        alert('Lỗi khi lưu quy tắc: ' + (err?.error?.message || err?.message || err));
      }
    });
  }

  public deleteRule(id: number): void {
    if (!confirm('Bạn có chắc muốn xóa quy tắc này?')) return;
    this.svc.deleteRule(id).subscribe({
      next: () => {},
      error: (err: any) => {
        alert('Lỗi khi xóa quy tắc: ' + (err?.error?.message || err?.message || err));
      }
    });
  }
}
