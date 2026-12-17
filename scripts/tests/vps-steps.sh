#!/usr/bin/env bash
# Logic regression for the two steps of scripts/vps-setup.sh that cannot run on a development
# machine (they need root, nginx and the Internet): the nginx site step and the runtime download
# step. The step text is taken verbatim from vps-setup.sh, its absolute paths are pointed at a
# scratch directory, and nginx / systemctl / curl / sleep / ln are replaced by printing stubs.
# What this does NOT check: the nginx configuration itself (no nginx here) and anything that only
# happens on a real server. That is what scripts/verify-vps.ps1 is for, after deploy-vps.ps1.
# Usage: bash scripts/tests/vps-steps.sh     (no root needed; also runs in Git Bash on Windows)
set -uo pipefail
cd "$(dirname "$0")/../.." || exit 1

src=scripts/vps-setup.sh
[ -f "$src" ] || { echo "FAIL: $src not found"; exit 1; }
work=artifacts/tmp/vps-steps-$$
mkdir -p "$work" && work="$(cd "$work" && pwd -P)" || { echo "FAIL: cannot create $work"; exit 1; }
trap 'rm -rf "$work"' EXIT
# Git Bash cannot create real symlinks (ln -s degrades to a copy), so there only the presence of
# the enabled entry is asserted.
case "$(uname -s)" in MINGW*|MSYS*) git_bash=1 ;; *) git_bash=0 ;; esac

passed=0
failed=0
check() {   # check <description> <bash expression>
  if eval "$2"; then passed=$((passed + 1)); echo "ok   $1"
  else failed=$((failed + 1)); echo "FAIL $1"; fi
}
lines() { echo $(( $(wc -l < "$1") )); }

