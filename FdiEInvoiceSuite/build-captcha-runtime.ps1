param(
    [Parameter(Mandatory = $true)][string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
$workspace = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$publishPrefix = ([IO.Path]::GetFullPath((Join-Path $workspace 'publish'))).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
$output = [IO.Path]::GetFullPath($OutputDirectory)
if (-not $output.StartsWith($publishPrefix, [StringComparison]::OrdinalIgnoreCase)) {
    throw "Đường dẫn OCR ngoài thư mục publish: $output"
}

$cache = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '.build/captcha-python'))
$downloads = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '.build/downloads'))
$requirements = Join-Path $PSScriptRoot 'FdiEInvoice.Wpf/CaptchaAi/requirements-portable.txt'
$requirementsHash = (Get-FileHash -LiteralPath $requirements -Algorithm SHA256).Hash.ToLowerInvariant()
$marker = Join-Path $cache 'requirements.sha256'
$python = Join-Path $cache 'python.exe'
$site = Join-Path $cache 'Lib/site-packages'

function Get-VerifiedDownload([string]$url, [string]$path, [string]$sha256) {
    if (Test-Path -LiteralPath $path) {
        if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() -eq $sha256) { return }
        Remove-Item -LiteralPath $path -Force
    }
    Write-Output "Tải $url"
    Invoke-WebRequest -Uri $url -OutFile $path -UseBasicParsing -TimeoutSec 180
    if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() -ne $sha256) {
        Remove-Item -LiteralPath $path -Force
        throw "SHA256 không khớp: $url"
    }
}

function Test-OcrRuntime {
    if (-not (Test-Path -LiteralPath $python) -or -not (Test-Path -LiteralPath $marker)) { return $false }
    if ((Get-Content -LiteralPath $marker -Raw).Trim() -ne $requirementsHash) { return $false }
    if (-not (Test-Path -LiteralPath (Join-Path $site 'rapidocr/models/PP-OCRv6_rec_small.onnx'))) { return $false }
    & $python -I -c 'import PIL, numpy, onnxruntime; from rapidocr import RapidOCR'
    return $LASTEXITCODE -eq 0
}

if (-not (Test-OcrRuntime)) {
    $cachePrefix = $workspace.TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
    if (-not $cache.StartsWith($cachePrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Cache OCR ngoài workspace: $cache"
    }
    if (Test-Path -LiteralPath $cache) { Remove-Item -LiteralPath $cache -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $cache, $downloads, $site | Out-Null

    $pythonZip = Join-Path $downloads 'python-3.13.17-embed-amd64.zip'
    Get-VerifiedDownload `
        'https://www.python.org/ftp/python/3.13.17/python-3.13.17-embed-amd64.zip' `
        $pythonZip '9e35319bffedab8b36ad44d8f377cb4f1733bcec257a0b6d04d94f01486ddb38'
    Expand-Archive -LiteralPath $pythonZip -DestinationPath $cache -Force
    Set-Content -LiteralPath (Join-Path $cache 'python313._pth') `
        -Value @('python313.zip', '.', 'Lib\site-packages', 'import site') -Encoding ascii

    $pipWheel = Join-Path $downloads 'pip-26.2.2-py3-none-any.whl'
    Get-VerifiedDownload `
        'https://files.pythonhosted.org/packages/3f/06/3e4420302363fbb71be3c7f35ce042f54bfca330e3e66b3a2e3c4cca579f/pip-26.2.2-py3-none-any.whl' `
        $pipWheel 'fd7f4dfa8190e014013b9f08f3e973f4e4c26ffd179a204895533a7254813a70'
    Expand-Archive -LiteralPath $pipWheel -DestinationPath $site -Force

    & $python -I -m pip install --disable-pip-version-check --no-cache-dir --only-binary=:all: `
        --target $site -r $requirements
    if ($LASTEXITCODE -ne 0) { throw "Không cài được thư viện OCR: $LASTEXITCODE" }
    Set-Content -LiteralPath $marker -Value $requirementsHash -Encoding ascii
    if (-not (Test-OcrRuntime)) { throw 'Runtime OCR vừa tạo không import được Pillow, RapidOCR hoặc ONNX Runtime.' }
}

if (Test-Path -LiteralPath $output) { Remove-Item -LiteralPath $output -Recurse -Force }
Copy-Item -LiteralPath $cache -Destination $output -Recurse

# pip is only a build tool; the user-facing runtime needs the installed OCR packages.
$stageSite = Join-Path $output 'Lib/site-packages'
$stagePip = Join-Path $stageSite 'pip'
if (Test-Path -LiteralPath $stagePip) { Remove-Item -LiteralPath $stagePip -Recurse -Force }
Get-ChildItem -LiteralPath $stageSite -Directory -Filter 'pip-*.dist-info' |
    Remove-Item -Recurse -Force

$stagePython = Join-Path $output 'python.exe'
& $stagePython -I -c 'import PIL, numpy, onnxruntime; from rapidocr import RapidOCR'
if ($LASTEXITCODE -ne 0) { throw 'Runtime OCR trong gói publish không chạy được.' }
Write-Output "Đã đóng gói OCR cục bộ: $output"
