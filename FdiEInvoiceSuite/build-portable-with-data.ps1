param(
    [string]$SourceDirectory = (Join-Path $PSScriptRoot 'FdiEInvoice.Wpf/bin/Debug/net10.0-windows')
)

$ErrorActionPreference = 'Stop'
$workspace = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$publishRoot = [IO.Path]::GetFullPath((Join-Path $workspace 'publish'))
$cleanStage = Join-Path $publishRoot 'FdiEInvoice-Pro-win-x64'
$stage = [IO.Path]::GetFullPath((Join-Path $publishRoot 'FdiEInvoice-Pro-with-data-win-x64'))
$zip = [IO.Path]::GetFullPath((Join-Path $publishRoot 'FdiEInvoice-Pro-with-data-win-x64.zip'))
$shaFile = "$zip.sha256"
$prefix = $workspace.TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
foreach ($target in @($publishRoot, $cleanStage, $stage, $zip, $shaFile)) {
    if (-not $target.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Đường dẫn ngoài workspace: $target"
    }
}

$source = [IO.Path]::GetFullPath($SourceDirectory)
$sourceDb = Join-Path $source 'Data/fdi_local_db.json'
$sourceConfig = Join-Path $source 'wpf_config.json'
$sourceXml = Join-Path $source 'XmlStorage'
foreach ($required in @(
    (Join-Path $cleanStage 'FdiEInvoiceWpf.exe'),
    (Join-Path $cleanStage 'CaptchaAi/Python/python.exe'),
    (Join-Path $cleanStage 'CaptchaAi/Python/Lib/site-packages/rapidocr/models/PP-OCRv6_rec_small.onnx'),
    $sourceDb, $sourceConfig, $sourceXml)) {
    if (-not (Test-Path -LiteralPath $required)) { throw "Thiếu nguồn: $required" }
}

if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
if (Test-Path -LiteralPath $shaFile) { Remove-Item -LiteralPath $shaFile -Force }
Copy-Item -LiteralPath $cleanStage -Destination $stage -Recurse
New-Item -ItemType Directory -Force -Path (Join-Path $stage 'Data') | Out-Null
Copy-Item -LiteralPath $sourceDb -Destination (Join-Path $stage 'Data/fdi_local_db.json')
Copy-Item -LiteralPath $sourceXml -Destination (Join-Path $stage 'XmlStorage') -Recurse

# Keep the records and preferences, but never distribute credentials or a login token.
# Replace only the known company fields so invoice numbers and amounts retain their JSON representation.
$dbPath = Join-Path $stage 'Data/fdi_local_db.json'
$dbJson = [IO.File]::ReadAllText($dbPath)
$sourceSnapshot = ConvertFrom-Json -InputObject $dbJson
$companyCount = @($sourceSnapshot.Companies).Count
foreach ($field in @('GdtPassword', 'SavedToken', 'TokenUpdatedAt')) {
    $pattern = '(?m)^([ \t]*"' + [regex]::Escape($field) + '"[ \t]*:[ \t]*)(?:"(?:\\.|[^"\\])*"|null)([ \t]*,?[ \t\r]*)$'
    $fieldCount = [regex]::Matches($dbJson, $pattern).Count
    if ($fieldCount -ne $companyCount) {
        throw "Không thể xóa an toàn trường $field trong $companyCount công ty (tìm thấy $fieldCount)."
    }
    $dbJson = [regex]::Replace($dbJson, $pattern, '${1}null${2}')
}
$verifiedSnapshot = ConvertFrom-Json -InputObject $dbJson
if (@($verifiedSnapshot.Companies | Where-Object { $_.GdtPassword -or $_.SavedToken -or $_.TokenUpdatedAt }).Count -ne 0) {
    throw 'Bản sao dữ liệu vẫn còn thông tin đăng nhập.'
}
[IO.File]::WriteAllText($dbPath, $dbJson, [Text.UTF8Encoding]::new($false))

$config = ConvertFrom-Json -InputObject ([IO.File]::ReadAllText($sourceConfig))
$config | Add-Member -NotePropertyName StorageMode -NotePropertyValue 'LOCAL' -Force
foreach ($section in @('Postgres', 'FdiReferencePostgres')) {
    if ($null -ne $config.$section) {
        $config.$section | Add-Member -NotePropertyName Password -NotePropertyValue '' -Force
    }
}
[IO.File]::WriteAllText((Join-Path $stage 'wpf_config.json'), (ConvertTo-Json -InputObject $config -Depth 100), [Text.UTF8Encoding]::new($false))

@'
FDI E-Invoice Pro - Windows x64, kèm bản sao dữ liệu hiện tại

1. Giải nén toàn bộ ZIP vào thư mục có quyền ghi, ví dụ Documents\FDI-EInvoice-Pro.
2. Chạy FdiEInvoiceWpf.exe. Không cần cài .NET hoặc PostgreSQL.
3. Dữ liệu đã kèm theo: danh sách công ty, hóa đơn, lịch sử đồng bộ và XML gốc đang lưu trên máy tạo gói.
4. Muốn đồng bộ thêm từ Cổng HĐĐT, hãy đăng nhập lại trên máy mới trong cửa sổ Đồng bộ.
5. Gói đã kèm Python, Pillow, RapidOCR, ONNX Runtime và model nhận diện captcha. Máy mới không cần cài Python; nếu OCR cục bộ không chạy được, ứng dụng thử dịch vụ OCR trực tuyến hoặc bạn có thể nhập captcha bằng tay.

Để gói an toàn khi chuyển cho người khác, mật khẩu PostgreSQL, mật khẩu Cổng HĐĐT và token đăng nhập đã được xóa khỏi BẢN SAO. Dữ liệu trên máy gốc không bị thay đổi.
Kho dữ liệu nằm tại Data\fdi_local_db.json cạnh EXE. Chỉ dữ liệu đã có trong kho ở thời điểm tạo gói được sao chép.
Không chạy ứng dụng trực tiếp trong ZIP; phải giải nén toàn bộ trước.
'@ | Set-Content -LiteralPath (Join-Path $stage 'README_PORTABLE.txt') -Encoding UTF8

Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip -CompressionLevel Optimal
$stream = [IO.File]::OpenRead($zip)
$sha256 = [Security.Cryptography.SHA256]::Create()
try {
    $hash = [BitConverter]::ToString($sha256.ComputeHash($stream)).Replace('-', '').ToLowerInvariant()
} finally {
    $sha256.Dispose()
    $stream.Dispose()
}
Set-Content -LiteralPath $shaFile -Value "$hash  $(Split-Path $zip -Leaf)" -Encoding ascii
Write-Output "Gói có dữ liệu: $zip"
Write-Output "Kích thước: $([math]::Round((Get-Item -LiteralPath $zip).Length / 1MB, 1)) MB"
Write-Output "SHA256: $hash"
