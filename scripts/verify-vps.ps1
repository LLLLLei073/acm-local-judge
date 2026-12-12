# Live acceptance on the deployed VPS: submits each of the five seeded example problems
# (Standard / Special / Interactive / Communication / Multiprocess) with its reference
# solution and asserts AC. Talks to the server through ssh + loopback curl, so no port
# needs to be open besides SSH.
# Usage:
#   powershell -File scripts\verify-vps.ps1 -Server <public-ip> -Key <path\to\aliyun.pem> [-User root] [-TimeoutSec 300]
# Kept pure ASCII on purpose (PowerShell 5.1 mis-reads BOM-less UTF-8 Chinese .ps1 files).
param(
    [Parameter(Mandatory = $true)][string]$Server,
    [Parameter(Mandatory = $true)][string]$Key,
    [string]$User = 'root',
    [string]$Dir = '/opt/acm-judge',
    [int]$TimeoutSec = 300
)
$ErrorActionPreference = 'Stop'
$OutputEncoding = [System.Text.Encoding]::ASCII
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$target = "$User@$Server"
$sshArgs = @('-i', $Key, '-o', 'StrictHostKeyChecking=accept-new', '-o', 'ConnectTimeout=15')
$base = 'http://127.0.0.1:27123'

$settings = & ssh @sshArgs $target "cat $Dir/data/settings.json" | ConvertFrom-Json
if (-not $settings -or -not $settings.token) { throw 'Could not read the admin token from settings.json - is the service deployed?' }
$token = $settings.token

function Api([string]$method, [string]$path, [string]$body = '') {
    $curl = "curl -s -X $method -H 'Authorization: Bearer $token'"
    if ($body -ne '') { $curl += " -H 'Content-Type: application/json' --data-binary @-" }
    $curl += " $base$path"
    if ($body -ne '') { $body | & ssh @sshArgs $target $curl }
    else { & ssh @sshArgs $target $curl }
}

function WaitVerdict([string]$id) {
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Seconds 3
        $row = (Api GET "/api/submissions/$id") | ConvertFrom-Json
        if ($row.result -eq $null) { continue }   # judge error writes a result too; null only while queued
        $status = $row.submission.status
        if ($status -notin @('Queued', 'Compiling', 'Running')) { return $row }
    }
    throw "Submission $id still active after $TimeoutSec s"
}

# 1) Health.
& ssh @sshArgs $target "curl -fsS $base/healthz" | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'healthz failed - is the judge service running?' }
Write-Host 'healthz OK'

# 2) The five seeded problems, one per judge mode.
$problems = @(Api GET '/api/problems' | ConvertFrom-Json)
$modes = @('Standard', 'Special', 'Interactive', 'Communication', 'Multiprocess')
$picks = @()
foreach ($mode in $modes) {
    $hit = @($problems | Where-Object { $_.mode -eq $mode })
    if ($hit.Count -eq 0) { throw "No seeded problem found for mode $mode (fresh data dir expected)" }
    $picks += $hit[0]
}

# 3) Submit each reference solution and demand AC.
$failures = 0
foreach ($p in $picks) {
    $full = (Api GET "/api/problems/$($p.id)") | ConvertFrom-Json
    if (-not $full.exampleSource) { Write-Host "SKIP $($p.title): no reference solution"; continue }
    $payload = @{ problemId = $p.id; source = $full.exampleSource; purpose = 'verify' } | ConvertTo-Json -Compress -Depth 4
    $sid = ((Api POST '/api/submissions' $payload) | ConvertFrom-Json).id
    $row = WaitVerdict $sid
    $verdict = if ($row.result) { $row.result.status } else { 'NoResult' }
    $mark = if ($verdict -eq 'AC') { 'PASS' } else { $failures++; 'FAIL' }
    Write-Host ("{0,-14} {1,-30} {2,-12} {3}" -f $mark, $p.title, $p.mode, $verdict)
}

# 4) Negative probe: a plainly wrong program must NOT be accepted on the standard problem.
$std = $picks[0]
$payload = @{ problemId = $std.id; source = "#include <iostream>`nint main(){std::cout<<0<<std::endl;}`n"; purpose = 'verify' } | ConvertTo-Json -Compress -Depth 4
$sid = ((Api POST '/api/submissions' $payload) | ConvertFrom-Json).id
$row = WaitVerdict $sid
$verdict = if ($row.result) { $row.result.status } else { 'NoResult' }
if ($verdict -eq 'AC') { $failures++; Write-Host 'FAIL   wrong-program probe was AC (judging is broken!)' }
else { Write-Host ("{0,-14} {1,-30} {2,-12} {3}" -f 'PASS', 'wrong-program probe', 'Standard', $verdict) }

if ($failures -gt 0) { throw "$failures acceptance check(s) failed" }
Write-Host 'ALL FIVE MODES ACCEPTED ON THE VPS'
