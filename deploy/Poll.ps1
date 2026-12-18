param([switch]$Rollback,[switch]$Resume,[switch]$CheckOnly)
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
$Root=Split-Path $PSScriptRoot -Parent
$Site='C:\inetpub\wwwroot\HUNG_TEST\0.App'
$History="$Root\Releases"
$Pause="$Root\State\pause"
$Pending="$History\pending.txt"
. "$PSScriptRoot\GitHub.ps1"
. "$PSScriptRoot\Release.ps1"
function Log($message){
    "$(Get-Date -Format s) $message" | Out-File "$Root\Logs\deploy.log" -Encoding utf8 -Append
    Write-Host $message
}
function Probe($revision){
    $key=(Get-Content "$Site\Server\thl-probe.key" -Raw).Trim()
    for($i=1;$i -le 12;$i++){
        try {
            $ready=Invoke-RestMethod 'http://localhost:9093/api/deployment/ready' -Headers @{'X-THL-Probe'=$key} -TimeoutSec 10
            if($ready -cne $revision){throw 'Server or DB not ready'}
            $html=Invoke-WebRequest "https://app.thlconsulting.vn/login?check=$revision" -UseBasicParsing -TimeoutSec 10
            if(!$html.Content.Contains("data-revision=""$revision""")){throw 'Wrong client version'}
            $oauth=Invoke-RestMethod 'https://app.thlconsulting.vn/api/identity/auth/google/start?mode=login' -TimeoutSec 10
            $u=[uri]$oauth.authorizationUrl
            if($u.Host -ne 'accounts.google.com' -or [uri]::UnescapeDataString($u.Query) -notmatch '[?&]redirect_uri=https://app\.thlconsulting\.vn/api/identity/auth/google/callback(&|$)'){throw 'Bad OAuth callback'}
            try {
                $null=Invoke-WebRequest 'https://app.thlconsulting.vn/api/identity/workspaces' -UseBasicParsing -TimeoutSec 10
                throw 'Anonymous access not blocked'
            } catch {if([int]$_.Exception.Response.StatusCode -ne 401){throw}}
            return
        } catch {
            if($i -eq 12){throw 'Health check failed'}
            Start-Sleep -Seconds 5
        }
    }
}
function Get-History {
    Get-ChildItem -LiteralPath $History -Directory | Where-Object {
        $_.Name -match '^\d{17}-[a-f0-9]{12}$' -and (Test-Path "$($_.FullName)\ok")
    } | Sort-Object Name -Descending
}
function Remove-OldFolder($folder,$parent){
    $item=Get-Item -LiteralPath $folder -Force
    if($item.Parent.FullName -ne $parent -or $item.Name -notmatch '^(\d{17}-[a-f0-9]{12}|[a-f0-9]{32})$' -or
       ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Unsafe cleanup'}
    Remove-Item -LiteralPath $item.FullName -Recurse -Force
}
try {$lock=[IO.File]::Open("$Root\State\lock",'OpenOrCreate','ReadWrite','None')}catch{throw 'Deployment is busy or state is not accessible'}
$phase='initialization'
$marker="$Site\Server\thl-release.txt"
$blocked=$null
try {
    if(Test-Path $Pending){
        if($CheckOnly){throw 'Pending recovery. Check the deployment journal.'}
        $id=(Get-Content $Pending -Raw).Trim()
        if($id -notmatch '^\d{17}-[a-f0-9]{12}$'){throw 'Invalid journal'}
        $manual=(Test-Path $Pause) -and (Get-Content $Pause -Raw).Trim() -eq 'Manual rollback'
        if(!$manual){Set-Content $Pause 'Interrupted deployment'}
        $phase="restore $id"
        $failed=(Get-Content "$History\$id\restore.json" -Raw | ConvertFrom-Json).revision
        if($failed -notmatch '^[a-f0-9]{40}$' -or !$id.EndsWith($failed.Substring(0,12))){throw 'Invalid journal revision'}
        Restore-Release $Site "$History\$id"
        $phase='health after recovery'
        $hasMarker=Test-Path -LiteralPath $marker -PathType Leaf
        if($hasMarker){Probe (Get-Content $marker -Raw).Trim()}
        if(Test-Path "$History\$id\ok"){Remove-Item -LiteralPath "$History\$id\ok"}
        Remove-Item -LiteralPath $Pending
        if($manual){Log 'Recovered manual rollback. Paused.';return}
        if(!$hasMarker){Log 'No previous release marker. Paused for manual verification.';return}
        Set-Content $Pause $failed
        Log "Restored healthy version. Blocked failed revision $failed only."
        if($Rollback -or $Resume){return}
    }
    if($Rollback){
        $prior=Get-History | Select-Object -First 1
        if(!$prior){throw 'No previous release'}
        Set-Content $Pause 'Manual rollback'
        Set-Content $Pending $prior.Name -Encoding ascii
        Restore-Release $Site $prior.FullName
        Remove-Item -LiteralPath "$($prior.FullName)\ok"
        Remove-Item -LiteralPath $Pending
        Log "Restored snapshot $($prior.Name). Paused."
        return
    }
    if($Resume -and (Test-Path $Pause)){Remove-Item -LiteralPath $Pause}
    if((Test-Path $Pause) -and !$CheckOnly){
        $blocked=(Get-Content $Pause -Raw).Trim()
        if($blocked -notmatch '^[a-f0-9]{40}$'){Log 'Paused. Review State\pause before resuming.';return}
    }
    $phase='read GitHub main'
    $bytes=[Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes("$Root\State\github.bin"),$null,'LocalMachine')
    $Headers=New-Headers ([Text.Encoding]::UTF8.GetString($bytes))
    $sha=Get-MainSha
    if($blocked -eq $sha -and !$CheckOnly){return}
    if(!$CheckOnly -and (Test-Path $marker) -and (Get-Content $marker -Raw).Trim() -eq $sha){return}
    $phase="workflow $sha"
    $artifact=Get-ApprovedArtifact $sha
    if(!$artifact){
        Log "Waiting for successful main workflow $sha"
        if($CheckOnly){return}
        for($attempt=1;$attempt -le 3 -and !$artifact;$attempt++){
            Start-Sleep -Seconds 10
            $artifact=Get-ApprovedArtifact $sha
        }
        if(!$artifact){return}
    }
    if($CheckOnly){Log "Artifact available $sha";return}
    $phase="download $sha"
    Log "Downloading verified build for $sha"
    $work=Join-Path "$Root\Temp" ([guid]::NewGuid().ToString('N'))
    $null=New-Item -ItemType Directory -Path $work
    Save-Artifact $artifact "$work\release.zip"
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory("$work\release.zip","$work\stage")
    if((Get-MainSha) -cne $sha){Log "Superseded $sha";return}
    if($blocked){Remove-Item -LiteralPath $Pause}
    $phase="deploy $sha"
    $backup=Join-Path $History ("$(Get-Date -Format yyyyMMddHHmmssfff)-"+$sha.Substring(0,12))
    Log "Installing $sha"
    try {
        Install-Release $Site "$work\stage" $backup $sha {Probe $sha}
    } catch {
        $failedPhase=$phase
        Set-Content $Pause $sha
        if($_.Exception.Message -like 'Rolled back.*'){
            Log 'Restored previous files after failed deployment.'
            if(Test-Path $marker){
                $phase='health of restored release'
                Probe (Get-Content $marker -Raw).Trim()
                Log 'Restored version healthy'
                $phase=$failedPhase
            }
        }
        throw
    }
    Log "Healthy $sha"
    foreach($old in (Get-History | Select-Object -Skip 5)){Remove-OldFolder $old.FullName $History}
} catch {
    $innerErr=$_.Exception.GetBaseException()
    $target=$_.Exception.Data['Target']
    Log "ERROR $phase at $($_.InvocationInfo.ScriptLineNumber) [$($innerErr.GetType().Name) $($innerErr.HResult)] file=$target. Check State\pause and IIS."
    exit 1
} finally {
    $lock.Dispose()
    if($work -and (Test-Path $work)){Remove-OldFolder $work "$Root\Temp"}
}
