$ErrorActionPreference = 'Stop'

$runtimePython = Join-Path $PSScriptRoot '.venv\Scripts\python.exe'
if (Test-Path -LiteralPath $runtimePython) {
    $runtimeScripts = Split-Path -Parent $runtimePython
    $env:Path = "$runtimeScripts;$env:Path"
} else {
    $runtimePython = 'python'
}

$runtimeHost = if ($env:VOICE_RUNTIME_HOST) { $env:VOICE_RUNTIME_HOST } else { '127.0.0.1' }
$runtimePort = if ($env:VOICE_RUNTIME_PORT) { $env:VOICE_RUNTIME_PORT } else { '8766' }

& $runtimePython -m uvicorn app:app --host $runtimeHost --port $runtimePort
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}
