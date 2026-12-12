# One-command deploy to the VPS: publish linux-x64 bundle, upload, init server, restart service.
# Usage:
#   powershell -File scripts\deploy-vps.ps1 -Server <public-ip> -Key <path\to\aliyun.pem> [-User root] [-Domain oj.example.edu] [-SkipPublish]
# Kept pure ASCII on purpose (PowerShell 5.1 mis-reads BOM-less UTF-8 Chinese .ps1 files).
param(
    [Parameter(Mandatory = $true)][string]$Server,
    [Parameter(Mandatory = $true)][string]$Key,
    [string]$User = 'root',          # Aliyun Ubuntu images log in as root with the key pair
    [string]$Dir = '/opt/acm-judge',
    [string]$Domain = '',            # when the site gets a domain: sets ACM_ALLOWED_HOSTS to it
    [switch]$SkipPublish
)
$ErrorActionPreference = 'Stop'
$target = "$User@$Server"
$sshArgs = @('-i', $Key, '-o', 'StrictHostKeyChecking=accept-new', '-o', 'ConnectTimeout=15')
$sudo = if ($User -eq 'root') { '' } else { 'sudo ' }

# 1) Build the bundle (publish-linux.ps1 throws on failure).
if (-not $SkipPublish) { & (Join-Path $PSScriptRoot 'publish-linux.ps1') }
$bundle = Join-Path $PSScriptRoot '..\artifacts\vps-bundle.tar.gz'
if (-not (Test-Path $bundle)) { throw "Bundle missing: $bundle" }

# 2) Probe SSH first so a key-ACL problem surfaces as a clear hint.
Write-Host "Probing ssh $target ..."
& ssh @sshArgs $target "echo ok" | Out-Null
if ($LASTEXITCODE -ne 0) {
    throw "ssh failed. Common causes: (1) private key permissions - run: icacls `"$Key`" /inheritance:r /grant:r `"$env:USERNAME`:R`" ; (2) Aliyun security group must allow inbound TCP 22; (3) wrong -User (Aliyun Ubuntu default is root)."
}

# 3) Upload setup script, unit file and bundle.
Write-Host 'Uploading vps-setup.sh, judge.service and the bundle ...'
& scp @sshArgs (Join-Path $PSScriptRoot 'vps-setup.sh') "$target`:/tmp/vps-setup.sh"
if ($LASTEXITCODE -ne 0) { throw 'scp vps-setup.sh failed' }
& scp @sshArgs (Join-Path $PSScriptRoot '..\deploy\judge.service') "$target`:/tmp/judge.service"
if ($LASTEXITCODE -ne 0) { throw 'scp judge.service failed' }
& scp @sshArgs $bundle "$target`:/tmp/acm-judge-bundle.tar.gz"
if ($LASTEXITCODE -ne 0) { throw 'scp bundle failed' }

# 4) Idempotent server init (apt packages, dotnet runtime, judge user, sysctl, ufw).
Write-Host 'Running server setup (first run installs packages; takes a few minutes) ...'
& ssh @sshArgs $target "${sudo}bash /tmp/vps-setup.sh"
if ($LASTEXITCODE -ne 0) { throw 'vps-setup.sh failed' }

# 5) Install unit, extract bundle (code only; data/ and judge.env survive), restart.
Write-Host 'Installing unit and extracting the bundle ...'
$remote = @(
    "${sudo}cp /tmp/judge.service /etc/systemd/system/judge.service",
    "${sudo}systemctl daemon-reload",
    "rm -rf $Dir/artifacts $Dir/wwwroot $Dir/toolkit",
    "tar -xzf /tmp/acm-judge-bundle.tar.gz -C $Dir",
    "printf 'ACM_ALLOWED_HOSTS=%s\nACM_PARALLELISM=2\n' '$(if ($Domain) { $Domain } else { $Server })' > $Dir/deploy/judge.env",
    "${sudo}chown -R judge:judge $Dir",
    "${sudo}systemctl enable --now judge >/dev/null 2>&1 || ${sudo}systemctl restart judge",
    'sleep 5',
    "${sudo}systemctl is-active judge",
    "curl -fsS http://127.0.0.1:27123/healthz"
) -join ' && '
& ssh @sshArgs $target $remote
if ($LASTEXITCODE -ne 0) { throw 'Remote install failed (check journalctl -u judge on the server).' }

# 6) Print the admin token so the operator can log in to /admin right away.
$settings = & ssh @sshArgs $target "cat $Dir/data/settings.json 2>/dev/null" | ConvertFrom-Json
$token = if ($settings -and $settings.token) { $settings.token } else { '(first boot prints it: journalctl -u judge | grep token)' }

Write-Host ''
Write-Host 'Deploy complete.'
Write-Host "  Admin console : http://$Server/admin   (token: $token)"
Write-Host "  Contestant OJ : http://$Server/"
Write-Host '  Reminders   : open inbound TCP 80/443 in the Aliyun security group;'
Write-Host '                acceptance: powershell -File scripts\verify-vps.ps1 -Server ' -NoNewline
Write-Host $Server -NoNewline
Write-Host ' -Key ' -NoNewline
Write-Host $Key
