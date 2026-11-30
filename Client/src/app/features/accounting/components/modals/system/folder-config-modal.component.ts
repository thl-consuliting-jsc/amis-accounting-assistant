import { CommonModule } from '@angular/common';
import { Component, inject, input, output } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { NgIcon } from '@ng-icons/core';
import {
  phosphorCheckCircle,
  phosphorFolderSimple,
  phosphorGear,
  phosphorInfo,
  phosphorX
} from '@ng-icons/phosphor-icons/regular';
import { AccountingService } from '../../../services/accounting.service';

@Component({
  selector: 'app-folder-config-modal',
  standalone: true,
  imports: [CommonModule, FormsModule, NgIcon],
  templateUrl: './folder-config-modal.component.html',
  styleUrl: './folder-config-modal.component.scss'
})
export class FolderConfigModalComponent {
  public readonly svc = inject(AccountingService);

  public readonly isOpen = input<boolean>(false);
  public readonly targetFolder = input<string>('');
  public readonly suggestedResultsFolder = input<string>('');
  public readonly suggestedDownloadsFolder = input<string>('');
  public readonly suggestedDesktopFolder = input<string>('');
  public readonly autoSave = input<boolean>(false);
  public readonly openExplorer = input<boolean>(true);
  public readonly isBrowsingFolder = input<boolean>(false);

  public readonly close = output<void>();
  public readonly save = output<void>();
  public readonly browseFolder = output<void>();
  public readonly openExplorerAction = output<void>();
  public readonly targetFolderChange = output<string>();
  public readonly autoSaveChange = output<boolean>();
  public readonly openExplorerChange = output<boolean>();

  protected readonly gearIcon = phosphorGear;
  protected readonly folderIcon = phosphorFolderSimple;
  protected readonly checkCircleIcon = phosphorCheckCircle;
  protected readonly infoIcon = phosphorInfo;
  protected readonly closeIcon = phosphorX;
}
