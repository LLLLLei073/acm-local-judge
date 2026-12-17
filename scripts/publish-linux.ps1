# Cross-publish the judge server + worker for linux-x64 and pack a VPS deploy bundle.
# Output: artifacts/vps-bundle.tar.gz  (artifacts/server, artifacts/worker, web/dist, toolkit, deploy)
# NOTE: kept pure ASCII on purpose (PowerShell 5.1 mis-reads BOM-less UTF-8 Chinese .ps1 files).
$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot -Parent)

# Prefer the user-dir SDK when the machine-wide dotnet.exe only carries runtimes
# (dotnet-install.sh default location: %USERPROFILE%\.dotnet\sdk).
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'dotnet not found on PATH' }
if (-not (& dotnet --list-sdks 2>$null)) {
    if (Test-Path "$env:USERPROFILE\.dotnet\sdk") {
        $env:PATH = "$env:USERPROFILE\.dotnet;$env:PATH"
        Write-Host 'Using the user-dir SDK in %USERPROFILE%\.dotnet.'
    } else {
        throw 'No .NET SDK found (install the .NET 10 SDK or dotnet-install into %USERPROFILE%\.dotnet).'
    }
}

# 1) Server-side publishes. Framework-dependent, RID-specific: ships runtimes/linux-x64
#    native assets (e.g. libe_sqlite3.so) but expects the ASP.NET Core runtime on the VPS.
New-Item -ItemType Directory -Force -Path artifacts/vps-bundle | Out-Null
Remove-Item -Recurse -Force artifacts/vps-bundle/* -ErrorAction SilentlyContinue

dotnet publish src/Judge.Worker/Judge.Worker.csproj -c Release -r linux-x64 --self-contained false -o artifacts/vps-bundle/artifacts/worker
if ($LASTEXITCODE -ne 0) { throw 'Worker linux-x64 publish failed' }
dotnet publish src/Judge.Server/Judge.Server.csproj -c Release -r linux-x64 --self-contained false -o artifacts/vps-bundle/artifacts/server
if ($LASTEXITCODE -ne 0) { throw 'Server linux-x64 publish failed' }

# 2) Frontend. Reuse web/dist when pnpm is unavailable (CI/second machine scenarios).
Push-Location web
try {
    if (Get-Command pnpm -ErrorAction SilentlyContinue) {
        pnpm install --frozen-lockfile
        if ($LASTEXITCODE -ne 0) { throw 'pnpm install failed' }
        # esbuild unlinks its own temp files during render; on machines where a security
        # scanner denies that under the user %TEMP%, redirect the build temp elsewhere.
        $buildTmp = Join-Path (Get-Location) 'node_modules\.build-tmp'
        New-Item -ItemType Directory -Force -Path $buildTmp | Out-Null
        $env:TMP = $buildTmp; $env:TEMP = $buildTmp
        pnpm build
        if ($LASTEXITCODE -ne 0) { throw 'Frontend build failed' }
    } elseif (Test-Path dist/index.html) {
        Write-Host 'pnpm not found; reusing existing web/dist.'
    } else {
        throw 'pnpm not found and web/dist is missing; install Node 22+ with pnpm 11 first.'
    }
} finally { Pop-Location }

# 3) The server serves the SPA from <content-root>/web/dist (Program.cs WebRootPath; systemd
#    WorkingDirectory=/opt/acm-judge), so the bundle must keep the web/dist layout.
New-Item -ItemType Directory -Force -Path artifacts/vps-bundle/web | Out-Null
Copy-Item -Recurse -Force web/dist artifacts/vps-bundle/web

# 4) Judging toolkit (testlib.h etc., used by checker/interactor compilation) and unit files.
Copy-Item -Recurse -Force toolkit artifacts/vps-bundle/toolkit
New-Item -ItemType Directory -Force -Path artifacts/vps-bundle/deploy | Out-Null
Copy-Item -Force deploy/judge.service artifacts/vps-bundle/deploy/judge.service

# 5) Pack. tar.exe ships with Windows 10+; keep top-level entries stable for idempotent extract.
Remove-Item -Force artifacts/vps-bundle.tar.gz -ErrorAction SilentlyContinue
tar -czf artifacts/vps-bundle.tar.gz -C artifacts/vps-bundle .
if ($LASTEXITCODE -ne 0) { throw 'Packing the bundle failed' }

$size = [math]::Round((Get-Item artifacts/vps-bundle.tar.gz).Length / 1MB, 1)
Write-Host "Bundle ready: artifacts/vps-bundle.tar.gz ($size MB)"
