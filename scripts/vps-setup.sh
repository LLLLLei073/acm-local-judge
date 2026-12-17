#!/usr/bin/env bash
# Idempotent one-time setup for the judge VPS (Ubuntu 22.04/24.04, Debian 12).
# Usage: scp this to the server and run as root (or: sudo bash vps-setup.sh).
# Installs the ASP.NET Core 10 runtime + g++ + nginx, creates the judge user and data dirs,
# writes the nginx entry proxy (port 80 -> 127.0.0.1:27123), and relaxes the Ubuntu 24.04
# user-namespace restriction so the netns sandbox works.
set -euo pipefail

echo "==[1/7] apt packages (g++, curl, util-linux, nginx) =="
export DEBIAN_FRONTEND=noninteractive
apt-get update -qq
apt-get install -y -qq g++ curl util-linux nginx >/dev/null

echo "==[2/7] ASP.NET Core 10 runtime =="
if ! command -v dotnet >/dev/null 2>&1 || ! dotnet --list-runtimes 2>/dev/null | grep -q 'Microsoft.AspNetCore.App 10\.'; then
  # dot.net answers with a redirect: bound the wait and retry, so a slow or blocked network fails
  # with a hint below instead of hanging the deploy.
  installer=/tmp/dotnet-install.sh
  downloaded=0
  for attempt in 1 2 3; do
    if curl -fsSL --connect-timeout 15 --max-time 120 https://dot.net/v1/dotnet-install.sh -o "$installer"; then
      downloaded=1
      break
    fi
    if [ "$attempt" -lt 3 ]; then
      echo "    download attempt $attempt of 3 failed; retrying in 5 s"
      sleep 5
    fi
  done
  if [ "$downloaded" != 1 ]; then
    echo "FATAL: could not download dotnet-install.sh from https://dot.net/v1/dotnet-install.sh."
    echo "       Check that the server can reach the Internet (curl -I https://dot.net), then re-run deploy-vps.ps1;"
    echo "       or install the ASP.NET Core 10 runtime by hand and re-run deploy-vps.ps1 -SkipPublish."
    exit 1
  fi
  if ! bash "$installer" --runtime aspnetcore --channel 10.0 --install-dir /usr/share/dotnet; then
    echo "FATAL: the ASP.NET Core 10 runtime download did not finish (the installer output is above)."
    echo "       It is safe to re-run deploy-vps.ps1: this step starts over. If builds.dotnet.microsoft.com is"
    echo "       unreachable from this server, install the runtime by hand and re-run deploy-vps.ps1 -SkipPublish."
    exit 1
  fi
  ln -sf /usr/share/dotnet/dotnet /usr/bin/dotnet
  rm -f "$installer"
fi
dotnet --list-runtimes | grep 'Microsoft.AspNetCore.App 10\.' || { echo "FATAL: ASP.NET Core 10 runtime missing"; exit 1; }

echo "==[3/7] judge user and directory =="
# Code under /opt/acm-judge is root-owned; only data/ belongs to the service user, because
# contestant programs run as 'judge' and must not be able to rewrite the server binaries.
# vps-install.sh re-asserts both on every deploy.
id judge >/dev/null 2>&1 || useradd -r -m -s /usr/sbin/nologin judge
install -d -m 0755 /opt/acm-judge
install -d -o judge -g judge -m 0750 /opt/acm-judge/data

echo "==[4/7] user-namespace sandbox (Ubuntu 24.04 apparmor restriction) =="
# The judge sandbox probes unprivileged netns via `unshare --user --map-root-user --net true`.
# Ubuntu 23.10+ blocks that by default; allow it and persist the setting (degrades gracefully if skipped).
if [ -f /proc/sys/kernel/apparmor_restrict_unprivileged_userns ]; then
  sysctl -qw kernel.apparmor_restrict_unprivileged_userns=0
  echo 'kernel.apparmor_restrict_unprivileged_userns=0' > /etc/sysctl.d/99-judge-userns.conf
else
  echo "    (no apparmor userns restriction on this kernel; skipped)"
fi

echo "==[5/7] nginx entry (port 80 -> 127.0.0.1:27123) =="
# The judge itself listens on loopback only (judge.service: ACM_HOST=127.0.0.1), so nginx is the
# public entry. Plain HTTP for now; the certificate goes into the site file when moving to HTTPS
# (docs/deploy.md, section 4).
site=/etc/nginx/sites-available/acm-judge
# The site file is written once. This script runs again on every deploy, and an operator's edits
# (certificates, extra locations) must survive them, so an existing file is left alone.
if [ -f "$site" ]; then
  echo "    $site exists; kept as is"
else
cat > "$site" <<'EOF'
server {
    listen 80 default_server;
    server_name _;

    # Problem packages are uploaded through nginx; keep in step with the Kestrel limit (90 MiB).
    client_max_body_size 90m;

    location / {
        proxy_pass http://127.0.0.1:27123;
        proxy_set_header Host $host;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto $scheme;
        proxy_http_version 1.1;
        proxy_set_header Connection "";
        # Live judging results are streamed (SSE); buffering would hold them back.
        proxy_buffering off;
        proxy_read_timeout 3600s;
    }
}
EOF
fi
# The stock site claims port 80 as the default server too, and nginx refuses to start with two.
rm -f /etc/nginx/sites-enabled/default
ln -sf "$site" /etc/nginx/sites-enabled/acm-judge
nginx -t
systemctl enable nginx >/dev/null 2>&1 || true
systemctl reload nginx 2>/dev/null || systemctl restart nginx

echo "==[6/7] firewall (ufw, only when active) =="
if command -v ufw >/dev/null 2>&1 && ufw status | grep -q "Status: active"; then
  ufw allow 80/tcp >/dev/null; ufw allow 443/tcp >/dev/null
  echo "    ufw: allowed 80/tcp, 443/tcp"
else
  echo "    ufw inactive or missing; skipped (manage the Aliyun security group instead)."
fi

echo "==[7/7] systemd unit (enabled here, started by deploy) =="
if [ -f /etc/systemd/system/judge.service ]; then
  systemctl daemon-reload
  systemctl enable judge >/dev/null 2>&1 || true
else
  echo "    unit not installed yet; vps-install.sh installs and starts it."
fi

echo "VPS setup done: $(g++ --version | head -1); $(dotnet --version 2>/dev/null || echo dotnet ok); nginx $(nginx -v 2>&1 | grep -o '[0-9.]*')"
