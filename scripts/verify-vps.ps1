# Live acceptance on the deployed VPS: checks health and the served frontend, then submits each
# of the five seeded example problems (Standard / Special / Interactive / Communication /
# Multiprocess) with its reference solution and asserts AC. Talks to the server through ssh +
# loopback curl, so no port needs to be open besides SSH.
# Usage:
#   powershell -File scripts\verify-vps.ps1 -Server <public-ip> -Key <path\to\aliyun.pem> [-User root] [-TimeoutSec 300] [-Token <admin-token>]
# Kept pure ASCII on purpose (PowerShell 5.1 mis-reads BOM-less UTF-8 Chinese .ps1 files).
param(
    [Parameter(Mandatory = $true)][string]$Server,
    [Parameter(Mandatory = $true)][string]$Key,
    [string]$User = 'root',
    [string]$Dir = '/opt/acm-judge',
    [int]$TimeoutSec = 300,
    [string]$Token = ''              # only needed when the token comes from ACM_TOKEN, not settings.json
)
$ErrorActionPreference = 'Stop'
# UTF-8 for text piped into native commands: the submitted reference sources contain non-ASCII.
$OutputEncoding = New-Object System.Text.UTF8Encoding $false
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$target = "$User@$Server"
$sshArgs = @('-i', $Key, '-o', 'StrictHostKeyChecking=accept-new', '-o', 'ConnectTimeout=15')
$sudo = if ($User -eq 'root') { '' } else { 'sudo ' }
$base = 'http://127.0.0.1:27123'

# Runs one command on the server. The ssh exit code is kept in $RemoteExit for the caller, so a
# curl -f failure is not lost between statements. (Functions take no pipeline input here: text that
# has to reach stdin goes through a direct ssh call, see JudgeApi.)
$script:RemoteExit = 0
function RemoteCommand([string]$command) {
    $output = & ssh @sshArgs $target $command
    $script:RemoteExit = $LASTEXITCODE
    return $output
}

if (-not $Token) {
    $settingsText = RemoteCommand "${sudo}cat $Dir/data/settings.json"
    if (-not $settingsText) { throw 'Could not read data/settings.json - is the service deployed?' }
    $Token = (($settingsText -join "`n") | ConvertFrom-Json).token
    if (-not $Token) { throw 'settings.json has no token - pass it with -Token when ACM_TOKEN is set in deploy/judge.env' }
}
$token = $Token

function JudgeApi([string]$method, [string]$path, [string]$body = '') {
    $curl = "curl -s -X $method -H 'Authorization: Bearer $token'"
    if ($body -ne '') { $curl += " -H 'Content-Type: application/json' --data-binary @-" }
    $curl += " $base$path"
    if ($body -ne '') { return ($body | & ssh @sshArgs $target $curl) }
    return RemoteCommand $curl
}

function WaitVerdict([string]$id) {
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Seconds 3
        $row = (JudgeApi GET "/api/submissions/$id") | ConvertFrom-Json
        if ($row.result -eq $null) { continue }   # judge error writes a result too; null only while queued
        $status = $row.submission.status
        if ($status -notin @('Queued', 'Compiling', 'Running')) { return $row }
    }
    throw "Submission $id still active after $TimeoutSec s"
}

# 1) Health.
RemoteCommand "curl -fsS $base/healthz" | Out-Null
if ($RemoteExit -ne 0) { throw 'healthz failed - is the judge service running?' }
Write-Host 'healthz OK'

# 2) Frontend. The API can be healthy while no page is served (wrong bundle layout), so the three
#    pages are asserted explicitly: the contestant app, the token gate, the admin console.
$index = (RemoteCommand "curl -fsS $base/") -join "`n"
if ($RemoteExit -ne 0 -or $index -notmatch 'id="app"') { throw 'the contestant frontend is not served at / (web/dist missing from the bundle?)' }
$gate = (RemoteCommand "curl -s $base/admin") -join "`n"
if ($gate -notmatch '/api/auth' -or $gate -match 'id="app"') { throw '/admin without a token must serve the login gate' }
$console = (JudgeApi GET '/admin') -join "`n"
if ($console -notmatch 'id="app"') { throw '/admin with the token must serve the admin console' }
Write-Host 'frontend OK (contestant app, admin gate, admin console)'

