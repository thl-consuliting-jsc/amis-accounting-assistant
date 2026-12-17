export function isDesktopApp(): boolean {
  return typeof window !== 'undefined' && '__TAURI_INTERNALS__' in window;
}

export function apiBaseUrl(): string {
  if (isDesktopApp()) return 'http://127.0.0.1:9193/api';
  if (typeof window === 'undefined') return 'http://localhost:9093/api';

  const { protocol, hostname, port } = window.location;
  if (!port || port === '80' || port === '443') {
    return `${protocol}//${hostname}/api`;
  }
  const apiPort = port === '4200' ? '5005' : '9093';
  return `${protocol}//${hostname}:${apiPort}/api`;
}

export function desktopInstallerUrl(): string {
  return 'http://103.107.183.86:9092/assets/downloads/TroLyKeToan_Setup.exe';
}
