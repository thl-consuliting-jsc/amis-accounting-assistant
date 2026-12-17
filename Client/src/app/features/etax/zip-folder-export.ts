interface FsWritable {
  write(data: BufferSource | Blob | string): Promise<void>;
  close(): Promise<void>;
}

export interface FsFileHandle {
  name?: string;
  createWritable(): Promise<FsWritable>;
  getFile?: () => Promise<File>;
}

export interface ExtractedZipFileEntry {
  path: string;
  size: number;
  handle: FsFileHandle;
}

export interface FsDirectoryHandle {
  name: string;
  getDirectoryHandle(name: string, options?: { create?: boolean }): Promise<FsDirectoryHandle>;
  getFileHandle(name: string, options?: { create?: boolean }): Promise<FsFileHandle>;
}

export function supportsDirectoryExport(): boolean {
  return typeof window !== 'undefined' && typeof (window as unknown as { showDirectoryPicker?: unknown }).showDirectoryPicker === 'function';
}

export async function pickExportDirectory(): Promise<FsDirectoryHandle> {
  const picker = (window as unknown as {
    showDirectoryPicker: (options?: { mode?: 'read' | 'readwrite' }) => Promise<FsDirectoryHandle>;
  }).showDirectoryPicker;
  return picker({ mode: 'readwrite' });
}

export async function extractZipBlobToDirectory(
  blob: Blob,
  targetRoot: FsDirectoryHandle,
  options?: { stripPrefix?: string }
): Promise<{ fileCount: number; rootFolderName: string; files: ExtractedZipFileEntry[] }> {
  const bytes = new Uint8Array(await blob.arrayBuffer());
  const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);

  // Locate End of Central Directory record (0x06054b50)
  const minOffset = Math.max(0, bytes.length - 65557);
  let eocdOffset = -1;
  for (let i = bytes.length - 22; i >= minOffset; i--) {
    if (view.getUint32(i, true) === 0x06054b50) {
      eocdOffset = i;
      break;
    }
  }
  if (eocdOffset < 0) {
    throw new Error('Gói ZIP không hợp lệ (thiếu EOCD).');
  }

  const totalEntries = view.getUint16(eocdOffset + 10, true);
  const centralDirOffset = view.getUint32(eocdOffset + 16, true);
  const utf8 = new TextDecoder('utf-8');

  let offset = centralDirOffset;
  let fileCount = 0;
  let rootFolderName = '';
  const files: ExtractedZipFileEntry[] = [];

  for (let idx = 0; idx < totalEntries; idx++) {
    if (view.getUint32(offset, true) !== 0x02014b50) {
      throw new Error('Gói ZIP không hợp lệ (sai chữ ký Central Directory).');
    }

    const method = view.getUint16(offset + 10, true);
    const compressedSize = view.getUint32(offset + 20, true);
    const nameLen = view.getUint16(offset + 28, true);
    const extraLen = view.getUint16(offset + 30, true);
    const commentLen = view.getUint16(offset + 32, true);
    const localHeaderOffset = view.getUint32(offset + 42, true);

    const entryPath = utf8.decode(bytes.subarray(offset + 46, offset + 46 + nameLen));
    offset += 46 + nameLen + extraLen + commentLen;

    const normalized = entryPath.replace(/\\/g, '/').replace(/^\/+/, '');
    if (!normalized || normalized.endsWith('/')) {
      continue;
    }

    let segments = normalized.split('/').filter(Boolean);
    if (segments.length === 0) continue;
    if (options?.stripPrefix && segments[0].toLowerCase() === options.stripPrefix.toLowerCase()) {
      segments = segments.slice(1);
      if (segments.length === 0) continue;
    }
    if (!rootFolderName && segments.length > 1) {
      rootFolderName = segments[0];
    }

    if (view.getUint32(localHeaderOffset, true) !== 0x04034b50) {
      throw new Error(`Không đọc được mục ${normalized} trong gói ZIP.`);
    }
    const lfhNameLen = view.getUint16(localHeaderOffset + 26, true);
    const lfhExtraLen = view.getUint16(localHeaderOffset + 28, true);
    const dataStart = localHeaderOffset + 30 + lfhNameLen + lfhExtraLen;
    const compressedSlice = bytes.subarray(dataStart, dataStart + compressedSize);

    let fileBytes: Uint8Array;
    if (method === 0) {
      fileBytes = compressedSlice;
    } else if (method === 8) {
      const copy = new Uint8Array(compressedSlice.byteLength);
      copy.set(compressedSlice);
      const ds = new DecompressionStream('deflate-raw');
      const decompressed = await new Response(new Blob([copy]).stream().pipeThrough(ds)).arrayBuffer();
      fileBytes = new Uint8Array(decompressed);
    } else {
      throw new Error(`Phương thức nén ZIP (${method}) chưa được hỗ trợ cho ${normalized}.`);
    }

    let dir = targetRoot;
    for (let s = 0; s < segments.length - 1; s++) {
      dir = await dir.getDirectoryHandle(segments[s], { create: true });
    }
    const fileHandle = await dir.getFileHandle(segments[segments.length - 1], { create: true });
    const writable = await fileHandle.createWritable();
    const outCopy = new Uint8Array(fileBytes.byteLength);
    outCopy.set(fileBytes);
    await writable.write(outCopy);
    await writable.close();
    files.push({
      path: segments.join('/'),
      size: fileBytes.byteLength,
      handle: fileHandle
    });
    fileCount++;
  }

  return { fileCount, rootFolderName, files };
}
