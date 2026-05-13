param(
    [int]$Port = 50051,
    [string]$PythonExe = ""
)

$ErrorActionPreference = "Stop"
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$backendRoot = Resolve-Path (Join-Path $scriptDir "..")

if ([string]::IsNullOrWhiteSpace($PythonExe)) {
    $pythonCandidates = @(
        (Join-Path $backendRoot ".venv\Scripts\python.exe"),
        (Join-Path $backendRoot "env\.venv\Scripts\python.exe"),
        (Join-Path $backendRoot "venv\Scripts\python.exe")
    )
    $PythonExe = "python"
    foreach ($candidate in $pythonCandidates) {
        if (Test-Path $candidate) {
            $PythonExe = $candidate
            break
        }
    }
}

$entrypoint = Join-Path $backendRoot "server\__main__.py"
if (-not (Test-Path $entrypoint)) {
    throw "Backend entrypoint not found: $entrypoint"
}

Set-Location $backendRoot
$env:MOTIONGEN_BACKEND_PORT = "$Port"
Write-Host "[MotionGen] Starting backend with $PythonExe on port $Port"
& $PythonExe -m server
