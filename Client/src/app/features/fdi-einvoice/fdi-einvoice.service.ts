import { inject, Injectable } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { environment } from '../../../environments/environment';
import { FdiApiResult, FdiFlatLine, FdiInvoice, FdiSyncJob, FdiSyncRequest, FdiSyncResult, GdtCaptcha, GdtLogin } from './fdi-einvoice.models';

@Injectable({ providedIn: 'root' })
export class FdiEInvoiceService {
  private readonly http = inject(HttpClient);
  private readonly base = `${environment.apiUrl}/accounting`;

  list(companyId: number, type: string, fromDate: string, toDate: string, search: string) {
    const q = new URLSearchParams({ type, fromDate, toDate });
    if (search.trim()) q.set('search', search.trim());
    return this.http.get<FdiApiResult<FdiInvoice[]>>(`${this.base}/companies/${companyId}/einvoices?${q}`);
  }

  lines(companyId: number, type: string, fromDate: string, toDate: string, search: string) {
    const q = new URLSearchParams({ type, fromDate, toDate });
    if (search.trim()) q.set('search', search.trim());
    return this.http.get<FdiApiResult<FdiFlatLine[]>>(`${this.base}/companies/${companyId}/einvoices/lines?${q}`);
  }

  detail(id: number) { return this.http.get<FdiApiResult<FdiInvoice>>(`${this.base}/einvoices/${id}`); }
  captcha() { return this.http.get<GdtCaptcha>(`${this.base}/einvoices/gdt/captcha`); }
  login(username: string, password: string, captchaKey: string, captchaValue: string) {
    return this.http.post<GdtLogin>(`${this.base}/einvoices/gdt/login`, { username, password, captchaKey, captchaValue });
  }
  sync(companyId: number, request: FdiSyncRequest) {
    return this.http.post<FdiApiResult<FdiSyncResult>>(`${this.base}/companies/${companyId}/einvoices/gdt/sync`, request);
  }
  startSyncJob(companyId: number, request: FdiSyncRequest) {
    return this.http.post<FdiApiResult<FdiSyncJob>>(`${this.base}/companies/${companyId}/einvoices/gdt/jobs`, request);
  }
  latestSyncJob(companyId: number) {
    return this.http.get<FdiApiResult<FdiSyncJob>>(`${this.base}/companies/${companyId}/einvoices/gdt/jobs/latest`);
  }
  syncJob(companyId: number, jobId: string) {
    return this.http.get<FdiApiResult<FdiSyncJob>>(`${this.base}/companies/${companyId}/einvoices/gdt/jobs/${jobId}`);
  }
  importFiles(companyId: number, files: File[]) {
    const form = new FormData();
    files.forEach(file => form.append('files', file, file.name));
    return this.http.post<FdiApiResult<FdiSyncResult>>(`${this.base}/companies/${companyId}/einvoices/import-xml`, form);
  }
  flags(id: number, payload: { isNotForDeclaration?: boolean; isRejectedForDeclaration?: boolean; isNotDeductible?: boolean }) {
    return this.http.put<FdiApiResult<unknown>>(`${this.base}/einvoices/${id}/flags`, payload);
  }
  html(id: number, template: 'fdi' | 'gdt') {
    return this.http.get(`${this.base}/einvoices/${id}/html?template=${template}`, { responseType: 'text' });
  }
  pdf(id: number, template: 'fdi' | 'gdt') {
    return this.http.get(`${this.base}/einvoices/${id}/pdf?template=${template}`, { responseType: 'blob' });
  }
  xml(id: number) { return this.http.get(`${this.base}/einvoices/${id}/xml`, { responseType: 'blob' }); }
  excel(companyId: number, type: string, fromDate: string, toDate: string, details: boolean) {
    const q = new URLSearchParams({ type, fromDate, toDate, details: String(details) });
    return this.http.get(`${this.base}/companies/${companyId}/einvoices/export-fdi?${q}`, { responseType: 'blob' });
  }
  download(blob: Blob, filename: string) {
    const url = URL.createObjectURL(blob);
    const link = document.createElement('a');
    link.href = url; link.download = filename; link.style.display = 'none';
    document.body.appendChild(link); link.click(); link.remove();
    window.setTimeout(() => URL.revokeObjectURL(url), 30_000);
  }
}
