import { CommonModule } from '@angular/common';
import { Component, inject, input, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { NgIcon } from '@ng-icons/core';
import {
  phosphorPlus,
  phosphorPencilSimple,
  phosphorTrash,
  phosphorX
} from '@ng-icons/phosphor-icons/regular';
import { AccountingService } from '../../../services/accounting.service';
import { Company } from '../../../models/accounting.model';

@Component({
  selector: 'app-company-manager-modal',
  standalone: true,
  imports: [CommonModule, FormsModule, NgIcon],
  templateUrl: './company-manager-modal.component.html',
  styleUrl: './company-manager-modal.component.scss'
})
export class CompanyManagerModalComponent {
  public readonly svc = inject(AccountingService);

  public readonly isOpen = input<boolean>(false);
  public readonly close = output<void>();
  public readonly companyChanged = output<number>();

  public readonly isCompanyFormOpen = signal<boolean>(false);
  public readonly isSaving = signal<boolean>(false);

  public companyFormData: Partial<Company> = {
    id: 0,
    companyName: '',
    taxCode: '',
    fiscalYear: 2026,
    dataFolder: '',
    rulesPath: '',
    autoFindPartner: true
  };

  protected readonly plusIcon = phosphorPlus;
  protected readonly editIcon = phosphorPencilSimple;
  protected readonly trashIcon = phosphorTrash;
  protected readonly closeIcon = phosphorX;

  public openCreateCompany(): void {
    this.companyFormData = {
      id: 0,
      companyName: '',
      taxCode: '',
      fiscalYear: 2026,
      dataFolder: '',
      rulesPath: '',
      autoFindPartner: true
    };
    this.isCompanyFormOpen.set(true);
  }

  public openEditCompany(c: Company): void {
    this.companyFormData = { ...c };
    this.isCompanyFormOpen.set(true);
  }

  public saveCompany(): void {
    if (!this.companyFormData.companyName?.trim()) {
      alert('Vui lòng nhập tên công ty');
      return;
    }
    this.isSaving.set(true);
    this.svc.saveCompany(this.companyFormData).subscribe({
      next: () => {
        this.isSaving.set(false);
        this.isCompanyFormOpen.set(false);
      },
      error: (err: any) => {
        this.isSaving.set(false);
        alert('Lỗi khi lưu công ty: ' + (err?.error?.message || err?.message || err));
      }
    });
  }

  public deleteCompany(id: number): void {
    if (!confirm('Bạn có chắc muốn xóa cấu hình công ty này?')) return;
    this.svc.deleteCompany(id).subscribe({
      next: () => {},
      error: (err: any) => {
        alert('Lỗi khi xóa công ty: ' + (err?.error?.message || err?.message || err));
      }
    });
  }

  public onSelectCompany(id: number): void {
    const comp = this.svc.companies().find(c => c.id === id);
    if (comp) {
      this.svc.selectCompany(comp);
    }
    this.companyChanged.emit(id);
    this.close.emit();
  }
}
