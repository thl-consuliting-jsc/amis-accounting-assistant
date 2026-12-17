import { CommonModule } from '@angular/common';
import { Component, effect, inject, input, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { NgIcon } from '@ng-icons/core';
import { phosphorDownloadSimple, phosphorX } from '@ng-icons/phosphor-icons/regular';
import { AccountingService } from '../../../services/accounting.service';
import { GenerateContractRequest } from '../../../models/accounting.model';

@Component({
  selector: 'app-contract-generate-modal',
  standalone: true,
  imports: [CommonModule, FormsModule, NgIcon],
  templateUrl: './contract-generate-modal.component.html',
  styleUrl: './contract-generate-modal.component.scss'
})
export class ContractGenerateModalComponent {
  public readonly svc = inject(AccountingService);

  public readonly isOpen = input<boolean>(false);
  public readonly templateCode = input<string>('HD_KINH_TE');
  public readonly prefillData = input<Partial<GenerateContractRequest> | null>(null);

  public readonly close = output<void>();
  public readonly generated = output<any>();

  public readonly isGenerating = signal<boolean>(false);

  public contractFormData: GenerateContractRequest = {
    companyId: 0,
    templateCode: 'HD_KINH_TE',
    title: '',
    partnerName: '',
    partnerTaxCode: '',
    partnerAddress: '',
    representative: '',
    position: 'Giám đốc',
    contractValue: 0,
    signDate: new Date().toISOString().substring(0, 10),
    effectiveDate: new Date().toISOString().substring(0, 10),
    details: ''
  };

  protected readonly downloadIcon = phosphorDownloadSimple;
  protected readonly closeIcon = phosphorX;

  constructor() {
    effect(() => {
      const comp = this.svc.selectedCompany();
      const prefill = this.prefillData();
      const tCode = this.templateCode();

      this.contractFormData = {
        companyId: comp?.id ?? 1,
        templateCode: tCode || 'HD_KINH_TE',
        title: prefill?.title || '',
        partnerName: prefill?.partnerName || '',
        partnerTaxCode: prefill?.partnerTaxCode || '',
        partnerAddress: prefill?.partnerAddress || '',
        representative: prefill?.representative || '',
        position: prefill?.position || 'Giám đốc',
        contractValue: prefill?.contractValue || 0,
        signDate: prefill?.signDate || new Date().toISOString().substring(0, 10),
        effectiveDate: prefill?.effectiveDate || new Date().toISOString().substring(0, 10),
        details: prefill?.details || '',
        cashFlowId: prefill?.cashFlowId
      };
    });
  }

  public submitGenerateContract(): void {
    if (!this.contractFormData.partnerName.trim()) {
      alert('Vui lòng nhập Tên đối tác / Người lao động.');
      return;
    }

    const comp = this.svc.selectedCompany();
    this.contractFormData.companyId = comp?.id ?? 1;
    this.isGenerating.set(true);

    this.svc.generateContract(this.contractFormData).subscribe({
      next: (res) => {
        this.isGenerating.set(false);
        this.generated.emit(res);
        this.close.emit();
        const downloadUrl = this.svc.getDownloadContractUrl(res.data.id);
        this.svc.downloadBlob(downloadUrl, res.data.fileName || 'HopDong.doc').subscribe();
      },
      error: (err) => {
        this.isGenerating.set(false);
        alert('Lỗi tạo hợp đồng: ' + (err?.error?.message || err?.message || 'Có lỗi xảy ra'));
      }
    });
  }
}
