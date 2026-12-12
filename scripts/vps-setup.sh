#!/usr/bin/env bash
# Idempotent one-time setup for the judge VPS (Ubuntu 22.04/24.04, Debian 12).
# Usage: scp this to the server and run as root (or: sudo bash vps-setup.sh).
# Installs the ASP.NET Core 10 runtime + g++, creates the judge user and data dirs,
# and relaxes the Ubuntu 24.04 user-namespace restriction so the netns sandbox works.
set -euo pipefail

echo "==[1/6] apt packages (g++, curl, util-linux) =="
export DEBIAN_FRONTEND=noninteractive
apt-get update -qq
apt-get install -y -qq g++ curl util-linux >/dev/null

echo "==[2/6] ASP.NET Core 10 runtime =="
if ! command -v dotnet >/dev/null 2>&1 || ! dotnet --list-runtimes 2>/dev/null | grep -q 'Microsoft.AspNetCore.App 10\.'; then
  curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh
  bash /tmp/dotnet-install.sh --runtime aspnetcore --channel 10.0 --install-dir /usr/share/dotnet
  ln -sf /usr/share/dotnet/dotnet /usr/bin/dotnet
  rm -f /tmp/dotnet-install.sh
fi
dotnet --list-runtimes | grep 'Microsoft.AspNetCore.App 10\.' || { echo "FATAL: ASP.NET Core 10 runtime missing"; exit 1; }

echo "==[3/6] judge user and directory =="
id judge >/dev/null 2>&1 || useradd -r -m -s /usr/sbin/nologin judge
install -d -o judge -g judge /opt/acm-judge

echo "==[4/6] user-namespace sandbox (Ubuntu 24.04 apparmor restriction) =="
# The judge sandbox probes unprivileged netns via `unshare --user --map-root-user --net true`.
# Ubuntu 23.10+ blocks that by default; allow it and persist the setting (degrades gracefully if skipped).
if [ -f /proc/sys/kernel/apparmor_restrict_unprivileged_userns ]; then
  sysctl -qw kernel.apparmor_restrict_unprivileged_userns=0
  echo 'kernel.apparmor_restrict_unprivileged_userns=0' > /etc/sysctl.d/99-judge-userns.conf
else
  echo "    (no apparmor userns restriction on this kernel; skipped)"
fi

echo "==[5/6] firewall (ufw, only when active) =="
if command -v ufw >/dev/null 2>&1 && ufw status | grep -q "Status: active"; then
  ufw allow 80/tcp >/dev/null; ufw allow 443/tcp >/dev/null
  echo "    ufw: allowed 80/tcp, 443/tcp"
else
  echo "    ufw inactive or missing; skipped (manage the Aliyun security group instead)."
fi

echo "==[6/6] systemd unit (enabled here, started by deploy) =="
if [ -f /etc/systemd/system/judge.service ]; then
  systemctl daemon-reload
  systemctl enable judge >/dev/null 2>&1 || true
else
  echo "    unit not uploaded yet; deploy-vps.ps1 installs and starts it."
fi

echo "VPS setup done: $(g++ --version | head -1); $(dotnet --version 2>/dev/null || echo dotnet ok)"
