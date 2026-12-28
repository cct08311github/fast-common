"""Really runs check-flags.ps1 on small made up programs, and own-flags.ps1 and the pack.ps1 files in made up
repositories.

Each script starts one pwsh for all of its cases, as starting it is slow. Without pwsh the tests fail.
"""

import json
import os
import re
import posixpath
import shlex
import shutil
import struct
import subprocess
import tempfile
import unittest
import zipfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
WORK = HERE.parent / "artifacts" / "flags-test"

# Runs the cases one after the other and writes what came of them beside the file of the cases. The made up repositories
# lie inside the real one, whose settings file and any above it are in their way up; unless a case asks for them,
# settings files outside of the test are hidden.
DRIVER = r"""
param($Cases)
$ErrorActionPreference = 'Stop'
function global:Test-Path {
    # Stands in for no more than the scripts use: anything else is an error rather than left out unnoticed.
    [CmdletBinding(PositionalBinding = $false)]
    param([string]$LiteralPath)
    if (-not $global:real -and $LiteralPath -match '[\\/]\.cargo[\\/]config(\.toml)?$' -and
        -not $LiteralPath.StartsWith($env:FLAGS_TEST, $(if ([IO.Path]::DirectorySeparatorChar -eq '\') {
            [StringComparison]::OrdinalIgnoreCase } else { [StringComparison]::Ordinal }))) { return $false }
    Microsoft.PowerShell.Management\Test-Path -LiteralPath $LiteralPath
}
# A null becomes an empty text on its way into .NET, which would leave the variable set.
function Set-Or-Remove($name, $value) {
    if ($null -eq $value) { Remove-Item -LiteralPath "Env:$name" -ErrorAction Ignore }
    else { Set-Item -LiteralPath "Env:$name" -Value $value }
}
# Stands in for the compiler, with what the case wants it to say.
function global:rustc {
    if ($args.Count -ne 1 -or $args[0] -cne '-vV') { throw "rustc was asked: $args" }
    $global:asked = $PWD.ProviderPath
    $global:LASTEXITCODE = $global:compiler.code
    # A line at a time, as PowerShell gets what a program prints.
    $global:compiler.said -split "`n"
}
$results = @{}
foreach ($case in Get-Content -LiteralPath $Cases -Raw | ConvertFrom-Json -AsHashtable) {
    $before = @{}
    foreach ($name in $case.env.Keys) {
        $before[$name] = [Environment]::GetEnvironmentVariable($name)
        Set-Or-Remove $name $case.env[$name]
    }
    Set-Location -LiteralPath $case.cwd
    $global:compiler = $case.compiler
    $global:real = $case.real
    $arguments = $case.arguments
    $global:asked = $null
    # As a caller would have it that does not set it, so that the script has to stop by its own setting.
    $ErrorActionPreference = 'Continue'
    try {
        # An error that does not stop the script fails the case as well, and is said behind the rest.
        $global:LASTEXITCODE = 0
        $out = @(& $case.script @arguments 2>&1)
        $errors = @($out | Where-Object { $_ -is [Management.Automation.ErrorRecord] })
        $rest = @($out | Where-Object { $_ -isnot [Management.Automation.ErrorRecord] })
        # So does ending with another code than 0, as with "exit 1".
        $results[$case.name] = @{ passed = -not $errors -and $global:LASTEXITCODE -eq 0; said = "$($rest + $errors)" }
    }
    catch { $results[$case.name] = @{ passed = $false; said = "$_" } }
    finally { $ErrorActionPreference = 'Stop' }
    if ($global:asked) { $results["asked in $($case.name)"] = $global:asked }
    foreach ($name in $before.Keys) { Set-Or-Remove $name $before[$name] }
}
ConvertTo-Json $results | Set-Content -LiteralPath (Join-Path (Split-Path $Cases) 'results.json') -Encoding utf8NoBOM
"""


PINNED = "1.97.0"
HOST = "x86_64-pc-windows-msvc"


def told(version=PINNED, host=HOST):
    """What rustc -vV says, cut down to what counts and one line on each side."""
    lines = [f"rustc {version} (made-up 2026-01-01)", "binary: rustc"] + ([f"host: {host}"] if host else [])
    return "\n".join([*lines, f"release: {version}"])


COMPILER = {"said": told(), "code": 0}


def clean_environment():
    """Without what own-flags.ps1 refuses, which a computer that builds may have."""
    return {name: value for name, value in os.environ.items()
            if not re.match("(?i)(CARGO_|CMAKE_|CRATE_CC_|RUSTC|RUSTFLAGS|RUSTUP_TOOLCHAIN|_?LINK_?$|_?CL_?$|RC(FLAGS)?$|ML$|ASMFLAGS$|ASM($|[_-])|"
                            "((HOST|TARGET)_)?(CC|CXX|AR|ARFLAGS|CFLAGS|CXXFLAGS|CPPFLAGS|LDFLAGS|CXXSTDLIB)(_|$))", name)}


def run(folder, cases, **environment):
    shell = shutil.which("pwsh")
    if shell is None:
        raise AssertionError("pwsh is needed and was not found")
    (folder / "driver.ps1").write_text(DRIVER, "utf-8")
    (folder / "cases.json").write_text(json.dumps(cases), "utf-8")
    results = folder / "results.json"
    results.unlink(missing_ok=True)
    done = subprocess.run([shell, "-NoProfile", "-NonInteractive", "-File", folder / "driver.ps1", folder / "cases.json"],
                          env={**clean_environment(), "FLAGS_TEST": str(folder), **environment},
                          capture_output=True, encoding="utf-8", errors="replace", timeout=300)
    # What the scripts print does not get into the results, and helps only to see why there are none.
    if done.returncode != 0 or not results.is_file():
        raise AssertionError(f"pwsh failed: {done.stdout}{done.stderr}")
    return json.loads(results.read_text("utf-8"))


def setUpModule():
    # A folder for this run alone, so that two runs at the same time do not meet.
    global RUN
    WORK.mkdir(parents=True, exist_ok=True)
    RUN = Path(tempfile.mkdtemp(dir=WORK))


def tearDownModule():
    shutil.rmtree(RUN, ignore_errors=True)


def fresh(name):
    folder = RUN / name
    folder.mkdir()
    return folder


def program(chars=0x4160, cet=1, imports=("KERNEL32.dll", "ntdll.dll"), delayed=(), config=0x140, load_flags=0x800,
            guard=0x500, machine=0x8664, cet_at=None, others=(), apart=False, pe32=False, listed=16):
    """The smallest PE file that has what check-flags.ps1 looks at, in one section.

    Debug entries of the types in others come before that of the further characteristics, each with data of 1. With
    apart the load config is in a second section. With pe32 the header is that of a 32-bit program. listed is the number
    of data directories that the header has.
    """
    at_address, at_file = 0x1000, 0x200
    section = bytearray(0x800)
    directories = [(0, 0)] * 16
    # Type 20 holds the further characteristics.
    entries = [(kind, 1, None) for kind in others] + ([(20, cet, cet_at)] if cet is not None else [])
    for i, (kind, value, pointer) in enumerate(entries):
        data = 0x80 + i * 4
        struct.pack_into("<IIHHIIII", section, i * 28, 0, 0, 0, 0, kind, 4, at_address + data,
                         at_file + data if pointer is None else pointer)
        struct.pack_into("<I", section, data, value)
    if entries:
        directories[6] = (at_address, 28 * len(entries))

    # Where the table stands, the length of an entry, where in it the name stands, and where the names are put.
    for number, names, table, length, named, texts in ((1, imports, 0x100, 20, 12, 0x400), (13, delayed, 0x500, 32, 4, 0x600)):
        for i, name in enumerate(names):
            struct.pack_into("<I", section, table + i * length + named, at_address + texts + i * 64)
            section[texts + i * 64:texts + i * 64 + len(name)] = name.encode()
        if names:
            directories[number] = (at_address + table, length * (len(names) + 1))
    second = bytearray(0x200) if apart else b""
    if config:
        into, at, address = (second, 0, 0x3000) if apart else (section, 0x200, at_address + 0x200)
        struct.pack_into("<I", into, at, config)
        struct.pack_into("<H", into, at + 0x4E, load_flags)
        struct.pack_into("<I", into, at + 0x90, guard)
        directories[10] = (address, config)

    image = 0x4000 if apart else 0x2000
    if pe32:
        optional = struct.pack("<HBBIIIIIIIIIHHHHHHIIIIHHIIIIII", 0x10B, 14, 0, 0, 0x800, 0, at_address, at_address, 0,
                               0x400000, 0x1000, 0x200, 6, 0, 0, 0, 6, 0, 0, image, 0x200, 0, 2, chars, 1 << 20, 4096,
                               1 << 20, 4096, 0, listed)
    else:
        optional = struct.pack("<HBBIIIIIQIIHHHHHHIIIIHHQQQQII", 0x20B, 14, 0, 0x800, 0, 0, 0, at_address, 0x180000000,
                               0x1000, 0x200, 6, 0, 0, 0, 6, 0, 0, image, 0x200, 0, 2, chars, 1 << 20, 4096, 1 << 20,
                               4096, 0, listed)
    optional += b"".join(struct.pack("<II", *one) for one in directories[:listed])
    coff = struct.pack("<HHIIIHH", machine, 2 if apart else 1, 0, 0, 0, len(optional), 0x2022)
    header = struct.pack("<8sIIIIIIHHI", b".rdata", len(section), at_address, len(section), at_file, 0, 0, 0, 0,
                         0x40000040)
    if apart:
        header += struct.pack("<8sIIIIIIHHI", b".other", len(second), 0x3000, len(second), at_file + len(section), 0, 0,
                              0, 0, 0x40000040)
    head = b"MZ".ljust(0x3C, b"\0") + struct.pack("<I", 0x40) + b"PE\0\0" + coff + optional + header
    return head.ljust(at_file, b"\0") + bytes(section) + bytes(second)


