$ErrorActionPreference = 'Stop'

$modelName = 'sherpa-onnx-x-asr-480ms-streaming-zipformer-transducer-zh-en-punct-int8-2026-06-05'
$archiveName = "$modelName.tar.bz2"
$expectedSha256 = 'fa5f63d618e5a01526e275a358bb7772e403f84808a4769fba52cffd8160bf74'
$modelsDirectory = Join-Path $PSScriptRoot 'models'
$modelDirectory = Join-Path $modelsDirectory $modelName
$archivePath = Join-Path $modelsDirectory $archiveName
$downloadUrl = "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/$archiveName"

if (Test-Path -LiteralPath $modelDirectory) {
    Write-Output "Sherpa model already installed: $modelDirectory"
    exit 0
}

New-Item -ItemType Directory -Path $modelsDirectory -Force | Out-Null
try {
    Invoke-WebRequest -UseBasicParsing -Uri $downloadUrl -OutFile $archivePath
    $actualSha256 = (Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actualSha256 -ne $expectedSha256) {
        throw "Sherpa model checksum mismatch. Expected $expectedSha256, received $actualSha256."
    }
    & tar.exe -xjf $archivePath -C $modelsDirectory
    if ($LASTEXITCODE -ne 0) {
        $python = Join-Path $PSScriptRoot '.venv\Scripts\python.exe'
        if (-not (Test-Path -LiteralPath $python)) {
            throw 'Windows tar could not extract bzip2 and the local Python runtime was not found.'
        }
        & $python -m tarfile -e $archivePath $modelsDirectory
    }
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $modelDirectory)) {
        throw 'Sherpa model extraction failed.'
    }
    Write-Output "Sherpa model installed: $modelDirectory"
}
finally {
    Remove-Item -LiteralPath $archivePath -Force -ErrorAction SilentlyContinue
}
