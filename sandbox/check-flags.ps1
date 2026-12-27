#Requires -Version 7.0
# Looks at finished programs and libraries written in Rust, because Cargo's settings files can replace flags too.
# -DotNet is for programs that .NET compiled ahead of time: they use the C runtime that is part of Windows.
param([Parameter(Mandatory)][string[]]$File, [switch]$DotNet)
$ErrorActionPreference = 'Stop'
# msvcrt.dll and msvcp_win.dll are part of Windows; msvcr and msvcp with a number are not.
$redistributed = 'vcruntime|msvcp\d|msvcr\d|concrt|vcomp|ucrtbased|vccorlib|vcamp|mfcm?\d|atl\d|libomp'
$notWanted = if ($DotNet) { "^($redistributed)" } else { "^($redistributed|ucrtbase|api-ms-win-crt-)" }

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
        # Windows does not look at the tables beyond the number that the header gives, but PEReader reads all 16.
        if ($header.NumberOfRvaAndSizes -lt 16) { throw 'Its header does not list all tables.' }
        $missing = @()

        $has = [int]$header.DllCharacteristics
        $wanted = [ordered]@{ HighEntropyVA = 0x20; DynamicBase = 0x40; NxCompatible = 0x100; GuardCF = 0x4000 }
        foreach ($name in $wanted.Keys) { if (-not ($has -band $wanted[$name])) { $missing += $name } }

        # Type 20 holds the further characteristics; 1 is CETCOMPAT.
        # At 0 stands the header of the file, whose first byte happens to have this bit.
        $cet = $pe.ReadDebugDirectory() | Where-Object {
            [int]$_.Type -eq 20 -and $_.DataSize -ge 4 -and $_.DataPointer -ne 0 -and ([BitConverter]::ToUInt32($bytes, $_.DataPointer) -band 1)
        }
        if (-not $cet) { $missing += 'CETCOMPAT' }

        # Both tables of libraries: how long an entry is, and where in it the address of the name stands.
        $imports = @()
        foreach ($kind in @($header.ImportTableDirectory, 20, 12), @($header.DelayImportTableDirectory, 32, 4)) {
            $directory, $length, $named = $kind
            if (-not $directory.RelativeVirtualAddress) { continue }
            for ($at = Find-Offset $pe $directory.RelativeVirtualAddress; ; $at += $length) {
                $name = [BitConverter]::ToUInt32($bytes, $at + $named)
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
            $size = [BitConverter]::ToUInt32($bytes, $at)
            if ($size -lt 0x50 -or [BitConverter]::ToUInt16($bytes, $at + 0x4E) -ne 0x800) {
                $missing += 'DependentLoadFlags 0x800'
            }
            # The bit in the header only says what was asked of the linker; the table says that it was done. 0x100 is
            # CF_INSTRUMENTED, 0x400 FUNCTION_TABLE_PRESENT.
            if ($size -lt 0x94 -or ([BitConverter]::ToUInt32($bytes, $at + 0x90) -band 0x500) -ne 0x500) { $missing += 'GuardFlags' }
        } else {
            # Without it Control Flow Guard does not take effect either.
            $missing += 'DependentLoadFlags 0x800 (no load config)', 'GuardFlags (no load config)'
        }
    } catch {
        throw "$path cannot be checked. $_"
    }

    if ($missing) { throw "$path lacks: $($missing -join ', ')." }
    "$path has the flags."
}
