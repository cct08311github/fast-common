# Shows which libraries a finished reader needs to start, and stops when one of them cannot load in the container.
param([Parameter(Mandatory)][string]$Reader)
$ErrorActionPreference = 'Stop'
$dumpbin = & "${env:ProgramFiles(x86)}/Microsoft Visual Studio/Installer/vswhere.exe" -latest -products * -find VC/Tools/MSVC/*/bin/Hostx64/x64/dumpbin.exe | Select-Object -Last 1
# A list also when there is only one, which -match would otherwise answer with true or false.
$needs = @(& $dumpbin /dependents $Reader | Select-String '^ +\S+\.dll$' | ForEach-Object { $_.Line.Trim() })
if (-not $needs) { throw "$Reader could not be looked at." }
"$Reader needs $($needs -join ', ')"
$cannot = $needs -match '^(ole32|oleaut32|user32|gdi32|shell32|shlwapi|crypt32|comctl32|combase)\.dll$'
if ($cannot) { throw "The reader cannot start in the container because of $($cannot -join ', ')." }