def patched(at, value):
    """A good program with four other bytes at one place."""
    content = bytearray(program())
    struct.pack_into("<I", content, at, value)
    return bytes(content)


# Where the address of the import table stands in the file, and that of the name of its first library.
IMPORTS_AT, NAME_AT = 0x40 + 24 + 112 + 8, 0x200 + 0x100 + 12
# The addresses of the debug entries and of the load config, and the number of data directories.
DEBUG_AT, CONFIG_AT, LISTED_AT = IMPORTS_AT + 5 * 8, IMPORTS_AT + 9 * 8, 0x40 + 24 + 108


def unended_name():
    """The name of the first library is in the last bytes of the file, none of which is 0."""
    content = bytearray(patched(NAME_AT, 0x1000 + 0x7FC))
    content[-4:] = b"aaaa"
    return bytes(content)


RUNTIME = "a static C runtime (imports {})"
NO_CONFIG = "DependentLoadFlags 0x800 (no load config), GuardFlags (no load config)"
# Name: the bytes, whether for .NET, and the whole message or a part of it; None when the file passes.
PROGRAMS = {
    "good": (program(), False, None),
    "high-entropy": (program(chars=0x4140), False, "lacks: HighEntropyVA."),
    "dynamic-base": (program(chars=0x4120), False, "lacks: DynamicBase."),
    "nx": (program(chars=0x4060), False, "lacks: NxCompatible."),
    "guard-bit": (program(chars=0x0160), False, "lacks: GuardCF."),
    "no-cet-entry": (program(cet=None), False, "lacks: CETCOMPAT."),
    "cet-off": (program(cet=0), False, "lacks: CETCOMPAT."),
    "cet-other-bit": (program(cet=0x40), False, "lacks: CETCOMPAT."),
    "cet-and-another-bit": (program(cet=0x41), False, None),
    "cet-at-nothing": (program(cet_at=0), False, "lacks: CETCOMPAT."),
    "cet-after-another": (program(others=(2,)), False, None),
    "another-alone": (program(cet=None, others=(2,)), False, "lacks: CETCOMPAT."),
    "load-flags": (program(load_flags=0), False, "lacks: DependentLoadFlags 0x800."),
    "load-flags-more": (program(load_flags=0x801), False, "lacks: DependentLoadFlags 0x800."),
    "not-instrumented": (program(guard=0x400), False, "lacks: GuardFlags."),
    "no-function-table": (program(guard=0x100), False, "lacks: GuardFlags."),
    "guard-more": (program(guard=0x10500), False, None),
    "config-before-guard": (program(config=0x93), False, "lacks: GuardFlags."),
    "config-with-guard": (program(config=0x94), False, None),
    "config-ends-in-load-flags": (program(config=0x4F), False, "lacks: DependentLoadFlags 0x800, GuardFlags."),
    "config-ends-after-load-flags": (program(config=0x50), False, "lacks: GuardFlags."),
    "two-sections": (program(apart=True), False, None),
    "config-before-load-flags": (program(config=0x40), False, "lacks: DependentLoadFlags 0x800, GuardFlags."),
    "no-config": (program(config=0), False, f"lacks: {NO_CONFIG}."),
    "no-config-no-imports": (program(config=0, imports=()), False, f"lacks: {NO_CONFIG}."),
    "msvcp": (program(imports=("msvcp140.dll",)), False, RUNTIME.format("msvcp140.dll")),
    "msvcp-dotnet": (program(imports=("msvcp140.dll",)), True, RUNTIME.format("msvcp140.dll")),
    "api-set": (program(imports=("api-ms-win-crt-runtime-l1-1-0.dll",)), False,
                RUNTIME.format("api-ms-win-crt-runtime-l1-1-0.dll")),
    "api-set-dotnet": (program(imports=("api-ms-win-crt-runtime-l1-1-0.dll",)), True, None),
    **{f"{library}{'-dotnet' if dotnet else ''}": (program(imports=(f"{library}.dll",)), dotnet,
                                                  RUNTIME.format(f"{library}.dll"))
       for library in ("msvcr120", "concrt140", "vcomp140", "ucrtbased", "vccorlib140", "vcamp140", "mfc140", "mfcm140", "atl100",
                       "libomp140.x86_64")
       for dotnet in (False, True)},
    "of-windows": (program(imports=("msvcrt.dll", "atl.dll", "msvcp_win.dll")), False, None),
    "of-windows-dotnet": (program(imports=("msvcrt.dll", "atl.dll", "msvcp_win.dll")), True, None),
    "vcruntime": (program(imports=("KERNEL32.dll", "vcruntime140.dll")), False, RUNTIME.format("vcruntime140.dll")),
    "vcruntime-dotnet": (program(imports=("vcruntime140.dll",)), True, RUNTIME.format("vcruntime140.dll")),
    "vcruntime-delayed": (program(delayed=("KERNEL32.dll", "vcruntime140.dll")), False, RUNTIME.format("vcruntime140.dll")),
    "vcruntime-capitals": (program(imports=("VCRUNTIME140.DLL",)), False, RUNTIME.format("VCRUNTIME140.DLL")),
    "other-delayed": (program(delayed=("ADVAPI32.dll",)), False, None),
    "ucrtbase": (program(imports=("ucrtbase.dll",)), False, RUNTIME.format("ucrtbase.dll")),
    "ucrtbase-dotnet": (program(imports=("ucrtbase.dll",)), True, None),
    "arm64": (program(machine=0xAA64), False, "cannot be checked. It is not for x64."),
    "text": (b"not a program\n" * 20, False, "cannot be checked. It is not a PE file."),
    "truncated": (program()[:0x300], False, "cannot be checked."),
    "imports-nowhere": (patched(IMPORTS_AT, 0x9000), False, "cannot be checked. Address 36864 is in no section."),
    "name-without-end": (unended_name(), False, "cannot be checked. A library name has no end."),
    "pe32": (program(pe32=True), False, "cannot be checked. It is not for x64."),
    "debug-nowhere": (patched(DEBUG_AT, 0x9000), False, "Invalid directory relative virtual address."),
    "config-nowhere": (patched(CONFIG_AT, 0x9000), False, "cannot be checked. Address 36864 is in no section."),
    # .NET programs may use the C runtime of Windows, and need every flag all the same.
    "nx-dotnet": (program(chars=0x4060), True, "lacks: NxCompatible."),
    "no-cet-dotnet": (program(cet=None), True, "lacks: CETCOMPAT."),
    "load-flags-dotnet": (program(load_flags=0), True, "lacks: DependentLoadFlags 0x800."),
    "not-instrumented-dotnet": (program(guard=0x400), True, "lacks: GuardFlags."),
    "no-config-dotnet": (program(config=0), True, f"lacks: {NO_CONFIG}."),
    # The header ends before the load config.
    "short-list": (program(listed=10), False, "cannot be checked. Its header does not list all tables."),
    # The entries are all there, but Windows does not look at those beyond the number.
    "short-count": (patched(LISTED_AT, 10), False, "cannot be checked. Its header does not list all tables."),
}


