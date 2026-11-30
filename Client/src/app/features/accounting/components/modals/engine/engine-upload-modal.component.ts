import { CommonModule } from '@angular/common';
import { Component, inject, input, output, signal } from '@angular/core';
import { NgIcon } from '@ng-icons/core';
import {
  phosphorArrowClockwise,
  phosphorCheckCircle,
  phosphorDownloadSimple,
  phosphorFileText,
  phosphorFolderSimple,
  phosphorX
} from '@ng-icons/phosphor-icons/regular';
import { AccountingService } from '../../../services/accounting.service';

@Component({
  selector: 'app-engine-upload-modal',
  standalone: true,
  imports: [CommonModule, NgIcon],
  templateUrl: './engine-upload-modal.component.html',
  styleUrl: './engine-upload-modal.component.scss'
})
export class EngineUploadModalComponent {
  public readonly svc = inject(AccountingService);

  public readonly isOpen = input<boolean>(false);
  public readonly month = input<number>(new Date().getMonth() + 1);
  public readonly year = input<number>(new Date().getFullYear());

  public readonly close = output<void>();
  public readonly downloadZip = output<void>();
  public readonly completed = output<any>();

  public readonly uploadFileCount = signal<number>(0);

  protected readonly syncIcon = phosphorArrowClockwise;
  protected readonly checkCircleIcon = phosphorCheckCircle;
  protected readonly downloadIcon = phosphorDownloadSimple;
  protected readonly folderIcon = phosphorFolderSimple;
  protected readonly fileTextIcon = phosphorFileText;
  protected readonly closeIcon = phosphorX;

  public async onPickDirectoryAndRun(folderInput?: HTMLInputElement): Promise<void> {
    const comp = this.svc.selectedCompany();
    if (!comp) {
      alert('Vui lòng chọn một công ty trước!');
      return;
    }

    if (typeof (window as any).showDirectoryPicker === 'function') {
      try {
        const files = await this.svc.pickDirectoryFiles();
        if (files && files.length > 0) {
          this.uploadFileCount.set(files.length);
          this.executeWebUploadSession(comp.id, this.month(), this.year(), files);
          return;
        }
        if (files && files.length === 0) {
          alert('Thư mục đã chọn không chứa tệp sao kê hoặc hóa đơn hợp lệ (.xlsx, .pdf, .xml).');
          return;
        }
      } catch (e: any) {
        if (e.name === 'AbortError') return;
        console.warn('showDirectoryPicker fallback to input:', e);
      }
    }

    if (folderInput) {
      folderInput.click();
    }
  }

  public onFolderFilesSelected(event: any): void {
    const fileList: FileList = event.target.files;
    if (!fileList || fileList.length === 0) return;

    const comp = this.svc.selectedCompany();
    if (!comp) return;

    const files: { file: File; relPath: string }[] = [];
    for (let i = 0; i < fileList.length; i++) {
      const f = fileList[i];
      const ext = f.name.substring(f.name.lastIndexOf('.')).toLowerCase();
      if (['.xlsx', '.xls', '.xml', '.pdf', '.csv'].includes(ext) && !f.name.startsWith('~$')) {
        files.push({ file: f, relPath: (f as any).webkitRelativePath || f.name });
      }
    }

    if (files.length === 0) {
      alert('Không tìm thấy tệp sao kê hoặc hóa đơn hợp lệ trong thư mục đã chọn.');
      return;
    }

    this.uploadFileCount.set(files.length);
    this.executeWebUploadSession(comp.id, this.month(), this.year(), files);
  }

  public onLooseFilesSelected(event: any): void {
    const fileList: FileList = event.target.files;
    if (!fileList || fileList.length === 0) return;

    const comp = this.svc.selectedCompany();
    if (!comp) return;

    const files: { file: File; relPath: string }[] = [];
    for (let i = 0; i < fileList.length; i++) {
      const f = fileList[i];
      const ext = f.name.substring(f.name.lastIndexOf('.')).toLowerCase();
      if (['.xlsx', '.xls', '.xml', '.pdf', '.csv'].includes(ext) && !f.name.startsWith('~$')) {
        files.push({ file: f, relPath: f.name });
      }
    }

    if (files.length === 0) {
      alert('Vui lòng chọn ít nhất 1 tệp Excel (.xlsx).');
      return;
    }

    this.uploadFileCount.set(files.length);
    this.executeWebUploadSession(comp.id, this.month(), this.year(), files);
  }

  private executeWebUploadSession(companyId: number, month: number, year: number, files: { file: File; relPath: string }[]): void {
    this.svc.executeSessionWithFiles(companyId, month, year, files).subscribe({
      next: (res) => {
        if (res.success) {
          this.completed.emit(res);
        } else {
          alert(`LỖI KHI LẬP FILE AMIS:\n\n${res.message || 'Không thành công'}`);
        }
      },
      error: (err) => {
        const msg = err.error?.message || err.message || 'Lỗi khi tải dữ liệu lên phiên lập file.';
        alert(`LỖI KHI LẬP FILE:\n${msg}`);
      }
    });
  }
}
