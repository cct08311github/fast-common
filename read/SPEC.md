# FastRead: what is in a document, read where it can do no harm

Version 1. The reader and the library that reads its answers are always taken from the same commit and shipped together, so the version stays 1 when the format changes before the first tool is released; after that every change needs a new version. `FastRead.exe` turns text files, `docx`, `xlsx` and `pptx` into plain blocks. It is started by `sandbox/` in its *strict* container, without rights and never in another one, gets the bytes of **one** document through standard input, and answers through standard output. It is never told a name or a path. **Its answer is as untrusted as the document.**

It gives the content, not the look. What it does not understand it names, so that nobody takes "nothing shown" for "nothing there".

**Until a computer has shown that the container holds there, no program may start this reader, and no program may contain its code.**

## 1. The input

Eight bytes, then the document up to the end of the input. Numbers are little-endian.

| Byte | Meaning |
|---|---|
| 0 | version: 1 |
| 1 | what for: 1 = to show and compare, 2 = only the cells of `xlsx`, with the wide limits of section 5; a document of another kind is then refused, as not a kind that is read (3) when nothing else refuses it first |
| 2 | encoding of a plain text: 0 = guess, 1 = UTF-8, 2 = UTF-16 LE, 3 = UTF-16 BE, 4 = Big5, 5 = GB18030 |
| 3 | 0 |
| 4–7 | the length of the document |

An asked encoding is used as given: a byte order mark of that encoding is left out and marked, one of another is read as part of the text.

The reader ends with 0 when it has given an answer, a refusal included; with 2 when the input breaks these rules, and then only **ready** has come; and with 3 after an error of its own.

## 2. The answer

Blocks: one byte for the type, four for the length of what follows, and that many bytes. Inside, a **text** is four bytes for its length in bytes and then UTF-8; a **list** is four bytes for the number and then the entries. A block is at most 32 MiB, and a row has at most 16,384 cells.

**An answer is wrong as a whole** when any of these holds. The parsers here check all of it:

- the first block is not **ready** with version 1, or it comes again;
- the second is none of **document**, **refused** and **end**, or **document** comes again;
- a type, kind, reason or encoding is unknown, a mark is set that this text does not name, or a yes or no is neither 0 nor 1;
- a length or the number of entries of a list does not fit into what is there, or a block has more than its content;
- a text is not valid UTF-8;
- the level of a paragraph or its depth in a list is above 9, or the size of a part is 2^63 or more;
- **document** has an encoding or mark that does not go with its kind: a plain text (kind 1) has an encoding from 1 to 5 and none or one of the marks 1 and 2; every other kind has encoding 0, and only `xlsx` may have mark 4;
- a section is of a kind that the document does not have: a plain text has kind 1 alone, `docx` kinds 1 to 7, `xlsx` 6 and 8, `pptx` 6, 9 and 10; **formats** comes in another document than `xlsx`, or a part (8) in a plain text;
- an empty cell (kind 0) has a stored value, or a cell of another kind than number or yes or no has a text for how it is shown;
- for "only cells": the document is not `xlsx`, or there is a block of kind 8 or a note of kind 1, 2 or 3;
- the number of a row is not 1 to 1,048,576; the columns of its cells do not rise or are not 1 to 16,384; a cell refers to a format that the last **formats** before it does not have; or a place of another cell is outside of these ranges, half 0, or there without a formula or the other way round;
- a row of a sheet (6) stands anywhere but in a section of kind 8, a paragraph or a row of a table (4, 5) stands in one, the row numbers of one sheet do not rise, or **formats** comes after the first section of kind 8;
- something other than **end** follows **refused**; after **refused**, **end** says complete or names a limit; otherwise **end** says complete without a **document** or with a limit that was reached, or says not complete without naming a limit;
- the answer has more than section 5 allows, something follows **end**, there is no **end**, or the exit code is not 0.

