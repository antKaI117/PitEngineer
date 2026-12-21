$ErrorActionPreference = 'Stop'

$target = Join-Path $PSScriptRoot 'models\multilingual-e5-small'
New-Item -ItemType Directory -Force -Path $target | Out-Null

$files = @(
    @{
        Name = 'model_quantized.onnx'
        Url = 'https://huggingface.co/Xenova/multilingual-e5-small/resolve/761b726dd34fb83930e26aab4e9ac3899aa1fa78/onnx/model_quantized.onnx?download=true'
        Sha256 = 'F80102D3F2A1229F387D3C81909990D8945513E347B0EAB049F7DE3C6F98C193'
    },
    @{
        Name = 'tokenizer.json'
        Url = 'https://huggingface.co/Xenova/multilingual-e5-small/resolve/761b726dd34fb83930e26aab4e9ac3899aa1fa78/tokenizer.json?download=true'
        Sha256 = '0B44A9D7B51C3C62626640CDA0E2C2F70FDACDC25BBBD68038369D14EBDF4C39'
    },
    @{
        Name = 'config.json'
        Url = 'https://huggingface.co/Xenova/multilingual-e5-small/resolve/761b726dd34fb83930e26aab4e9ac3899aa1fa78/config.json?download=true'
        Sha256 = 'CB99455288675345E1A4F411438D5D0ADBBA5FBD3A67EA4FB03C015433B996C1'
    }
)

foreach ($file in $files) {
    $destination = Join-Path $target $file.Name
    if (!(Test-Path -LiteralPath $destination) -or
        (Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash -ne $file.Sha256) {
        Write-Host "Downloading $($file.Name)..."
        Invoke-WebRequest -Uri $file.Url -OutFile $destination
    }
    $actual = (Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash
    if ($actual -ne $file.Sha256) {
        throw "Checksum verification failed for $($file.Name)."
    }
}

Write-Host "Semantic intent model ready at $target"
