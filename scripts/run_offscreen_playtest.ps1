<#
.SYNOPSIS
  Runs the scripted OpenUAD visual playtest in a hidden off-screen Godot window.

.DESCRIPTION
  The PlaytestDriver autoload drives the real UI with Input.ParseInputEvent mouse,
  wheel and keyboard events (no OS cursor/keyboard injection, no window activation)
  and saves viewport screenshots, playtest-log.txt and playtest-summary.json.

  The process runs at 1920x1080 positioned at (-4000,-4000) with a hidden window,
  and uses an isolated APPDATA folder inside the output directory so the real
  OpenUAD user saves, feedback and autosaves are never touched.

  The driver itself is inert during normal launches (only enabled when
  OPENUAD_PLAYTEST_DIR is set, which this script does for its child process).

.PARAMETER OutDir
  Directory for screenshots, logs, summary and isolated appdata.
  Defaults to a fresh timestamped folder under the system temp directory.

.PARAMETER Resolution
  Window/viewport resolution. Defaults to 1920x1080.

.PARAMETER TimeoutSeconds
  Maximum run time before the game process is stopped. Defaults to 360.

.PARAMETER VanillaSave
  Optional path to a vanilla .bin campaign save. When provided, the run also exercises
  the top-bar Inspect preview and its read-only Load campaign import and checks that
  the source file's bytes and timestamp are unchanged. Can also come from the
  OPENUAD_PLAYTEST_VANILLA_SAVE environment variable.

.EXAMPLE
  .\scripts\run_offscreen_playtest.ps1

.EXAMPLE
  .\scripts\run_offscreen_playtest.ps1 -VanillaSave 'E:\saves\save_0.bin' -Resolution 1440x900
#>
param(
    [string]$OutDir,
    [string]$Resolution = '1920x1080',
    [int]$TimeoutSeconds = 360,
    [string]$VanillaSave = $env:OPENUAD_PLAYTEST_VANILLA_SAVE
)

$ErrorActionPreference = 'Stop'

function Quote-Arg([string]$Value) {
    if ($Value -match '[\s"]') { return '"' + ($Value -replace '"', '\"') + '"' }
    return $Value
}

$repoRoot = Split-Path -Parent $PSScriptRoot
$projectPath = Join-Path $repoRoot 'src\OpenUad.Client.Godot'

if ([string]::IsNullOrWhiteSpace($OutDir)) {
    $OutDir = Join-Path ([System.IO.Path]::GetTempPath()) ('openuad-playtest-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
}
$OutDir = [System.IO.Path]::GetFullPath($OutDir)
$appDataDir = Join-Path $OutDir 'appdata'
New-Item -ItemType Directory -Path $OutDir -Force | Out-Null
New-Item -ItemType Directory -Path $appDataDir -Force | Out-Null

# Resolve Godot the same way scripts/run_godot.ps1 does (follow the WinGet symlink to the real package folder).
$command = Get-Command godot -ErrorAction SilentlyContinue
if ($null -eq $command) {
    throw 'godot not found on PATH. Install Godot 4 (.NET) with: winget install GodotEngine.GodotEngine.Mono'
}
$exe = $command.Source
$item = Get-Item $exe
if ($item.LinkType -eq 'SymbolicLink' -and $item.Target) {
    $target = $item.Target
    $exe = if ($target -is [array]) { $target[0] } else { $target }
}
$exeDir = Split-Path $exe -Parent
$console = Get-ChildItem $exeDir -Filter '*_console.exe' | Select-Object -First 1
if ($console) { $exe = $console.FullName }

$oldAppData = $env:APPDATA
$oldPlaytestDir = $env:OPENUAD_PLAYTEST_DIR
$oldVanillaSave = $env:OPENUAD_PLAYTEST_VANILLA_SAVE
$exitCode = 1
try {
    $env:APPDATA = $appDataDir
    $env:OPENUAD_PLAYTEST_DIR = $OutDir
    if (-not [string]::IsNullOrWhiteSpace($VanillaSave)) {
        if (-not (Test-Path -LiteralPath $VanillaSave -PathType Leaf)) { throw "Vanilla save not found: $VanillaSave" }
        $env:OPENUAD_PLAYTEST_VANILLA_SAVE = (Resolve-Path -LiteralPath $VanillaSave).Path
        Write-Host "Vanilla save for Inspect coverage: $VanillaSave"
    } else {
        Remove-Item Env:OPENUAD_PLAYTEST_VANILLA_SAVE -ErrorAction SilentlyContinue
    }
    $stdout = Join-Path $OutDir 'stdout.txt'
    $stderr = Join-Path $OutDir 'stderr.txt'
    $arguments = @(
        '--path', (Quote-Arg $projectPath),
        '--position', '-4000,-4000',
        '--resolution', (Quote-Arg $Resolution.Trim()),
        '--max-fps', '60'
    )
    Write-Host "Running off-screen playtest at $Resolution (hidden window at -4000,-4000)..."
    Write-Host "Output: $OutDir"
    $process = Start-Process -FilePath $exe -ArgumentList $arguments -PassThru -WindowStyle Hidden `
        -RedirectStandardOutput $stdout -RedirectStandardError $stderr
    if (-not $process.WaitForExit($TimeoutSeconds * 1000)) {
        $process.Kill()
        throw "Playtest timed out after $TimeoutSeconds seconds."
    }
    $exitCode = $process.ExitCode
} finally {
    $env:APPDATA = $oldAppData
    $env:OPENUAD_PLAYTEST_DIR = $oldPlaytestDir
    if ($null -eq $oldVanillaSave) { Remove-Item Env:OPENUAD_PLAYTEST_VANILLA_SAVE -ErrorAction SilentlyContinue }
    else { $env:OPENUAD_PLAYTEST_VANILLA_SAVE = $oldVanillaSave }
}

$summaryPath = Join-Path $OutDir 'playtest-summary.json'
if (Test-Path $summaryPath) {
    $summary = Get-Content $summaryPath -Raw | ConvertFrom-Json
    $passed = @($summary.checks | Where-Object { $_.ok }).Count
    $failed = @($summary.checks | Where-Object { -not $_.ok }).Count
    $pngs = @(Get-ChildItem $OutDir -Filter '*.png' -ErrorAction SilentlyContinue).Count
    Write-Host "Driver exit code: $exitCode; completed: $($summary.completed); checks: $($summary.checks.Count) ($passed passed, $failed failed); screenshots: $pngs"
    if ($failed -gt 0) {
        Write-Host 'Failed checks:'
        $summary.checks | Where-Object { -not $_.ok } | ForEach-Object { Write-Host "  - $($_.id): $($_.detail)" }
    }
} else {
    Write-Host "Driver exit code: $exitCode (no playtest-summary.json was produced)."
    if (Test-Path (Join-Path $OutDir 'stderr.txt')) {
        Get-Content (Join-Path $OutDir 'stderr.txt') -Tail 20 | Write-Host
    }
}
Write-Host "Screenshots/log/summary: $OutDir"
exit $exitCode