They do not check everything the reader keeps to. Accepted are, for example, a line end in another document than a plain text, the marks of a section of a kind that is never hidden, a level or depth of a paragraph or a paragraph or row of a table where the reader would write none, and a limit that the document or the question cannot reach.

A caller that gets a wrong answer ends the view, takes away what it has shown of it and says nothing about equality. It does the same after **refused**, and then says why. Control and direction characters are replaced for showing only.

| Type | Name | Content |
|---|---|---|
| 1 | ready | `u8` version = 1. Comes before the document is read. The time limit of the caller does not wait for it: it runs from the start of the exchange, see `sandbox/` |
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

The marks of **document** are set only where they apply: 1 and 2 for a plain text, 4 for `xlsx`. The name of a **section** is that of the part for body, header, footer, footnotes, endnotes and comments of Word, empty for a text box, that of the sheet for a sheet and its comments, and the number of the slide, from 1, for a slide, its notes and its comments.

With "only cells" there are no blocks of kind 8 and no notes of kinds 1, 2 and 3.

A **run** is a `u16` with marks and a text. Marks: 1 inserted, 2 deleted, 4 hidden, 8 field code, 16 target of the link before it, 32 bytes that are no text in this encoding, written as hexadecimal digits, 64 reference to a note or comment.

A **cell** is `u32` column from 1; `u8` kind: 0 empty, 1 number, 2 text, 3 yes or no, 4 error, 5 date as text; `u8` marks: 1 = the column is hidden, 2 = the formula is taken from another cell; `u32` index into the formats; text: stored value; text: formula; text: how it is shown, empty when that is the stored value. Shown are dates and times, rounded to seconds, from 1900-01-01 (1904-01-01) to 9999-12-31, never for a negative number; percentages only when the part of the format for the number, colors aside, is `0%` or `0.00%` with up to 15 zeros behind the point, rounded half away from zero from 15 significant digits, and zero without a sign; `TRUE` and `FALSE` for a yes or no stored as exactly `1` or `0`. The parts of a format are separated by `;`. That for the number is the first, and for zero the third when there is one, also for dates and times. Nothing is shown when the format has more than 255 characters, counted as in section 5, when a part starts a bracket with `<`, `>` or `=` (a condition), and for a negative number when there is a second part. Dates count as Excel counts them: under the 1900 system the serial 60, the 29 February 1900 that never was, is not shown, whatever the format; a date below 1 is not shown under the 1900 system (under the 1904 system 0 is 1 January 1904), while a format of the time of day alone shows the time of any serial that is not negative and not 60. Only with mark 2 there follow `u32` row and `u32` column of the cell that the formula is taken from.

A formula with mark 2 is given **as it stands in that other cell**; its relative references are not moved. So `A1+1` taken from B1 means `A2+1` in B2. Row and column are 0 when the other cell cannot be told: it is not there, comes later, has no formula text of its own, two cells before this one claim to be it, or this cell is not in the range (`ref`) that the original names. That range is one cell or two with a colon between them, top left first, in capital letters and without `$`; one that cannot be read, or in which the original itself does not stand, holds no cell. The formula is empty then, and nobody knows what this cell calculates. A cell sent before a second claim keeps the place it was given; section 2 says what that means for comparing.

A cell with neither value nor formula is left out, also when it has a format; one with mark 2 has a formula, even when its text is not known, and always comes. A cell of a shared text (`t="s"`) with a formula but no `v` comes as empty. A cell with a formula of its own but no `v` keeps the kind that its `t` says, except that a number comes as empty; one that takes a shared formula always comes as empty. The value is empty in both. A row without cells is left out as well.

**Kinds of section**: 1 body, 2 header, 3 footer, 4 footnotes, 5 endnotes, 6 comments, 7 text box, 8 sheet, 9 slide, 10 notes of a slide.

