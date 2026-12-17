import { Injectable, signal } from '@angular/core';

/**
 * Cầu nối lưu trữ cục bộ tại máy khách cho Website:
 * - Bảo vệ vùng OPFS (C:\Users\<User>\AppData\...) bằng navigator.storage.persist() để chạy PGlite không bị trình duyệt dọn.
 * - Ghi file chứng từ thật (.xml, .pdf, .xlsx, backup .tar.gz) vào thư mục Documents của User (startIn: 'documents'),
 *   tương thích 100% laptop chỉ có ổ C: và không yêu cầu quyền Administrator.
 */
@Injectable({ providedIn: 'root' })
export class DocumentsFolderService {
  private rootHandle: FileSystemDirectoryHandle | null = null;

  readonly isSupported = typeof window !== 'undefined' && 'showDirectoryPicker' in window;
  readonly linkedFolderName = signal<string>('');
  readonly opfsPersisted = signal<boolean>(false);

  async ensureOpfsPersistence(): Promise<boolean> {
    if (typeof navigator === 'undefined' || !navigator.storage?.persist) {
      return false;
    }
    const granted = await navigator.storage.persist();
    this.opfsPersisted.set(granted);
    return granted;
  }

  async pickDocumentsFolder(): Promise<boolean> {
    if (!this.isSupported) return false;
    try {
      const handle = await (window as unknown as {
        showDirectoryPicker: (opts: {
          id: string;
          mode: 'readwrite' | 'read';
          startIn: 'documents' | 'desktop' | 'downloads';
        }) => Promise<FileSystemDirectoryHandle>;
      }).showDirectoryPicker({
        id: 'tro-ly-ke-toan-thl-storage',
        mode: 'readwrite',
        startIn: 'documents'
      });

      this.rootHandle = handle;
      this.linkedFolderName.set(handle.name);
      return true;
    } catch {
      return false;
    }
  }

  async saveCompanyAsset(
    taxCode: string,
    relativeSubFolders: string[],
    fileName: string,
    content: Blob | ArrayBuffer | string
  ): Promise<boolean> {
    if (!this.rootHandle) return false;

    const appDir = await this.rootHandle.getDirectoryHandle('TroLyKeToan_THL', { create: true });
    let current = await appDir.getDirectoryHandle(`MST_${taxCode}`, { create: true });
    for (const segment of relativeSubFolders) {
      if (segment.trim()) {
        current = await current.getDirectoryHandle(segment.trim(), { create: true });
      }
    }

    const fileHandle = await current.getFileHandle(fileName, { create: true });
    const writable = await fileHandle.createWritable();
    await writable.write(content);
    await writable.close();
    return true;
  }
}
