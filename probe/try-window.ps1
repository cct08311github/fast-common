#Requires -Version 7.0
# For the automatic checks: opens the window, does what can be done without a person, and takes a picture of it.
param([string]$Picture = 'artifacts/window.png')
$ErrorActionPreference = 'Stop'
Set-DisplayResolution -Width 1920 -Height 1080 -Force -ErrorAction Continue
Add-Type -AssemblyName System.Drawing, System.Windows.Forms
Add-Type -Namespace Try -Name Keys -MemberDefinition '[DllImport("user32.dll")] public static extern void keybd_event(byte key, byte scan, uint flags, nuint extra);'
$probe = Start-Process artifacts/FastProbe/FastProbe.exe -PassThru
Start-Sleep 12
Set-Clipboard 'some words'
foreach ($up in 0, 2) { foreach ($key in 0x11, 0x12, 0x20) { [Try.Keys]::keybd_event($key, 0, $up, 0) } }
Start-Sleep 12
$screen = [System.Windows.Forms.SystemInformation]::VirtualScreen
$bitmap = [System.Drawing.Bitmap]::new($screen.Width, $screen.Height)
[System.Drawing.Graphics]::FromImage($bitmap).CopyFromScreen($screen.Location, [System.Drawing.Point]::Empty, $bitmap.Size)
$bitmap.Save("$PWD/$Picture")
# A small copy in the log, for whoever cannot get the picture.
$small = [System.Drawing.Bitmap]::new($bitmap, 960, 540)
$memory = [System.IO.MemoryStream]::new()
$small.Save($memory, [System.Drawing.Imaging.ImageFormat]::Jpeg)
"PICTURE $([Convert]::ToBase64String($memory.ToArray()))"
if ($probe.HasExited) { throw "The window has closed with $($probe.ExitCode)." }
Stop-Process $probe
