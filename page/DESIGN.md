# FastPage: PDF pages, drawn where they can do no harm

A prototype. Nothing here is agreed, reviewed or used by any tool.

PDFium reads every PDF inside the program that shows it, with all rights of the user. FastPage is a program of its own that holds PDFium and runs in the container of `sandbox/`.

## Proposal

- **All of the engine moves, not only drawing.** With PDFium in both places, a harmful document would need only one edit to be read with full rights. The program that shows it keeps the window, the file and saving.
- **The reader gets no file.** It asks for bytes over its pipe, and the program answers from the one file that is open. So reading ahead from a slow server stays as it is in FastPdf.
- **One reader for each document**, so that documents cannot reach each other. The program starts one when it starts itself, and keeps one spare.
- **Fonts that are not in the file** are asked for over the same pipe. The program finds them as Windows does and sends their bytes.
- `without-windows` stands in for gdi32 and user32, which PDFium asks for when it is loaded and which do not load in the container.

## The talk so far

Little-endian. After each question the reader may ask for bytes any number of times, then it answers.

| Direction | Bytes |
| --- | --- |
| open | `u8` 1, `i64` length of the document, `u16` length of the password, password in UTF-8 |
| draw | `u8` 2, `i32` page, X, Y, width, height, page width, page height, `u8` quarter turns |
| answer | `u8` 0; for open `i32` pages, `f32` width and height of the first; for draw the pixels |
| failure | `u8` 1, `u8` reason |
| bytes, please | `u8` 2, `i64` place, `i32` count; the program sends `u8` 1 and the bytes, or `u8` 0 |

## To find out, in this order

1. Whether PDFium loads in the container with the stand-ins (job `readers`).
2. How long a start takes on the computers that matter; FastProbe measures it. Starting any program is slow on some of them, and the first page must not come later than now.
3. Fonts: the question for them, and pages that look the same as before.
4. Stopping a page that is being drawn when another one is more urgent.
5. The questions that the engine of FastPdf needs, agreed with it.
