import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Injectable, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { apiBaseUrl } from '../api-base-url';

export type LoginAuthState =
  | 'idle'
  | 'authenticating'
  | 'pending_approval'
  | 'error'
  | 'authenticated';

export interface AuthUserSession {
  googleSub: string;
  email: string;
  displayName: string;
  pictureUrl?: string | null;
  companyTaxCode?: string | null;
  membershipStatus?: 'PENDING' | 'APPROVED' | 'REVOKED' | null;
  role?: 'OWNER' | 'ADMIN' | 'ACCOUNTANT' | 'VIEWER' | null;
}

export interface AuthSessionResponse {
  authenticated: boolean;
  user?: AuthUserSession | null;
}

export interface GoogleOAuthStartResponse {
  authorizationUrl: string;
}

@Injectable({ providedIn: 'root' })
export class AuthService {
  private readonly http = inject(HttpClient);

  readonly state = signal<LoginAuthState>('idle');
  readonly errorMessage = signal<string | null>(null);
  readonly pendingEmail = signal<string | null>(null);
  readonly currentUser = signal<AuthUserSession | null>(null);

  private readonly authBaseUrl = `${apiBaseUrl()}/identity/auth`;

  /**
   * Synchronizes UI state from OAuth callback query parameters (if any).
   * Does not fabricate authentication or bypass backend verification.
   */
  applyCallbackQueryParams(params: {
    authStatus?: string | null;
    error?: string | null;
    email?: string | null;
  }): void {
    const error = params.error?.trim();
    if (error) {
      this.state.set('error');
      this.errorMessage.set(this.mapErrorMessage(error));
      this.pendingEmail.set(null);
      return;
    }

    const authStatus = params.authStatus?.trim().toLowerCase();
    if (authStatus === 'pending_approval' || authStatus === 'pending') {
      this.state.set('pending_approval');
      this.pendingEmail.set(params.email?.trim() || null);
      this.errorMessage.set(null);
      return;
    }

    if (authStatus === 'revoked') {
      this.state.set('error');
      this.errorMessage.set(
        'Quyền truy cập công ty của tài khoản này đã bị thu hồi. Vui lòng liên hệ quản trị viên công ty.'
      );
      this.pendingEmail.set(null);
    }
  }

  /**
   * Starts real Google OAuth flow via backend endpoint.
   * Never mocks login success when backend OAuth is unavailable.
   */
  async signInWithGoogle(returnUrl = '/'): Promise<void> {
    if (this.state() === 'authenticating') {
      return;
    }

    this.state.set('authenticating');
    this.errorMessage.set(null);
    this.pendingEmail.set(null);

    try {
      const response = await firstValueFrom(
        this.http.get<GoogleOAuthStartResponse>(`${this.authBaseUrl}/google/start`, {
          params: { returnUrl, mode: 'login' },
          withCredentials: true
        })
      );

      if (!response?.authorizationUrl) {
        this.state.set('error');
        this.errorMessage.set(
          'Máy chủ chưa trả về đường dẫn xác thực Google hợp lệ. Vui lòng liên hệ quản trị viên.'
        );
        return;
      }

      window.location.assign(response.authorizationUrl);
    } catch (err) {
      this.state.set('error');
      this.errorMessage.set(this.resolveHttpErrorMessage(err));
    }
  }

  async startLinkCompanyDriveVault(
    taxCode: string,
    companyName: string,
    returnUrl = '/etax'
  ): Promise<void> {
    const response = await firstValueFrom(
      this.http.get<GoogleOAuthStartResponse>(`${this.authBaseUrl}/google/start`, {
        params: {
          mode: 'link_vault',
          taxCode,
          companyName: companyName || taxCode,
          returnUrl
        },
        withCredentials: true
      })
    );

    if (!response?.authorizationUrl) {
      throw new Error('Máy chủ chưa trả về đường dẫn liên kết Google Drive.');
    }

    window.location.assign(response.authorizationUrl);
  }

  resetFeedback(): void {
    this.state.set('idle');
    this.errorMessage.set(null);
    this.pendingEmail.set(null);
  }

  async loadSession(): Promise<AuthUserSession | null> {
    try {
      const res = await firstValueFrom(
        this.http.get<AuthSessionResponse>(`${this.authBaseUrl}/session`, {
          withCredentials: true
        })
      );
      if (res?.authenticated && res.user) {
        this.currentUser.set(res.user);
        this.state.set('authenticated');
        return res.user;
      }
      this.currentUser.set(null);
      return null;
    } catch {
      return null;
    }
  }

  async logout(): Promise<void> {
    try {
      await firstValueFrom(
        this.http.post(`${this.authBaseUrl}/logout`, {}, { withCredentials: true })
      );
    } catch {
      // Clear local session state even if network call fails.
    }
    this.currentUser.set(null);
    this.state.set('idle');
    this.errorMessage.set(null);
    this.pendingEmail.set(null);
  }

  private resolveHttpErrorMessage(err: unknown): string {
    if (err instanceof HttpErrorResponse) {
      if (err.status === 404) {
        return 'Không tìm thấy API đăng nhập Google (404). Vui lòng kiểm tra phiên bản máy chủ và đường dẫn API.';
      }
      if (err.status === 501) {
        return 'Máy chủ chưa có đủ cấu hình Google OAuth (501). Vui lòng liên hệ quản trị viên.';
      }
      if (err.status === 0) {
        return 'Không thể kết nối tới máy chủ xác thực. Vui lòng kiểm tra kết nối mạng hoặc trạng thái máy chủ.';
      }
      const serverMsg =
        typeof err.error === 'object' && err.error && 'message' in err.error
          ? String((err.error as { message?: unknown }).message ?? '').trim()
          : '';
      if (serverMsg) {
        return serverMsg;
      }
    }
    return 'Đăng nhập Google không thành công. Vui lòng thử lại.';
  }

  private mapErrorMessage(codeOrMessage: string): string {
    switch (codeOrMessage.toLowerCase()) {
      case 'access_denied':
        return 'Bạn đã hủy hoặc từ chối cấp quyền đăng nhập Google.';
      case 'oauth_not_configured':
        return 'Hệ thống chưa cấu hình Google OAuth. Vui lòng liên hệ quản trị viên.';
      case 'invalid_state':
        return 'Phiên xác thực đã hết hạn hoặc không hợp lệ. Vui lòng thử đăng nhập lại.';
      default:
        return codeOrMessage;
    }
  }
}
