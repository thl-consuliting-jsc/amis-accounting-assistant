$ErrorActionPreference = 'Stop'
$clientDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$serverProject = Join-Path $clientDir '..\Server\AmisAssistant.Server.csproj'
$serverOutput = Join-Path $clientDir 'src-tauri\resources\server'

Push-Location $clientDir
try {
    npm run build:ci
    if ($LASTEXITCODE -ne 0) { throw "Angular build failed: $LASTEXITCODE" }

    # The website download belongs in the deployment package, not inside the desktop app.
    $nestedInstaller = Join-Path $clientDir 'dist\amt-chat-internal\browser\assets\downloads\TroLyKeToan_Setup.exe'
    if (Test-Path -LiteralPath $nestedInstaller) {
        Remove-Item -LiteralPath $nestedInstaller -Force
    }

    dotnet publish $serverProject -c Release -r win-x64 --self-contained true `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:DebugType=None -p:DebugSymbols=false -o $serverOutput --nologo
    if ($LASTEXITCODE -ne 0) { throw "Desktop API publish failed: $LASTEXITCODE" }
    if (-not (Test-Path (Join-Path $serverOutput 'AmisAssistant.Server.exe'))) {
        throw 'Desktop API executable is missing.'
    }
}
finally {
    Pop-Location
}
