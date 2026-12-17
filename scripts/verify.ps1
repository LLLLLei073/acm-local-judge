$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot -Parent)
# Frontend first: the server serves the SPA from web/dist and the deploy bundle packs it,
# so the UI and package checks below need a fresh build.
Push-Location web
try {
    pnpm install --frozen-lockfile
    if ($LASTEXITCODE -ne 0) { throw 'Frontend dependency install failed' }
    pnpm test
    if ($LASTEXITCODE -ne 0) { throw 'Frontend behavior verification failed' }
    pnpm build
    if ($LASTEXITCODE -ne 0) { throw 'Frontend build failed' }
} finally { Pop-Location }
dotnet publish src/Judge.Server/Judge.Server.csproj -c Release -o artifacts/server
if ($LASTEXITCODE -ne 0) { throw 'Backend build failed' }
dotnet publish src/Judge.Worker/Judge.Worker.csproj -c Release -o artifacts/worker
if ($LASTEXITCODE -ne 0) { throw 'Worker build failed' }
dotnet run --project tests/Judge.Smoke/Judge.Smoke.csproj -c Release
if ($LASTEXITCODE -ne 0) { throw 'Native judge verification failed' }
dotnet run --project tests/Judge.MultiprocessTests/Judge.MultiprocessTests.csproj -c Release
if ($LASTEXITCODE -ne 0) { throw 'Multiprocess relay verification failed' }
dotnet run --project tests/Judge.ApiTests/Judge.ApiTests.csproj -c Release
if ($LASTEXITCODE -ne 0) { throw 'API verification failed' }
dotnet run --project tests/Judge.FlowTests/Judge.FlowTests.csproj -c Release
if ($LASTEXITCODE -ne 0) { throw 'Visual communication flow verification failed' }
# Housekeeping must never turn a green run into a failed one: a lingering handle on an old
# evidence folder is only worth a warning.
try {
    # Every suite leaves a timestamped evidence folder (artifacts/<suite>-<timestamp>); keep the newest 5.
    foreach ($suite in @('api', 'smoke', 'multiprocess', 'flow')) {
        Get-ChildItem artifacts -Directory -Filter "$suite-*" |
            Sort-Object Name -Descending | Select-Object -Skip 5 | Remove-Item -Recurse -Force
    }
    # Build tools drop random temp folders under artifacts/tmp when TEMP points there; drop the empty ones.
    if (Test-Path artifacts\tmp) {
        Get-ChildItem artifacts\tmp -Directory |
            Where-Object { -not (Get-ChildItem $_.FullName -Recurse -Force -File | Select-Object -First 1) } |
            Remove-Item -Recurse -Force
    }
} catch { Write-Warning "Evidence cleanup skipped: $($_.Exception.Message)" }
Write-Host 'ALL CHECKS PASSED'
