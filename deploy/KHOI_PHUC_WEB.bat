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
function Find-Original($file,$state){
    $xml=New-Object Xml.XmlDocument
    $xml.Load($file)
    $xpath='/configuration/system.webServer/rewrite/rules/rule[@name="THL GitHub webhook"]'
    $rule=$xml.SelectSingleNode($xpath)
    if(!$rule){throw 'No THL rule. No change.'}
    $null=$rule.ParentNode.RemoveChild($rule)
    foreach($item in Get-ChildItem $state -Filter 'client-*.config' -File | Sort-Object LastWriteTime -Descending){
        $old=New-Object Xml.XmlDocument
        $old.Load($item.FullName)
        if(!$old.SelectSingleNode($xpath) -and $old.DocumentElement.OuterXml -ceq $xml.DocumentElement.OuterXml){return $item.FullName}
    }
    throw 'No matching backup. No change.'
}
function Test-Http($url,$method){
    try{
        $r=Invoke-WebRequest -Uri $url -Method $method -ContentType application/json -UseBasicParsing -TimeoutSec 10 -MaximumRedirection 0
        return [int]$r.StatusCode
    }catch{return [int]$_.Exception.Response.StatusCode}
}
function Show-Status{
    $script:login=Test-Http 'https://app.thlconsulting.vn/login' GET
    $local=Test-Http 'http://127.0.0.1:19095/ready' GET
    $hook=Test-Http 'https://app.thlconsulting.vn/thl-deploy/github' POST
    Write-Host "Login=$login  LocalHook=$local  UnsignedHook=$hook (expected 200 / 200 / 401; 0=network error)"
}
function Restore-Client($file,$state){
    $original=Find-Original $file $state
    $id=[guid]::NewGuid().ToString('N')
    $save="$state\before-repair-$id.config"
    $tmp="$state\restore-$id.config"
    [IO.File]::Copy($original,$tmp)
    [IO.File]::Replace($tmp,$file,$save)
    Write-Host "Restored original Client web.config. Previous copy: $save"
}
#MAIN
if(!([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){throw 'Run as administrator'}
[Net.ServicePointManager]::SecurityProtocol=[Net.SecurityProtocolType]::Tls12
Show-Status
Get-ChildItem "$env:SystemDrive\inetpub\logs\LogFiles\W3SVC*\u_ex*.log" -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 6 | ForEach-Object {
    $fields=Get-Content $_.FullName -First 20 | Where-Object {$_ -like '#Fields:*'} | Select-Object -Last 1
    if($fields){
        $names=$fields.Substring(9) -split ' '
        Get-Content $_.FullName -Tail 500 | Where-Object {$_ -match ' /(login|thl-deploy/github) '} | Select-Object -Last 3 | ForEach-Object {
            $v=$_ -split ' '
            $entry=@{}
            for($i=0;$i -lt $names.Count;$i++){$entry[$names[$i]]=$v[$i]}
            Write-Host ('IIS {0} {1} HTTP {2}.{3} Win32={4}' -f $entry.time,$entry['cs-uri-stem'],$entry['sc-status'],$entry['sc-substatus'],$entry['sc-win32-status'])
        }
    }
}
if($login -ne 500){Write-Host 'Login is not HTTP 500. No change.';return}
$lock=[IO.File]::Open("$state\lock",'OpenOrCreate','ReadWrite','None')
try{
    $null=Find-Original $file $state
    if((Read-Host 'Type YES to restore Client web.config without the webhook route') -cne 'YES'){return}
    Restore-Client $file $state
}finally{$lock.Dispose()}
Start-Sleep 3
Show-Status
