# FastOcr: the text in pictures, read where it can do no harm

Version 1. `FastOcr.exe` finds the lines of text in a picture and reads them with two small networks from PaddleOCR. It is started by `sandbox/` in a container without rights, and may read only its own folder, which holds the networks and the library that runs them. Everything happens on this computer. **Its answer is as untrusted as the picture.**

One reader reads the pictures of **one** document, one after another, because loading the networks takes longer than reading a small picture. It is never told a name or a path.

**Until a computer has shown that the container holds there, no program may start this reader, and no program may contain its code.**

## 1. The talk

Numbers are little-endian. The reader begins with one answer without lines, once the networks are loaded. Then the caller sends a picture and gets its answer, until it closes the input. The reader then ends with 0.

A **picture**: `u32` width, `u32` height, then width × height pixels of four bytes, blue, green, red and one that is ignored, from the top left, row by row. Each side is 1 to 10,000, and there are at most 25 million pixels. About 200 dots per inch are best. The reader ends with 2 when a picture breaks these rules.

An **answer**: `u32` length of what follows, at most 32 MiB; `u8` version = 1; `u32` number of lines, at most 3,000; the lines in the order in which a person reads them.

A **line**, all places in pixels of the picture as `f64`: X and Y of the corner where the line starts, on the side of the tops of its characters; width along the line; height; angle clockwise in radians; how sure the reader is, 0 to 1; then `u32` number of characters, at most 10,000. A **character**: `u8` length and that many bytes of UTF-8, `f64` start and `f64` end, measured along the line.

The caller refuses the whole answer when a number is not finite or outside its range, a text is empty or not UTF-8, or the length does not fit exactly.
