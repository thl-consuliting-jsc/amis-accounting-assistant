/** Lý do lỗi máy chủ trả về. Khi tải tệp, phần lỗi cũng về dạng Blob nên phải đọc ra trước. */
export async function httpErrorMessage(e: any, fallback: string): Promise<string> {
  let body = e?.error;
  if (body instanceof Blob) {
    try { body = JSON.parse(await body.text()); } catch { return fallback; }
  }
  return body?.message || fallback;
}
