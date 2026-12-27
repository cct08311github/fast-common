# Looks at finished programs and libraries written in Rust, because Cargo's settings files can replace flags too.
# -DotNet is for programs that .NET compiled ahead of time: they use the C runtime that is part of Windows.
param([Parameter(Mandatory)][string[]]$File, [switch]$DotNet)
$ErrorActionPreference = 'Stop'
$notWanted = if ($DotNet) { '^(vcruntime|msvcp)' } else { '^(vcruntime|msvcp|ucrtbase|api-ms-win-crt-)' }

# Where an address of the loaded image is in the file.
function Find-Offset($pe, [long]$address) {
    foreach ($section in $pe.PEHeaders.SectionHeaders) {
        $into = $address - $section.VirtualAddress
        if ($into -ge 0 -and $into -lt $section.SizeOfRawData) { return $section.PointerToRawData + $into }
    }
    throw "Address $address is in no section."
}

foreach ($path in $File) {
    $full = (Resolve-Path -LiteralPath $path).ProviderPath
    # What is wrong with a damaged file surfaces anywhere below, mostly without its name.
    try {
        $bytes = [IO.File]::ReadAllBytes($full)
        $pe = [Reflection.PortableExecutable.PEReader]::new([IO.MemoryStream]::new($bytes))
        # A file without the header of a program is read as an object file, which has no such part.
        $header = $pe.PEHeaders.PEHeader
        if ($null -eq $header) { throw 'It is not a PE file.' }
        if ($pe.PEHeaders.CoffHeader.Machine -ne 'Amd64' -or $header.Magic -ne 'PE32Plus') { throw 'It is not for x64.' }
        $missing = @()

        $has = [int]$header.DllCharacteristics
        $wanted = [ordered]@{ HighEntropyVA = 0x20; DynamicBase = 0x40; NxCompatible = 0x100; GuardCF = 0x4000 }
        foreach ($name in $wanted.Keys) { if (-not ($has -band $wanted[$name])) { $missing += $name } }

        # Type 20 holds the further characteristics; 1 is CETCOMPAT.
        $cet = $pe.ReadDebugDirectory() | Where-Object {
            [int]$_.Type -eq 20 -and $_.DataSize -ge 4 -and ([BitConverter]::ToUInt32($bytes, $_.DataPointer) -band 1)
        }
        if (-not $cet) { $missing += 'CETCOMPAT' }

        $imports = @()
        $table = $header.ImportTableDirectory.RelativeVirtualAddress
        if ($table) {
            for ($at = Find-Offset $pe $table; ; $at += 20) {
                $name = [BitConverter]::ToUInt32($bytes, $at + 12)
                if (-not $name) { break }
                $start = Find-Offset $pe $name
                $end = [Array]::IndexOf($bytes, [byte]0, [int]$start)
                if ($end -lt 0) { throw 'A library name has no end.' }
                $imports += [Text.Encoding]::ASCII.GetString($bytes, $start, $end - $start)
            }
        }
        $runtime = @($imports -match $notWanted)
        if ($runtime) { $missing += "a static C runtime (imports $($runtime -join ', '))" }

        $config = $header.LoadConfigTableDirectory.RelativeVirtualAddress
        if ($config) {
            # The structure starts with its own size; DependentLoadFlags is the two bytes at 0x4E.
            $at = Find-Offset $pe $config
            if ([BitConverter]::ToUInt32($bytes, $at) -lt 0x50 -or [BitConverter]::ToUInt16($bytes, $at + 0x4E) -ne 0x800) {
                $missing += 'DependentLoadFlags 0x800'
            }
        } elseif ($imports -notmatch '^(KERNEL32|ntdll)\.dll$') {
            $missing += 'DependentLoadFlags 0x800 (no load config)'
        }
    } catch {
        throw "$path cannot be checked. $_"
    }

    if ($missing) { throw "$path lacks: $($missing -join ', ')." }
    "$path has the flags."
}
