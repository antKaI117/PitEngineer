param(
    [string]$Revision = "150c8107ad03af621afec83712e96109cf2a3a93"
)

$ErrorActionPreference = "Stop"
$repositoryRoot = Split-Path -Parent $PSScriptRoot
$sourceUrl = "https://gitlab.com/mr_belowski/CrewChiefV4/-/raw/$Revision/CrewChiefV4/trackLandmarksData.json"
$destination = Join-Path $repositoryRoot "src\RaceEngineer.Core\Data\iracing-track-landmarks.json"
$temporarySource = Join-Path ([System.IO.Path]::GetTempPath()) "crew-chief-track-landmarks-$Revision.json"

Invoke-WebRequest -Uri $sourceUrl -OutFile $temporarySource
$source = Get-Content -LiteralPath $temporarySource -Raw | ConvertFrom-Json
$tracks = @($source.trackLandmarksData |
    Where-Object { -not [string]::IsNullOrWhiteSpace($_.irTrackName) -and $_.trackLandmarks.Count -gt 0 } |
    ForEach-Object {
        [pscustomobject][ordered]@{
            trackCode = $_.irTrackName
            approximateTrackLengthMeters = $_.approximateTrackLength
            landmarks = @($_.trackLandmarks | ForEach-Object {
                [pscustomobject][ordered]@{
                    name = $_.landmarkNames[0]
                    aliases = @($_.landmarkNames | Select-Object -Skip 1)
                    startMeters = $_.distanceRoundLapStart
                    endMeters = $_.distanceRoundLapEnd
                    commonOvertakingSpot = [bool]$_.isCommonOvertakingSpot
                }
            })
        }
    } | Sort-Object trackCode)

$duplicates = @($tracks | Group-Object { $_.trackCode } | Where-Object Count -gt 1)
if ($duplicates.Count -gt 0) {
    throw "Duplicate iRacing track codes in Crew Chief data: $(($duplicates | ForEach-Object Name) -join ', ')"
}

$output = [ordered]@{
    schemaVersion = "1.0"
    source = "CrewChiefV4 trackLandmarksData.json"
    sourceRevision = $Revision
    sourceUrl = $sourceUrl
    license = "MIT"
    tracks = $tracks
}

$directory = Split-Path -Parent $destination
New-Item -ItemType Directory -Path $directory -Force | Out-Null
$json = $output | ConvertTo-Json -Depth 8
[System.IO.File]::WriteAllText($destination, $json + [Environment]::NewLine, [System.Text.UTF8Encoding]::new($false))
Remove-Item -LiteralPath $temporarySource -Force
Write-Host "Imported $($tracks.Count) iRacing track layouts to $destination"
