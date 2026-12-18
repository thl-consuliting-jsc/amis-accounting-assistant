$ErrorActionPreference='Stop'
. "$PSScriptRoot\GitHub.ps1"
Assert-DeployToken 'github_pat_dummy_test'
foreach($bad in @(('a'*64),'','wrong')){
    $rejected=$false
    try{Assert-DeployToken $bad}catch{$rejected=$true}
    if(!$rejected){throw 'Invalid PAT accepted'}
}
foreach($code in 0,401,403,404,500){if(!(Get-AccessHint $code)){throw 'Missing diagnostic'}}
$bin=Join-Path $PSScriptRoot 'Hook\bin\package'
$dir=Join-Path $PSScriptRoot "Hook\bin\test-$([guid]::NewGuid().ToString('N'))"
$null=New-Item -ItemType Directory $dir
Copy-Item "$bin\ThlHook.*" $dir
$key=[guid]::NewGuid().ToString('N')
Set-Content "$dir\hook.key" $key -Encoding ascii
. "$PSScriptRoot\Route.ps1"
# The IIS configuration is maintained on the VPS and excluded from web builds.
Set-Content -LiteralPath "$dir\client.config" -Encoding utf8 -Value '<configuration><system.webServer><rewrite><rules><rule name="SPA"><match url=".*"/><action type="Rewrite" url="/index.html"/></rule></rules></rewrite></system.webServer></configuration>'
1..2 | ForEach-Object { Add-HookRoute "$dir\client.config" "$dir\backup$_.config" }
[xml]$result=Get-Content "$dir\client.config" -Raw
if($result.SelectNodes('//rule[@name="THL GitHub webhook"]').Count -ne 1 -or $result.SelectSingleNode('//rules/rule[1]/action').url -ne 'http://127.0.0.1:19095/github' -or !(Test-Path "$dir\backup1.config")){throw 'IIS route'}
$proc=Start-Process dotnet -ArgumentList ('"'+$dir+'\ThlHook.dll" --test') -WorkingDirectory $dir -PassThru -WindowStyle Hidden
try{
    $url='http://127.0.0.1:19096'
    foreach($i in 1..12){
        Start-Sleep -Milliseconds 400
        try{if((Invoke-RestMethod "$url/ready") -eq 'thl-hook-v1'){break}}catch{}
    }
    if($proc.HasExited){throw 'Hook test exited'}
    $repo=@{full_name='thl-consuliting-jsc/amis-accounting-assistant'}
    $run=@{status='completed';conclusion='success';event='push';head_branch='main';path='.github/workflows/thl-release.yml';head_repository=$repo}
    $payload=@{repository=$repo;action='completed';workflow_run=$run}
    function Assert-Hook($event,$code,$secret=$key){
        $body=$payload | ConvertTo-Json -Depth 5 -Compress
        $mac=[Security.Cryptography.HMACSHA256]::new([Text.Encoding]::UTF8.GetBytes($secret))
        $sig=[Convert]::ToHexString($mac.ComputeHash([Text.Encoding]::UTF8.GetBytes($body))).ToLowerInvariant()
        $resp=Invoke-WebRequest "$url/github" -Method Post -Body $body -ContentType 'application/json' -Headers @{'X-Hub-Signature-256'="sha256=$sig";'X-GitHub-Event'=$event} -SkipHttpErrorCheck
        if($resp.StatusCode -ne $code){throw "Expected $code got $($resp.StatusCode)"}
    }
    Assert-Hook ping 200
    Assert-Hook workflow_run 401 'wrong'
    Assert-Hook workflow_run 202
    Assert-Hook workflow_run 204
    foreach($field in 'path','head_branch','event','status','conclusion'){
        $val=$run[$field]; $run[$field]='wrong'; Assert-Hook workflow_run 204; $run[$field]=$val
    }
    $repo.full_name='wrong/repo'; Assert-Hook workflow_run 403
    'PASS: IIS routing, signed ping, invalid signature, accepted, duplicate, 5 workflow filters, wrong repo'
}finally{if(!$proc.HasExited){$proc.Kill();$proc.WaitForExit()}}
