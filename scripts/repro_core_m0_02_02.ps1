param(
    [string]$RepositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path,
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '..\artifacts\verification\m0-02-02-repro'),
    [switch]$SkipFullUiRegression
)

$ErrorActionPreference = 'Stop'
$RepositoryRoot = (Resolve-Path $RepositoryRoot).Path
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null

function Invoke-Logged([string]$Name, [string]$Project, [string[]]$Arguments) {
    $log = Join-Path $OutputDirectory ($Name + '.log')
    Write-Host "RUN ${Name}: dotnet run --project $Project $($Arguments -join ' ')"
    Push-Location $RepositoryRoot
    try {
        & dotnet run --project $Project @Arguments 2>&1 | Tee-Object -FilePath $log
        if ($LASTEXITCODE -ne 0) { throw "$Name failed with exit code $LASTEXITCODE; see $log" }
    }
    finally { Pop-Location }
}

Push-Location $RepositoryRoot
try {
    $buildLog = Join-Path $OutputDirectory 'release-build.log'
    Write-Host 'RUN Release solution build'
    & dotnet build ScheduleDesk.sln -c Release 2>&1 | Tee-Object -FilePath $buildLog
    if ($LASTEXITCODE -ne 0) { throw "Release build failed; see $buildLog" }
}
finally { Pop-Location }

Invoke-Logged 'core-tests' 'tests/ScheduleDesk.Scheduling.Tests/ScheduleDesk.Scheduling.Tests.csproj' @('-c','Release','--no-build')
Invoke-Logged 'sqlite-tests' 'tests/ScheduleDesk.Persistence.Tests/ScheduleDesk.Persistence.Tests.csproj' @('-c','Release','--no-build','--','--output',(Join-Path $OutputDirectory 'sqlite'))
Push-Location $RepositoryRoot
try {
    $goldenLog = Join-Path $OutputDirectory 'golden-reconciliation.log'
    & python scripts/compare_persisted_golden_results.py --repository-root $RepositoryRoot --results-dir (Join-Path $OutputDirectory 'sqlite') --output (Join-Path $OutputDirectory 'golden-reconciliation.json') 2>&1 | Tee-Object -FilePath $goldenLog
    if ($LASTEXITCODE -ne 0) { throw "Frozen Golden persisted Result comparison failed; see $goldenLog" }
}
finally { Pop-Location }
Invoke-Logged 'cpm-adapter-tests' 'tests/ScheduleDesk.CpmDemo.Tests/ScheduleDesk.CpmDemo.Tests.csproj' @('-c','Release','--no-build')
Invoke-Logged 'snapshot-browser-wpf' 'tests/ScheduleDesk.Tests/ScheduleDesk.Tests.csproj' @('-c','Release','--no-build','--',(Join-Path $OutputDirectory 'browser'),'--snapshot-browser-only')
Invoke-Logged 'window-startup-wpf' 'tests/ScheduleDesk.Tests/ScheduleDesk.Tests.csproj' @('-c','Release','--no-build','--',(Join-Path $OutputDirectory 'window-startup'),'--window-startup')
if (-not $SkipFullUiRegression) {
    Invoke-Logged 'full-ui-regression' 'tests/ScheduleDesk.Tests/ScheduleDesk.Tests.csproj' @('-c','Release','--no-build','--',(Join-Path $OutputDirectory 'ui-regression'),'--no-capture')
}

Write-Host "PASS All requested CORE-M0-02-02 suites completed. Logs: $OutputDirectory"