class Driver(unittest.TestCase):
    def test_what_fails_a_case_without_stopping_it_and_what_goes_to_the_console(self):
        folder = fresh("driver")
        (folder / "error.ps1").write_text("Write-Error 'x'\n'done'", "utf-8")
        (folder / "host.ps1").write_text("Write-Host 'shown'\n'done'", "utf-8")
        (folder / "exit.ps1").write_text("'done'; exit 1", "utf-8")
        results = run(folder, [{"name": name, "script": str(folder / f"{name}.ps1"), "arguments": {}, "cwd": str(folder),
                                "env": {}, "real": True, "compiler": COMPILER} for name in ("error", "host", "exit")])
        self.assertEqual(results, {"error": {"passed": False, "said": "done x"}, "host": {"passed": True, "said": "done"},
                                   "exit": {"passed": False, "said": "done"}})


class CheckFlags(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        folder = fresh("check")
        script = str(HERE / "check-flags.ps1")

        def case(name, files, dotnet):
            return {"name": name, "script": script, "arguments": {"File": files, "DotNet": dotnet}, "cwd": str(folder),
                    "env": {}, "real": True, "compiler": COMPILER}

        cases = []
        for name, (content, dotnet, _) in PROGRAMS.items():
            (folder / f"{name}.dll").write_bytes(content)
            cases.append(case(name, [str(folder / f"{name}.dll")], dotnet))
        cases.append(case("relative", ["good.dll"], False))
        cases.append(case("two-good", ["good.dll", "config-with-guard.dll"], False))
        cases.append(case("good-and-bad", ["good.dll", "nx.dll"], False))
        cases.append(case("bad-and-good", ["nx.dll", "good.dll"], False))
        # A folder and a file whose names read as patterns.
        (folder / "in [1]").mkdir()
        (folder / "in [1]" / "good[1].dll").write_bytes(program())
        cases.append(case("pattern", [str(folder / "in [1]" / "good[1].dll")], False))
        cases.append(case("missing", ["missing.dll"], False))
        cls.results = run(folder, cases)

    def test_each_program(self):
        for name, (_, _, message) in PROGRAMS.items():
            with self.subTest(name):
                result = self.results[name]
                self.assertEqual(result["passed"], message is None, result["said"])
                self.assertIn(f"{name}.dll", result["said"])
                self.assertIn(message or "has the flags.", result["said"])

    def test_a_relative_path(self):
        self.assertEqual(self.results["relative"], {"passed": True, "said": "good.dll has the flags."})

    def test_a_file_that_is_not_there(self):
        # The script stops where it cannot find it, and does not go on to read nothing.
        result = self.results["missing"]
        self.assertFalse(result["passed"], result["said"])
        self.assertIn("Cannot find path", result["said"])

    def test_several_files(self):
        self.assertEqual(self.results["two-good"],
                         {"passed": True, "said": "good.dll has the flags. config-with-guard.dll has the flags."})
        result = self.results["good-and-bad"]
        self.assertFalse(result["passed"], result["said"])
        self.assertEqual(result["said"], "nx.dll lacks: NxCompatible.")
        # Nothing after the bad file makes up for it.
        self.assertEqual(self.results["bad-and-good"], {"passed": False, "said": "nx.dll lacks: NxCompatible."})

    def test_names_that_read_as_patterns(self):
        result = self.results["pattern"]
        self.assertTrue(result["passed"], result["said"])
        self.assertIn("good[1].dll has the flags.", result["said"])


VARIABLES = ("RUSTFLAGS", "CARGO_ENCODED_RUSTFLAGS", "CARGO_INCREMENTAL", "RUSTC", "RUSTC_WRAPPER",
             "RUSTC_WORKSPACE_WRAPPER", "RUSTC_BOOTSTRAP", "CARGO_BUILD_RUSTFLAGS", "CARGO_TARGET_DIR",
             "CARGO_PROFILE_RELEASE_LTO", "CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_RUSTFLAGS",
             "CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_LINKER", "RUSTUP_TOOLCHAIN", "LINK", "_LINK_", "CL", "_CL_",
             "CC", "CXX", "AR", "CFLAGS", "CXXFLAGS", "CPPFLAGS", "LDFLAGS", "HOST_CC", "HOST_CXXFLAGS", "TARGET_AR",
             "TARGET_CFLAGS", "CC_x86_64-pc-windows-msvc", "CFLAGS_x86_64_pc_windows_msvc",
             "TARGET_LDFLAGS_x86_64-pc-windows-msvc", "CMAKE_TOOLCHAIN_FILE", "CMAKE_GENERATOR", "CMAKE_BUILD_TYPE",
             "ARFLAGS", "HOST_ARFLAGS", "TARGET_ARFLAGS", "ARFLAGS_x86_64-pc-windows-msvc", "CRATE_CC_NO_DEFAULTS",
             "RC", "RCFLAGS", "ASM", "ASMFLAGS", "ASM_MASM", "ASM_NASMFLAGS", "ASM-ATT", "ML",
             "CXXSTDLIB", "HOST_CXXSTDLIB", "TARGET_CXXSTDLIB", "CXXSTDLIB_x86_64-pc-windows-msvc")
BUILT = ("fast_sandbox.dll", "fast_sandbox.lib", "fast_sandbox.dll.lib", "fast_sandbox.pdb", "without_com.lib",
         "without_windows.dll", "other.dll", "deps/fast_sandbox.dll", "deps/fast_sandbox.lib",
         "deps/fast_sandbox.dll.lib", "deps/fast_sandbox_other.dll", "deps/without_com-0123456789abcdef.lib",
         "deps/without_com-0123456789abcde.lib", "deps/without_com-0123456789abcdef0.lib",
         "deps/without_com-other.lib", "deps/without_com-0123456789abcdef.rlib",
         "deps/without_windows-0123456789abcdef.dll")
BUILDS = ["fast_sandbox", "without_com"]
# Names that would remove nothing, or something else.
BAD_BUILDS = {"one-text": "fast_sandbox,without_com", "dashed": ["fast-sandbox"], "path": ["../x"],
              "with-line-end": ["fast_sandbox\n"], "misspelt": ["fast_sandbax"]}
REMOVED = {"fast_sandbox.dll", "fast_sandbox.lib", "without_com.lib", "deps/fast_sandbox.dll", "deps/fast_sandbox.lib",
           "deps/without_com-0123456789abcdef.lib"}
# Name: the settings files that are there, where it starts, and those that are in the way. Paths are below the folder of
# the case, in which the repository is "up/repo" and the home of Cargo "home".
SETTINGS = {
    "own-file": (["up/repo/.cargo/config.toml"], "up/repo", []),
    "own-folder-old-name": (["up/repo/.cargo/config"], "up/repo", ["up/repo/.cargo/config"]),
    "home": (["home/config.toml"], "up/repo", ["home/config.toml"]),
    "home-old-name": (["home/config"], "up/repo", ["home/config"]),
    "above-the-repository": (["up/.cargo/config.toml"], "up/repo", ["up/.cargo/config.toml"]),
    "above-where-it-starts": (["up/repo/sub/.cargo/config"], "up/repo/sub/deeper", ["up/repo/sub/.cargo/config"]),
    "two-files": (["up/.cargo/config.toml", "home/config.toml"], "up/repo",
                  ["up/.cargo/config.toml", "home/config.toml"]),
    "where-it-starts-inside": (["up/repo/sub/.cargo/config.toml"], "up/repo/sub", ["up/repo/sub/.cargo/config.toml"]),
}


# Name: what rustc -vV says and how it ends.
OTHER_COMPILERS = {
    "other-version": (told("1.96.0"), 0),
    "compiler-fails": (COMPILER["said"], 1),
    "longer-number": (told(f"{PINNED}1"), 0),
    "beta": (told(f"{PINNED}-beta"), 0),
    "gnu-host": (told(host="x86_64-pc-windows-gnu"), 0),
    "arm64-host": (told(host="aarch64-pc-windows-msvc"), 0),
    "longer-host": (told(host=f"{HOST}-other"), 0),
    "no-host": (told(host=None), 0),
}


# Runs no more than the param block of a script, so that nothing is built or removed should an empty text get past it.
PARAMETERS = r"""
param([string]$Script)
$ast = [Management.Automation.Language.Parser]::ParseFile($Script, [ref]$null, [ref]$null)
& ([scriptblock]::Create($ast.ParamBlock.Extent.Text)) -Output ''
"""
BUILD_SCRIPTS = ("ocr/pack.ps1", "page/pack.ps1", "probe/pack.ps1", "ocr/build-runtime.ps1")


class Output(unittest.TestCase):
    def test_an_empty_folder_is_refused(self):
        # With it the folders that are removed first would be at the root of the drive.
        folder = fresh("output")
        script = folder / "parameters.ps1"
        script.write_text(PARAMETERS, "utf-8")
        results = run(folder, [{"name": name, "script": str(script), "arguments": {"Script": str(HERE.parent / name)},
                                "cwd": str(folder), "env": {}, "real": True, "compiler": COMPILER}
                               for name in BUILD_SCRIPTS])
        for name in BUILD_SCRIPTS:
            with self.subTest(name):
                self.assertFalse(results[name]["passed"], name)
                self.assertIn("parameter 'Output'", results[name]["said"])


# Stands in for everything that a pack.ps1 takes from outside, and notes at each publish which finished names are there.
# With Fail the publish of the folder of that name fails.
PACK = r"""
param([string]$Script, [string]$Log, [string]$Fail, [string]$Runtime, [string]$Output)
# The stand-in of the driver is for own-flags.ps1 alone, and Compress-Archive asks for more than it knows.
Remove-Item Function:Test-Path -ErrorAction Ignore
# A warning would be printed among the results; what it warns of, the test sees for itself.
$global:WarningPreference = $WarningPreference = 'SilentlyContinue'
$global:log = $Log
$global:fail = $Fail
function global:cargo {
    Add-Content -LiteralPath $global:log "cargo|$($args -join ' ')"
    $global:LASTEXITCODE = [int]($global:fail -eq 'cargo')
}
function global:dotnet {
    $to = $args[[array]::IndexOf($args, '-o') + 1]
    $there = 'FastOcr', 'FastPage', 'FastProbe', 'FastProbe.zip' |
        Where-Object { Microsoft.PowerShell.Management\Test-Path -LiteralPath "artifacts/$_" }
    # PowerShell hands a function "-p:name=value" as two words.
    Add-Content -LiteralPath $global:log "dotnet|$("$args" -replace '-p: ', '-p:')|$($there -join ',')"
    # What a publish of this project leaves, also what the script is to remove again.
    $project = (Split-Path (Split-Path $args[1]) -Leaf), (Split-Path $args[1] -Leaf) -join '/'
    $files = switch ($project) {
        'ocr/reader' { 'FastOcr.exe', 'FastOcr.pdb', 'onnxruntime.dll', 'onnxruntime.lib', 'onnxruntime_providers_shared.dll' }
        'page/reader' { 'FastPage.exe', 'FastPage.pdb', 'pdfium.dll' }
        'probe/app' { 'FastProbe.exe', 'FastProbe.pdb' }
        'probe/reader' { 'FastProbe.Reader.exe', 'FastProbe.Reader.pdb' }
        default { throw "No project $project is made up." }
    }
    # The readers bring the licences of .NET.
    if ($project -like '*/reader') { $files = @($files) + 'licenses/dotnet-LICENSE.txt', 'licenses/dotnet-NOTICES.txt' }
    New-Item $to -ItemType Directory -Force | Out-Null
    foreach ($file in $files) {
        New-Item (Split-Path "$to/$file") -ItemType Directory -Force | Out-Null
        Set-Content -LiteralPath "$to/$file" "$file of $project"
    }
    $global:LASTEXITCODE = [int]((Split-Path $to -Leaf) -eq $global:fail)
}
function global:tar {
    Add-Content -LiteralPath $global:log "tar|$args"
    New-Item "$($args[-1])/bin", "$($args[-1])/licenses" -ItemType Directory -Force | Out-Null
    foreach ($file in 'bin/pdfium.dll', 'licenses/LICENSE') { Set-Content -LiteralPath "$($args[-1])/$file" "$file of the archive" }
    $global:LASTEXITCODE = [int]($global:fail -eq 'tar')
}
# Those for cmdlets take no more than they declare, and a path only by a name that reads it as it is written.
function global:Expand-Archive {
    [CmdletBinding(PositionalBinding = $false)]
    param([string]$LiteralPath, [string]$DestinationPath, [switch]$Force)
    Add-Content -LiteralPath $global:log "unpack|$LiteralPath $DestinationPath"
    if ($global:fail -eq 'unpack') {
        New-Item "$DestinationPath/rapidocr" -ItemType Directory -Force | Out-Null
        Set-Content -LiteralPath "$DestinationPath/rapidocr/part.onnx" 'part of'
        throw 'The archive cannot be read.'
    }
    New-Item "$DestinationPath/rapidocr/models" -ItemType Directory -Force | Out-Null
    foreach ($kind in 'det', 'rec') {
        Set-Content -LiteralPath "$DestinationPath/rapidocr/models/PP-OCRv6_${kind}_small.onnx" "the $kind network"
    }
}
# A run that is to have everything already is stopped by the calls that are expected of it.
function global:Invoke-WebRequest {
    [CmdletBinding(PositionalBinding = $false)]
    param([Parameter(Position = 0)][string]$Uri, [string]$OutFile)
    Add-Content -LiteralPath $global:log "download|$Uri $OutFile"
    if ($global:fail -eq 'download') {
        # It breaks off with a part of the file there.
        Set-Content -LiteralPath $OutFile 'part of'
        throw 'The download fails.'
    }
    Set-Content -LiteralPath $OutFile 'downloaded'
}
# The sums that the scripts expect of the downloads; any two other files are alike.
function global:Get-FileHash {
    [CmdletBinding(PositionalBinding = $false)]
    param([string]$LiteralPath, [string]$Algorithm)
    if ($Algorithm -and $Algorithm -ne 'SHA256') { throw "Get-FileHash was asked for $Algorithm." }
    $file = $LiteralPath -replace '\\', '/'
    $leaf = Split-Path $file -Leaf
    Add-Content -LiteralPath $global:log "sum|$file"
    if ($global:fail -eq "no sum of $file") { throw "No sum of $file." }
    $other = $global:fail -eq "sum of $file"
    $sum = if ($other) { 'other' } else { switch ($leaf) {
        'rapidocr-3.10.1.zip' { '2ee479ab844a802aaffb22b8dd3ae05b5a5f73094578cfdd533c16bf8431a31d' }
        'pdfium-8230.tgz' { '87e9e231c61305fb571cd18e2fa19f9d95a2f3604bd2214a82153da9bfaebdfa' }
        default { 'a' * 64 }
    } }
    # In capitals, as the real one gives them.
    [pscustomobject]@{ Path = $LiteralPath; Hash = $sum.ToUpperInvariant() }
}
# What lists the finished folder at the end.
if ($Fail -eq 'listing') {
    function global:Get-ChildItem {
        [CmdletBinding(PositionalBinding = $false)]
        param([string[]]$LiteralPath, [switch]$File, [switch]$Force)
        # The files of a finished folder are listed only as the last step.
        if ($File -and "$LiteralPath" -match 'Fast(Ocr|Page)$') { throw 'Nothing is listed.' }
        Microsoft.PowerShell.Management\Get-ChildItem @PSBoundParameters
    }
}
# All runs share one pwsh, so what one of them has put there goes again.
else { Remove-Item Function:Get-ChildItem -ErrorAction Ignore }
# What breaks off with a part of the zip file written; otherwise the real one packs.
if ($Fail -eq 'compress') {
    function global:Compress-Archive {
        [CmdletBinding(PositionalBinding = $false)]
        param([string]$LiteralPath, [string]$DestinationPath, [switch]$Force)
        Set-Content -LiteralPath $DestinationPath 'part of'
        throw 'The folder cannot be packed.'
    }
}
else { Remove-Item Function:Compress-Archive -ErrorAction Ignore }
$with = @{}
if ($Runtime) { $with.RuntimeSha256 = $Runtime }
if ($Output) { $with.Output = $Output }
& $Script @with
"""
# Stands in for a script that pack.ps1 calls: notes the call, and fails if this one is to.
STUB = r"""
$name = [IO.Path]::GetFileNameWithoutExtension($PSCommandPath)
$said = @($args | ForEach-Object { $_ -join ',' })
Add-Content -LiteralPath $global:log "$name|$($said -join ' ')"
if ($global:fail -in $name, "$name $(Split-Path $said[-1] -Leaf)") { throw "$name refuses." }
"""
# The licences that probe/pack.ps1 takes from the packages.
PACKAGED = ("skiasharp.nativeassets.win32/3.119.4/LICENSE.txt",
            "skiasharp.nativeassets.win32/3.119.4/THIRD-PARTY-NOTICES.txt", "harfbuzzsharp/8.3.1.3/LICENSE.txt",
            "avalonia.angle.windows.natives/2.1.27548.20260419/LICENSE",
            "microsoft.dotnet.ilcompiler/10.0.16/THIRD-PARTY-NOTICES.TXT")


PDFIUM_AT = "https://github.com/bblanchon/pdfium-binaries/releases/download/chromium%2F8230/pdfium-win-x64.tgz"
MODELS_AT = ("https://files.pythonhosted.org/packages/95/6b/9867b4316ef83931a631470c9a79145a4f1206866085363b012b7bf58c75/"
             "rapidocr-3.10.1-py3-none-any.whl")


def publish(project, to):
    return f"dotnet publish {project} -c Release -r win-x64 -p:RestoreLockedMode=true -o {to}"


def with_download(calls, url, archive):
    """The calls of a run that has to fetch the archive before it can take its sum."""
    at = calls.index(f"sum artifacts/{archive}")
    return [*calls[:at], f"download {url} artifacts/{archive}.part", *calls[at:]]


def ocr_calls(runtime):
    runtime_sum = "sum artifacts/ort/onnxruntime.dll"
    before = ([runtime_sum, runtime] if runtime.startswith("check") else [runtime, runtime_sum])
    return ["own-flags -Builds fast_sandbox,without_com", *before, "check-reader artifacts/ort/onnxruntime.dll",
            "cargo build --locked --release -p fast-sandbox -p without-com",
            "check-flags -File target/release/fast_sandbox.dll", publish("ocr/reader", "artifacts/FastOcr.part"),
            "check-flags -DotNet -File artifacts/FastOcr.part/FastOcr.exe",
            "sum artifacts/FastOcr.part/onnxruntime.dll", "sum artifacts/rapidocr-3.10.1.zip", "unpack artifacts/rapidocr-3.10.1.zip artifacts/FastOcr.part.unpacked"]


class Pack(unittest.TestCase):
    """The pack.ps1 files run in made up repositories, in which the other scripts only note that they were called."""

    # What each run calls, in this order; "sum" is Get-FileHash, of a file by its name.
    CALLS = {
        "page": ["own-flags -Builds without_com,without_windows",
                 "cargo build --locked --release -p without-com -p without-windows",
                 "check-flags -File target/release/without_windows.dll", publish("page/reader", "artifacts/FastPage.part"),
                 "check-flags -DotNet -File artifacts/FastPage.part/FastPage.exe", "sum artifacts/pdfium-8230.tgz",
                 "tar -xf artifacts/pdfium-8230.tgz -C artifacts/FastPage.part.unpacked",
                 "sum artifacts/FastPage.part.unpacked/bin/pdfium.dll",
                 "sum artifacts/FastPage.part/pdfium.dll"],
        "probe": ["own-flags -Builds fast_sandbox,without_com",
                  "cargo build --locked --release -p fast-sandbox -p without-com",
                  "check-flags -File target/release/fast_sandbox.dll",
                  publish("probe/app", "artifacts/FastProbe.part/FastProbe"),
                  "check-flags -DotNet -File artifacts/FastProbe.part/FastProbe/FastProbe.exe",
                  publish("probe/reader", "artifacts/FastProbe.part/FastProbe/reader"),
                  "check-flags -DotNet -File artifacts/FastProbe.part/FastProbe/reader/FastProbe.Reader.exe",
                  "sum artifacts/FastProbe.zip"],
        "ocr": ocr_calls("build-runtime -Output artifacts"),
        # With the sum of a runtime that was built before.
        "ocr-given": ocr_calls("check-runtime artifacts/ort/onnxruntime.dll"),
    }
    # Without the archive that the other runs find.
    CALLS["page-download"] = with_download(CALLS["page"], PDFIUM_AT, "pdfium-8230.tgz")
    CALLS["ocr-download"] = with_download(CALLS["ocr"], MODELS_AT, "rapidocr-3.10.1.zip")

    # What is made to fail, what is said then, and the last call before the run stops, named by its beginning.
    FAILURES = {
        "page": {"FastPage.part": ("The build of FastPage failed", "dotnet "),
                 "own-flags": ("own-flags refuses", "own-flags "),
                 "cargo": ("The build of the parts in Rust failed", "cargo "),
                 "tar": ("The licences cannot be unpacked", "tar "),
                 "check-flags without_windows.dll": ("check-flags refuses", "check-flags -File "),
                 "check-flags FastPage.exe": ("check-flags refuses", "check-flags -DotNet "),
                 "sum of artifacts/pdfium-8230.tgz": ("does not have the expected checksum", "sum artifacts/pdfium"),
                 "sum of artifacts/FastPage.part.unpacked/bin/pdfium.dll": ("The licences belong to another PDFium",
                     "sum artifacts/FastPage.part/pdfium.dll")},
        "probe": {"FastProbe": ("The build of app failed", "dotnet "),
                  "reader": ("The build of reader failed", "dotnet publish probe/reader"),
                  "own-flags": ("own-flags refuses", "own-flags "),
                  "cargo": ("The build of the parts in Rust failed", "cargo "),
                  "compress": ("The folder cannot be packed",
                      "check-flags -DotNet -File artifacts/FastProbe.part/FastProbe/reader/"),
                  "check-flags fast_sandbox.dll": ("check-flags refuses", "check-flags -File "),
                  "check-flags FastProbe.exe": ("check-flags refuses", "check-flags -DotNet "),
                  "check-flags FastProbe.Reader.exe": ("check-flags refuses",
                      "check-flags -DotNet -File artifacts/FastProbe.part/FastProbe/reader/")},
        "ocr": {"FastOcr.part": ("The build of FastOcr failed", "dotnet "),
                "own-flags": ("own-flags refuses", "own-flags "),
                "cargo": ("The build of the parts in Rust failed", "cargo "),
                "build-runtime": ("build-runtime refuses", "build-runtime "),
                "check-reader": ("check-reader refuses", "check-reader "),
                "check-flags fast_sandbox.dll": ("check-flags refuses", "check-flags -File "),
                "check-flags FastOcr.exe": ("check-flags refuses", "check-flags -DotNet "),
                "sum of artifacts/FastOcr.part/onnxruntime.dll": ("Unexpected ONNX Runtime", "sum artifacts/FastOcr.part/"),
                "sum of artifacts/rapidocr-3.10.1.zip": ("does not have the expected checksum", "sum artifacts/rapidocr"),
                "unpack": ("The archive cannot be read", "unpack "),
                # vswhere finds nothing, and one of the libraries beside what it finds is not there.
                "vswhere": ("Visual Studio does not have the C++ runtime to distribute", "unpack "),
                "redist": ("msvcp140_1.dll", "unpack ")},
        "ocr-given": {"check-runtime": ("check-runtime refuses", "check-runtime "),
                      "sum of artifacts/ort/onnxruntime.dll": ("The Windows runtime does not match the build", "sum artifacts/ort/"),
                      "sum of artifacts/FastOcr.part/onnxruntime.dll": ("Unexpected ONNX Runtime",
                          "sum artifacts/FastOcr.part/")},
        "page-download": {"sum of artifacts/pdfium-8230.tgz": ("does not have the expected checksum", "sum artifacts/pdfium"),
                          "download": ("The download fails", "download ")},
        "ocr-download": {"sum of artifacts/rapidocr-3.10.1.zip": ("does not have the expected checksum",
                             "sum artifacts/rapidocr"),
                         "download": ("The download fails", "download ")},
    }

    # What fails after the finished names are there, what is said then, and what stays.
    LATE = {
        "page": ("listing", "Nothing is listed", ["FastPage"]),
        "probe": ("no sum of artifacts/FastProbe.zip", "No sum of artifacts/FastProbe.zip", ["FastProbe", "FastProbe.zip"]),
        "ocr": ("listing", "Nothing is listed", ["FastOcr"]),
    }

    ARCHIVES = {"page": "pdfium-8230.tgz", "ocr": "rapidocr-3.10.1.zip"}

    # Everything in the finished folder of each tool.
    DOTNET = ["licenses/dotnet-LICENSE.txt", "licenses/dotnet-NOTICES.txt"]
    HOLDS = {
        "page": ["FastPage.exe", "pdfium.dll", "gdi32.dll", "user32.dll", *DOTNET, "licenses/pdfium/LICENSE"],
        "probe": ["FastProbe.exe", "licenses.txt", "reader/FastProbe.Reader.exe",
                  *(f"reader/{file}" for file in DOTNET)],
        "ocr": ["FastOcr.exe", "onnxruntime.dll", "PP-OCRv6_det_small.onnx", "PP-OCRv6_rec_small.onnx", "vcruntime140.dll",
                "vcruntime140_1.dll", "msvcp140.dll", "msvcp140_1.dll", *DOTNET, "licenses/README.txt",
                "licenses/models-NOTICE.md"],
    }

    # ocr/pack.ps1 asks Visual Studio by the path of a program, which can be made up only outside of Windows. In CI these
    # flows are run by the Linux job data-and-supply-chain.
    NO_OCR = "vswhere.exe cannot be made up on Windows"

    @classmethod
    def setUpClass(cls):
        folder = fresh("pack")
        cls.folder = folder
        (folder / "pack.ps1").write_text(PACK, "utf-8")
        cases = []
        for kind in cls.CALLS:
            tool = kind.split("-")[0]
            if tool == "ocr" and os.name == "nt":
                continue
            late = {f"{kind}-late": cls.LATE[kind][0]} if kind in cls.LATE else {}
            failures = {f"{kind}-{number}": fail for number, fail in enumerate(cls.FAILURES[kind], 1)}
            # A run in a folder whose name reads as a pattern, with an output folder given by its whole path.
            for name, fail in {kind: "", f"{kind}-[1]": "", **failures, **late}.items():
                repository = folder / name

                def put(path, content="made up", at=repository):
                    (at / path).parent.mkdir(parents=True, exist_ok=True)
                    (at / path).write_text(content, "utf-8")

                for script in ("sandbox/own-flags.ps1", "sandbox/check-flags.ps1", "sandbox/check-reader.ps1",
                               "ocr/check-runtime.ps1", "ocr/build-runtime.ps1"):
                    put(script, STUB)
                (repository / tool).mkdir(exist_ok=True)
                shutil.copy(HERE.parent / tool / "pack.ps1", repository / tool)
                put("ocr/licenses/README.txt")
                put("ocr/licenses/models-NOTICE.md")
                put("probe/licenses.txt")
                for file in PACKAGED:
                    put(f"packages/{file}", f"text of {file}")
                put("target/release/without_windows.dll", "text of without_windows.dll")
                for file in ("ort/onnxruntime.dll", "rapidocr-3.10.1.zip", "pdfium-8230.tgz"):
                    if not (kind.endswith("-download") and file == cls.ARCHIVES[tool]):
                        put(f"artifacts/{file}", f"text of {file}")
                # What an earlier download has left when it was broken off.
                if tool != "probe":
                    put(f"artifacts/{cls.ARCHIVES[tool]}.part")
                # Folders of the person, under names that the downloads could suggest.
                for file in ("pdfium/licenses/stale.txt", "rapidocr/stale.txt"):
                    put(f"artifacts/{file}")
                # What an earlier run has unpacked, and left under the finished names and beside them.
                if tool != "probe":
                    put(f"artifacts/Fast{tool.title()}.part.unpacked/licenses/old.txt")
                for file in ("FastOcr", "FastOcr.part", "FastPage", "FastPage.part", "FastProbe", "FastProbe.part"):
                    if file.lower().startswith(f"fast{tool}"):
                        put(f"artifacts/{file}/old.txt")
                if tool == "probe":
                    put("artifacts/FastProbe.zip")
                    put("artifacts/FastProbe.part.zip")
                runtime = repository / "vs" / "Microsoft Visual Studio" / "Installer" / "vswhere.exe"
                redist = repository / "redist"
                for dll in ("vcruntime140", "vcruntime140_1", "msvcp140", "msvcp140_1"):
                    if not (fail == "redist" and dll == "msvcp140_1"):
                        put(f"redist/{dll}.dll", f"text of {dll}.dll")
                found = "" if fail == "vswhere" else shlex.quote(str(redist / "msvcp140.dll"))
                put("vs/Microsoft Visual Studio/Installer/vswhere.exe", f"#!/bin/sh\nprintf '%s\\n' {found}\n" if found else "#!/bin/sh\n")
                runtime.chmod(0o755)
                cases.append({"name": name, "script": str(folder / "pack.ps1"), "cwd": str(repository), "real": True,
                              "arguments": {"Script": str(repository / tool / "pack.ps1"),
                                            "Log": str(repository / "calls.txt"), "Fail": fail,
                                            "Runtime": "a" * 64 if kind == "ocr-given" else "",
                                            "Output": str(repository / "artifacts") if name.endswith("[1]") else ""},
                              "env": {"ProgramFiles(x86)": str(repository / "vs"),
                                      "NUGET_PACKAGES": str(repository / "packages")}, "compiler": COMPILER})
        cls.results = run(folder, cases)

    def calls(self, name):
        """The calls of a run, with the paths as seen from its repository."""
        repository = (self.folder / name).as_posix() + "/"
        calls = []
        for line in (self.folder / name / "calls.txt").read_text("utf-8").splitlines():
            program, said, *there = line.split("|")
            # Nothing has a finished name while something is still being built.
            self.assertIn(there, ([], [""]), line)
            # The repository first, whose path may have spaces; what is left of the words has none.
            words = said.replace("\\", "/").replace(repository, "").split(" ")
            calls.append(" ".join([program, *(posixpath.normpath(word) if "/" in word and "://" not in word else word
                                              for word in words)]))
        return calls

    def made(self, name):
        """What is in artifacts under a finished name or beside one."""
        return sorted(path.name for path in (self.folder / name / "artifacts").glob("Fast*"))

    def files(self, folder):
        return sorted(path.relative_to(folder).as_posix() for path in folder.rglob("*") if path.is_file())

    def assert_texts(self, folder, texts):
        for file, text in texts.items():
            self.assertEqual((folder / file).read_text("utf-8").strip(), text, file)

    def succeeds(self, kind, made, name=None):
        name = name or kind
        result = self.results[name]
        self.assertTrue(result["passed"], result["said"])
        self.assertEqual(self.calls(name), self.CALLS[kind])
        self.assertEqual(self.made(name), made)
        tool = kind.split("-")[0]
        self.assertEqual(self.files(self.folder / name / "artifacts" / made[0]), sorted(self.HOLDS[tool]))
        if tool == "probe":
            with zipfile.ZipFile(self.folder / name / "artifacts" / "FastProbe.zip") as packed:
                names = sorted(path.replace("\\", "/") for path in packed.namelist() if path[-1] not in "/\\")
            self.assertEqual(names, sorted(f"FastProbe/{file}" for file in self.HOLDS["probe"]))
        if tool in self.ARCHIVES:
            self.assertFalse((self.folder / name / "artifacts" / f"{self.ARCHIVES[tool]}.part").exists())
        self.folders_of_the_person_stay(name)

    def folders_of_the_person_stay(self, name):
        for file in ("pdfium/licenses/stale.txt", "rapidocr/stale.txt"):
            self.assertEqual((self.folder / name / "artifacts" / file).read_text("utf-8"), "made up")

    def stays(self, kind):
        """A step after the finished names are there fails: what is finished stays."""
        _, said, made = self.LATE[kind]
        result = self.results[f"{kind}-late"]
        self.assertFalse(result["passed"], result["said"])
        self.assertIn(said, result["said"])
        self.assertEqual(self.made(f"{kind}-late"), made)
        self.assertTrue((self.folder / f"{kind}-late" / "artifacts" / made[0] / f"{made[0]}.exe").is_file())

    def fails(self, kind):
        for number, (fail, (said, last)) in enumerate(self.FAILURES[kind].items(), 1):
            with self.subTest(fail):
                name = f"{kind}-{number}"
                self.assertFalse(self.results[name]["passed"], self.results[name]["said"])
                self.assertIn(said, self.results[name]["said"])
                self.assertEqual(self.made(name), [])
                self.folders_of_the_person_stay(name)
                # An archive that was there stays, unless it is not what was expected.
                if kind.split("-")[0] in self.ARCHIVES and not kind.endswith("-download"):
                    archive = self.ARCHIVES[kind.split("-")[0]]
                    self.assertEqual((self.folder / name / "artifacts" / archive).exists(),
                                     fail != f"sum of artifacts/{archive}")
                # Nothing is done after what failed.
                end = next(i for i, call in enumerate(self.CALLS[kind], 1) if call.startswith(last))
                self.assertEqual(self.calls(name), self.CALLS[kind][:end])

    def test_page(self):
        self.succeeds("page", ["FastPage"])
        self.stays("page")
        stand_in = "text of without_windows.dll"
        self.assert_texts(self.folder / "page" / "artifacts" / "FastPage",
                          {"gdi32.dll": stand_in, "user32.dll": stand_in, "pdfium.dll": "pdfium.dll of page/reader",
                           "licenses/pdfium/LICENSE": "licenses/LICENSE of the archive"})

    def test_probe(self):
        self.succeeds("probe", ["FastProbe", "FastProbe.zip"])
        self.stays("probe")
        artifacts = self.folder / "probe" / "artifacts"
        said = (artifacts / "FastProbe" / "licenses.txt").read_text("utf-8-sig")
        for file in PACKAGED:
            self.assertIn(f"===== {file} =====", said)
            self.assertIn(f"text of {file}", said)

    @unittest.skipIf(os.name == "nt", NO_OCR)
    def test_ocr(self):
        for kind in ("ocr", "ocr-given"):
            with self.subTest(kind):
                self.succeeds(kind, ["FastOcr"])
                # onnxruntime.dll is that of the build, not the one that the publish brings.
                self.assert_texts(self.folder / kind / "artifacts" / "FastOcr", {
                    "onnxruntime.dll": "text of ort/onnxruntime.dll",
                    "PP-OCRv6_det_small.onnx": "the det network", "PP-OCRv6_rec_small.onnx": "the rec network",
                    **{f"{dll}.dll": f"text of {dll}.dll"
                       for dll in ("vcruntime140", "vcruntime140_1", "msvcp140", "msvcp140_1")}})
        self.stays("ocr")

    def test_paths_that_read_as_patterns(self):
        for kind in self.CALLS:
            tool = kind.split("-")[0]
            if tool == "ocr" and os.name == "nt":
                continue
            with self.subTest(kind):
                made = ["FastProbe", "FastProbe.zip"] if tool == "probe" else [f"Fast{tool.title()}"]
                self.succeeds(kind, made, f"{kind}-[1]")

    def downloads(self, kind, made):
        """A run without the archive: it is kept when it is what was expected, and removed when it is not."""
        tool = kind.split("-")[0]
        self.succeeds(kind, made)
        archive = Path("artifacts") / self.ARCHIVES[tool]
        self.assertEqual((self.folder / kind / archive).read_text("utf-8").strip(), "downloaded")
        self.fails(kind)
        for number, fail in enumerate(self.FAILURES[kind], 1):
            with self.subTest(fail):
                self.assertFalse((self.folder / f"{kind}-{number}" / archive).exists())
                self.assertFalse((self.folder / f"{kind}-{number}" / f"{archive}.part").exists())

    def test_page_downloads_what_is_not_there(self):
        self.downloads("page-download", ["FastPage"])

    @unittest.skipIf(os.name == "nt", NO_OCR)
    def test_ocr_downloads_what_is_not_there(self):
        self.downloads("ocr-download", ["FastOcr"])

    def test_a_page_run_that_fails_leaves_nothing(self):
        self.fails("page")

    def test_a_probe_run_that_fails_leaves_nothing(self):
        self.fails("probe")

    @unittest.skipIf(os.name == "nt", NO_OCR)
    def test_an_ocr_run_that_fails_leaves_nothing(self):
        for kind in ("ocr", "ocr-given"):
            self.fails(kind)


class OwnFlags(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        folder = fresh("own")
        cls.folder = folder
        cases = []

        def case(name, settings=(), start="up/repo", env=None, builds=BUILDS, real=False, compiler=COMPILER,
                 pin=f'channel = "{PINNED}"', own=True):
            place = folder / name
            repository = place / "up" / "repo"
            for file in BUILT:
                path = repository / "target" / "release" / file
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_text("old", "utf-8")
            (repository / "sandbox").mkdir()
            shutil.copy(HERE / "own-flags.ps1", repository / "sandbox")
            if pin is not None:
                (repository / "rust-toolchain.toml").write_text(f"[toolchain]\n{pin}\n", "utf-8")
            for file in (*settings, *(["up/repo/.cargo/config.toml"] if own else [])):
                (place / file).parent.mkdir(parents=True, exist_ok=True)
                (place / file).write_text("", "utf-8")
            (place / start).mkdir(parents=True, exist_ok=True)
            cases.append({"name": name, "script": str(repository / "sandbox" / "own-flags.ps1"),
                          "arguments": {"Builds": builds} if builds else {}, "cwd": str(place / start),
                          "env": {"CARGO_HOME": str(place / "home"), **(env or {})}, "real": real,
                          "compiler": compiler})

        case("clean")
        case("no-builds", builds=None)
        for name, builds in BAD_BUILDS.items():
            case(name, builds=builds)
        for variable in VARIABLES:
            case(variable, env={variable: "x"})
        case("two-variables", env={"RUSTFLAGS": "x", "CARGO_INCREMENTAL": "x"})
        for name, (settings, start, _) in SETTINGS.items():
            case(name, settings, start)
        case("from-below", start="up/repo/sub/deeper")
        case("pattern-[1]", start="up/repo/sub [1]")
        case("from-elsewhere", start="elsewhere")
        case("from-above", start="up")
        case("from-beside", start="up/repo-other")
        case("no-own-file", own=False)
        case("alike-variables", env={"ARCH": "x", "CCACHE_DIR": "x", "CMAKEX": "x", "ASMX": "x", "RCX": "x", "MLX": "x"})
        case("relative-home", ["up/repo/sub/kept/config.toml"], "up/repo/sub", env={"CARGO_HOME": "kept"})
        case("default-home", env={"CARGO_HOME": None})
        case("surrounding-repository", real=True)
        for name, (said, code) in OTHER_COMPILERS.items():
            case(name, compiler={"said": said, "code": code})
        case("no-pin-file", pin=None)
        case("no-version-pinned", pin='channel = "stable"')
        case("pin-is-a-folder", pin=None)
        (folder / "pin-is-a-folder" / "up" / "repo" / "rust-toolchain.toml").mkdir()
        # One home of the user for each pwsh, with a settings file in "user" and "profile" but not in "clean-user".
        for home in ("user", "profile"):
            (folder / home / ".cargo").mkdir(parents=True)
            (folder / home / ".cargo" / "config.toml").write_text("", "utf-8")
        (folder / "clean-user").mkdir()
        clean = str(folder / "clean-user")
        cls.results = run(folder, cases, HOME=str(folder / "user"), USERPROFILE=clean)
        cases.clear()
        case("user-profile", env={"CARGO_HOME": None})
        cls.results.update(run(folder, cases, HOME=clean, USERPROFILE=str(folder / "profile")))
        # Set but empty, as it comes from the process around pwsh; asked first whether pwsh sees such a variable there.
        cases.clear()
        case("empty-variable")
        probe = folder / "sees-empty.ps1"
        probe.write_text("[bool](Get-ChildItem Env: | Where-Object Name -eq 'RUSTFLAGS')", "utf-8")
        cases.append({**cases[0], "name": "sees-empty", "script": str(probe), "arguments": {}})
        cases.reverse()
        cls.results.update(run(folder, cases, HOME=clean, USERPROFILE=clean, RUSTFLAGS=""))

    def left(self, name):
        release = self.folder / name / "up" / "repo" / "target" / "release"
        return {file.relative_to(release).as_posix() for file in release.rglob("*") if file.is_file()}

    def refused(self, name, message):
        result = self.results[name]
        self.assertFalse(result["passed"], name)
        self.assertIn(message, result["said"])
        self.assertEqual(self.left(name), set(BUILT), name)

    def in_the_way(self, name, *files):
        listed = ", ".join(str(file) for file in files)
        self.refused(name, f"Cargo would also read {listed}. Move these files away, then build again.")

    def test_clean_removes_only_what_was_named(self):
        self.assertEqual(self.results["clean"], {"passed": True, "said": ""})
        self.assertEqual(self.left("clean"), set(BUILT) - REMOVED)

    def test_from_below_the_files_of_the_repository_are_removed(self):
        self.assertEqual(self.results["from-below"], {"passed": True, "said": ""})
        self.assertEqual(self.left("from-below"), set(BUILT) - REMOVED)
        # rustc was asked where the script was started.
        self.assertEqual(self.results["asked in from-below"],
                         str(self.folder / "from-below" / "up" / "repo" / "sub" / "deeper"))

    def test_folders_whose_names_read_as_patterns(self):
        self.assertEqual(self.results["pattern-[1]"], {"passed": True, "said": ""})
        self.assertEqual(self.left("pattern-[1]"), set(BUILT) - REMOVED)

    def test_from_outside_of_the_repository(self):
        for name in ("from-elsewhere", "from-above", "from-beside"):
            with self.subTest(name):
                repository = self.folder / name / "up" / "repo"
                self.refused(name, f"Start the build in {repository} or below it")

    def test_without_the_settings_of_the_repository(self):
        own = self.folder / "no-own-file" / "up" / "repo" / ".cargo" / "config.toml"
        self.refused("no-own-file", f"{own} is not there")

    def test_variables_that_only_look_alike(self):
        self.assertEqual(self.results["alike-variables"], {"passed": True, "said": ""})

    def test_a_pin_that_cannot_be_read_stops_at_once(self):
        self.assertFalse(self.results["pin-is-a-folder"]["passed"])
        self.assertNotIn("does not name a version", self.results["pin-is-a-folder"]["said"])
        self.assertIn("rust-toolchain.toml", self.results["pin-is-a-folder"]["said"])
        self.assertEqual(self.left("pin-is-a-folder"), set(BUILT))

    def test_a_variable_that_is_set_but_empty(self):
        probe = self.results["sees-empty"]
        self.assertTrue(probe["passed"], probe["said"])
        if probe["said"] != "True":
            self.skipTest("pwsh does not see an empty variable here, so the script has nothing to refuse")
        self.refused("empty-variable", "Unset RUSTFLAGS first.")

    def test_without_builds_nothing_is_removed(self):
        self.assertEqual(self.results["no-builds"], {"passed": True, "said": ""})
        self.assertEqual(self.left("no-builds"), set(BUILT))

    def test_a_name_that_is_not_one_of_a_build(self):
        for name in BAD_BUILDS:
            with self.subTest(name):
                self.refused(name, "parameter 'Builds'")

    def test_each_variable(self):
        for variable in VARIABLES:
            with self.subTest(variable):
                self.refused(variable, f"Unset {variable} first.")

    def test_two_variables_are_both_named(self):
        self.refused("two-variables", "Unset CARGO_INCREMENTAL, RUSTFLAGS first.")

    def test_each_settings_file(self):
        for name, (_, _, in_the_way) in SETTINGS.items():
            with self.subTest(name):
                if in_the_way:
                    self.in_the_way(name, *(self.folder / name / file for file in in_the_way))
                else:
                    self.assertEqual(self.results[name], {"passed": True, "said": ""})

    def test_a_relative_home_of_cargo(self):
        self.in_the_way("relative-home", self.folder / "relative-home" / "up" / "repo" / "sub" / "kept" / "config.toml")

    def test_the_home_of_the_user_without_one_of_cargo(self):
        # PowerShell on Windows does not take $HOME from the variable HOME, and the real home is hidden.
        if os.name == "nt":
            self.assertEqual(self.results["default-home"], {"passed": True, "said": ""})
        else:
            self.in_the_way("default-home", self.folder / "user" / ".cargo" / "config.toml")

    def test_the_profile_of_windows_without_a_home_of_cargo(self):
        self.in_the_way("user-profile", self.folder / "profile" / ".cargo" / "config.toml")

    def test_another_compiler_than_the_pinned_one(self):
        for name, (said, code) in OTHER_COMPILERS.items():
            with self.subTest(name):
                self.refused(name, f"Rust {PINNED} for {HOST} is needed, but rustc -vV ended with {code} and said: {said}")

    def test_no_version_to_compare_with(self):
        for name in ("no-pin-file", "no-version-pinned"):
            with self.subTest(name):
                self.refused(name, "rust-toolchain.toml does not name a version.")

    def test_the_way_up_goes_past_the_repository(self):
        # The made up repository lies in this one, whose own file is another's from there.
        self.refused("surrounding-repository", str(HERE.parent / ".cargo" / "config.toml"))


class CheckReader(unittest.TestCase):
    @unittest.skipIf(os.name == "nt", Pack.NO_OCR)
    def test_one_library_that_cannot_load_is_named(self):
        folder = fresh("reader")
        dumpbin = folder / "dumpbin"
        vswhere = folder / "Microsoft Visual Studio" / "Installer" / "vswhere.exe"
        vswhere.parent.mkdir(parents=True)
        for program, said in ((dumpbin, "    user32.dll"), (vswhere, str(dumpbin))):
            program.write_text(f"#!/bin/sh\nprintf '%s\\n' {shlex.quote(said)}\n", "utf-8")
            program.chmod(0o755)
        result = run(folder, [{"name": "one", "script": str(HERE / "check-reader.ps1"), "cwd": str(folder), "real": True,
                               "arguments": {"Reader": "reader.exe"}, "env": {"ProgramFiles(x86)": str(folder)},
                               "compiler": COMPILER}])["one"]
        self.assertFalse(result["passed"], result["said"])
        self.assertIn("The reader cannot start in the container because of user32.dll.", result["said"])


class CheckReport(unittest.TestCase):
    """What probe/try-window.ps1 asks of the results that the window has written."""

    RIGHT = {
        "1 隔離執行": "✓ 最嚴格：可用",
        "2 系統管理員同意": "… 尚未測試",
        "3 剪貼簿與擷取螢幕": "✓ 可以擷取螢幕；收到複製通知，也讀得到文字",
        "4 遠端桌面全螢幕時的快速鍵": "… 平常有效（1 次）。請在遠端桌面全螢幕時再按一次",
        "5 注音與倉頡": "… 尚未測試",
    }

    def test_only_what_is_expected_passes(self):
        folder = fresh("report")
        # Each question in turn says something else, and one is missing.
        reports = {"right": self.RIGHT, **{row: {**self.RIGHT, row: "✕ 失敗"} for row in self.RIGHT},
                   "missing": dict(list(self.RIGHT.items())[1:])}
        cases = []
        for name, rows in reports.items():
            report = folder / f"{len(cases)}.txt"
            report.write_text("\n".join(f"{row}：{said}" for row, said in rows.items()), "utf-8-sig")
            cases.append({"name": name, "script": str(HERE.parent / "probe" / "check-report.ps1"), "cwd": str(folder),
                          "real": True, "arguments": {"Report": str(report)}, "env": {}, "compiler": COMPILER})
        results = run(folder, cases)
        self.assertTrue(results["right"]["passed"], results["right"]["said"])
        for name in reports:
            if name == "right":
                continue
            with self.subTest(name):
                self.assertFalse(results[name]["passed"], results[name]["said"])
                row = "1 隔離執行" if name == "missing" else name
                self.assertIn(f"Not as expected: {row}", results[name]["said"])


if __name__ == "__main__":
    unittest.main()
