$ErrorActionPreference = 'Stop'

$virtualEnvironment = Join-Path $PSScriptRoot '.venv'
if (-not (Test-Path -LiteralPath $virtualEnvironment)) {
    python -m venv $virtualEnvironment
}

$runtimePython = Join-Path $virtualEnvironment 'Scripts\python.exe'
& $runtimePython -m pip install --upgrade pip
& $runtimePython -m pip install -r (Join-Path $PSScriptRoot 'requirements.txt')

Write-Host 'Local voice dependencies installed.'
Write-Host 'For streaming Chinese + English STT, run .\download-sherpa-model.ps1, then select Sherpa ONNX in the app.'
Write-Host 'Configure Piper voice model paths in the app.'
