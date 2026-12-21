#requires -Version 7.0
[CmdletBinding()]
param(
    [ValidateSet('Smoke', 'AuditRecording', 'HistoricalReplay')]
    [string]$Mode = 'Smoke',
    [string]$RecordingPath,
    [string]$Day,
    [ValidateSet('en', 'zh-CN')]
    [string]$Language = 'zh-CN',
    [ValidateSet('None', 'Focused', 'Full')]
    [string]$PythonSuite = 'None',
    [ValidateRange(1, 3600)]
    [int]$TimeoutSeconds = 300,
    [switch]$PlanOnly
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$solution = Join-Path $repoRoot 'iRacingRaceEngineer.sln'
if (!(Test-Path -LiteralPath $solution)) { throw 'Run this script from its repository scripts directory.' }

# Validate data before starting a build. No credentials or user settings are read.
if ($Mode -eq 'AuditRecording') {
    if (!$RecordingPath) { throw 'AuditRecording requires -RecordingPath.' }
    $recording = if ([IO.Path]::IsPathRooted($RecordingPath)) { $RecordingPath } else { Join-Path $repoRoot $RecordingPath }
    $recording = (Resolve-Path -LiteralPath $recording).Path
    if (!(Test-Path -LiteralPath (Join-Path $recording 'manifest.json'))) { throw 'Recording manifest.json is missing.' }
    $segments = @(Get-ChildItem -LiteralPath $recording -Filter '*-strategy.jsonl.gz' -File)
    if (!$segments.Count) { throw 'Recording has no strategy segments.' }
    foreach ($segment in $segments) {
        $stream = [IO.File]::OpenRead($segment.FullName)
        try { $gzip = $stream.ReadByte() -eq 0x1f -and $stream.ReadByte() -eq 0x8b }
        finally { $stream.Dispose() }
        if (!$gzip) { throw "Not a gzip recording (possibly an unmaterialized Git LFS pointer): $($segment.Name)" }
    }
}
if ($Mode -eq 'HistoricalReplay') {
    $parsedDay = [datetime]::MinValue
    if (![datetime]::TryParseExact($Day, 'yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture,
            [Globalization.DateTimeStyles]::None, [ref]$parsedDay)) {
        throw 'HistoricalReplay requires -Day yyyy-MM-dd (the console filters a UTC calendar day).'
    }
    foreach ($item in @('stt-diagnostics.jsonl', 'traces.jsonl', 'model-exchanges.jsonl', 'telemetry-recordings')) {
        if (!(Test-Path -LiteralPath (Join-Path $repoRoot ".local-data/$item"))) { throw "Historical replay input is missing: $item" }
    }
}

$consoleArguments = switch ($Mode) {
    'AuditRecording' { @('--audit-recording', $recording) }
    'HistoricalReplay' { @('--replay-log-day', $Day, '--replay-language', $Language) }
    default { @() }
}
if ($PlanOnly) {
    [ordered]@{
        mode = $Mode; pythonSuite = $PythonSuite; invokesProvider = $false; startsApp = $false
        build = @('build', 'iRacingRaceEngineer.sln', '-warnaserror', '--no-restore', '-m:1', '-nodeReuse:false', '-p:OutDir=<unique-local-run>/build/')
        consoleArguments = @($consoleArguments); output = '.local-data/skill-runs/<unique-run>/run.json'
        note = 'No commands executed. Python Focused is a subset; HistoricalReplay is local transcript/telemetry replay, not live STT or Poe.'
    } | ConvertTo-Json -Depth 5
    exit 0
}

$runId = [datetime]::UtcNow.ToString('yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0, 8)
$runDirectory = Join-Path $repoRoot ".local-data/skill-runs/$runId"
$buildDirectory = Join-Path $runDirectory 'build'
[void][IO.Directory]::CreateDirectory($runDirectory)
$manifestPath = Join-Path $runDirectory 'run.json'
$checks = [Collections.Generic.List[object]]::new()
$oldRoot = $env:DOTNET_ROOT
$oldCliHome = $env:DOTNET_CLI_HOME
$env:DOTNET_CLI_HOME = Join-Path $repoRoot '.dotnet-cli-home'
$result = [ordered]@{
    schemaVersion = '1.0'; startedAtUtc = [datetime]::UtcNow.ToString('O'); mode = $Mode
    branch = $null; commit = $null; dirty = $null; sdk = $null; checks = $checks
    appArtifact = $null; consoleArtifact = $null; status = 'running'; notRun = @()
}

function Invoke-RecordedCheck {
    param([string]$Name, [string]$Executable, [string[]]$Arguments, [string]$WorkingDirectory)
    $logPath = Join-Path $runDirectory ((1 + $checks.Count).ToString('00') + '-' + $Name + '.log')
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $Executable
    $start.WorkingDirectory = $WorkingDirectory
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    foreach ($argument in $Arguments) { $start.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::new()
    $process.StartInfo = $start
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $exitCode = $null
    $status = 'failed'
    $output = ''
    $errors = ''
    try {
        if (!$process.Start()) { throw "Cannot start check: $Name" }
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if (!$process.WaitForExit($TimeoutSeconds * 1000)) {
            # Only terminate this newly spawned check process and its children.
            $process.Kill($true)
            $process.WaitForExit()
            $status = 'timed_out'
        } else {
            $exitCode = $process.ExitCode
            $status = if ($exitCode -eq 0) { 'passed' } else { 'failed' }
        }
        $output = $stdout.GetAwaiter().GetResult()
        $errors = $stderr.GetAwaiter().GetResult()
    } catch { $errors += $_.Exception.Message }
    finally { $process.Dispose(); $watch.Stop() }
    [IO.File]::WriteAllText($logPath, $output + [Environment]::NewLine + $errors, [Text.UTF8Encoding]::new($false))
    $checks.Add([ordered]@{ name = $Name; status = $status; exitCode = $exitCode
        elapsedMilliseconds = [math]::Round($watch.Elapsed.TotalMilliseconds, 1)
        log = [IO.Path]::GetRelativePath($repoRoot, $logPath) })
    Write-Host "$Name : $status ($exitCode)"
    return $status -eq 'passed'
}

Write-Host "Local check manifest: $manifestPath"
try {
    $gitCommand = Get-Command git -ErrorAction SilentlyContinue
    if ($gitCommand) {
        $result.branch = (& $gitCommand.Source -C $repoRoot branch --show-current).Trim()
        $result.commit = (& $gitCommand.Source -C $repoRoot rev-parse HEAD).Trim()
        $result.dirty = @(& $gitCommand.Source -C $repoRoot status --porcelain).Count -gt 0
    }
    $candidates = @((Join-Path $repoRoot '.dotnet/dotnet.exe'), (Join-Path $repoRoot '.dotnet-sdk/dotnet.exe'))
    $pathDotnet = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($pathDotnet) { $candidates += $pathDotnet.Source }
    $dotnet = $null
    foreach ($candidate in ($candidates | Select-Object -Unique)) {
        if (!(Test-Path -LiteralPath $candidate)) { continue }
        $env:DOTNET_ROOT = Split-Path -Parent $candidate
        $installedSdks = @(& $candidate --list-sdks 2>$null)
        if ($LASTEXITCODE -eq 0 -and $installedSdks.Count) { $dotnet = $candidate; break }
    }
    if (!$dotnet) { throw 'No .NET SDK found. A runtime-only dotnet installation cannot build the project.' }
    $result.sdk = $dotnet
    $built = Invoke-RecordedCheck 'build' $dotnet @('build', $solution, '-warnaserror', '--no-restore', '-m:1', '-nodeReuse:false', "-p:OutDir=$buildDirectory/") $repoRoot
    if ($built) {
        $app = Join-Path $buildDirectory 'RaceEngineer.App.exe'
        $console = Join-Path $buildDirectory 'RaceEngineer.SmokeTests.dll'
        $fingerprints = foreach ($name in @('RaceEngineer.App.exe', 'RaceEngineer.App.dll', 'RaceEngineer.Core.dll', 'RaceEngineer.Application.dll', 'RaceEngineer.SmokeTests.dll')) {
            $artifact = Join-Path $buildDirectory $name
            if (!(Test-Path -LiteralPath $artifact)) { throw "Expected build artifact is missing: $name" }
            [ordered]@{ path = [IO.Path]::GetRelativePath($repoRoot, $artifact); sha256 = (Get-FileHash -LiteralPath $artifact -Algorithm SHA256).Hash }
        }
        $result.appArtifact = [ordered]@{ path = [IO.Path]::GetRelativePath($repoRoot, $app); fingerprints = @($fingerprints) }
        $result.consoleArtifact = [IO.Path]::GetRelativePath($repoRoot, $console)
        [void](Invoke-RecordedCheck $Mode.ToLowerInvariant() $dotnet (@($console) + $consoleArguments) $repoRoot)
        if ($PythonSuite -ne 'None') {
            $python = Join-Path $repoRoot 'voice-server/.venv/Scripts/python.exe'
            if (!(Test-Path -LiteralPath $python)) { throw 'The existing voice-server Python environment is missing.' }
            $pythonArgs = if ($PythonSuite -eq 'Full') { @('-m', 'unittest', 'discover', '-s', 'tests') } else {
                @('-m', 'unittest', 'tests.test_contract_versions', 'tests.test_intent_examples', 'tests.test_semantic_intent',
                  'tests.test_safety.SafetyTests.test_intent_routing',
                  'tests.test_safety.SafetyTests.test_bilingual_pit_timing_prompt',
                  'tests.test_safety.SafetyTests.test_top_speed_scope_and_fallback',
                  'tests.test_safety.SafetyTests.test_simplified_chinese_radio_text',
                  'tests.test_safety.SafetyTests.test_weather_permission_words_are_suppressed')
            }
            [void](Invoke-RecordedCheck ('python-' + $PythonSuite.ToLowerInvariant()) $python $pythonArgs (Join-Path $repoRoot 'voice-server'))
        }
    } else { $result.notRun = @('Console and Python checks skipped because the fresh build failed.') }
    $result.status = if (@($checks | Where-Object { $_.status -ne 'passed' }).Count) { 'failed' } else { 'passed' }
} catch {
    $result.status = 'failed'
    $result.error = $_.Exception.Message
    Write-Warning $_.Exception.Message
} finally {
    $result.completedAtUtc = [datetime]::UtcNow.ToString('O')
    [IO.File]::WriteAllText($manifestPath, ($result | ConvertTo-Json -Depth 8), [Text.UTF8Encoding]::new($false))
    $env:DOTNET_ROOT = $oldRoot
    $env:DOTNET_CLI_HOME = $oldCliHome
}
Write-Host "Result: $($result.status) | $manifestPath"
if ($result.status -ne 'passed') { exit 1 }