**Kinds of note**: 1 a link to something outside the document, 2 macros, 3 an embedded object (2 and 3 by the name of a part or the type of a link that names it, once for each part), 4 cells joined into one, 5 the name of a part of the workbook, with what it stands for, as `name = text`, where `localSheetId=` and the sheet's number from 0 follow the name when it belongs to one sheet, and then `hidden=1` when it is hidden, 6 a formula of a special kind, such as one for several cells or a data table: the cell, then a space and `name=value` for each of its attributes `t`, `ref`, `dt2D`, `dtr`, `r1`, `r2`, `del1`, `del2`, `aca` that is there, in this order. Other marks, such as `ca`, `bx` or the `cm` of the cell, are not told of. Also a formula that is marked as shared but has a text of its own, unless it is the first cell with a range for its id: programs differ in whether they take that text or the original; at the end stands `from=` and the cell of the original, or `from=0` when that cannot be told. It comes before the row of the cell, if the cell has one; a cell with neither value nor formula is itself left out. 7 a form that this reader does not know and that stands somewhere in the part being read: the namespace it is named by, once for each part and namespace; a prefix that is not declared appears as the prefix itself; empty when it names none. What Office shows there may differ from what came instead, if anything did. For `altChunk` and `subDoc` of Word, which put another document in their place, it is that name of the element, once for each part: their content is not read.

A block is complete as soon as it has arrived, and the parsers here can hand on each one while the reader still works. Only **end** and the exit code show that it was all right; until then a program may show the blocks but conclude nothing. An answer to "only cells" can have 2 GB and is always read this way.

### What may be called equal

What is compared is what this reader reads, which is less than what a document has. So the most that may be said from the blocks is **"what was read is equal"**, never that the documents are equal. That may be said only when both have the same parts with the same name, size and SHA-256 (blocks of kind 8), those that were read included. Not read, so that a program must not say that they are equal even when no difference is seen: the text of text boxes and other shapes on a sheet, and the headers and footers of its printed pages. In no answer are, among others: bytes of the file that neither the directory of the ZIP nor an entry covers, such as those between entries, before the first one or in the remark at the end; where a link of a shape, of the end of a paragraph or for the pointer moving over something leads inside a presentation, such as to another slide (a target outside is a note of kind 1); a hidden row or column without cells, the format of an empty cell, conditional formats, authors of comments, help for reading aloud, fonts and colors, and the marks of formulas and cells that notes of kind 6 are said to leave out.

All of this presupposes that the reader has not been taken over by one of the documents: the answer, the sizes and the SHA-256 included, is its word alone.

What was read is equal only when both answers have ended with **complete**, no limit reached, no refusal and exit code 0. Anything else is "not known", also when all blocks that came are equal.

A **plain text** has no parts of kind 8, so the sentence about them does not apply: what was read is equal when the paragraphs, the marks and texts of their runs and their line ends are the same. When the encoding, the byte order mark or whether the encoding was guessed differ, the user is told so as well.

When either answer has a note of kind 7, the result is "not known" as well, also when all notes are the same: such a note tells neither where the form stands nor what is in it. This also holds for a comparison of the cells alone: not even "the cells are equal" may be said. A difference in what did come is still a difference.

Two **cells** are equal when these are: the kind; the stored value; the **text** of the format, not its index, which counts within one answer only; the formula; and with mark 2 also the row and column it is taken from. A cell with mark 2 and place 0 is equal to none, and so is a note of kind 6 that ends with `from=0`. How it is shown is never compared. The same formula can be stored in two ways, on its own or taken from another cell; that counts as a difference, because telling it apart from a real one would need a parser for formulas.

When a second cell claims to be the original, the cells before it have been sent with their place already. So when a sheet of either answer has a note that ends with `from=0`, or a cell with mark 2 and place 0, no cell with mark 2 of that sheet is equal to any.

