$ErrorActionPreference = 'Stop'

$modelName = 'sherpa-onnx-sense-voice-zh-en-ja-ko-yue-int8-2025-09-09'
$archiveName = "$modelName.tar.bz2"
$expectedSha256 = '7305f7905bfcf77fa0b39388a313f3da35c68d971661a65475b56fb2162c8e63'
$modelsDirectory = Join-Path $PSScriptRoot 'models'
$modelDirectory = Join-Path $modelsDirectory $modelName
$archivePath = Join-Path $modelsDirectory $archiveName
$downloadUrl = "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/$archiveName"

if (Test-Path -LiteralPath $modelDirectory) {
    Write-Output "SenseVoiceSmall INT8 already installed: $modelDirectory"
    exit 0
}

New-Item -ItemType Directory -Path $modelsDirectory -Force | Out-Null
try {
    Invoke-WebRequest -UseBasicParsing -Uri $downloadUrl -OutFile $archivePath
    $actualSha256 = (Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actualSha256 -ne $expectedSha256) {
        throw "SenseVoice model checksum mismatch. Expected $expectedSha256, received $actualSha256."
    }
    & tar.exe -xjf $archivePath -C $modelsDirectory
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $modelDirectory)) {
        throw 'SenseVoice model extraction failed.'
    }
    Write-Output "SenseVoiceSmall INT8 installed: $modelDirectory"
}
finally {
    Remove-Item -LiteralPath $archivePath -Force -ErrorAction SilentlyContinue
}
