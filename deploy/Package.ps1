$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try{
    dotnet publish Hook/ThlHook.csproj -c Release -o Hook/bin/package --no-self-contained
    if($LASTEXITCODE){throw 'Publish failed'}
    & ./Test-Hook.ps1
    $folder="Hook\bin\zip-$([guid]::NewGuid().ToString('N'))"
    $null=New-Item -ItemType Directory "$folder\Payload" -Force
    foreach($f in 'ThlHook.dll','ThlHook.deps.json','ThlHook.runtimeconfig.json'){
        Copy-Item "Hook\bin\package\$f" "$folder\Payload"
    }
    foreach($f in 'CAI_DAT_VPS.bat','CHECK.bat','RESUME.bat','ROLLBACK.bat','UPGRADE.bat','Update-Runner.ps1','GitHub.ps1','Install.ps1','Poll.ps1','Release.ps1','Route.ps1','web.config'){
        Copy-Item $f $folder
    }
    Copy-Item SUA_IIS_500.bat $folder
    Compress-Archive -Path "$folder\*" -DestinationPath ../THL-VPS-AutoDeploy.zip -Force
}finally{Pop-Location}
