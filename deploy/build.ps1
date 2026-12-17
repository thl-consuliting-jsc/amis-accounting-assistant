param([Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{40}$')][string]$Revision,
      [Parameter(Mandatory)][string]$Output)
$ErrorActionPreference='Stop'
if(Test-Path $Output){throw 'Use a fresh output folder'}
$root=Split-Path $PSScriptRoot -Parent
$stage=New-Item -ItemType Directory -Path $Output
$server=Join-Path $stage Server
$client=Join-Path $stage Client
Push-Location $root
try {
    dotnet test Server.Tests/Server.Tests.csproj -c Release
    if($LASTEXITCODE){throw 'Server tests failed'}
    Push-Location Client
    try {
        pnpm.cmd run build:ci
        if($LASTEXITCODE){throw 'Angular build failed'}
    } finally {Pop-Location}
    dotnet publish Server/AmisAssistant.Server.csproj -c Release -r win-x64 --no-self-contained -o $server
    if($LASTEXITCODE){throw 'Publish failed'}
    Copy-Item Client/dist/amt-chat-internal/browser $client -Recurse
    foreach($folder in @($server,$client)){
        Get-ChildItem -LiteralPath $folder -Recurse -File | Where-Object {
            $_.Name -like 'appsettings*.json' -or $_.Name -in @('web.config','.env') -or
            $_.Extension -in @('.pfx','.p12','.pem','.key','.map','.pdb','.db','.sqlite','.mdf','.ldf')
        } | ForEach-Object {Remove-Item -LiteralPath $_.FullName -Force}
    }
    Copy-Item "$PSScriptRoot/update.js" "$client/thl-update.js"
    $html=Get-Content "$client/index.html" -Raw
    if(!$html.Contains('</body>')){throw 'Invalid Angular build'}
    $html.Replace('</body>',"<script src=""/thl-update.js"" data-revision=""$Revision"" defer></script></body>") | Set-Content "$client/index.html" -Encoding utf8
    foreach($folder in @($server,$client)){
        Set-Content "$folder/thl-release.txt" -Value $Revision -Encoding ascii -NoNewline
    }
    if(!(Test-Path "$server/AmisAssistant.Server.dll")){throw 'Missing server assembly'}
} finally {Pop-Location}
