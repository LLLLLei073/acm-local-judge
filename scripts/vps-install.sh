#!/usr/bin/env bash
# Install or upgrade the judge on the VPS. deploy-vps.ps1 uploads the three inputs and runs this
# script as root:   bash vps-install.sh [install-dir] [--set-host]
# Inputs (uploaded by deploy-vps.ps1):
#   /tmp/acm-judge-bundle.tar.gz   linux-x64 publish + web/dist + toolkit + deploy/judge.service
#   /tmp/judge.service             systemd unit
#   /tmp/acm-judge.env             judge.env template. It is installed only when deploy/judge.env
#                                  is missing; --set-host rewrites just its ACM_ALLOWED_HOSTS line.
# Idempotent. The bundle is unpacked into <install-dir>.new first, so a broken archive never
# touches the live tree. data/ and judge.env survive every run. The previous build waits in
# <install-dir>.prev until the new one answers /healthz and /, and is restored if it never does.
set -euo pipefail

DIR="${1:-/opt/acm-judge}"
MODE="${2:-}"
BUNDLE=/tmp/acm-judge-bundle.tar.gz
UNIT=/tmp/judge.service
ENV_SRC=/tmp/acm-judge.env
STAGE="$DIR.new"
PREV="$DIR.prev"
BASE="http://127.0.0.1:27123"
PARTS="artifacts web toolkit"

for f in "$BUNDLE" "$UNIT" "$ENV_SRC"; do
  [ -f "$f" ] || { echo "FATAL: uploaded input missing: $f"; exit 1; }
done
id judge >/dev/null 2>&1 || { echo "FATAL: user 'judge' does not exist - run vps-setup.sh first"; exit 1; }

rollback() {
  local restored=0 part
  for part in $PARTS; do
    if [ -d "$PREV/$part" ]; then
      rm -rf "$DIR/$part"; mv "$PREV/$part" "$DIR/$part"; restored=1
    fi
  done
  if [ "$restored" = 1 ]; then
    systemctl start judge >/dev/null 2>&1 || true
    echo "!! Previous build restored from $PREV."
  else
    echo "!! No previous build to restore to (first deploy); fix the cause and re-run deploy-vps.ps1."
  fi
  rm -rf "$PREV"
}

# 1) Unpack into the staging dir and prove the bundle is complete before touching the live tree.
echo "==[1/5] unpacking the bundle =="
rm -rf "$STAGE" "$PREV"
mkdir -p "$STAGE"
tar -xzf "$BUNDLE" -C "$STAGE"
for part in artifacts/server/Judge.Server.dll artifacts/worker/Judge.Worker.dll web/dist/index.html web/dist/admin.html toolkit/testlib.h deploy/judge.service; do
  if [ ! -f "$STAGE/$part" ]; then echo "FATAL: bundle is incomplete: $part is missing"; rm -rf "$STAGE"; exit 1; fi
done

# 2) Swap the code directories one by one; data/ is never touched. The previous build waits in
#    $PREV until the health check passes. wwwroot is the SPA layout of bundles before 2026-12.
echo "==[2/5] installing code to $DIR =="
mkdir -p "$DIR" "$PREV"
for part in $PARTS; do
  mv "$STAGE/$part" "$DIR/$part.new"
  if [ -d "$DIR/$part" ]; then mv "$DIR/$part" "$PREV/$part"; fi
  mv "$DIR/$part.new" "$DIR/$part"
done
rm -rf "$DIR/wwwroot"

# 3) Environment file and ownership. judge.env is operator-owned after the first deploy: keep any
#    keys added by hand, and only touch the allowed host when the deploy asked for it.
echo "==[3/5] environment file and ownership =="
install -D -m 0644 "$STAGE/deploy/judge.service" "$DIR/deploy/judge.service"
if [ ! -f "$DIR/deploy/judge.env" ]; then
  install -D -m 0644 "$ENV_SRC" "$DIR/deploy/judge.env"
elif [ "$MODE" = "--set-host" ]; then
  host="$(sed -n 's/^ACM_ALLOWED_HOSTS=//p' "$ENV_SRC" | head -n 1)"
  sed -i "s/^ACM_ALLOWED_HOSTS=.*/ACM_ALLOWED_HOSTS=$host/" "$DIR/deploy/judge.env"
fi
rm -rf "$STAGE"
# Code stays root-owned: submissions run as the service user and must not be able to rewrite the
# server binaries. Only data/ belongs to judge.
chown root:root "$DIR"
chown -R root:root "$DIR/artifacts" "$DIR/web" "$DIR/toolkit" "$DIR/deploy"
install -d -o judge -g judge "$DIR/data"
[ "$(stat -c '%U:%G' "$DIR/data")" = "judge:judge" ] || chown -R judge:judge "$DIR/data"
chmod 0750 "$DIR/data"

# 4) Unit file. Enabling is enough here; the restart below loads the new code on every deploy.
echo "==[4/5] systemd unit =="
install -D -m 0644 "$UNIT" /etc/systemd/system/judge.service
systemctl daemon-reload
systemctl enable judge >/dev/null 2>&1 || true

# 5) Restart and wait for health. The check covers the API and the frontend, so a bundle with the
#    wrong SPA layout fails here instead of leaving a server without pages.
echo "==[5/5] restarting judge and waiting for health =="
systemctl restart judge
healthy=0
for ((i = 0; i < 30; i++)); do
  if systemctl is-active --quiet judge && curl -fsS -o /dev/null "$BASE/healthz" && curl -fsS -o /dev/null "$BASE/"; then
    healthy=1; break
  fi
  sleep 1
done
if [ "$healthy" != 1 ]; then
  echo "!! judge did not become healthy within 30 s. Last service log lines:"
  journalctl -u judge -n 40 --no-pager || true
  systemctl stop judge >/dev/null 2>&1 || true
  rollback
  exit 1
fi
rm -rf "$PREV"

# Optional end-to-end probe through nginx (port 80) with the allowed Host. A warning here means
# the service is fine but the site is not reachable from the public Internet.
host="$(sed -n 's/^ACM_ALLOWED_HOSTS=//p' "$DIR/deploy/judge.env" | head -n 1)"
if command -v nginx >/dev/null 2>&1 && [ -n "$host" ]; then
  if ! curl -fsS -o /dev/null -H "Host: $host" http://127.0.0.1/healthz; then
    echo "WARN: http://$host/ through nginx did not answer; check 'systemctl status nginx' and ACM_ALLOWED_HOSTS in $DIR/deploy/judge.env"
  fi
fi
echo "Install OK: $DIR (code root-owned, data/ judge-owned)."
