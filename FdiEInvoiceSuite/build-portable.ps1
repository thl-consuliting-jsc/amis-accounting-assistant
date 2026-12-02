param(
    [string]$Runtime = 'win-x64',
    [switch]$StageOnly,
    [switch]$NoRestore
)

$ErrorActionPreference = 'Stop'
if ($Runtime -ne 'win-x64') { throw 'Gói phát hành hiện chỉ hỗ trợ win-x64.' }

$workspace = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$publishRoot = [IO.Path]::GetFullPath((Join-Path $workspace 'publish'))
$stage = [IO.Path]::GetFullPath((Join-Path $publishRoot 'FdiEInvoice-Pro-win-x64'))
$zip = [IO.Path]::GetFullPath((Join-Path $publishRoot 'FdiEInvoice-Pro-win-x64.zip'))
$shaFile = "$zip.sha256"
$workspacePrefix = $workspace.TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
foreach ($target in @($publishRoot, $stage, $zip, $shaFile)) {
    if (-not $target.StartsWith($workspacePrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Đường dẫn ngoài workspace: $target"
    }
}

New-Item -ItemType Directory -Force -Path $publishRoot | Out-Null
if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
if (-not $StageOnly) {
    if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
    if (Test-Path -LiteralPath $shaFile) { Remove-Item -LiteralPath $shaFile -Force }
}

$project = Join-Path $PSScriptRoot 'FdiEInvoice.Wpf/FdiEInvoice.Wpf.csproj'
$publishArgs = @('publish', $project, '-c', 'Release', '-r', $Runtime,
    '--self-contained', 'true',
    '-p:PublishSingleFile=true',
    '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:EnableCompressionInSingleFile=true',
    '-p:DebugType=None',
    '-p:DebugSymbols=false',
    '-o', $stage)
if ($NoRestore) { $publishArgs += '--no-restore' }
& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { throw "dotnet publish thất bại: $LASTEXITCODE" }

& (Join-Path $PSScriptRoot 'build-captcha-runtime.ps1') `
    -OutputDirectory (Join-Path $stage 'CaptchaAi/Python')

Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README_PORTABLE.txt') -Destination (Join-Path $stage 'README_PORTABLE.txt')
if (-not (Test-Path -LiteralPath (Join-Path $stage 'FdiEInvoiceWpf.exe'))) {
    throw 'Gói publish thiếu FdiEInvoiceWpf.exe.'
}
if (-not (Test-Path -LiteralPath (Join-Path $stage 'CaptchaAi/Python/Lib/site-packages/rapidocr/models/PP-OCRv6_rec_small.onnx'))) {
    throw 'Gói publish thiếu model OCR cục bộ.'
}

$files = @(Get-ChildItem -LiteralPath $stage -Recurse -File)
$forbiddenNames = @('company_catalog.json', 'company_passwords.dpapi', 'fdi_local_db.json', 'wpf_config.json')
$publicCaBundle = Join-Path $stage 'CaptchaAi/Python/Lib/site-packages/certifi/cacert.pem'
$leaks = @($files | Where-Object {
    $_.Name -in $forbiddenNames -or
    ($_.Extension -in @('.pdb', '.key', '.pem') -and $_.FullName -ne $publicCaBundle) -or
    $_.FullName -match '[\\/](XmlStorage|CaptchaDataset)[\\/]'
})
if ($leaks.Count -gt 0) {
    throw ('Gói chứa dữ liệu riêng tư hoặc tệp debug: ' + ($leaks.Name -join ', '))
}

if ($StageOnly) {
    Write-Output "Đã dựng EXE: $stage"
    return
}

Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip -CompressionLevel Optimal
$hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -LiteralPath $shaFile -Value "$hash  $(Split-Path $zip -Leaf)" -Encoding ascii

Add-Type -AssemblyName System.IO.Compression
$archive = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    if (-not ($archive.Entries | Where-Object FullName -eq 'FdiEInvoiceWpf.exe')) {
        throw 'ZIP thiếu tệp EXE.'
    }
    if (-not ($archive.Entries | Where-Object { ($_.FullName -replace '\\', '/') -eq 'CaptchaAi/Python/python.exe' })) {
        throw 'ZIP thiếu Python OCR cục bộ.'
    }
    foreach ($entry in $archive.Entries) {
        if ($entry.Name -in $forbiddenNames) { throw "ZIP chứa dữ liệu riêng tư: $($entry.FullName)" }
    }
} finally {
    $archive.Dispose()
}

Write-Output "Gói phát hành: $zip"
Write-Output "Kích thước: $([math]::Round((Get-Item -LiteralPath $zip).Length / 1MB, 1)) MB"
Write-Output "SHA256: $hash"
