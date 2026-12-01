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
foreach ($required in @((Join-Path $cleanStage 'FdiEInvoiceWpf.exe'), $sourceDb, $sourceConfig, $sourceXml)) {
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
$dbPath = Join-Path $stage 'Data/fdi_local_db.json'
$db = [System.Text.Json.Nodes.JsonNode]::Parse([IO.File]::ReadAllText($dbPath))
foreach ($company in $db['Companies'].AsArray()) {
    $company['GdtPassword'] = $null
    $company['SavedToken'] = $null
    $company['TokenUpdatedAt'] = $null
}
$jsonOptions = [System.Text.Json.JsonSerializerOptions]::new()
$jsonOptions.WriteIndented = $true
[IO.File]::WriteAllText($dbPath, $db.ToJsonString($jsonOptions))

$config = [System.Text.Json.Nodes.JsonNode]::Parse([IO.File]::ReadAllText($sourceConfig))
$config['StorageMode'] = [System.Text.Json.Nodes.JsonValue]::Create('LOCAL')
foreach ($section in @('Postgres', 'FdiReferencePostgres')) {
    if ($null -ne $config[$section]) {
        $config[$section]['Password'] = [System.Text.Json.Nodes.JsonValue]::Create('')
    }
}
[IO.File]::WriteAllText((Join-Path $stage 'wpf_config.json'), $config.ToJsonString($jsonOptions))

@'
FDI E-Invoice Pro - Windows x64, kèm bản sao dữ liệu hiện tại

1. Giải nén toàn bộ ZIP vào thư mục có quyền ghi, ví dụ Documents\FDI-EInvoice-Pro.
2. Chạy FdiEInvoiceWpf.exe. Không cần cài .NET hoặc PostgreSQL.
3. Dữ liệu đã kèm theo: danh sách công ty, hóa đơn, lịch sử đồng bộ và XML gốc đang lưu trên máy tạo gói.
4. Muốn đồng bộ thêm từ Cổng HĐĐT, hãy đăng nhập lại trên máy mới trong cửa sổ Đồng bộ.

Để gói an toàn khi chuyển cho người khác, mật khẩu PostgreSQL, mật khẩu Cổng HĐĐT và token đăng nhập đã được xóa khỏi BẢN SAO. Dữ liệu trên máy gốc không bị thay đổi.
Kho dữ liệu nằm tại Data\fdi_local_db.json cạnh EXE. Chỉ dữ liệu đã có trong kho ở thời điểm tạo gói được sao chép.
Không chạy ứng dụng trực tiếp trong ZIP; phải giải nén toàn bộ trước.
'@ | Set-Content -LiteralPath (Join-Path $stage 'README_PORTABLE.txt') -Encoding UTF8

Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip -CompressionLevel Optimal
$hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -LiteralPath $shaFile -Value "$hash  $(Split-Path $zip -Leaf)" -Encoding ascii
Write-Output "Gói có dữ liệu: $zip"
Write-Output "Kích thước: $([math]::Round((Get-Item -LiteralPath $zip).Length / 1MB, 1)) MB"
Write-Output "SHA256: $hash"
