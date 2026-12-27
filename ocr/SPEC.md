# FastOcr: the text in pictures, read where it can do no harm

Version 1. `FastOcr.exe` finds the lines of text in a picture and reads them with two small networks from PaddleOCR. It is started by `sandbox/` in a container without rights, and may read only its own folder, which holds the networks and the library that runs them. Everything happens on this computer. **Its answer is as untrusted as the picture.**

One reader reads the pictures of **one** document, one after another, because loading the networks takes longer than reading a small picture. It is never told a name or a path.

**Until a computer has shown that the container holds there, no program may start this reader, and no program may contain its code.**

## 1. The talk

Numbers are little-endian. The reader begins with one answer without lines, once the networks are loaded. Then the caller sends a picture and gets its answer, until it closes the input. The reader then ends with 0.

A **picture**: `u32` width, `u32` height, then width × height pixels of four bytes, blue, green, red and one that is ignored, from the top left, row by row. Each side is 1 to 10,000, and there are at most 25 million pixels. About 200 dots per inch are best. The reader ends with 2 when a picture breaks these rules.

An **answer**: `u32` length of what follows, at most 32 MiB; `u8` version = 1; `u32` number of lines, at most 3,000; the lines in the order in which a person reads them.

A **line**, all places in pixels of the picture as `f64`: X and Y of the corner where the line starts, on the side of the tops of its characters; width along the line; height; angle clockwise in radians; how sure the reader is, 0 to 1; then `u32` number of characters, at most 10,000. A **character**: `u8` length and that many bytes of UTF-8, `f64` start and `f64` end, measured along the line. It can be any character, also one that steers the text around it, so it is shown like other text from outside.

The caller refuses the whole answer when a number is not finite or outside its range, a text is empty or not UTF-8, or the length does not fit exactly.

## 2. Building the Windows reader

From the repository root, run `./ocr/pack.ps1` in PowerShell 7 on Windows x64. Along with the repository's .NET SDK and Rust toolchain, use Visual Studio with the x64 C++ tools and Windows SDK, Git, Python 3.10 or later, CMake 3.28 or later and Ninja. The first build needs a network connection. Use a trusted, private build directory. The default is `artifacts/`. Pass `-Output` with a fresh directory to rebuild from scratch.

The CPU library is built from the Microsoft revision matching the C# package. Windows could not create the activation context for the packaged DLL in the strict container. This library needs no side-by-side assemblies, so we link it without a DLL manifest. The build checks the version, x64 architecture, ASLR, NX, CFG and absence of that manifest. Packaging also checks the DLL against the same list of unsupported dependencies as the readers. The sandbox and the startup deadline stay the same.

CI can reuse the native library for the same build inputs, Windows runner image and Git ref. It checks the DLL and its dependencies, then passes the library and licence notices to the test job as a one-day artifact. The test job verifies the archive digest and compares the DLL's SHA-256 with the build job before and after copying it into `FastOcr/`.

The real reader tests require one ready message and a clean exit on empty input, two reads of the same page, and permanent refusal after a timeout, in both containers.
