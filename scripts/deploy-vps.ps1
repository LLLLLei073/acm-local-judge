# One-command deploy to the VPS: publish linux-x64 bundle, upload, init server, install, restart.
# Usage:
#   powershell -File scripts\deploy-vps.ps1 -Server <public-ip> -Key <path\to\aliyun.pem> [-User root] [-Domain oj.example.edu] [-SkipPublish]
# Kept pure ASCII on purpose (PowerShell 5.1 mis-reads BOM-less UTF-8 Chinese .ps1 files).
# The remote logic lives in vps-setup.sh (one-time init) and vps-install.sh (staged install with
# rollback). This script only builds, uploads and runs them, so no quoting-sensitive command is
# assembled here.
param(
    [Parameter(Mandatory = $true)][string]$Server,
    [Parameter(Mandatory = $true)][string]$Key,
    [string]$User = 'root',          # Aliyun Ubuntu images log in as root with the key pair
    [string]$Dir = '/opt/acm-judge',
    [string]$Domain = '',            # when the site gets a domain: rewrites ACM_ALLOWED_HOSTS to it
    [switch]$SkipPublish
)
$ErrorActionPreference = 'Stop'
$target = "$User@$Server"
$sshArgs = @('-i', $Key, '-o', 'StrictHostKeyChecking=accept-new', '-o', 'ConnectTimeout=15')
$sudo = if ($User -eq 'root') { '' } else { 'sudo ' }
$repo = Split-Path $PSScriptRoot -Parent

# 1) Build the bundle (publish-linux.ps1 throws on failure).
if (-not $SkipPublish) { & (Join-Path $PSScriptRoot 'publish-linux.ps1') }
$bundle = Join-Path $repo 'artifacts\vps-bundle.tar.gz'
if (-not (Test-Path $bundle)) { throw "Bundle missing: $bundle" }

# 2) Probe SSH first so a key-ACL problem surfaces as a clear hint.
Write-Host "Probing ssh $target ..."
& ssh @sshArgs $target "echo ok" | Out-Null
if ($LASTEXITCODE -ne 0) {
    throw "ssh failed. Common causes: (1) private key permissions - run: icacls `"$Key`" /inheritance:r /grant:r `"$env:USERNAME`:R`" ; (2) Aliyun security group must allow inbound TCP 22; (3) wrong -User (Aliyun Ubuntu default is root)."
}

# 3) Upload the scripts, the unit file, the env template and the bundle.
#    scp takes the working-tree bytes as they are. A CRLF checkout of the shell scripts (or of the
#    unit file) would break on the server, so LF copies are sent from the ignored artifacts dir.
$utf8NoBom = New-Object System.Text.UTF8Encoding $false
$upload = Join-Path $repo 'artifacts\vps-upload'
New-Item -ItemType Directory -Force -Path $upload | Out-Null
foreach ($pair in @(@('vps-setup.sh', (Join-Path $PSScriptRoot 'vps-setup.sh')), @('vps-install.sh', (Join-Path $PSScriptRoot 'vps-install.sh')), @('judge.service', (Join-Path $repo 'deploy\judge.service')))) {
    $text = [System.IO.File]::ReadAllText($pair[1]) -replace "`r`n", "`n"
    [System.IO.File]::WriteAllText((Join-Path $upload $pair[0]), $text, $utf8NoBom)
}
# judge.env is installed only on the first deploy (keys added by hand afterwards survive);
# -Domain rewrites just its ACM_ALLOWED_HOSTS line. Retention keeps the disk bounded on a small VPS.
$allowedHost = if ($Domain) { $Domain } else { $Server }
[System.IO.File]::WriteAllText((Join-Path $upload 'acm-judge.env'), "ACM_ALLOWED_HOSTS=$allowedHost`nACM_PARALLELISM=2`nACM_RETAIN_SUBMISSIONS=300`n", [System.Text.Encoding]::ASCII)

function SendVpsFile([string]$source, [string]$remoteName) {
    & scp @sshArgs $source "$target`:/tmp/$remoteName"
    if ($LASTEXITCODE -ne 0) { throw "scp $remoteName failed" }
}
Write-Host 'Uploading vps-setup.sh, vps-install.sh, judge.service, judge.env and the bundle ...'
SendVpsFile (Join-Path $upload 'vps-setup.sh') 'vps-setup.sh'
SendVpsFile (Join-Path $upload 'vps-install.sh') 'vps-install.sh'
SendVpsFile (Join-Path $upload 'judge.service') 'judge.service'
SendVpsFile (Join-Path $upload 'acm-judge.env') 'acm-judge.env'
SendVpsFile $bundle 'acm-judge-bundle.tar.gz'

# 4) Idempotent server init (apt packages, dotnet runtime, judge user, nginx proxy, sysctl, ufw).
Write-Host 'Running server setup (first run installs packages; takes a few minutes) ...'
& ssh @sshArgs $target "${sudo}bash /tmp/vps-setup.sh"
if ($LASTEXITCODE -ne 0) { throw 'vps-setup.sh failed' }

# 5) Staged install (data/ and judge.env survive), then restart with a health check.
#    The service is restarted on every deploy: 'enable --now' alone would leave an already
#    running service on the old build.
Write-Host 'Installing the bundle and restarting the service ...'
$setHost = if ($Domain) { ' --set-host' } else { '' }
& ssh @sshArgs $target "${sudo}bash /tmp/vps-install.sh $Dir$setHost"
if ($LASTEXITCODE -ne 0) { throw 'Remote install failed: the log above ends with the service journal; the previous build was restored when there was one.' }

# 6) Print the admin token so the operator can log in to /admin right away.
$settingsText = & ssh @sshArgs $target "${sudo}cat $Dir/data/settings.json 2>/dev/null"
$token = '(not in settings.json: it comes from ACM_TOKEN in deploy/judge.env)'
if ($settingsText) {
    $settings = ($settingsText -join "`n") | ConvertFrom-Json
    if ($settings -and $settings.token) { $token = $settings.token }
}

$site = if ($Domain) { $Domain } else { $Server }
Write-Host ''
Write-Host 'Deploy complete.'
Write-Host "  Contestant OJ : http://$site/"
Write-Host "  Admin console : http://$site/admin   (token: $token)"
Write-Host '  Reminders     : open inbound TCP 80/443 in the Aliyun security group;'
Write-Host "                  acceptance: powershell -File scripts\verify-vps.ps1 -Server $Server -Key $Key"
