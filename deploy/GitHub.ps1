Add-Type -AssemblyName System.Net.Http
Add-Type -AssemblyName System.Security
[Net.ServicePointManager]::SecurityProtocol=[Net.SecurityProtocolType]::Tls12
$Api='https://api.github.com/repos/thl-consuliting-jsc/amis-accounting-assistant'
function Get-RepoJson($Path){
    for($try=1;$try -le 3;$try++){
        try {return Invoke-RestMethod -Method Get -Uri "$Api/$Path" -Headers $Headers -TimeoutSec 25 -MaximumRedirection 0}
        catch {
            if($try -eq 3 -or [int]$_.Exception.Response.StatusCode -in 401,403,404){throw}
            Start-Sleep -Seconds (2*$try)
        }
    }
}
function Get-MainSha {
    $sha=(Get-RepoJson 'commits/main').sha
    if($sha -notmatch '^[0-9a-f]{40}$'){throw 'Invalid SHA'}
    $sha
}
function Get-ApprovedArtifact($sha){
    $runs=Get-RepoJson "actions/workflows/thl-release.yml/runs?branch=main&event=push&head_sha=$sha&per_page=10"
    $run=$runs.workflow_runs | Where-Object {
        $_.head_sha -ceq $sha -and $_.head_branch -ceq 'main' -and $_.event -ceq 'push' -and
        $_.head_repository.id -eq $_.repository.id -and $_.path -ceq '.github/workflows/thl-release.yml'
    } | Sort-Object id -Descending | Select-Object -First 1
    if(!$run -or $run.conclusion -ne 'success' -or $run.status -ne 'completed'){return}
    $artifacts=Get-RepoJson "actions/runs/$($run.id)/artifacts"
    $artifact=$artifacts.artifacts | Where-Object {$_.name -ceq "thl-$sha" -and !$_.expired} | Select-Object -First 1
    if(!$artifact -or $artifact.digest -notmatch '^sha256:[0-9a-f]{64}$'){throw 'Missing verified artifact'}
    $artifact
}
function Save-Artifact($Artifact,$Destination){
    $ProgressPreference='SilentlyContinue'
    for($try=1;$try -le 2;$try++){
        try {Save-ArtifactOnce $Artifact $Destination;return}
        catch {
            $err=$_.Exception.GetBaseException()
            if($try -eq 2 -or ($err -isnot [Net.WebException] -and $err -isnot [Net.Http.HttpRequestException] -and
                $err -isnot [OperationCanceledException] -and $err -isnot [IO.IOException] -and $err -isnot [Net.Sockets.SocketException])){throw}
            Start-Sleep -Seconds 3
        }
    }
}
function Save-ArtifactOnce($Artifact,$Destination){
    # Never forward the repo credential to object storage.
    $handler=New-Object Net.Http.HttpClientHandler
    $handler.AllowAutoRedirect=$false
    $http=New-Object Net.Http.HttpClient($handler)
    try {
        foreach($k in $Headers.Keys){$null=$http.DefaultRequestHeaders.TryAddWithoutValidation($k,[string]$Headers[$k])}
        $response=$http.GetAsync("$Api/actions/artifacts/$([long]$Artifact.id)/zip").GetAwaiter().GetResult()
        $url=$response.Headers.Location
        if([int]$response.StatusCode -ne 302 -or $url.Scheme -ne 'https'){throw 'Invalid redirect'}
        Invoke-WebRequest -Uri $url -OutFile $Destination -UseBasicParsing -TimeoutSec 300
    } finally {if($response){$response.Dispose()};$http.Dispose()}
    if("sha256:$((Get-FileHash -LiteralPath $Destination -Algorithm SHA256).Hash)" -ne $Artifact.digest){throw 'Digest mismatch'}
}
function New-Headers($Token){
    @{Authorization="Bearer $Token"; Accept='application/vnd.github+json'; 'User-Agent'='THL-Release'; 'X-GitHub-Api-Version'='2026-03-10'; 'Cache-Control'='no-cache'}
}
function Read-SavedToken($Path){
    if(!(Test-Path -LiteralPath $Path -PathType Leaf)){return}
    try{
        $value=[Text.Encoding]::UTF8.GetString([Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($Path),$null,'LocalMachine'))
        Assert-DeployToken $value
        $value
    }catch{}
}
function Read-SavedSecret($Path){
    if(!(Test-Path -LiteralPath $Path -PathType Leaf)){return}
    $value=[IO.File]::ReadAllText($Path).Trim()
    if($value -cmatch '^[!-~]{32,128}$'){$value}
}
function Assert-DeployToken([string]$Value){
    if($Value -cmatch '^[0-9a-fA-F]{64}$'){throw 'This looks like a Webhook Secret. Enter a NEW GitHub PAT starting with github_pat_ here. Secret comes next.'}
    if($Value -cnotmatch '^github_pat_[a-zA-Z0-9_]+$'){throw 'Expected a fine-grained token starting with github_pat_. Copy the full PAT, not the token name or webhook secret.'}
}
function Get-AccessHint([int]$Code){
    switch($Code){
        401 {'Invalid, expired or revoked PAT. Generate a new fine-grained PAT.'}
        403 {'Check token permissions, organization approval, SSO and API rate limits.'}
        404 {'Check resource owner thl-consuliting-jsc, repository amis-accounting-assistant, main and token access.'}
        0 {'No HTTP status. Check DNS, TLS, proxy and outbound HTTPS to api.github.com.'}
        default {'Check GitHub API availability and request settings.'}
    }
}
