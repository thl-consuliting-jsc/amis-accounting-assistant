#Requires -RunAsAdministrator
#Requires -Version 5.1
$ErrorActionPreference='Stop'
$site='C:\inetpub\wwwroot\HUNG_TEST\0.App'
$Root="$site\THL-VPS-AutoDeploy"
if($PSScriptRoot -ne $Root){throw "Extract and run the installer in $Root"}
if(!(Test-Path "$Root\web.config" -PathType Leaf)){throw 'Missing IIS protection file'}
$task='THL-Main-Deploy'
foreach($p in @($site,$Root)+@(Get-ChildItem $Root -Force | ForEach-Object FullName)){
    if((Get-Item -LiteralPath $p -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Unexpected junction'}
}
# Restrict the installation to Administrators and SYSTEM, independent of OS language.
$acl=New-Object Security.AccessControl.DirectorySecurity
$acl.SetSecurityDescriptorSddlForm('O:BAG:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)')
Set-Acl -LiteralPath $Root -AclObject $acl
foreach($part in 'Deployment','State','Logs','Temp','Releases'){
    $null=[IO.Directory]::CreateDirectory("$Root\$part")
}
. "$PSScriptRoot\GitHub.ps1"
foreach($path in 'Server\web.config','Client\web.config','Server\AmisAssistant.Server.dll','Client\index.html','Server\appsettings.json'){
    if(!(Test-Path "$site\$path" -PathType Leaf)){throw "Existing IIS installation required. Missing $site\$path"}
}
foreach($part in 'Server','Client'){
    if((Get-Item -LiteralPath "$site\$part").Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Expected physical IIS folders'}
}
if(!(Test-Path "$env:windir\System32\inetsrv\appcmd.exe")){throw 'Install IIS and .NET 10 Hosting Bundle first'}
if(!(& dotnet --list-runtimes | Where-Object {$_ -match '^Microsoft.AspNetCore.App 10\.'})){throw 'Requires .NET 10 Hosting Bundle'}
if((Get-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue).State -eq 'Running'){throw 'Wait for the active release to finish'}
Write-Host "Server: $site"
Write-Host 'GitHub fine-grained PAT for thl-consuliting-jsc/amis-accounting-assistant'
Write-Host 'Read-only permissions: Actions and Contents. Token is not displayed.'
$token=Read-SavedToken "$Root\State\github.bin"
if($token){
    $Headers=New-Headers $token
    try{
        $null=Get-MainSha
        $null=Get-RepoJson 'actions/runs?per_page=1'
        Write-Host '[OK] 1/2 Reusing the saved GitHub token'
    }catch{
        Write-Host '[!] The saved GitHub token no longer works. Enter a new one.'
        $token=$null
    }
}
if(!$token){
    $secure=Read-Host '1/2 GitHub PAT (github_pat_... NOT Webhook Secret)' -AsSecureString
    $token=([Net.NetworkCredential]::new('github',$secure).Password).Trim()
    Assert-DeployToken $token
}
$Headers=New-Headers $token
try{
    $phase='main (Contents: Read)'
    $sha=Get-MainSha
    $phase='workflow runs (Actions: Read)'
    $null=Get-RepoJson 'actions/runs?per_page=1'
}catch{
    $code=[int]$_.Exception.Response.StatusCode
    throw "GitHub $phase - HTTP $code. $(Get-AccessHint $code)"
}
Write-Host '[OK] GitHub main + Actions'
$hookTask='THL-GitHub-Hook'
$hook="$Root\Webhook"
$payload="$Root\Payload"
$dotnet="$env:ProgramFiles\dotnet\dotnet.exe"
foreach($file in "$payload\ThlHook.dll","$payload\ThlHook.runtimeconfig.json",$dotnet){
    if(!(Test-Path $file -PathType Leaf)){throw "Missing $file. Extract full package first."}
}
if(Test-Path "$Root\Releases\pending.txt"){throw 'Resolve interrupted deployment first'}
$hookSecret=Read-SavedSecret "$hook\hook.key"
$newSecret=$false
if($hookSecret){Write-Host '[OK] 2/2 Reusing the saved webhook secret'}
else{
    $hookSecret=[Net.NetworkCredential]::new('hook',(Read-Host '2/2 Webhook secret (same as GitHub webhook Secret). Press Enter to create a new one' -AsSecureString)).Password
    if(!$hookSecret){
        $hookSecret=[guid]::NewGuid().ToString('N')+[guid]::NewGuid().ToString('N')
        $newSecret=$true
    }
}
if($hookSecret -match '^(github_pat_|gh[pousr]_)'){throw 'Do not use a GitHub token as webhook secret.'}
if($hookSecret -cnotmatch '^[!-~]{32,128}$'){throw 'Use 32-128 printable ASCII characters without spaces'}
if(Get-ScheduledTask -TaskName $hookTask -ErrorAction SilentlyContinue){
    Stop-ScheduledTask -TaskName $hookTask
    Start-Sleep -Seconds 2
}
if(Get-NetTCPConnection -LocalPort 19095 -State Listen -ErrorAction SilentlyContinue){throw 'Port 19095 busy'}
$null=[IO.Directory]::CreateDirectory($hook)
$hookAcl=New-Object Security.AccessControl.DirectorySecurity
$hookAcl.SetSecurityDescriptorSddlForm('O:BAG:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;GRGX;;;LS)')
Set-Acl -LiteralPath $hook -AclObject $hookAcl
foreach($file in 'ThlHook.dll','ThlHook.runtimeconfig.json','ThlHook.deps.json'){
    Copy-Item "$payload\$file" $hook -Force
}
[IO.File]::WriteAllText("$hook\hook.key",$hookSecret)
# Stop the previous schedule only after validating credentials and files.
$oldTask=Get-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue
if($oldTask){
    Disable-ScheduledTask -TaskName $task | Out-Null
    if((Get-ScheduledTask -TaskName $task).State -eq 'Running' -or (Test-Path "$Root\Releases\pending.txt")){
        Enable-ScheduledTask -TaskName $task | Out-Null
        throw 'Deployment in progress. Retry later.'
    }
}
try {
$bytes=[Security.Cryptography.ProtectedData]::Protect([Text.Encoding]::UTF8.GetBytes($token),$null,'LocalMachine')
[IO.File]::WriteAllBytes("$Root\State\github.bin",$bytes)
$probe="$site\Server\thl-probe.key"
if(!(Test-Path $probe)){
    [IO.File]::WriteAllText($probe,[guid]::NewGuid().ToString('N')+[guid]::NewGuid().ToString('N'))
}
foreach($file in 'Poll.ps1','Release.ps1','GitHub.ps1','ROLLBACK.bat','RESUME.bat','CHECK.bat'){
    Copy-Item -LiteralPath "$PSScriptRoot\$file" -Destination "$Root\Deployment" -Force
}
$exe="$env:windir\System32\WindowsPowerShell\v1.0\powershell.exe"
$action=New-ScheduledTaskAction -Execute $exe -Argument "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File $Root\Deployment\Poll.ps1"
# Poll.ps1 exits at once when the site already runs main, so a missed webhook only costs minutes.
$trigger=New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(1) -RepetitionInterval (New-TimeSpan -Minutes 5)
$settings=New-ScheduledTaskSettingsSet -MultipleInstances Queue -StartWhenAvailable -ExecutionTimeLimit (New-TimeSpan -Minutes 30)
Register-ScheduledTask -TaskName $task -Action $action -Trigger $trigger -Settings $settings -User SYSTEM -RunLevel Highest -Force | Out-Null
} finally {
    if($oldTask){Enable-ScheduledTask -TaskName $task | Out-Null}
}
# Local Service may only read and run the fixed deploy task.
$scheduler=New-Object -ComObject Schedule.Service
$scheduler.Connect()
$job=$scheduler.GetFolder('\').GetTask($task)
$job.SetSecurityDescriptor('D:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;GRGX;;;LS)',0)
$account=([Security.Principal.SecurityIdentifier]'S-1-5-19').Translate([Security.Principal.NTAccount]).Value
$principal=New-ScheduledTaskPrincipal -UserId $account -LogonType ServiceAccount
$listen=New-ScheduledTaskAction -Execute $dotnet -Argument "$hook\ThlHook.dll" -WorkingDirectory $hook
$policy=New-ScheduledTaskSettingsSet -MultipleInstances IgnoreNew -ExecutionTimeLimit ([TimeSpan]::Zero) -RestartCount 10 -RestartInterval (New-TimeSpan -Minutes 1) -StartWhenAvailable
# RestartCount does not cover a listener that was ended or killed. The repeating trigger starts it again; IgnoreNew keeps one copy.
$hookTriggers=@((New-ScheduledTaskTrigger -AtStartup),(New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(1) -RepetitionInterval (New-TimeSpan -Minutes 5)))
Register-ScheduledTask -TaskName $hookTask -Action $listen -Principal $principal -Trigger $hookTriggers -Settings $policy -Force | Out-Null
Start-ScheduledTask -TaskName $hookTask
for($i=0;$i -lt 15;$i++){
    Start-Sleep -Seconds 1
    try{if((Invoke-RestMethod 'http://127.0.0.1:19095/ready' -TimeoutSec 2) -eq 'thl-hook-v1'){break}}catch{}
}
if($i -eq 15){throw 'Webhook startup failed. Check THL-GitHub-Hook task. Fallback scheduled.'}
. "$Root\Route.ps1"
Add-HookRoute "$site\Client\web.config" "$Root\State\client-$([guid]::NewGuid().ToString('N')).config"
Write-Host "Installed $task. Current GitHub main: $sha"
Write-Host "Log: $Root\Logs\deploy.log"
Write-Host 'First check in one minute, then every 5 minutes.'
if($newSecret){
    Set-Clipboard $hookSecret
    Write-Host '[!] A NEW webhook secret is on the clipboard. Paste it now in GitHub: Settings > Webhooks > Edit > Secret > Update webhook.'
    $null=Read-Host 'Press Enter after saving it in GitHub'
    Set-Clipboard ' '
}
Write-Host 'GitHub webhook: https://app.thlconsulting.vn/thl-deploy/github (application/json, Workflow runs)'
Write-Host 'Checking for a new version now. This can take a few minutes...'
Start-ScheduledTask -TaskName $task
$until=(Get-Date).AddMinutes(12)
do{Start-Sleep -Seconds 5}while([string](Get-ScheduledTask -TaskName $task).State -in 'Running','Queued' -and (Get-Date) -lt $until)
if(Test-Path "$Root\Logs\deploy.log"){Get-Content "$Root\Logs\deploy.log" -Tail 5}
$marker="$site\Server\thl-release.txt"
$live=if(Test-Path $marker){(Get-Content $marker -Raw).Trim()}
if($live -eq $sha){Write-Host "[OK] The site is running the latest main: $sha"}
elseif(Test-Path "$Root\State\pause"){Write-Host '[!] Updates are paused. Review the log above, then run Deployment\RESUME.bat as administrator.'}
else{Write-Host "[!] Site: $live  main: $sha. Review the log above."}