# 2b) Public entry. The judge listens on loopback only; nginx on port 80 is what the Internet
#     reaches, so it is asserted explicitly with the allowed Host (deploy-vps.ps1 only warns about
#     this one). The allowed host is the first entry of ACM_ALLOWED_HOSTS in judge.env.
$allowed = (RemoteCommand "${sudo}sed -n 's/^ACM_ALLOWED_HOSTS=//p' $Dir/deploy/judge.env") -join ''
$siteHost = (($allowed -split ',')[0]).Trim()
if (-not $siteHost) { $siteHost = $Server }
$proxy = 'http://127.0.0.1'
RemoteCommand "curl -fsS -o /dev/null -H 'Host: $siteHost' $proxy/healthz" | Out-Null
if ($RemoteExit -ne 0) { throw "nginx did not forward port 80 to the judge (Host: $siteHost) - is /etc/nginx/sites-enabled/acm-judge present? Re-run deploy-vps.ps1, which runs vps-setup.sh." }
$app = (RemoteCommand "curl -fsS -H 'Host: $siteHost' $proxy/") -join "`n"
if ($RemoteExit -ne 0 -or $app -notmatch 'id="app"') { throw 'the contestant frontend is not served through nginx on port 80' }
Write-Host "nginx entry OK (port 80 -> judge, Host: $siteHost; the security group must still allow inbound TCP 80)"

# 3) The five seeded problems, one per judge mode.
$problems = @(JudgeApi GET '/api/problems' | ConvertFrom-Json)
$modes = @('Standard', 'Special', 'Interactive', 'Communication', 'Multiprocess')
$picks = @()
foreach ($mode in $modes) {
    $hit = @($problems | Where-Object { $_.mode -eq $mode })
    if ($hit.Count -eq 0) { throw "No seeded problem found for mode $mode (fresh data dir expected)" }
    $picks += $hit[0]
}

# 4) Submit each reference solution and demand AC.
$failures = 0
foreach ($p in $picks) {
    $full = (JudgeApi GET "/api/problems/$($p.id)") | ConvertFrom-Json
    if (-not $full.exampleSource) { Write-Host "SKIP $($p.title): no reference solution"; continue }
    $payload = @{ problemId = $p.id; source = $full.exampleSource; purpose = 'verify' } | ConvertTo-Json -Compress -Depth 4
    $sid = ((JudgeApi POST '/api/submissions' $payload) | ConvertFrom-Json).id
    $row = WaitVerdict $sid
    $verdict = if ($row.result) { $row.result.status } else { 'NoResult' }
    $mark = if ($verdict -eq 'AC') { 'PASS' } else { $failures++; 'FAIL' }
    Write-Host ("{0,-14} {1,-30} {2,-12} {3}" -f $mark, $p.title, $p.mode, $verdict)
}

# 5) Negative probe: a plainly wrong program must NOT be accepted on the standard problem.
$std = $picks[0]
$payload = @{ problemId = $std.id; source = "#include <iostream>`nint main(){std::cout<<0<<std::endl;}`n"; purpose = 'verify' } | ConvertTo-Json -Compress -Depth 4
$sid = ((JudgeApi POST '/api/submissions' $payload) | ConvertFrom-Json).id
$row = WaitVerdict $sid
$verdict = if ($row.result) { $row.result.status } else { 'NoResult' }
if ($verdict -eq 'AC') { $failures++; Write-Host 'FAIL   wrong-program probe was AC (judging is broken!)' }
else { Write-Host ("{0,-14} {1,-30} {2,-12} {3}" -f 'PASS', 'wrong-program probe', 'Standard', $verdict) }

if ($failures -gt 0) { throw "$failures acceptance check(s) failed" }
Write-Host 'ALL FIVE MODES ACCEPTED ON THE VPS'
