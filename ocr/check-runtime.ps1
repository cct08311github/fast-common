#Requires -Version 7.0
# Inspect the linked DLL without executing any of its code.
using namespace System.Reflection.PortableExecutable
param([Parameter(Mandatory)][string]$Library)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Reflection.Metadata
$image = $null
$stream = [IO.File]::OpenRead((Resolve-Path -LiteralPath $Library).ProviderPath)
try {
    $image = [PEReader]::new($stream)
    $headers = $image.PEHeaders
    if (-not $headers.IsDll -or $headers.CoffHeader.Machine -ne [Machine]::Amd64) { throw 'Expected an x64 DLL.' }
    $required = [DllCharacteristics]'DynamicBase, HighEntropyVirtualAddressSpace, NxCompatible, ControlFlowGuard'
    if (-not $headers.PEHeader.DllCharacteristics.HasFlag($required)) { throw 'Expected ASLR, NX and CFG.' }

    # A root entry of type RT_MANIFEST (24) would bring back the activation step that fails under strict isolation.
    $resources = $headers.PEHeader.ResourceTableDirectory
    if ($resources.Size -ne 0) {
        if ($resources.Size -lt 16) { throw 'Incomplete resource directory header.' }
        $section = $image.GetSectionData($resources.RelativeVirtualAddress)
        [byte[]]$header = $section.GetContent(0, 16)
        $count = [BitConverter]::ToUInt16($header, 12) + [BitConverter]::ToUInt16($header, 14)
        if (16 + 8 * $count -gt $resources.Size) { throw 'Incomplete resource directory.' }
        [byte[]]$entries = $section.GetContent(16, 8 * $count)
        for ($i = 0; $i -lt $count; $i++) {
            if ([BitConverter]::ToUInt32($entries, 8 * $i) -eq 24) { throw 'Unexpected DLL manifest.' }
        }
    }
    $package = ([xml](Get-Content -LiteralPath "$PSScriptRoot/core/Fast.Ocr.Core.csproj" -Raw)).Project.ItemGroup.PackageReference |
        Where-Object { $_.Include -eq 'Microsoft.ML.OnnxRuntime' }
    $version = (Get-Item -LiteralPath $Library).VersionInfo.FileVersionRaw.ToString(3)
    if ($version -ne $package.Version) { throw 'Unexpected native runtime version.' }
    "Verified ONNX Runtime $version with x64, ASLR, NX, CFG and no DLL manifest."
} finally {
    if ($image) { $image.Dispose() }
    $stream.Dispose()
}
