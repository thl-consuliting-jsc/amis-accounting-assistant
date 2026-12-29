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
foreach($base in $site,$stage){Set-Content "$base\Server\shared.dll" 'same'}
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
if(Test-Path "$dir\history\first\Server\shared.dll"){throw 'Backed up unchanged DLL'}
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
. "$PSScriptRoot\Update-Runner.ps1"
$runner="$dir\runner"
foreach($folder in 'State','Deployment','Releases'){[void][IO.Directory]::CreateDirectory("$runner\$folder")}
foreach($f in 'GitHub.ps1','Release.ps1','Poll.ps1'){Set-Content "$runner\Deployment\$f" 'old'}
Set-Content "$runner\State\github.bin" 'unchanged'
Set-Content "$runner\State\pause" 'Manual rollback'
try{Update-DeploymentFiles $runner;throw 'Overrode manual pause'}
catch{if($_.Exception.Message -notlike 'Manual pause*'){throw}}
Set-Content "$runner\State\pause" 'Interrupted deployment'
Set-Content "$runner\Releases\pending.txt" 'pending'
try{Update-DeploymentFiles $runner;throw 'Overrode pending recovery'}
catch{if($_.Exception.Message -notlike 'Pending recovery*'){throw}}
Remove-Item -LiteralPath "$runner\Releases\pending.txt"
Update-DeploymentFiles $runner
$backup=Get-ChildItem "$runner\State" -Directory -Filter 'previous-runner-*'
if((Get-Content "$($backup.FullName)\Poll.ps1") -ne 'old' -or (Test-Path "$runner\State\pause") -or
    (Get-Content "$runner\State\github.bin") -ne 'unchanged' -or !(Test-SameFile "$runner\Deployment\Poll.ps1" "$PSScriptRoot\Poll.ps1")){
    throw 'Bad runner upgrade'
}
Write-Host 'PASS: syntax, deploy, restore, rollback, protected files, workflow gates, lock retry, runner upgrade'
$history="$runner\Releases"
foreach($n in 1..6){
    $id="2026121812000000$n-aaaaaaaaaaaa"
    [void][IO.Directory]::CreateDirectory("$history\$id")
    @{revision=('a'*40)} | ConvertTo-Json | Set-Content "$history\$id\restore.json"
    if($n -ne 5){Set-Content "$history\$id\ok" 'ok'}
}
[void][IO.Directory]::CreateDirectory("$history\unmanaged")
foreach($guard in "$history\pending.txt","$runner\State\pause"){
    Set-Content $guard 'pending'
    Remove-ExpiredReleases $history
    if(@(Get-ChildItem $history -Directory).Count -ne 7){throw 'Unsafe pruning'}
    Remove-Item -LiteralPath $guard
}
Remove-ExpiredReleases $history
$left=(Get-ChildItem $history -Directory | Sort-Object Name).Name -join ','
if($left -ne '20261218120000003-aaaaaaaaaaaa,20261218120000004-aaaaaaaaaaaa,20261218120000006-aaaaaaaaaaaa,unmanaged'){throw "Wrong retention $left"}
Write-Host 'PASS: three latest rollback points, pending and paused protected'

# The installer needs a real VPS, so only its schedules are evaluated here. Nothing is registered.
$ast=[Management.Automation.Language.Parser]::ParseFile("$PSScriptRoot\Install.ps1",[ref]$null,[ref]$null)
foreach($name in 'trigger','settings','hookTriggers','policy'){
    $found=@($ast.FindAll({param($n) $n -is [Management.Automation.Language.AssignmentStatementAst] -and $n.Left.Extent.Text -eq ('$'+$name)},$true))
    if($found.Count -ne 1){throw "Installer schedule $name"}
    . ([scriptblock]::Create($found[0].Extent.Text))
}
if($trigger.Repetition.Interval -ne 'PT5M' -or $trigger.Repetition.Duration -or [string]$settings.MultipleInstances -ne 'Queue'){throw 'Deploy schedule'}
if($hookTriggers.Count -ne 2 -or $hookTriggers[0].CimClass.CimClassName -ne 'MSFT_TaskBootTrigger' -or
    $hookTriggers[1].Repetition.Interval -ne 'PT5M' -or $hookTriggers[1].Repetition.Duration -or [string]$policy.MultipleInstances -ne 'IgnoreNew'){throw 'Hook schedule'}
'PASS: deploy check and hook restart repeat every 5 minutes'
