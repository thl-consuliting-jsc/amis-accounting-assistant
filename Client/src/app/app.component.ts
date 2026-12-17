import { Component, OnInit, inject } from '@angular/core';
import { AccountingDashboardComponent } from './features/accounting/components/accounting-dashboard/accounting-dashboard.component';
import { UpdateBannerComponent } from './core/layouts/update-banner/update-banner.component';
import { ArchitectureSyncService } from './core/architecture/architecture-sync.service';
import { DocumentsFolderService } from './core/storage/documents-folder.service';
import { RouterOutlet } from '@angular/router';

@Component({
  selector: 'app-root',
  standalone: true,
  imports: [
    RouterOutlet,
    UpdateBannerComponent
  ],
  templateUrl: './app.component.html',
  styleUrl: './app.component.css',
})
export class AppComponent implements OnInit {
  private readonly architectureSync = inject(ArchitectureSyncService);
  private readonly documentsStorage = inject(DocumentsFolderService);

  ngOnInit(): void {
    void this.architectureSync.start();
    void this.documentsStorage.ensureOpfsPersistence();
  }
}
