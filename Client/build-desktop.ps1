$ErrorActionPreference = 'Stop'
$clientDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$config = Get-Content (Join-Path $clientDir 'src-tauri\tauri.conf.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$installer = Join-Path $clientDir "src-tauri\target\release\bundle\nsis\$($config.productName)_$($config.version)_x64-setup.exe"
$downloadAsset = Join-Path $clientDir 'src\assets\downloads\TroLyKeToan_Setup.exe'
$builtDownload = Join-Path $clientDir 'dist\amt-chat-internal\browser\assets\downloads\TroLyKeToan_Setup.exe'

Push-Location $clientDir
try {
    & (Join-Path $clientDir 'node_modules\.bin\tauri.cmd') build --bundles nsis
    if ($LASTEXITCODE -ne 0) { throw "Tauri build failed: $LASTEXITCODE" }
    if (-not (Test-Path $installer)) { throw "Installer is missing: $installer" }
    Copy-Item -LiteralPath $installer -Destination $downloadAsset -Force
    if (Test-Path (Split-Path -Parent $builtDownload)) {
        Copy-Item -LiteralPath $installer -Destination $builtDownload -Force
    }
    Write-Host "Desktop installer: $installer"
    Write-Host "Download asset: $downloadAsset"
}
finally {
    Pop-Location
}
