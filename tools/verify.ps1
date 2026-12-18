[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$SkipBuild,
    [switch]$Full,
    [switch]$Idle,
    [string]$E2EFilter = ''
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    if (-not $SkipBuild) {
        & dotnet build OpenPixel.csproj -c $Configuration -v:minimal
        if ($LASTEXITCODE -ne 0) { throw "Build failed with exit code $LASTEXITCODE" }
    }

    $exe = Join-Path $root 'OpenPixel.exe'
    if ($Configuration -eq 'Debug' -or -not (Test-Path $exe)) {
        $candidate = Join-Path $root "bin\$Configuration\net10.0-windows10.0.19041.0\OpenPixel.exe"
        if (Test-Path $candidate) { $exe = $candidate }
    }
    if (-not (Test-Path $exe)) { throw "OpenPixel.exe not found. Build first." }

    $logDir = Join-Path $root '.tmp'
    New-Item -ItemType Directory -Force -Path $logDir | Out-Null

    function Invoke-Check([string]$Name, [string[]]$CliArgs) {
        $log = Join-Path $logDir "$Name.log"
        $errLog = "$log.err"
        $p = Start-Process -FilePath $exe -ArgumentList $CliArgs -Wait -NoNewWindow -PassThru `
            -RedirectStandardOutput $log -RedirectStandardError $errLog
        Get-Content $log -Tail 4 -ErrorAction SilentlyContinue | ForEach-Object { Write-Host $_ }
        if ($p.ExitCode -ne 0) {
            if (Test-Path $errLog) { Get-Content $errLog -Tail 10 | ForEach-Object { Write-Host $_ } }
            throw "$Name failed (exit $($p.ExitCode)). See $log"
        }
        Write-Host "[ok] $Name"
    }

    # Fast, deterministic gates (no windows, clipboard, network or settings changes).
    Invoke-Check 'unit-test' @('--unit-test')
    Invoke-Check 'qr-test' @('--qr-test')

    if ($Full) {
        Invoke-Check 'self-test' @('--self-test')
        Invoke-Check 'modal-test' @('--modal-test')
    }

    if ($Idle) {
        foreach ($mode in @('closed', 'openstill', 'open')) {
            Invoke-Check "idle-$mode" @('--idle-test', '5', $mode)
        }
    }

    if ($E2EFilter) {
        if (-not $env:OPENPIXEL_E2E_ALLOW_KILL) {
            Write-Warning 'E2E tests need OpenPixel closed, or OPENPIXEL_E2E_ALLOW_KILL=1 to allow terminating it.'
        }
        & dotnet test tests\OpenPixel.E2E.Tests.csproj -c $Configuration --filter $E2EFilter -v:minimal
        if ($LASTEXITCODE -ne 0) { throw "E2E tests failed with exit code $LASTEXITCODE" }
    }

    Write-Host "Verification passed ($Configuration)."
}
finally {
    Pop-Location
}
