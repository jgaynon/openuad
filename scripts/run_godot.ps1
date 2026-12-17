<#
.SYNOPSIS
  Launches Godot 4 (.NET) for this project, bypassing the WinGet symlink shim.

.DESCRIPTION
  The WinGet GodotEngine.GodotEngine.Mono package puts godot.exe / godot_console.exe
  symlinks in %LOCALAPPDATA%\Microsoft\WinGet\Links. Launched through that symlink,
  Godot's .NET bridge looks for its GodotSharp folder next to the executable path,
  does not find it, and stalls forever after printing ".NET: Initializing module..."
  (no hostfxr or CLR module is ever loaded). Launching the real executable in the
  package folder works.

  This script resolves the symlink target of `godot` on PATH and runs the sibling
  *_console.exe from the real package folder instead. On this machine a `GodotSharp`
  junction in the Links folder also fixes plain `godot`; the script works either way.

.EXAMPLE
  .\scripts\run_godot.ps1 --path src\OpenUad.Client.Godot -- --screenshot shots\client.png --demo-hull
#>
$ErrorActionPreference = 'Stop'

$command = Get-Command godot -ErrorAction SilentlyContinue
if ($null -eq $command) {
    throw "godot not found on PATH. Install Godot 4 (.NET) with: winget install GodotEngine.GodotEngine.Mono"
}

# Follow the WinGet symlink to the real package folder.
$exe = $command.Source
$item = Get-Item $exe
if ($item.LinkType -eq 'SymbolicLink' -and $item.Target) {
    $target = $item.Target
    $exe = if ($target -is [array]) { $target[0] } else { $target }
}
$dir = Split-Path $exe -Parent

# Prefer the console variant so output and the exit code reach the caller.
$console = Get-ChildItem $dir -Filter '*_console.exe' | Select-Object -First 1
if ($console) { $exe = $console.FullName }

& $exe @args
exit $LASTEXITCODE
