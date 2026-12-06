param(
    [switch]$NoRestore,
    [switch]$ReusePayload
)

$ErrorActionPreference = 'Stop'
$workspace = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$publish = [IO.Path]::GetFullPath((Join-Path $workspace 'publish'))
$work = [IO.Path]::GetFullPath((Join-Path $publish '.onefile-work'))
$output = [IO.Path]::GetFullPath((Join-Path $publish 'onefile'))
$prefix = $workspace.TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
foreach ($path in @($publish, $work, $output)) {
    if (-not $path.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Đường dẫn phát hành ngoài workspace: $path"
    }
}

New-Item -ItemType Directory -Force -Path $publish | Out-Null
foreach ($path in @($work, $output)) {
    if ($ReusePayload -and $path -eq $work) { continue }
    if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Recurse -Force }
    New-Item -ItemType Directory -Path $path | Out-Null
}

$payload = Join-Path $work 'payload'
$python = Join-Path $payload 'CaptchaAi/Python'
$publishStage = Join-Path $work 'published'
$archive = Join-Path $work 'payload.zip'
$hashFile = Join-Path $work 'payload.sha256'
if ($ReusePayload) {
    if (-not (Test-Path -LiteralPath $archive) -or -not (Test-Path -LiteralPath $hashFile)) {
        throw 'Chưa có payload để dùng lại.'
    }
    $payloadHash = (Get-Content -LiteralPath $hashFile -Raw).Trim()
    if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant() -ne $payloadHash) {
        throw 'Payload cũ không khớp SHA-256.'
    }
} else {
    New-Item -ItemType Directory -Force -Path (Join-Path $payload 'CaptchaAi') | Out-Null
    & (Join-Path $PSScriptRoot 'build-captcha-runtime.ps1') -OutputDirectory $python
    if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) { throw "Không tạo được OCR runtime: $LASTEXITCODE" }

    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'FdiEInvoice.Wpf/CaptchaAi/predict.py') `
        -Destination (Join-Path $payload 'CaptchaAi/predict.py')
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'FdiEInvoice.Core/Templates') `
        -Destination $payload -Recurse

    $model = Join-Path $python 'Lib/site-packages/rapidocr/models/PP-OCRv6_rec_small.onnx'
    if (-not (Test-Path -LiteralPath $model)) { throw 'Thiếu model OCR trong payload.' }

    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory(
        $payload, $archive, [IO.Compression.CompressionLevel]::Optimal, $false)
    $payloadHash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText($hashFile, $payloadHash, [Text.Encoding]::ASCII)
}

$project = Join-Path $PSScriptRoot 'FdiEInvoice.Wpf/FdiEInvoice.Wpf.csproj'
$arguments = @(
    'publish', $project, '-c', 'Release', '-r', 'win-x64',
    '--self-contained', 'true',
    '-p:PublishSingleFile=true',
    '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:EnableCompressionInSingleFile=true',
    '-p:PublishTrimmed=false',
    '-p:DebugType=None',
    '-p:DebugSymbols=false',
    "-p:OneFilePayloadZip=$archive",
    "-p:OneFilePayloadHash=$hashFile",
    '-o', $publishStage)
if ($NoRestore) { $arguments += '--no-restore' }
& dotnet @arguments
if ($LASTEXITCODE -ne 0) { throw "dotnet publish thất bại: $LASTEXITCODE" }

$exe = Join-Path $publishStage 'FdiEInvoiceWpf.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw 'Gói publish thiếu EXE.' }

# All application assets are embedded in the EXE. Remove loose copies created by
# project references, then fail if the publisher still requires another file.
foreach ($name in @('CaptchaAi', 'Templates', 'Data')) {
    $path = [IO.Path]::GetFullPath((Join-Path $publishStage $name))
    $stagePrefix = ([IO.Path]::GetFullPath($publishStage)).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
    if (-not $path.StartsWith($stagePrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Đường dẫn dọn tệp ngoài stage: $path"
    }
    if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Recurse -Force }
}
$remaining = @(Get-ChildItem -LiteralPath $publishStage -Recurse -File)
if ($remaining.Count -ne 1 -or $remaining[0].FullName -ne $exe) {
    throw ('Publish chưa phải một EXE duy nhất: ' + ($remaining.Name -join ', '))
}

$final = Join-Path $output 'FdiEInvoiceWpf.exe'
Copy-Item -LiteralPath $exe -Destination $final
$hash = (Get-FileHash -LiteralPath $final -Algorithm SHA256).Hash.ToLowerInvariant()
Write-Output "EXE: $final"
Write-Output "Kích thước: $([math]::Round((Get-Item -LiteralPath $final).Length / 1MB, 1)) MB"
Write-Output "SHA256: $hash"
