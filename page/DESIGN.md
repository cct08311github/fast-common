# FastPage: PDF pages, drawn where they can do no harm

A prototype. Nothing here is agreed, reviewed or used by any tool.

PDFium reads every PDF inside the program that shows it, with all rights of the user. FastPage is a program of its own that holds PDFium and runs in the *strict* container of `sandbox/`, never in another one.

## Proposal

- **All of the engine moves, not only drawing.** With PDFium in both places, a harmful document would need only one edit to be read with full rights. The program that shows it keeps the window, the file and saving.
- **The reader gets no file.** It asks for bytes over its pipe, and the program answers from the one file that is open. So reading ahead from a slow server stays as it is in FastPdf.
- **One reader for each document**, so that documents cannot reach each other. The program starts one when it starts itself, and keeps one spare.
- **Fonts that are not in the file** are asked for over the same pipe. `WindowsFonts` finds them as Windows does and sends only what PDFium takes of them. PDFium must not look for them itself: in the strict container that took more than a second.
- `without-windows` stands in for gdi32 and user32, which PDFium asks for when it is loaded and which do not load in the container.
- **Drawing stops when the page is no longer wanted.** Every 10 ms the reader asks whether to go on, so nothing is ever sent to it without a question. Reading a page before it is drawn does not stop. A reader that stops without having been told to does not follow the format.
- **Nothing that lacks something is shown.** PDFium goes on when bytes of the document or of a font do not come. The reader then answers 1 damaged for open and 4 for draw, and closes what it had opened or loaded. After such a failure, or after a stop that left something unread, it loads the document anew before the next page, because PDFium keeps in the document what it made without it.

## The talk so far

Little-endian. After each question the reader may ask for bytes and fonts any number of times, then it answers. It could ask for ever, so the program gives every question a limit in time and ends the reader after it.

Both sides keep to these limits: 1 MiB for each request for bytes, a name of 255 bytes, 1,000,000 pages, pages of up to 10,000,000 points, pictures of up to 32,768 pixels on each side and 100,000,000 in all. Pixels are blue, green, red and one byte to ignore, row by row.

| Direction | Bytes |
| --- | --- |
| open | `u8` 1, `i64` length of the document, `u16` length of the password, password in UTF-8 |
| draw | `u8` 2, `i32` page, X, Y, width, height, page width, page height, `u8` quarter turns |
| answer | `u8` 0; for open `i32` pages, `f32` width and height of the first; for draw the pixels |
| failure | `u8` 1, `u8` reason: for open 1 damaged, 2 password needed or wrong, 3 a protection that is not known, 6 over 4 GiB; for draw 4 this page does not work, 5 stopped |
| bytes, please | `u8` 2, `i64` place, `i32` count; the program sends `u8` 1 and the bytes, or `u8` 0 |
| font, please | `u8` 3, `i32` weight, `u8` 1 for italic, `i32` charset and `i32` pitch as in LOGFONT, `u8` length of the name, name as the document has it; the program sends `u8` 1, `i32` length of the file and `i32` start of the font in it, which is 0 unless the file is a collection, or `u8` 0 |
| bytes of the font | `u8` 4, `i32` place in the file of the font that was found last, `i32` count; answered as for bytes |
| still wanted? | `u8` 5; the program sends `u8` 1, or `u8` 0 to stop, and the failure 5 follows |

After a stop the reader asks for nothing more. It may have finished the picture just then and send the answer in place of the failure 5: the program reads it and drops it, and the draw counts as stopped.

## To find out, in this order

1. How long a start takes on the computers that matter; FastProbe measures it. Starting any program is slow on some of them, and the first page must not come later than now.
2. Whether pages with fonts that are not in the file look the same as before, with real documents.
3. The questions that the engine of FastPdf needs, agreed with it.
