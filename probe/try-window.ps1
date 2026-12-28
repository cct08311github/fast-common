#Requires -Version 7.0
# For the automatic checks: opens the window, does what can be done without a person, and takes a picture of it.
param([string]$Picture = 'artifacts/window.png')
$ErrorActionPreference = 'Stop'
# Only Windows Server has this.
if (Get-Command Set-DisplayResolution -ErrorAction Ignore) { Set-DisplayResolution -Width 1920 -Height 1080 -Force -ErrorAction Continue }
Add-Type -AssemblyName System.Drawing, System.Windows.Forms
Add-Type -Namespace Try -Name Keys -MemberDefinition '[DllImport("user32.dll")] public static extern void keybd_event(byte key, byte scan, uint flags, nuint extra);'
# A full path, also when a full one was given.
$file = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Picture)
$report = "$file.txt"
$null = [System.IO.Directory]::CreateDirectory((Split-Path -Parent $file))
# What an earlier run has left must not count.
foreach ($old in $file, $report) { if (Test-Path -LiteralPath $old) { Remove-Item -LiteralPath $old } }
$probe = Start-Process artifacts/FastProbe/FastProbe.exe '--report', "`"$report`"" -PassThru
try {
    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    while (-not $probe.HasExited -and $probe.MainWindowHandle -eq 0) {
        if ($clock.Elapsed.TotalSeconds -gt 30) { throw 'No window has appeared.' }
        Start-Sleep -Milliseconds 200
        $probe.Refresh()
    }
    if ($probe.HasExited) { throw "The program has closed with $($probe.ExitCode)." }
    Start-Sleep 12
    Set-Clipboard 'some words'
    foreach ($up in 0, 2) { foreach ($key in 0x11, 0x12, 0x20) { [Try.Keys]::keybd_event($key, 0, $up, 0) } }
    Start-Sleep 12
    # The first question takes the longest.
    $clock.Restart()
    while (-not $probe.HasExited -and $clock.Elapsed.TotalSeconds -lt 120 -and
        -not ((Test-Path -LiteralPath $report) -and (Get-Content -LiteralPath $report -Encoding utf8) -match '^1 隔離執行：[^…]')) {
        Start-Sleep 1
    }
    $screen = [System.Windows.Forms.SystemInformation]::VirtualScreen
    $bitmap = [System.Drawing.Bitmap]::new($screen.Width, $screen.Height)
    [System.Drawing.Graphics]::FromImage($bitmap).CopyFromScreen($screen.Location, [System.Drawing.Point]::Empty, $bitmap.Size)
    $bitmap.Save($file)
    if (-not (Test-Path -LiteralPath $file) -or (Get-Item -LiteralPath $file).Length -eq 0) { throw 'No picture was saved.' }
    # A small copy in the log, for whoever cannot get the picture.
    $small = [System.Drawing.Bitmap]::new($bitmap, 960, 540)
    $memory = [System.IO.MemoryStream]::new()
    $small.Save($memory, [System.Drawing.Imaging.ImageFormat]::Jpeg)
    "PICTURE $([Convert]::ToBase64String($memory.ToArray()))"
    if ($probe.HasExited) { throw "The window has closed with $($probe.ExitCode)." }
    # Each question, and what it has to say after the above: nobody has pressed the second or typed in the fifth.
    $expected = [ordered]@{
        '1 隔離執行' = '^✓ '
        '2 系統管理員同意' = '^… 尚未測試$'
        '3 剪貼簿與擷取螢幕' = '^✓ .*也讀得到文字$'
        '4 遠端桌面全螢幕時的快速鍵' = '^… 平常有效（1 次）'
        '5 注音與倉頡' = '^… 尚未測試$'
    }
    if (-not (Test-Path -LiteralPath $report)) { throw 'The window has not written its results.' }
    $lines = @(Get-Content -LiteralPath $report -Encoding utf8)
    $lines
    $wrong = foreach ($row in $expected.Keys) {
        $said = @($lines | Where-Object { $_.StartsWith("${row}：") })
        if ($said.Count -ne 1 -or $said[0].Substring($row.Length + 1) -notmatch $expected[$row]) { $row }
    }
    if ($wrong) { throw "Not as expected: $($wrong -join ', ')" }
}
finally {
    # Only the one that was started here.
    if (-not $probe.HasExited) { Stop-Process -InputObject $probe }
}
