# FastRead: what is in a document, read where it can do no harm

Version 1. `FastRead.exe` turns text files, `docx`, `xlsx` and `pptx` into plain blocks. It is started by `sandbox/` in a container without rights, gets the bytes of **one** document through standard input, and answers through standard output. It is never told a name or a path. **Its answer is as untrusted as the document.**

It gives the content, not the look. What it does not understand it names, so that nobody takes "nothing shown" for "nothing there".

**Until a computer has shown that the container holds there, no program may start this reader, and no program may contain its code.**

## 1. The input

Eight bytes, then the document up to the end of the input. Numbers are little-endian.

| Byte | Meaning |
|---|---|
| 0 | version: 1 |
| 1 | what for: 1 = to show and compare, 2 = only the cells of `xlsx`, with the wide limits of section 5 |
| 2 | encoding of a plain text: 0 = guess, 1 = UTF-8, 2 = UTF-16 LE, 3 = UTF-16 BE, 4 = Big5, 5 = GB18030 |
| 3 | 0 |
| 4–7 | the length of the document |

## 2. The answer

Blocks: one byte for the type, four for the length of what follows, and that many bytes. Inside, a **text** is four bytes for its length in bytes and then UTF-8; a **list** is four bytes for the number and then the entries. A block is at most 32 MiB, and a row has at most 16,384 cells.

The caller ends the view and says nothing about equality when a type is unknown, a length does not fit, the answer has more than section 5 allows, a text is not valid UTF-8, something follows the last block, the last block is not **end**, or the exit code is not 0. Control and direction characters are replaced for showing only.

| Type | Name | Content |
|---|---|---|
| 1 | ready | `u8` version = 1. Comes before the document is read; the time limit starts here |
| 2 | document | `u8` kind: 1 text, 2 docx, 3 xlsx, 4 pptx; `u8` encoding as in section 1, 0 when it does not matter; `u8` marks: 1 = starts with a byte order mark, 2 = the encoding was guessed, 4 = dates count from 1904 |
| 3 | section | `u8` kind, see below; `u8` marks: 1 = hidden, 2 = very hidden; text: name |
| 4 | paragraph | `u8` level: 0 = body text, 1 to 9 = heading; `u8` depth in a list, 0 = none; `u8` how the line ends in a plain text: 0 = not a plain text, or no end, 1 = LF, 2 = CR LF, 3 = CR; list of runs |
| 5 | row of a table | `u8` marks: 1 = first row of a table; list of cells, each a list of runs. Paragraphs in a cell are parted by a line feed |
| 6 | row of a sheet | `u32` number from 1; `u8` marks: 1 = hidden; list of cells |
| 7 | formats | list of texts: the number formats that cells refer to, at least one in a workbook. Comes before the first sheet |
| 8 | part | `u8` 1 = read, 0 = not read; `u64` size; 32 bytes SHA-256 of the unpacked content; text: name |
| 9 | note | `u8` kind, see below; text |
| 10 | end | `u8` 1 = complete; `u32` limits that were reached, see section 5 |
| 11 | refused | `u8` reason: 1 damaged, 2 perhaps with a password or an old format, 3 not a kind that is read, 4 too large. May come after content, which is then not to be used. Followed only by **end** with 0 |

A **run** is a `u16` with marks and a text. Marks: 1 inserted, 2 deleted, 4 hidden, 8 field code, 16 target of the link before it, 32 bytes that are no text in this encoding, written as hexadecimal digits, 64 reference to a note or comment.

A **cell** is `u32` column from 1; `u8` kind: 0 empty, 1 number, 2 text, 3 yes or no, 4 error, 5 date as text; `u8` marks: 1 = the column is hidden, 2 = the formula is taken from another cell; `u32` index into the formats; text: stored value; text: formula; text: how it is shown, empty when that is the stored value. **Compared are formula, stored value and format**, never what is shown.

**Kinds of section**: 1 body, 2 header, 3 footer, 4 footnotes, 5 endnotes, 6 comments, 7 text box, 8 sheet, 9 slide, 10 notes of a slide.

**Kinds of note**: 1 a link to something outside the document, 2 macros, 3 an embedded object, 4 cells joined into one, 5 the name of a part of the workbook, with what it stands for.

A block is complete as soon as it has arrived, and the parsers here can hand on each one while the reader still works. Only **end** and the exit code show that it was all right; until then a program may show the blocks but conclude nothing. An answer to "only cells" can have 2 GB and is always read this way.

## 3. What is read

Read and marked: body text, tables, headers, footers, foot- and endnotes, comments, text boxes, inserted and deleted text of tracked changes, codes and results of fields, the characters of equations (not how they stand), hidden text, also when a style hides it, hidden and very hidden sheets, rows and columns, formulas **and** stored values, targets of links, connections of a workbook to databases, files and pages, the order of slides and their notes.

Named with size and SHA-256, but not read: macros, embedded objects, stores of pivot tables, custom XML, properties such as the author, pictures, charts, SmartArt, masters.

Not recognised: white or tiny text. The caller does not suggest that all hidden content was found.

## 4. How it is read

**ZIP.** Refused as damaged: encrypted entries; methods other than stored and deflate; a name, size or method that differs between the entry and the directory; more than one possible end record; entries that overlap; equal names, ignoring case; a real size or CRC-32 other than claimed. The kind of an Office document is taken from the folder of its main part (`word`, `xl`, `ppt`), as every common program writes it; others are refused as unknown. Unpacking goes on to the natural end of the data, whatever the entry claims.

**XML.** No document type definitions, no resolver, a limit on characters and depth. Names in the file are only looked up in the list of entries. The strict form of OOXML and unknown main parts are refused, never shown as empty. In `mc:AlternateContent` the first choice that is known is read, otherwise the fallback, never both.

**Plain text** is decoded strictly. Bytes that do not fit are given as hexadecimal digits with their mark, so that two unreadable places are equal only when their bytes are.

## 5. Limits

| Bit | Limit | To show | Only cells |
|---|---|---|---|
| | document | 200 MB, refused above | the same |
| | entries in the ZIP | 10,000, refused above | the same |
| | one part / all parts unpacked | 200 MB / 500 MB, refused above | 2 GB / 2 GB |
| | depth of XML | 256, refused above | the same |
| 1 | shared texts of a workbook | 100 MB | 200 MB |
| 2 | answer | 100 MB | 2 GB |
| 4 | blocks | 3 million | 20 million |
| 8 | one text | 1 million characters, the rest is left out | the same |
| 16 | cells | 2 million, 16,384 in a row | 100 million, 16,384 in a row |

The parsers know what was asked and take no more than this, plus the two last blocks: the reader is not trusted to stop.

A limit that was reached makes the answer incomplete; what came before it may be shown as such.
