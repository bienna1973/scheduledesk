param([string]$DotnetPath='dotnet')
$ErrorActionPreference='Stop'
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    New-Item -ItemType Directory -Path artifacts/verification/ui01 -Force | Out-Null
    & $DotnetPath build ScheduleDesk.sln -c Release -v minimal 2>&1 | Tee-Object artifacts/verification/ui01/release-build.log
    if($LASTEXITCODE -ne 0){throw 'Release build failed'}
    & $DotnetPath run --project tests/ScheduleDesk.Tests -c Release --no-build -- artifacts/verification/ui01
    if($LASTEXITCODE -ne 0){throw 'Native UI tests failed'}
    & $DotnetPath publish src/ScheduleDesk.Desktop -c Release -r win-x64 --self-contained true -o artifacts/publish/UI01-win-x64 2>&1 | Tee-Object artifacts/verification/ui01/publish.log
    if($LASTEXITCODE -ne 0){throw 'Publish failed'}
} finally {Pop-Location}