# ----------------------------------------------------------------------------------------------
# nginx site step
# ----------------------------------------------------------------------------------------------
site_step=$(awk '/^site=\/etc\/nginx\/sites-available\/acm-judge$/{f=1} f{print} /^systemctl reload nginx/{exit}' "$src")
[ -n "$site_step" ] || { echo "FAIL: nginx step not found in $src"; exit 1; }
nginx_step() {   # nginx_step <scratch dir>  -> prints what the stubs were asked to do
  local dir="$1" step="$site_step"
  step=${step//\/etc\/nginx\/sites-available/$dir/sites-available}
  step=${step//\/etc\/nginx\/sites-enabled/$dir/sites-enabled}
  nginx() { echo "[stub] nginx $*"; }
  systemctl() { echo "[stub] systemctl $*"; }
  eval "$step"
}

dir="$work/nginx"
mkdir -p "$dir/sites-available" "$dir/sites-enabled"
site="$dir/sites-available/acm-judge"
echo "--- nginx step: fresh server, stock default site present"
touch "$dir/sites-enabled/default"
nginx_step "$dir" > "$dir/run1.log"
check "site file written" '[ -f "$site" ]'
check "stock default site disabled" '[ ! -e "$dir/sites-enabled/default" ]'
if [ "$git_bash" = 1 ]; then
  check "site enabled (entry present; Git Bash cannot create real symlinks)" '[ -e "$dir/sites-enabled/acm-judge" ]'
else
  check "site enabled by symlink" '[ -L "$dir/sites-enabled/acm-judge" ] && [ "$(readlink "$dir/sites-enabled/acm-judge")" = "$site" ]'
fi
for needle in 'listen 80 default_server;' 'client_max_body_size 90m;' 'proxy_pass http://127.0.0.1:27123;' \
  'proxy_set_header Host $host;' 'proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;' \
  'proxy_set_header X-Forwarded-Proto $scheme;' 'proxy_set_header Connection "";' \
  'proxy_buffering off;' 'proxy_read_timeout 3600s;'; do
  check "config has: $needle" "grep -qF '$needle' \"\$site\""
done
check "nginx variables in the site file stay literal (\$host is not expanded)" 'grep -qF "Host \$host;" "$site"'
check "the config is tested with nginx -t" 'grep -qF "[stub] nginx -t" "$dir/run1.log"'
check "nginx is reloaded" 'grep -qF "[stub] systemctl reload nginx" "$dir/run1.log"'

echo "--- nginx step: re-deploy on an unchanged server"
before=$(md5sum "$site" | cut -d" " -f1)
nginx_step "$dir" > "$dir/run2.log"
check "site file unchanged" '[ "$(md5sum "$site" | cut -d" " -f1)" = "$before" ]'
check "enabled entry still there" '[ -e "$dir/sites-enabled/acm-judge" ]'

echo "--- nginx step: the operator added a certificate by hand, then deployed again"
printf '\n# operator: listen 443 ssl, certificate added by hand\n' >> "$site"
edited=$(md5sum "$site" | cut -d" " -f1)
nginx_step "$dir" > "$dir/run3.log"
check "operator edits survive the deploy" '[ "$(md5sum "$site" | cut -d" " -f1)" = "$edited" ]'
check "the step says it kept the file" 'grep -qF "exists; kept as is" "$dir/run3.log"'

# ----------------------------------------------------------------------------------------------
# ASP.NET Core runtime download step
# ----------------------------------------------------------------------------------------------
runtime_step=$(awk '/^  installer=\/tmp\/dotnet-install\.sh$/{f=1} f{print} /^  rm -f "\$installer"$/{exit}' "$src")
[ -n "$runtime_step" ] || { echo "FAIL: runtime step not found in $src"; exit 1; }
runtime_step=${runtime_step//\/tmp\/dotnet-install.sh/@WORK@/dotnet-install.sh}
runtime_run() {   # runtime_run <scratch dir> <curl failures before the first success> <installer exit code>
  local dir="$1" curl_fail_times="$2" installer_exit="$3" step="$runtime_step"
  step=${step//@WORK@/$dir}
  # A fake dotnet-install.sh: records its arguments, exits as the case needs.
  printf '#!/usr/bin/env bash\necho "installer $*" >> "%s/installer.log"\nexit %s\n' "$dir" "$installer_exit" > "$dir/dotnet-install.sh"
  curl() {
    echo "curl $*" >> "$dir/curl.log"
    [ "$(lines "$dir/curl.log")" -gt "$curl_fail_times" ]
  }
  sleep() { echo "sleep $*" >> "$dir/sleep.log"; }
  ln() { echo "ln $*" >> "$dir/ln.log"; }
  (eval "$step") > "$dir/out.log" 2>&1
}
count() { [ -f "$2" ] && lines "$2" || echo 0; }

for case_ in ok flaky download-fail installer-fail; do
  case "$case_" in
    ok)             curl_fail_times=0;  installer_exit=0; want_exit=0; want_curl=1; want_installer=1 ;;
    flaky)          curl_fail_times=2;  installer_exit=0; want_exit=0; want_curl=3; want_installer=1 ;;
    download-fail)  curl_fail_times=99; installer_exit=0; want_exit=1; want_curl=3; want_installer=0 ;;
    installer-fail) curl_fail_times=0;  installer_exit=1; want_exit=1; want_curl=1; want_installer=1 ;;
  esac
  dir="$work/$case_"
  mkdir -p "$dir"
  echo "--- runtime step: $case_"
  runtime_run "$dir" "$curl_fail_times" "$installer_exit"
  code=$?
  check "exits with $want_exit" '[ "$code" = "$want_exit" ]'
  check "curl called $want_curl time(s)" '[ "$(count x "$dir/curl.log")" = "$want_curl" ]'
  check "installer ran $want_installer time(s)" '[ "$(count x "$dir/installer.log")" = "$want_installer" ]'
  if [ "$(count x "$dir/curl.log")" -gt 0 ]; then
    check "the download is bounded (connect 15 s, total 120 s) and follows the redirect" 'grep -qF -- "--connect-timeout 15 --max-time 120 https://dot.net/v1/dotnet-install.sh" "$dir/curl.log"'
    check "an HTTP error is a failure, not an installer file (-f)" 'grep -qF -- "-fsSL" "$dir/curl.log"'
  fi
  if [ "$(count x "$dir/installer.log")" -gt 0 ]; then
    check "the installer gets runtime, channel and target directory" 'grep -qF -- "--runtime aspnetcore --channel 10.0 --install-dir /usr/share/dotnet" "$dir/installer.log"'
  fi
  case "$case_" in
    flaky)          check "waits between attempts" '[ "$(count x "$dir/sleep.log")" = 2 ]' ;;
    download-fail)  check "stops after 3 attempts" '[ "$(count x "$dir/sleep.log")" = 2 ]'
                    check "says what to do next" 'grep -qF "could not download dotnet-install.sh" "$dir/out.log" && grep -qF "re-run deploy-vps.ps1" "$dir/out.log"' ;;
    installer-fail) check "says the runtime download did not finish and that a re-run is safe" 'grep -qF "runtime download did not finish" "$dir/out.log" && grep -qF "It is safe to re-run deploy-vps.ps1" "$dir/out.log"' ;;
  esac
done

echo "--------------------------------------------------------------------------------"
if [ "$failed" = 0 ]; then echo "ALL $passed PASSED"; else echo "$failed FAILED, $passed passed"; exit 1; fi
