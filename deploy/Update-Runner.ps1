$ErrorActionPreference='Stop'
. "$PSScriptRoot\Release.ps1"

function Update-DeploymentFiles($Root){
    $state="$Root\State"
    $pauseFile="$state\pause"
    $dest="$Root\Deployment"
    $files='GitHub.ps1','Release.ps1','Poll.ps1'
    $lock=[IO.File]::Open("$state\lock",'OpenOrCreate','ReadWrite','None')
    try {
        if(Test-Path "$Root\Releases\pending.txt"){throw 'Pending recovery. Keep the journal. Inspect Logs\deploy.log.'}
        $resume=Test-Path $pauseFile
        if($resume -and (Get-Content $pauseFile -Raw).Trim() -ne 'Interrupted deployment'){
            throw 'Manual pause or blocked revision. Review State\pause before updating.'
        }
        foreach($name in $files){
            $errors=$null
            $null=[Management.Automation.Language.Parser]::ParseFile("$PSScriptRoot\$name",[ref]$null,[ref]$errors)
            if($errors -or !(Test-Path "$dest\$name" -PathType Leaf)){throw "Cannot validate $name"}
        }
        $backup="$state\previous-runner-$([guid]::NewGuid().ToString('N'))"
        foreach($name in $files){Copy-ReleaseFile "$dest\$name" "$backup\$name"}
        if($resume){Copy-ReleaseFile $pauseFile "$backup\pause"}
        Write-Host "Previous scripts: $backup"
        try {
            foreach($name in $files){
                Copy-ReleaseFile "$PSScriptRoot\$name" "$dest\$name"
                if(!(Test-SameFile "$PSScriptRoot\$name" "$dest\$name")){throw "Verification failed for $name"}
            }
            if($resume){Remove-ReleaseFile $pauseFile}
        } catch {
            foreach($name in $files){Copy-ReleaseFile "$backup\$name" "$dest\$name"}
            throw
        }
    } finally {$lock.Dispose()}
}

if($MyInvocation.InvocationName -ne '.'){
    $root='C:\inetpub\wwwroot\HUNG_TEST\0.App\THL-VPS-AutoDeploy'
    $task='THL-Main-Deploy'
    $user=[Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
    if(!$user.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){throw 'Run UPGRADE.bat as Administrator.'}
    if($PSScriptRoot.StartsWith($root,[StringComparison]::OrdinalIgnoreCase)){throw 'Extract to a separate directory outside the site.'}
    if((Get-ScheduledTask -TaskName $task).State -ne 'Ready'){throw 'Deploy task not ready. Check Task Scheduler.'}
    if(!(Test-Path "$root\State\github.bin" -PathType Leaf)){throw 'Existing deployment configuration required.'}
    Update-DeploymentFiles $root
    Write-Host 'Runner upgraded. Checking latest approved main build...'
    & "$root\Deployment\Poll.ps1" -Prune
    if($LASTEXITCODE){exit $LASTEXITCODE}
    Get-Content "$root\Logs\deploy.log" -Tail 5
    Write-Host "Hook task: $((Get-ScheduledTask -TaskName 'THL-GitHub-Hook').State)"
}
