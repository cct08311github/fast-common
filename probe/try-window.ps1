#Requires -Version 7.0
# For the automatic checks: opens the window, does what can be done without a person, and takes a picture of it.
param([string]$Picture = 'artifacts/window.png')
$ErrorActionPreference = 'Stop'
Set-DisplayResolution -Width 1920 -Height 1080 -Force -ErrorAction Continue
Add-Type -AssemblyName System.Drawing, System.Windows.Forms
Add-Type -Namespace Try -Name Keys -MemberDefinition '[DllImport("user32.dll")] public static extern void keybd_event(byte key, byte scan, uint flags, nuint extra);'
# A picture of an earlier run must not count.
if (Test-Path -LiteralPath $Picture) { Remove-Item -LiteralPath $Picture }
$probe = Start-Process artifacts/FastProbe/FastProbe.exe -PassThru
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
    $screen = [System.Windows.Forms.SystemInformation]::VirtualScreen
    $bitmap = [System.Drawing.Bitmap]::new($screen.Width, $screen.Height)
    [System.Drawing.Graphics]::FromImage($bitmap).CopyFromScreen($screen.Location, [System.Drawing.Point]::Empty, $bitmap.Size)
    $bitmap.Save("$PWD/$Picture")
    if (-not (Test-Path -LiteralPath $Picture) -or (Get-Item -LiteralPath $Picture).Length -eq 0) { throw 'No picture was saved.' }
    # A small copy in the log, for whoever cannot get the picture.
    $small = [System.Drawing.Bitmap]::new($bitmap, 960, 540)
    $memory = [System.IO.MemoryStream]::new()
    $small.Save($memory, [System.Drawing.Imaging.ImageFormat]::Jpeg)
    "PICTURE $([Convert]::ToBase64String($memory.ToArray()))"
    if ($probe.HasExited) { throw "The window has closed with $($probe.ExitCode)." }
}
finally {
    # Only the one that was started here.
    if (-not $probe.HasExited) { Stop-Process -InputObject $probe }
}
