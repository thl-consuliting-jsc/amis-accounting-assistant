$ErrorActionPreference='Stop'
. "$PSScriptRoot\Release.ps1"
. "$PSScriptRoot\GitHub.ps1"
foreach($script in Get-ChildItem $PSScriptRoot -Filter *.ps1){
    $err=$null
    $null=[Management.Automation.Language.Parser]::ParseFile($script.FullName,[ref]$null,[ref]$err)
    if($err){throw $err[0]}
}
$sha='a'*40
$dir=Join-Path $env:TEMP ("thl-proof-"+[guid]::NewGuid().ToString('N'))
$site="$dir\iis"
$stage="$dir\stage"
foreach($base in $site,$stage){
    foreach($part in 'Client','Server'){
        $null=[IO.Directory]::CreateDirectory("$base\$part")
    }
    Set-Content "$base\Client\index.html" $base
    Set-Content "$base\Server\AmisAssistant.Server.dll" $base
}
$null=[IO.Directory]::CreateDirectory("$dir\history")
foreach($part in 'Server','Client'){Set-Content "$stage\$part\thl-release.txt" $sha}
Set-Content "$stage\Client\new.js" 'new'
foreach($file in 'appsettings.json','appsettings.Production.json','web.config','thl-probe.key'){
    Set-Content "$site\Server\$file" 'original-config'
}
function Assert-Old{
    foreach($file in 'appsettings.json','appsettings.Production.json','web.config','thl-probe.key'){
        if((Get-Content "$site\Server\$file") -ne 'original-config'){throw "Changed $file"}
    }
    if((Get-Content "$site\Client\index.html") -ne $site -or (Get-Content "$site\Server\AmisAssistant.Server.dll") -ne $site -or
        (Test-Path "$site\Client\new.js") -or (Test-Path "$site\Server\app_offline.htm")){throw 'Bad restore'}
}
Install-Release $site "$stage\." "$dir\history\first" $sha {
    if((Get-Content "$site\Client\index.html") -ne $stage){throw 'Bad install'}
}
Restore-Release $site "$dir\history\first"
Assert-Old
try{Install-Release $site $stage "$dir\history\second" $sha {throw 'Probe failure'};throw 'Did not roll back'}
catch{if($_.Exception.Message -ne 'Rolled back. Probe failure'){throw}}
Assert-Old
Set-Content "$stage\Server\appsettings.json" 'unwanted'
try{Install-Release $site $stage "$dir\history\third" $sha {};throw 'Accepted unsafe package'}
catch{if($_.Exception.Message -notlike 'Refusing reserved path*'){throw}}
Assert-Old
function Get-RepoJson($Path){
    if($Path -like 'actions/runs/*'){return @{artifacts=@(@{name="thl-$sha";digest="sha256:$('a'*64)";id=1})}}
    return @{workflow_runs=@(@{head_sha=$sha;head_branch='main';event=$eventType;head_repository=@{id=9};repository=@{id=9};path='.github/workflows/thl-release.yml';id=1;conclusion=$conclusion;status='completed'})}
}
$eventType='pull_request';$conclusion='success'
if(Get-ApprovedArtifact $sha){throw 'PR accepted'}
$eventType='push';$conclusion='failure'
if(Get-ApprovedArtifact $sha){throw 'Failed workflow accepted'}
$conclusion='success'
if(!(Get-ApprovedArtifact $sha)){throw 'Valid release not selected'}

# Transient IIS/Defender file-lock retry proof
$lockedTarget="$dir\locked-dll.bin"
$lockedSource="$dir\new-dll.bin"
Set-Content $lockedTarget 'old-binary'
Set-Content $lockedSource 'new-binary'
$rs=[runspacefactory]::CreateRunspace()
$rs.Open()
$ps=[powershell]::Create()
$ps.Runspace=$rs
$null=$ps.AddScript({
    param($p)
    $fs=[IO.File]::Open($p,'Open','ReadWrite','None')
    try { Start-Sleep -Milliseconds 1200 } finally { $fs.Dispose() }
}).AddArgument($lockedTarget)
$handle=$ps.BeginInvoke()
try {
    Start-Sleep -Milliseconds 150
    Copy-ReleaseFile $lockedSource $lockedTarget
    if((Get-Content $lockedTarget) -ne 'new-binary'){throw 'Transient file-lock retry failed'}
} finally {
    $null=$ps.EndInvoke($handle)
    $ps.Dispose()
    $rs.Dispose()
}
Write-Host 'PASS: syntax, deploy, restore, failure rollback, protected files, workflow gates, transient lock retry'