What was read of two **workbooks** or sheets is equal only when besides the cells also these are: the mark for dates from 1904, without which one number is two dates; the names and marks of the sheets; the marks for hidden rows and columns; all notes; and, as said above for every document, name, size and SHA-256 of all parts, those that were read included. Whoever leaves one of these out says so to the user, as "the cells are equal"; a note of kind 7 is never left out in this way. Answers to "only cells" have no parts, so from them the most that may be said is "the cells are equal". When the marks for dates from 1904 differ, not even "the cells are equal" may be said: the same number is another date.

## 3. What is read

Read and marked: body text, tables, headers, footers, foot- and endnotes, comments, text boxes, inserted and deleted text of tracked changes, codes and results of fields, the characters of equations (not how they stand), hidden text, also when a style hides it, the text of hidden shapes and groups of a slide, the text of hidden rows of a table, hidden and very hidden sheets, rows and columns, formulas **and** stored values, targets of links, connections of a workbook to databases, files and pages, the order of slides and their notes.

Named with size and SHA-256, but not read: macros, embedded objects, stores of pivot tables, custom XML, properties such as the author, pictures, charts, SmartArt, masters.

Not read: the documents that `altChunk` and `subDoc` put into a Word document (a note of kind 7 tells of them), and text boxes, other shapes and the headers and footers for printing of a sheet (no note tells of them).

Of tracked changes, inserted and deleted **text** is marked. That a paragraph mark, a row or a cell of a table was inserted or deleted, and changes of formatting, are not told.

A cell of a table keeps its empty paragraphs as line feeds. A note or comment without content still has the paragraph with its number. A header, footer, footnotes, notes of a slide or comments that several links lead to are read once.

Of tables only cells and their text are given: not how many columns or rows a cell of a Word table spans, so also not in which column it stands (the cells of a row follow one another), and not how a table in a cell is built, whose rows become lines with tabs. A line feed or tab in a text can be one of the document or one of these.

A style counts only where it is of the type that is asked for, `paragraph` or `character`, and is based only on a style of that type; styles of two types may have the same `styleId`. One that does not say its type counts as either, where no style of the type asked for has its id; based on an id, it takes a style without a type, then one of paragraphs, then one of characters. Styles are followed as far as they go, and once around a circle. Text in Word is hidden by what the document says for all text, by the default styles of paragraphs and characters (also where a named style is not there), by named styles and by the text itself; what table styles say is not applied. When what is said for all text hides, no style takes that back; otherwise, where a style of paragraphs and one of characters both hide, the text is not hidden. What stands at the text itself decides. All that stands in a text box of hidden text is hidden. On a slide, only a link of a run or field is given with its text.

Text in an element that this reader does not know is not read, and no note tells of it: in Word only that of `t`, `delText`, `instrText`, `delInstrText` of Word and `t` of equations, on slides that of `t` of drawings and equations and `text` of comments, in a sheet the values, formulas and own texts of cells.

Not recognised: white or tiny text. The caller does not suggest that all hidden content was found.

## 4. How it is read

**ZIP.** An encrypted entry is refused as with a password (2). Refused as damaged: methods other than stored and deflate; a name, size or method that differs between the entry and the directory; more than one possible end record; entries that overlap; equal names, ignoring case; a real size or CRC-32 other than claimed. Sizes behind the data (data descriptor) and ZIP64 are read; the entry itself may then leave them open, but what it says must be right. A ZIP64 end record is 56 bytes long, without more data, and stands right before its locator. Beside it, each field of the old end record must say the same or be all ones, which without such a record is refused; in the same way an extra field of ZIP64 may not say something else than the fields beside it. The kind of an Office document is taken from the folder of its main part (`word`, `xl`, `ppt`), as every common program writes it; others are refused as unknown. Unpacking goes on to the natural end of the data, whatever the entry claims; deflate data that ends before the packed size or has no end within it is refused as damaged.

