import { CommonModule } from '@angular/common';
import { Component, input, output } from '@angular/core';
import { NgIcon } from '@ng-icons/core';
import { phosphorDownloadSimple, phosphorWindowsLogo, phosphorX } from '@ng-icons/phosphor-icons/regular';

@Component({
  selector: 'app-desktop-download-modal',
  standalone: true,
  imports: [CommonModule, NgIcon],
  templateUrl: './desktop-download-modal.component.html',
  styleUrl: './desktop-download-modal.component.scss'
})
export class DesktopDownloadModalComponent {
  public readonly isOpen = input<boolean>(false);
  public readonly close = output<void>();

  protected readonly windowsIcon = phosphorWindowsLogo;
  protected readonly downloadSimpleIcon = phosphorDownloadSimple;
  protected readonly closeIcon = phosphorX;
}
