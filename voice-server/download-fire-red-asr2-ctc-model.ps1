$ErrorActionPreference = 'Stop'

$modelName = 'sherpa-onnx-fire-red-asr2-ctc-zh_en-int8-2026-02-25'
$archiveName = "$modelName.tar.bz2"
$expectedSha256 = '1da8b737ecc5e29f36759a4460c754863e7c919a4ba325aea187331fbfc83274'
$downloadUrl = "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/$archiveName"
$modelsDirectory = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'iRacingRaceEngineer\models'
$modelDirectory = Join-Path $modelsDirectory $modelName
$temporaryDirectory = Join-Path ([IO.Path]::GetTempPath()) ('race-engineer-fire-red-' + [Guid]::NewGuid().ToString('N'))
$archivePath = Join-Path $temporaryDirectory $archiveName

if (Test-Path -LiteralPath (Join-Path $modelDirectory 'model.int8.onnx')) {
    Write-Output "FireRedASR2 CTC INT8 already installed: $modelDirectory"
    exit 0
}

New-Item -ItemType Directory -Path $temporaryDirectory -Force | Out-Null
New-Item -ItemType Directory -Path $modelsDirectory -Force | Out-Null
try {
    Invoke-WebRequest -UseBasicParsing -Uri $downloadUrl -OutFile $archivePath
    $archiveSha256 = (Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($archiveSha256 -ne $expectedSha256) {
        throw "FireRedASR2 CTC model checksum mismatch. Expected $expectedSha256, received $archiveSha256."
    }
    & tar.exe -xjf $archivePath -C $modelsDirectory
    if ($LASTEXITCODE -ne 0 -or
        -not (Test-Path -LiteralPath (Join-Path $modelDirectory 'model.int8.onnx')) -or
        -not (Test-Path -LiteralPath (Join-Path $modelDirectory 'tokens.txt'))) {
        throw 'FireRedASR2 CTC model extraction failed.'
    }
    Write-Output "FireRedASR2 CTC INT8 installed: $modelDirectory"
}
finally {
    Remove-Item -LiteralPath $temporaryDirectory -Recurse -Force -ErrorAction SilentlyContinue
}
