@echo off
setlocal
set "THL_FIX=%~f0"
powershell.exe -NoProfile -ExecutionPolicy Bypass -Command "$ErrorActionPreference='Stop'; $s=[IO.File]::ReadAllText($env:THL_FIX); & ([scriptblock]::Create($s.Substring($s.LastIndexOf('#PS-BEGIN'))))"
if errorlevel 1 echo [ERROR] See message above.
pause
exit /b
#PS-BEGIN
$ErrorActionPreference='Stop'
$site='C:\inetpub\wwwroot\HUNG_TEST\0.App'
$state="$site\THL-VPS-AutoDeploy\State"
$file="$site\Client\web.config"
function Test-Http($url,$method){
    try{
        $r=Invoke-WebRequest -Uri $url -Method $method -ContentType application/json -UseBasicParsing -TimeoutSec 10 -MaximumRedirection 0
        return [int]$r.StatusCode
    }catch{return [int]$_.Exception.Response.StatusCode}
}
function Show-Status{
    $script:login=Test-Http 'https://app.thlconsulting.vn/login' GET
    $script:local=Test-Http 'http://127.0.0.1:19095/ready' GET
    $script:hook=Test-Http 'https://app.thlconsulting.vn/thl-deploy/github' POST
    Write-Host "Login=$login  LocalHook=$local  UnsignedHook=$hook (expected 200 / 200 / 401; 0=network error)"
}
function Add-HookRoute($config,$backup){
    $xml=New-Object System.Xml.XmlDocument
    $xml.PreserveWhitespace=$true
    $xml.Load($config)
    $rules=$xml.SelectSingleNode('/configuration/system.webServer/rewrite/rules')
    if(!$rules){throw 'Client web.config requires IIS Rewrite rules'}
    $rule=$xml.CreateElement('rule')
    $rule.SetAttribute('name','THL GitHub webhook')
    $rule.SetAttribute('stopProcessing','true')
    $rule.InnerXml='<match url="^thl-deploy/github/?$"/><conditions><add input="{HTTPS}" pattern="^ON$"/></conditions><action type="Rewrite" url="http://127.0.0.1:19095/github" appendQueryString="false"/>'
    $old=$rules.SelectSingleNode('rule[@name="THL GitHub webhook"]')
    if($old -and $old.OuterXml -eq $rule.OuterXml -and $rules.SelectSingleNode('rule') -eq $old){return}
    if($old){$null=$rules.RemoveChild($old)}
    $null=$rules.PrependChild($rule)
    # Stage alongside web.config so inherited IIS read permissions survive replacement.
    $temp=Join-Path (Split-Path -Parent $config) ("thl-"+[guid]::NewGuid().ToString('N')+".config")
    $xml.Save($temp)
    [IO.File]::Replace($temp,$config,$backup)
}

function Grant-WebRead($path){
    $acl=Get-Acl -LiteralPath $path
    $sid=[Security.Principal.SecurityIdentifier]::new('S-1-5-32-568')
    $read=[Security.AccessControl.FileSystemRights]::Read
    foreach($entry in $acl.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier])){
        if($entry.IdentityReference -eq $sid -and $entry.AccessControlType -eq 'Allow' -and ($entry.FileSystemRights -band $read) -eq $read){return}
    }
    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($sid,$read,'Allow'))
    Set-Acl -LiteralPath $path -AclObject $acl
    Write-Host 'Added IIS_IUSRS Read to Client\web.config only.'
}
#MAIN
if(!([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){throw 'Run as administrator'}
[Net.ServicePointManager]::SecurityProtocol=[Net.SecurityProtocolType]::Tls12
foreach($p in @($site,"$site\Client",$file,"$site\THL-VPS-AutoDeploy",$state)){
    if((Get-Item -LiteralPath $p -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Unexpected link'}
}
$lock=[IO.File]::Open("$state\lock",'OpenOrCreate','ReadWrite','None')
try{
    Show-Status
    if($login -eq 200 -and $hook -eq 401){Write-Host 'Already healthy';return}
    if($login -notin 200,500){throw 'Unexpected login status. No change.'}
    $id=[guid]::NewGuid().ToString('N')
    $save="$state\iis-$id"
    [IO.File]::Copy($file,"$save.config")
    $before=Get-Acl -LiteralPath $file
    $before.Sddl | Set-Content "$save.acl" -Encoding ascii
    Write-Host "Backup: $save.config and .acl"
    if($login -eq 500){
        Grant-WebRead $file
        Start-Sleep 3
        Show-Status
        if($login -ne 200){
            Start-Sleep 4
            Show-Status
            if($login -ne 200){
                if($login -eq 500){Set-Acl -LiteralPath $file -AclObject $before}
                throw 'Login not confirmed. Check IIS site path, directory permissions and latest IIS substatus.'
            }
        }
    }
    if($hook -eq 405 -and $local -eq 200){
        $bak="$state\client-$id.config"
        Add-HookRoute $file $bak
        if(Test-Path $bak){
            try{
                Grant-WebRead $file
                Start-Sleep 3
                Show-Status
                if($login -ne 200 -or $hook -ne 401){throw 'Route check failed'}
            }catch{
                [IO.File]::Copy($bak,$file,$true)
                throw 'Restored previous route configuration. Check IIS Rewrite and ARR.'
            }
        }
    }
    if($login -eq 200 -and $hook -eq 401 -and $local -eq 200){Write-Host '[OK] Redeliver GitHub ping now.'}
    else{Write-Host 'Login OK. Webhook needs further diagnosis.'}
}finally{$lock.Dispose()}
