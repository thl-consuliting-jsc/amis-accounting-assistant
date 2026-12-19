function Remove-OldFolder($folder,$parent){
    $item=Get-Item -LiteralPath $folder -Force
    if($item.Parent.FullName -ne $parent -or $item.Name -notmatch '^(\d{17}-[a-f0-9]{12}|[a-f0-9]{32})$' -or
       ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Unsafe cleanup'}
    Remove-Item -LiteralPath $item.FullName -Recurse -Force
}
# Windows PowerShell 5.1. All paths refer to a fixed IIS installation.
function Remove-ExpiredReleases($History){
    # Only after a healthy probe, with the deployment lock held.
    if((Test-Path "$History\pending.txt") -or (Test-Path "$History\..\State\pause")){return}
    $root=Get-Item -LiteralPath $History -Force
    if($root.Name -ne 'Releases' -or ($root.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Unsafe release root'}
    $retained=0
    foreach($item in Get-ChildItem -LiteralPath $root.FullName -Directory | Sort-Object Name -Descending){
        if($item.Name -notmatch '^\d{17}-[a-f0-9]{12}$' -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)){continue}
        $record=Join-Path $item.FullName 'restore.json'
        if(!(Test-Path -LiteralPath $record -PathType Leaf)){continue}
        try {
            $revision=(Get-Content -LiteralPath $record -Raw | ConvertFrom-Json -ErrorAction Stop).revision
            if($revision -notmatch '^[a-f0-9]{40}$' -or !$item.Name.EndsWith($revision.Substring(0,12))){continue}
            if(Test-Path -LiteralPath "$($item.FullName)\ok" -PathType Leaf){
                $retained++
                if($retained -le 3){continue}
            }
            Remove-OldFolder $item.FullName $root.FullName
            Write-Host "Removed expired release $($item.Name)"
        } catch {Write-Warning "Skipped cleanup of $($item.Name)"}
    }
}

function Get-PayloadFiles($Source,$Site) {
    foreach($part in 'Server','Client'){
        # TEMP may use an 8.3 alias while enumerated names use the long path.
        $root=Get-Item -LiteralPath (Join-Path $Source $part) -Force
        foreach($file in Get-ChildItem -LiteralPath $root.FullName -File -Recurse -Force){
            $rel=$file.Name
            $parent=$file.Directory
            while($parent.FullName -ne $root.FullName){
                if(!$parent){throw 'Invalid payload root'}
                $rel=$parent.Name+'\'+$rel
                $parent=$parent.Parent
            }
            $rel=$part+'\'+$rel
            if(($rel -match '(^|[\\/])Data[\\/]' -and $rel -ne 'Client\assets\data\misa_reports_full.json') -or
                $rel -match '(^|[\\/])(appsettings[^\\/]*\.json|web\.config|app_offline\.htm|\.env[^\\/]*|App_Data|DataProtectionKeys|Logs|Uploads|6\. APP|\.git)([\\/]|$)' -or
                $file.Extension -in @('.key','.pem','.pfx','.p12','.sqlite','.db','.mdf','.ldf') -or $rel.Contains(':')){
                throw "Refusing reserved path $rel"
            }
            $p=Join-Path $Site $rel
            while($p -ne $Site){
                if(!$p.StartsWith($Site+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Unsafe target'}
                if((Test-Path -LiteralPath $p) -and ((Get-Item -Force -LiteralPath $p).Attributes -band [IO.FileAttributes]::ReparsePoint)){throw "Reparse point $p"}
                $p=Split-Path -Parent $p
            }
            $rel
        }
    }
}
function Remove-ReleaseFile($path){
    for($attempt=1;$attempt -le 10;$attempt++){
        if(![IO.File]::Exists($path)){return}
        try {[IO.File]::Delete($path);return}
        catch {
            $inner=if($_.Exception.InnerException){$_.Exception.InnerException}else{$_.Exception}
            if($attempt -eq 10 -or ($inner -isnot [IO.IOException] -and $inner -isnot [UnauthorizedAccessException])){throw}
            Start-Sleep -Milliseconds 300
        }
    }
}
function Test-SameFile($src,$dst){
    if(![IO.File]::Exists($dst)){return $false}
    try {
        if((Get-Item -LiteralPath $src -Force).Length -ne (Get-Item -LiteralPath $dst -Force).Length){return $false}
        $a=Get-FileHash -LiteralPath $src -Algorithm SHA256 -ErrorAction Stop
        $b=Get-FileHash -LiteralPath $dst -Algorithm SHA256 -ErrorAction Stop
        return ($a.Hash -and $a.Hash -eq $b.Hash)
    } catch {return $false}
}
function Copy-ReleaseFile($src,$dst){
    $null=[IO.Directory]::CreateDirectory((Split-Path -Parent $dst))
    $temp=$dst+'.'+[guid]::NewGuid().ToString('N')+'.tmp'
    try {
        [IO.File]::Copy($src,$temp,$true)
        for($attempt=1;$attempt -le 24;$attempt++){
            try {
                if([IO.File]::Exists($dst)){[IO.File]::Replace($temp,$dst,[System.Management.Automation.Language.NullString]::Value)}
                else{[IO.File]::Move($temp,$dst)}
                break
            } catch {
                $inner=if($_.Exception.InnerException){$_.Exception.InnerException}else{$_.Exception}
                if($attempt -eq 24 -or ($inner -isnot [IO.IOException] -and $inner -isnot [UnauthorizedAccessException])){
                    $_.Exception.Data['Target']=[IO.Path]::GetFileName($dst)
                    throw
                }
                Start-Sleep -Milliseconds 750
            }
        }
    } finally {if([IO.File]::Exists($temp)){Remove-ReleaseFile $temp}}
}
function Set-Offline($Site,[bool]$offline){
    foreach($part in 'Server','Client'){
        $path=Join-Path $Site "$part\app_offline.htm"
        if($offline){[IO.File]::WriteAllText($path,'THL release in progress')}
        elseif([IO.File]::Exists($path)){Remove-ReleaseFile $path}
    }
    if($offline -and (Test-Path "$Site\Server\web.config")){Start-Sleep -Seconds 6}
}
function Restore-Release($Site,$Backup){
    $record=Get-Content "$Backup\restore.json" -Raw | ConvertFrom-Json
    try {
        Set-Offline $Site $true
        foreach($rel in $record.files){
            if($rel -notmatch '^(Server|Client)\\' -or $rel -match '(\.\.|:|/)' ){throw 'Invalid restore list'}
            $dst=Join-Path $Site $rel
            $old=Join-Path $Backup $rel
            if([IO.File]::Exists($old)){
                if(!(Test-SameFile $old $dst)){Copy-ReleaseFile $old $dst}
            }
            elseif([IO.File]::Exists($dst)){Remove-ReleaseFile $dst}
        }
    } finally {Set-Offline $Site $false}
}
function Install-Release($Site,$Source,$Backup,$Revision,[scriptblock]$Check){
    foreach($part in 'Server','Client'){
        if((Get-Content "$Source\$part\thl-release.txt" -Raw).Trim() -cne $Revision){throw 'Wrong release'}
        if(Test-Path "$Site\$part\app_offline.htm"){throw 'Site already offline'}
    }
    foreach($rel in 'Server\AmisAssistant.Server.dll','Client\index.html'){
        if(!(Test-Path "$Source\$rel" -PathType Leaf)){throw "Incomplete package $rel"}
    }
    $files=@(Get-PayloadFiles $Source $Site | Where-Object {
        !(Test-SameFile (Join-Path $Source $_) (Join-Path $Site $_))
    })
    $null=New-Item -ItemType Directory -Path $Backup
    foreach($rel in $files){
        $dst=Join-Path $Site $rel
        if([IO.File]::Exists($dst)){Copy-ReleaseFile $dst (Join-Path $Backup $rel)}
    }
    @{revision=$Revision;files=$files} | ConvertTo-Json -Depth 4 | Set-Content "$Backup\restore.json" -Encoding UTF8
    $pending=Join-Path (Split-Path $Backup -Parent) 'pending.txt'
    Set-Content $pending -Value (Split-Path $Backup -Leaf) -Encoding ascii
    try {
        Set-Offline $Site $true
        foreach($rel in $files | Sort-Object {$_ -eq 'Client\index.html'}){
            Copy-ReleaseFile (Join-Path $Source $rel) (Join-Path $Site $rel)
        }
        Set-Offline $Site $false
        & $Check
        New-Item -ItemType File -Path "$Backup\ok" | Out-Null
        Remove-Item -LiteralPath $pending
    } catch {
        $why=$_.Exception
        Restore-Release $Site $Backup
        Remove-Item -LiteralPath $pending
        $failure=[Exception]::new("Rolled back. $($why.Message)",$why)
        $failure.Data['Target']=$why.Data['Target']
        throw $failure
    }
}
