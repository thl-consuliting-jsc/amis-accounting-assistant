/** Gói nhiều tệp thành một tệp .zip ngay trong trình duyệt. Không nén, vì PDF và Excel vốn đã nén sẵn. */
export interface ZipEntry { name: string; data: Uint8Array<ArrayBuffer>; }

const table = Uint32Array.from({ length: 256 }, (_, n) => {
  let c = n;
  for (let k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1;
  return c >>> 0;
});

function crc32(data: Uint8Array): number {
  let c = 0xffffffff;
  for (const b of data) c = table[(c ^ b) & 0xff] ^ (c >>> 8);
  return (c ^ 0xffffffff) >>> 0;
}

export function zip(entries: ZipEntry[], at = new Date()): Blob {
  const time = at.getHours() << 11 | at.getMinutes() << 5 | at.getSeconds() >> 1;
  const date = (at.getFullYear() - 1980) << 9 | (at.getMonth() + 1) << 5 | at.getDate();
  const body: BlobPart[] = [], index: BlobPart[] = [];
  let offset = 0, indexSize = 0;
  for (const { name, data } of entries) {
    const label = new TextEncoder().encode(name);
    // Phần chung của đầu tệp và mục lục. Cờ 0x0800: tên tệp là UTF-8, để giữ được dấu tiếng Việt.
    const common = new DataView(new ArrayBuffer(26));
    [20, 0x0800, 0, time, date].forEach((v, i) => common.setUint16(i * 2, v, true));
    common.setUint32(10, crc32(data), true);
    common.setUint32(14, data.length, true);
    common.setUint32(18, data.length, true);
    common.setUint16(22, label.length, true);
    const tail = new DataView(new ArrayBuffer(14));
    tail.setUint32(10, offset, true);
    body.push(new Uint8Array([0x50, 0x4b, 3, 4]), common.buffer, label, data);
    index.push(new Uint8Array([0x50, 0x4b, 1, 2, 20, 0]), common.buffer, tail.buffer, label);
    offset += 30 + label.length + data.length;
    indexSize += 46 + label.length;
  }
  const end = new DataView(new ArrayBuffer(22));
  end.setUint32(0, 0x06054b50, true);
  end.setUint16(8, entries.length, true);
  end.setUint16(10, entries.length, true);
  end.setUint32(12, indexSize, true);
  end.setUint32(16, offset, true);
  return new Blob([...body, ...index, end.buffer], { type: 'application/zip' });
}
