import { CommonModule } from '@angular/common';
import { Component, inject, input, output } from '@angular/core';
import { NgIcon } from '@ng-icons/core';
import { phosphorDownloadSimple, phosphorFileText, phosphorX } from '@ng-icons/phosphor-icons/regular';
import { AccountingService } from '../../../services/accounting.service';
import { GeneratedFile } from '../../../models/accounting.model';

@Component({
  selector: 'app-file-preview-modal',
  standalone: true,
  imports: [CommonModule, NgIcon],
  templateUrl: './file-preview-modal.component.html',
  styleUrl: './file-preview-modal.component.scss'
})
export class FilePreviewModalComponent {
  public readonly svc = inject(AccountingService);

  public readonly file = input<GeneratedFile | null>(null);
  public readonly close = output<void>();
  public readonly download = output<GeneratedFile>();

  protected readonly fileTextIcon = phosphorFileText;
  protected readonly downloadIcon = phosphorDownloadSimple;
  protected readonly closeIcon = phosphorX;
}
