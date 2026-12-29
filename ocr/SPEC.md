# FastOcr: the text in pictures, read where it can do no harm

Version 1. `FastOcr.exe` finds the lines of text in a picture and reads them with two small networks from PaddleOCR. It is started by `sandbox/` in a container without rights, and may read only its own folder, which holds the networks and the library that runs them. Only a drive that keeps rules about who may read, such as NTFS or ReFS, can give that folder to a container. On FAT32 or exFAT the strict kind fails to start at the folder step with error 50, and the tool asks the user to put it on an NTFS drive. That error does not count as the strict kind being unavailable: the tool does not fall back to the ordinary kind because of it. The ordinary kind starts there, and its reader can also read files on that drive that nobody has given it, which is one more reason to use the strict kind. Everything happens on this computer. **Its answer is as untrusted as the picture.**

One reader reads the pictures of **one** document, one after another, because loading the networks takes longer than reading a small picture. It is never told a name or a path. A picture can take the reader over, and the reader can then give a wrong answer for every picture after it: an answer is only as trustworthy as all the pictures that its reader has read up to then.

**Until a computer has shown that the container holds there, no program may start this reader, and no program may contain its code.**

## 1. The talk

Numbers are little-endian. The reader begins with one answer without lines, once the networks are loaded. Then the caller sends a picture and gets its answer, until it closes the input. The reader then ends with 0. It ends with 2 when the input stops inside a picture or a picture breaks the rules below, and with 3 after an error of its own; no answer comes for that picture then.

A **picture**: `u32` width, `u32` height, then width × height pixels of four bytes, blue, green, red and one that is ignored, from the top left, row by row. Each side is 1 to 10,000, and there are at most 25 million pixels. About 200 dots per inch are best. The reader looks for lines in a copy whose longer side is shrunk to at most 2,000 pixels, so in a very long or wide picture, such as a screenshot of a long page, small text can be missed.

An **answer**: `u32` length of what follows, at most 32 MiB; `u8` version = 1; `u32` number of lines, at most 3,000; the lines in the order in which a person reads them.

A **line**, all places in pixels of the picture as `f64`: X and Y of the corner where the line starts, on the side of the tops of its characters; width along the line; height; angle clockwise in radians; how sure the reader is, 0 to 1; then `u32` number of characters, at most 10,000. A **character**: `u8` length and that many bytes of UTF-8, `f64` start and `f64` end, measured along the line. One "character" is what the network reads at one place: mostly one code point, sometimes several, 1 to 255 bytes. It can be any character, also one that steers the text around it, so it is shown like other text from outside.

The caller refuses the **whole** answer when anything in it is outside of these ranges, where *far* is 2 × (width + height) of the picture, because a tilted line can begin outside of it and be longer than its sides:

| Value | Range |
|---|---|
| X, Y | −far to far |
| width, height of a line | 0 to far |
| angle | −7 to 7 |
| how sure | 0 to 1 |
| start of a character | 0 to far |
| end of a character | its start to far |
| length of a character | 1 to 255 bytes, valid UTF-8 |

What is not a number is in no range. It also refuses another version, more lines or characters than allowed or than the length has room for, and bytes that are missing or left over. A line without characters is allowed and shows nothing.

**The order of the lines.** Rows are read from the top. Columns of running text, two to four, of equal or different widths, are read one after the other; a line across columns, such as a heading, is meant to part only the columns that it spans. The reader judges this from the places of the lines alone. A column is taken for one only when it has at least four lines and most of them fill its width and are at least seven times as long as high, so columns of very short lines, and more than four columns, are read row by row across the page. A table whose cells hold long lines looks like columns and is then read column by column.

The order can be wrong in these cases. With three or four columns, a heading over some of them can also part the others, for example when the page has more than one such heading. When one of the columns has fewer than four lines, or when the number of columns changes down the page, such as three above two, the lines can be read row by row across columns, even with a heading between the parts. Chinese written from top to bottom is not supported.

**Simplified characters.** On a page that is mostly traditional, a simplified character that the network gives is replaced by the traditional form that Taiwan writes. Characters that traditional text also uses are left as they are, and so is every variant that is printed on the page. A page with at least two different kana, not counting の, and at least one such kana for every 20 Chinese characters is taken for Japanese and none of its characters is replaced. This only keeps the reader from changing them: Japanese is not supported, and how well it is read is not assured.

**What is left out.** The reader looks at no more than 3,000 places that look like text, and leaves out lines of which it is not sure enough. The answer does not say so. A caller never says that it has found all text of a picture. An answer that would be longer than 32 MiB is refused by the caller like any wrong one.

**Time.** The reader has no clock. The caller waits 30 s for the first answer and sets a limit for each picture. After a wrong answer, one that comes too late or an end of the program, this reader is ended and never asked again; the lines of earlier pictures stay valid. The caller may start a new reader for the other pictures, but does not send it the same picture again by itself. It starts a new one at most once after a picture has failed; when a picture fails in that one too, it reports the failure and starts no other by itself. The first picture counts like any other. A reader that does not send its first answer, whether it is the first reader or a new one, has not started: the caller reports that and starts no other by itself. A picture that no reader has answered, the failed one and any that was not sent, is reported as not read, never as a picture without text.

The answer is taken only from a reader that `sandbox/` has started and checked in its *strict* container. When that start fails, for whatever reason, there is no reading of text: no caller turns to the *ordinary* container or runs the reader without one. The ordinary one is there for FastProbe to compare.

## 2. The networks

`PP-OCRv6_det_small.onnx` finds the lines and `PP-OCRv6_rec_small.onnx` reads them. They are taken unchanged from the package `rapidocr` 3.10.1 of PyPI. `pack.ps1` names the address and stops when the SHA-256 of the package is not `2ee479ab844a802aaffb22b8dd3ae05b5a5f73094578cfdd533c16bf8431a31d`, before anything is unpacked. Their licences are in `licenses/`.

## 3. Building the Windows reader

From the repository root, run `./ocr/pack.ps1` in PowerShell 7 on Windows x64. Along with the repository's .NET SDK and Rust toolchain, use Visual Studio with the x64 C++ tools and Windows SDK, Git, Python 3.10 or later, CMake 3.28 or later and Ninja. The first build needs a network connection. Use a trusted, private build directory. The default is `artifacts/`. Pass `-Output` with a fresh directory to rebuild from scratch. In it `FastOcr`, `FastOcr.part`, `FastOcr.part.unpacked` and `rapidocr-3.10.1.zip.part` are deleted at the start. The new folder is built as `FastOcr.part` and gets its name only when everything has passed.

The CPU library is built from the Microsoft revision matching the C# package. Windows could not create the activation context for the packaged DLL in the strict container. This library needs no side-by-side assemblies, so we link it without a DLL manifest. The build checks the version, x64 architecture, ASLR, NX, CFG and absence of that manifest. Packaging also checks the DLL against the same list of unsupported dependencies as the readers. The sandbox and the startup deadline stay the same.

CI can reuse the native library for the same build inputs, Windows runner image and Git ref. It checks the DLL and its dependencies, then passes the library and licence notices to the test job as a one-day artifact. The test job verifies the archive digest and compares the DLL's SHA-256 with the build job before and after copying it into `FastOcr/`.

The real reader tests require one ready message and a clean exit on empty input, two reads of the same page, and refusal for good after a timeout (of that reader, not of the picture), in both containers.