**Links between parts.** A link must have `Id`, `Type` and `Target`. Only a type of the transitional OOXML relationships or of `http://schemas.microsoft.com/office/` counts by its last step; any other stays whole and is no known kind. A target that is also found with its percent signs decoded (strict UTF-8; not when that gives `/`, `\` or a control character) is taken so, and refused as damaged when both parts are there. A link to a part that is read, and a sheet or slide in its list, must lead to a part that is there.

**XML.** No document type definitions, no resolver, a limit on characters (that of a part, section 5) and on depth (256). Names in the file are only looked up in the list of entries. Every part that is read must begin with the element that its kind has; another one, also the same one in the strict form of OOXML, is refused as unknown, never shown as empty. In `mc:AlternateContent` the first choice that is known is read, otherwise the fallback, never both. Known are, in Word, its shapes, groups, canvases (`wps`, `wpg`, `wpc`) and the places of pictures in percent (`wp14`); in PowerPoint equations (`a14`) and what it uses for transitions and ink (`p14`, `p15`); in a workbook nothing. Some emoji in Word (`w16se`) are not among them: their fallback is read, with a note of kind 7. Notes of kind 7 name what a choice required that was passed over because it is not known, also when something else was read instead. The only exception is the folder of the file, which Excel keeps in this way in the main part of a workbook. Refused as damaged: a choice behind the fallback, a second fallback, a choice or fallback that does not stand directly in an `mc:AlternateContent`, and any other element or text that does; white space there is no content. Every other element of the namespace `mc` is refused too. The attributes `mc:Ignorable`, `mc:ProcessContent` and `mc:MustUnderstand` are not interpreted: in Word and PowerPoint an element of a namespace that is not known is passed by, but what is known inside of it is read, so what is read need not be what Office shows; in a workbook the rules below on where elements stand apply. Refused as damaged as well: a choice with more than 100 names in `Requires`, among the choices that are looked at, which are those up to the one that is read.

Refused as damaged as well: links to two different main parts of the document, and in it to two different parts with the styles, the shared texts or the connections of a workbook; the connections only when they are read. And in Word, in a table: a paragraph or a table that stands in no cell, a row inside a row, and a cell that stands in no row or directly in a cell; elements around a row or cell, such as `sdt` or `customXml`, are no matter. And on slides: a table inside a table, a row outside of a table or inside a row, a cell outside of a row or inside a cell, and a paragraph in a table that stands in no cell. And on slides, in their notes and comments, any element inside of a text (`t`, also that of equations, and `text` of a comment), with the same rule for an `mc:AlternateContent` there as follows for Word. And in Word any element inside of a text (`t`, `delText`, `instrText`, `delInstrText` and `t` of equations); an `mc:AlternateContent` there is followed as elsewhere, so an element counts when it stands in the branch that is read. And in Word two styles of one type with one `styleId` that differ in level, hiding or the style they are based on, or two default styles of one type that differ in these.

In a workbook every element that is read must be a child of the one it belongs to, the alternatives around it left aside: a row in the data of the sheet, a cell in a row, a value, formula or text in a cell, a sheet or name in its list. Anywhere else it is refused as damaged, because programs could differ in whether it is part of the workbook. A text of its own (`is`) in a cell whose kind is not `inlineStr` is refused in the same way, because it could be taken for the stored value. A number format or cell style that belongs to another list, such as that of a conditional format, is left out.

**Sheets.** Refused as damaged: a cell whose kind (`t`) is none of `n`, `s`, `str`, `inlineStr`, `b`, `e`, `d` (without one it is `n`), a defined name whose `name` or `localSheetId` has `=` or XML white space (space, tab, carriage return, line feed; other characters, such as a full-width space, are read), a cell whose style (`s`) is not in `cellXfs` (without any there, only 0 is), a `numFmtId` that is not a number from 0, which a `numFmt` must have, and in the same way an `r` of a row or a `min` or `max` of a column that is there but is not such a number. White space around these is left out. Also refused as damaged, because it could be read in two ways: a cell outside of a row or inside another cell, a cell with two formulas or two values (an empty `v` beside an `is` is not a second one), a comment with two texts, a shared text, cell text or run with two `t`, a second `workbookPr`, `sheets`, `definedNames`, `numFmts`, `cellXfs`, `sheetData`, `mergeCells` or `commentList` in a part, `cols` behind the `sheetData`, whose marks would come too late, two number formats with one number but different codes, any element inside of a formula, a value, a text or a defined name, `mc:AlternateContent` included, a text outside of the cell, shared text or comment that it would belong to, a value, formula or text of its own (`v`, `f`, `t`, `is`) outside of a cell in a sheet, a value or formula (`v`, `f`) inside of the own text of a cell (`is`), the help for reading aloud (`rPh`, never read) anywhere in a shared text, cell text or comment but directly in it, an `si` of a shared formula that is not a number from 0 to 4,294,967,295 (XML white space around it is left out, so `0` and `00` are one; a shared formula without `si` has no known original), rows or columns that do not rise, more ranges of hidden columns in a sheet than it has columns, and white space or `=` in an attribute that a note of kind 6 names. Of the ranges of hidden columns, a `min` of 0 counts as 1 and a `max` beyond the last column as the last one; a range without a column after that is left out, and a column is hidden when any range holds it.

**Plain text.** Without a byte order mark or an asked encoding it is UTF-8 when the whole file is and its first MiB has no zero byte. It is also guessed as UTF-8 when the first MiB has no zero byte, at least three characters beyond plain letters are whole, and the broken places are no more than one in a hundred of those characters, or just one: a character cut at the end, or a few damaged bytes. Otherwise zero bytes in the first MiB mean UTF-16, or a file that is no text: the lower byte first when more than one byte in twenty of that MiB is a zero at an odd place, counted from 0, and more than four times as many are there as at even places, the higher byte first when it is the other way round, and no text otherwise; without them it is Big5 or GB18030, whichever fits the whole file better, Big5 when both fit alike. A guess is marked as one (mark 2 of **document**; UTF-8 without a broken place only when it is plain letters alone). It is decoded strictly, also a guessed UTF-8 with broken places. Bytes that do not fit are given as hexadecimal digits with their mark, so that two unreadable places are equal only when their bytes are. Nothing more of a line is read after a piece of it that is longer than a text may be; the answer is incomplete then (limit 8).

## 5. Limits

MB and GB are 1,000,000 and 1,000,000,000 bytes, MiB is 1,048,576. The characters of a text are counted in UTF-16 units; a surrogate pair is never cut apart.

| Bit | Limit | To show | Only cells |
|---|---|---|---|
| | document | 200 MB, refused above | the same |
| | entries in the ZIP | 10,000, refused above | the same |
| | one list that is kept: different XML names of one part, links of one file, styles of Word, cell styles or number formats or sheets or defined names of a workbook, originals of shared formulas of one sheet, slides | 1 million, refused above | the same |
| | one part / all parts unpacked | 200 MB / 500 MB, refused above | 2 GB / 2 GB |
| | depth of XML | 256, refused above | the same |
| 1 | shared texts of a workbook, each counted with 16 bytes besides its own; a cell that refers to one left out has an empty text | 100 MB | 200 MB |
| 2 | answer; also one block of 32 MiB, so that a row of many long texts ends the reading; also what has to be held back until it can be written, such as a row of a table or of a sheet, or text boxes | 100 MB | 2 GB |
| 4 | blocks | 3 million | 20 million |
| 8 | one text | 1 million characters, the rest is left out | the same |
| 16 | cells | 2 million, 16,384 in a row | 100 million, 16,384 in a row; the 2 GB are reached before, as a cell has at least 22 bytes |

The parsers know what was asked and take no more bytes, blocks, cells and bytes of a block than this, plus the two last blocks: the reader is not trusted to stop. They do not count the characters of one text; the block is its limit there.

The reader has no clock. How long it may take and how much memory it may use is for the caller to set when it starts it, see `sandbox/`; a reader that was ended has no exit code 0.

A limit that was reached makes the answer incomplete; what came before it may be shown as such.
