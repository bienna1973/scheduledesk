$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
Set-Location -LiteralPath $repoRoot
$evidence = Join-Path $repoRoot 'artifacts/verification/m0-02-01-repro'
New-Item -ItemType Directory -Path $evidence -Force | Out-Null

function Invoke-Logged([string]$Name, [string]$File, [scriptblock]$Command) {
    Write-Host "=== $Name ==="
    & $Command 2>&1 | Tee-Object -FilePath (Join-Path $evidence $File)
    if ($LASTEXITCODE -ne 0) { throw "$Name failed with exit code $LASTEXITCODE" }
}

Invoke-Logged 'Restore' 'restore.log' { dotnet restore ScheduleDesk.sln }
Invoke-Logged 'Package vulnerability audit' 'package-audit.log' { dotnet list ScheduleDesk.sln package --vulnerable --include-transitive }
Invoke-Logged 'Windows Release build' 'release-build.log' { dotnet build ScheduleDesk.sln -c Release --no-restore }
Invoke-Logged 'Scheduling core regression' 'scheduling-tests.log' { dotnet run --project tests/ScheduleDesk.Scheduling.Tests/ScheduleDesk.Scheduling.Tests.csproj -c Release --no-build }
Invoke-Logged 'CPM demo adapter tests' 'demo-adapter-tests.log' { dotnet run --project tests/ScheduleDesk.CpmDemo.Tests/ScheduleDesk.CpmDemo.Tests.csproj -c Release --no-build }
Invoke-Logged 'SQLite persistence integration tests' 'persistence-tests.log' { dotnet run --project tests/ScheduleDesk.Persistence.Tests/ScheduleDesk.Persistence.Tests.csproj -c Release --no-build -- --output (Join-Path $evidence 'results') }
Invoke-Logged 'Native WPF/UI regression (captures disabled)' 'ui-regression.log' { dotnet run --project tests/ScheduleDesk.Tests/ScheduleDesk.Tests.csproj -c Release --no-build -- (Join-Path $evidence 'ui-regression') --no-capture }
Write-Host "PASS: all reproduction commands completed. Logs: $evidence"
