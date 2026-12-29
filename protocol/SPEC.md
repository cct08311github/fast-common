# How the Fast tools talk to each other

Version 1. This file is the only description of the format; the tools link to it. `cases/` holds samples that every implementation must pass. Where this text and a sample differ, that is a mistake in one of them and must be reported, not worked around.

The tools are independent programs. One may ask another to open a window and fill something in. **No action runs a program, signs in, saves, deletes, moves, unlocks or hands out a password**, and none will be added that does.

## 1. The way

There are two ways for the same text.

1. **The named pipe** of the other program, when it is already open. One request per connection. In front of the request and of the answer stands its length in bytes as an unsigned 32-bit little-endian number.
2. **`X.exe --request`**, when the pipe does not exist. The request goes to standard input without a length and ends with the end of the input. The answer comes on standard output with its length in front, as through the pipe. The caller reads that much and closes its end at once, so that nothing the program prints later waits for a reader. It takes no notice of what may follow, and does not wait for the program to end. The program never closes the two handles while it runs: C runtimes and other libraries in it note them by themselves, and once the number of a closed handle belongs to a file, what they write would end up in that file. It only takes them away as the standard handles, so that code which asks for them later gets none, and keeps programs that it starts from getting them. For that it takes the request before anything else in it uses standard input or output. A C runtime that was loaded before still notes them: until the answer is out, the program calls no library that prints, or the answer would not count. It answers every request that it has taken; without an answer the caller waits until its time is up. The caller gives no standard error, or a handle of its own for it. When standard input is not a pipe, it ends at once with exit code 2; when the input has not ended after 5 s, it drops what has come and ends with exit code 2 as well, without an answer. Nor does it wait longer than 5 s for a caller that does not read the answer. The exit code is 0 whenever an answer was given; whether all of it came shows in its length and in the text itself, which must be one whole JSON object.

`X.exe --capabilities` prints one JSON object and opens no window:

```json
{"version":1,"program":"FastPdf","program_version":"1.8.0","actions":["compare","open"]}
```

This one has no length in front, and the program ends after it. FastPdf 1.8.0 and 1.8.1 answer `--request` without a length and are not asked. An older version takes `--capabilities` for a file name. So the caller first reads the version resource of the program file and does not ask versions that are not known to support it. The caller may remember the answer, with the path, size and time of the program file, while it runs; it asks again after code 4, when the file has changed and, for `search`, each time it opens its own search window. What is not listed in `actions` is not offered to the user.

- **Nothing is sent twice.** `--request` is only used while nothing has been sent through the pipe. When an answer stays out after sending, the user is told that there was no answer.
- **Time**: 5 s for the whole exchange through the pipe, for the caller as for the receiver, which then ends the connection whatever has come, so that no caller can hold it by sending or reading slowly; what the receiver itself does between the two should be short, as it keeps the place until then; 1 s for `status` and `search`; 15 s for `--request` with the start of the program, which security software can hold up for seconds. A caller whose time for the pipe is up before it has sent the first byte has sent nothing. The receiver answers as soon as it has checked the request, and asks its user afterwards; only `capture` and `lock` are answered once they are done (section 5).
- **When `X.exe --request` finds its own program already running**, it passes the request on through the pipe, and lets that process take the front as every caller does (section 7). The time for that is the one of the action: 1 s for `status` and `search`, else 5 s, of which it waits at most 2 s for a pipe that is busy. Without an answer by then, it opens no second window and answers with code 7 when nothing was sent, and with code 9 when the request may have arrived.

## 2. The text

One JSON object (RFC 8259), at most **1 MiB** (1,048,576 bytes). Only `capture` may have up to **32 MiB**; a program that does not offer `capture` refuses more than 1 MiB. The length is checked before memory is reserved. A program that offers `capture` reserves memory only as bytes arrive.

Reading is strict, and the same in every program. The whole text is code 1 when any of these holds, also inside fields that nobody knows:

- it is not valid UTF-8, or starts with a byte order mark;
- something other than white space follows the object, or the outermost value is not an object;
- one object has the same name twice, compared after resolving escapes;
- a `\u` escape gives half a surrogate pair;
- `null` stands anywhere;
- a number has a fraction or an exponent, is `-0`, or is outside −(2^53−1) to 2^53−1;
- objects and lists are nested deeper than 8, the outermost counting as 1.

An empty or missing text is code 1 as well. Wherever this text counts **characters**, it means Unicode code points.

## 3. The request

| Field | Meaning |
|---|---|
| `version` | the number 1 |
| `request_id` | 1 to 64 characters from `A-Z a-z 0-9 -`, new for each request |
| `action` | see section 5 |

Further fields belong to the action. Unknown fields are ignored. **A new field that the receiver must understand raises `version`.**

The receiver checks in this order and answers with the first thing that is wrong: a length above the most it takes for any action, 32 MiB if it offers `capture` and else 1 MiB (2); text (1); `request_id` (1); `version` (3); `action` (4); more than 1 MiB although the action is not `capture` (2); the fields of the action (1); paths (5). A `version` that is missing or not a whole number is code 1. A field with the wrong type is code 1.

## 4. The answer

```json
{"version":1,"request_id":"7f3a","code":0,"message":"","result":{}}
```

`message` and `result` may be missing. A sender cuts a longer `message`, and in place of an answer that the caller would refuse it sends the same `code` without `message` and `result`: the code says whether the request was taken over, and that stays true. A `result` with half a surrogate pair is such an answer; in a `message` each half that stands alone is sent as U+FFFD. A caller that expects a `result` and gets code 0 without one, as for `status`, `moved` and `search`, treats it as no answer and never as an empty result. `request_id` is that of the request, or empty when it could not be read. The caller reads the answer as strictly as the receiver reads the request, refuses another `request_id`, and shows `message` only as plain text of at most 1,000 characters, with a sign in place of control and direction characters.

| Code | Meaning |
|---|---|
| 0 | taken over and handed to the window. **It never means that something has been opened or done**; only for `capture` and `lock` it also means that it is done: what came is saved in the inbox, or what the one that answers holds is locked (section 5) |
| 1 | the request is malformed |
| 2 | too large |
| 3 | version not supported |
| 4 | action not supported, or switched off by the user |
| 5 | path not accepted |
| 6 | cancelled by the user. Kept for later: in this version nobody waits for the user before answering |
| 7 | busy, or timed out |
| 8 | the file or item that is meant does not match or does not exist |
| 9 | passed on, but no answer came: it may have been taken over or not. The user is told just that, and nothing is sent again by itself. For whoever started the program it is the same as no answer |

An unknown code is a failure like any other. The numbers are given out here and never used again for something else.

## 5. Actions

Optional fields are marked with `?`. Lists have 1 to 10,000 entries, except the `items` that `search` answers with, which are 0 to `limit`. Texts have at most 1,000 characters unless something else is said; `text` fields that are searched for are not empty. `line`, `column` and `page` count from 1; they and `total` go up to 2^53−1; whether there is such a place is for the receiver to see; **a column counts Unicode code points**, not UTF-16 units.

A **file** is `{"path": …, "volume"?: …, "file_id"?: …}`. `volume` has 16 and `file_id` 32 lower-case hexadecimal digits. They are text because JSON numbers lose digits. Both come from **one** call of `GetFileInformationByHandleEx` with `FileIdInfo` on a handle of the file, and from no other function, because older ones give shorter numbers that do not agree with these:

- `volume` is `VolumeSerialNumber` written as a 64-bit number, the highest digit first: `0x00000000A1B2C3D4` is `00000000a1b2c3d4`;
- `file_id` is the 16 bytes of `FileId.Identifier` **in the order in which they stand in memory**, two digits each: the bytes `D2 04 00 … 00` are `d2040000000000000000000000000000`. It is not turned into a number first. No released program has written it another way, so the `version` of a request stays 1.

All zeros or all `f` mean "not known", the same as leaving them out. Two files are compared by their identity only when both fields of both are known; else the answer is "not known", never "another file".

| Action | Taken by | Fields |
|---|---|---|
| `open` | FastEdit, FastPdf | `files`: files, each with `line`?, `column`?, `page`?. `temporary`?: true keeps them out of recent files, history and the next restore |
| `compare` | FastEdit, FastPdf | `files`: exactly two, the older first |
| `merge` | FastPdf | `files` in the order wanted |
| `word` | FastPdf | `files` for the window that turns them into Word documents. Only fills in; the user starts it |
| `batch` | FastPdf | `files` for the batch window |
| `show` | all | none. Brings the window to the front as it is; what is locked stays locked |
| `find` | FastFiles, FastPdf, FastRemote | `text`?, `folder`? (not for FastRemote). Opens the search and fills it in, starts nothing |
| `results` | FastEdit | `text`: what was searched for; `hits`: a list of `{"path", "line", "column", "text"}`; `total`: how many there were, never fewer than the entries of `hits`, so at least 1; `truncated`: whether some are left out. The two are not checked against each other: some are missing when `truncated` is true or `total` is more than the entries of `hits` |
| `replace` | FastEdit | `files`, `search` (not empty), `replacement` (may be empty), `regex`?, `match_case`?, `whole_word`?, all false unless given. Only fills in; the user starts it |
| `table` | FastEdit | `path`, `sheet`?, `filters`?: a list of `{"column", "is", "value"}` with `column` from 1 and `is` one of `equal`, `different`, `contains`, `starts`, `greater`, `less`. `value` is always text, may be empty and is given as a user would type it; whether it is compared as a number is for FastEdit to decide and to show |
| `workspace` | FastEdit, FastFiles, FastRemote | `name`, `folders`?, `files`?, `host_group`? (an id). Each takes what concerns it. When it knows no such name and the request has nothing for it, it changes nothing and answers with code 8. Nothing unsaved is closed, no connection is ended or made |
| `status` | FastEdit | `files`. `result.states` has one entry for each, in the same order: `closed`, `open`, `dirty` or `unknown` |
| `moved` | FastEdit | `from`, `to`: files |
| `reveal` | FastFiles | `path`. Shows the folder with the entry selected |
| `collect` | FastFiles | `files` for the basket. Nothing is touched |
| `search` | FastFiles, FastRemote | `text`, `limit` from 1 to 20. `result.items`: a list of `{"id", "name", "kind", "modified"?, "folder"?}` |
| `show_results` | FastNotes | `text`, `x`, `y`, `width`, `height` in pixels of the whole desktop, `x` and `y` may be negative and are within ±1,000,000, `width` and `height` are from 1 to 1,000,000. Shows its own panel there, or moves the one it shows; the answer has no titles and no count |
| `hide_results` | FastNotes | none. Closes that panel; code 0 also when there is none |
| `open_item` | FastFiles, FastNotes, FastRemote | `id`. FastFiles only selects it, FastRemote only selects the host. An id that is not known any more is code 8 |
| `capture` | FastNotes | at least one of `text` (up to 1,000,000 characters), `image`, `files`; and `source`: `{"program", "title"?, "path"?}`. Goes to the inbox only. Code 0 only once it is saved there; code 7 when it cannot be saved. For `files` code 0 does not say that their content is saved: where the inbox keeps only the paths it says so there, and no caller deletes or moves a file because of it. While the notes are locked, see below |
| `quick_note` | FastNotes | none. Opens the small window for a new note, empty. While the notes are locked it asks for the password first |
| `lock` | FastNotes, FastVault | none. There is no action to unlock |

**A program started with `--request`** and not open before: after `status`, `moved`, `search`, `hide_results`, `lock` and `capture` it opens no window, answers and ends; for `capture` it ends once what came is in the inbox, and what is said below about locked notes holds. For the other actions it opens a window, also a FastNotes whose notes are locked for `open_item`: it answers with code 7 and asks for the password in that window. For `workspace` answered with code 8 it opens none and ends, as there is nothing to change.

**`lock`**: code 0 only when the one that answers has locked what it holds, or when no program is running. One raised by User Account Control has no pipe (section 7), so a program that was started with `--request` and finds no pipe answers with code 7 when another process with the file name of its program runs, of whatever user, or when that cannot be told. Code 0 through the pipe speaks for the process that answers only: a raised one beside it is not reached.

**`status`**: path, final path (resolved through links and other drive letters) **or** identity is enough for a match, so a file opened through another drive letter is found, and so is one that has been replaced on the disk since it was opened. `closed` is only said when it is certain: nothing is open, or every open file is known to be another one by its identity **and** its final path differs from the final path of the file asked for. A different path alone does not show that, nor does a different identity alone; when the final path of either cannot be told, the state is `unknown`. A program knows only what it has open itself, so whether it was started with `--request` or was open already, it says `closed` only when it is also certain that no other FastEdit of the same user is running, and `unknown` otherwise. That includes one raised by User Account Control, which has no pipe (section 7) and so cannot be seen or asked through one. For a folder, the state is the strongest of what may be open below it: `dirty`, `unknown`, `open`, `closed`, so `open` says that nothing that may be open below it is unsaved or cannot be told; `closed` only when nothing is open, or when every open file lies elsewhere both by the path it was opened with and by its final path, resolved through links and other drive letters; when that cannot be told of one of them, `unknown`. For a folder only paths are compared: a file below it that is open under another name, as a hard link gives one, is not found. For a folder `open` is about what this program knows, too: when another FastEdit of the same user is running, or that cannot be told, it says `unknown` instead of `open`. For a single file that is open here it still says `open`. So for a folder the caller takes neither `closed` nor `open` as a promise that nothing below the folder is open or unsaved. The caller shows a missing answer as "cannot be confirmed", never as saved.

**`moved`**: the receiver first tells which tabs belong to `from`: those whose path, as opened or the final path noted then, is that of `from` or, for a folder, lies below it, and those whose noted identity is that of `from` when nothing is at the path they were opened with any more. While something is still there, as with another hard link to the file, such a tab is not part of this move. `from` is gone by now, so its final path is that of the nearest folder above it that still exists, with the rest added. A tab of which it cannot be told whether it belongs does not follow and counts as kept, unless nothing points to `from`: its noted identity is not known to be that of `from`, and none of its paths has in it the last name of `from`, in any case of the letters. For each tab that belongs it opens `to` itself, reads its identity, size and time, none of which it takes from the request, and compares them with those it noted when it last opened or saved the file. On the same volume the id of `to` must be the noted one. A move to another volume gives the file a new id, which is then not compared: the size of `to` must be the noted one and its time at most 2 seconds from the noted one, as FAT keeps times only that exactly. Where Windows gives no id, as FAT may not, the volume may be told in another way, such as by the volume paths of `to` and of the folder that `from` was in; the same volume without an id is then checked like a move to another one. When what is compared, or whether the volume is the same, cannot be told (section 5), the tab does not follow and counts as kept. When the check fails the tab stays as it was. A tab that follows takes over the new path and identity only: the size, time and content noted when it last opened or saved the file stay the noted ones, so that a change made by someone else is still found before saving. When `from` is a folder, this is done for every open file below it, each with the same path below `to`; `C:\ab` is not below `C:\a`. `result` is `{"followed", "kept"}`, how many tabs follow and how many count as kept: those that belong and whose check failed, and those counted above because it cannot be told. No other tab is counted, and both are 0 when nothing of it is open. When some stay and none follows, the code is 8. Both numbers are about the tabs of the program that answers only. After a move across volumes, or one on the same volume that was checked like that, before it writes over `to`, the receiver compares the content of `to` with the content as the tab last opened or saved it; unless it can tell that they are the same, it does not write over it by itself.

**`search`** is the only action that hands names to another program, and any program of the same user can ask. So it can be switched off: then it is missing from `--capabilities` and answered with code 4, and the caller does not send it again while its search window is open. It can also be switched on while the caller runs, so each time the caller opens its own search window it asks again whether `search` is offered (section 1). It is on by default only when FastHub is installed. A receiver answers at most 20 a second and gives code 7 beyond that. `kind` is `file`, `folder` or `host`. `id` is 1 to 128 characters from `A-Z a-z 0-9 -`, says nothing about the thing it stands for, and need not outlive the receiver, except for one that was given through `--request`: that program ends once it has answered (below), so `open_item` must still take the id when the program is started again. A program that answers such a `search` itself and cannot do that answers with code 7 and gives no ids. One that passes the request on to a program that was open already hands back the answer of that one, whose ids need not outlive it, so the caller searches again when `open_item` does not find the thing. `modified` is a time in UTC such as `2026-01-31T08:15:00Z`. `folder` is the name of the last folder only; there is never a full path, an address or an account. Names that are not valid UTF-16 are left out. The caller shows control and direction characters in names as visible signs, because they can disguise an ending.

**The panel of `show_results`** belongs to the search window of the caller, which sends `hide_results` when that window goes away. FastNotes also closes it by itself as soon as the window in front belongs neither to it nor to the process that asked (section 7), so that no notes stay on the screen when the caller has crashed. Locking closes it too. So the process that owns that window sends `show_results` through the pipe itself, never by `--request`: passed on that way it would name a process that ends at once, or none. A caller that finds no pipe first starts FastNotes without a request and sends when the pipe is there.

**`open_item`**: the `id` comes from `search`. FastNotes has no `search` yet, so its ids are those it gives out itself, for example in a link it writes. A caller never makes one up.

**While the notes are locked** FastNotes shows nothing for `show_results` and answers with code 7; it answers `open_item` with code 7, whether or not there is such an item, and `hide_results` with code 0.

**`image`** in `capture` is `{"width", "height", "pixels"}`: pixels from top to bottom without gaps, three bytes each in the order blue, green, red, as base64 without line breaks. `width` and `height` are at least 1. The number of bytes must be exactly width × height × 3, so there is never any `=`; the product is worked out so that it cannot overflow, and no memory is reserved by what `width` and `height` say. There is no file format in it, so nothing has to be unpacked. One screen of 3840 × 2160 fits.

**`capture` while the notes are locked**: what comes is encrypted for the inbox at once and nothing of it is shown. It is never written to a disk unencrypted, also not for a moment or into a log. A FastNotes that cannot do that answers with code 7 and keeps nothing; the caller then says that it was not taken over.

## 6. Paths

A path must mean the same file for both programs. Windows silently changes some names: `a.txt.` becomes `a.txt`. The sender does not send such a path and says that the name cannot be handed over. The receiver answers with code 5 and **never corrects a path**. Accepted is only:

- `X:\` with a letter, or `\\server\share`, followed by parts separated by one `\`. No `/`, no `\` at the end except in `X:\`;
- at most 32,000 UTF-16 units, each part at most 255;
- no part that is empty, `.` or `..`, or that ends with a dot or a space;
- none of `< > : " | ? *` and no character below U+0020 in a part, a server or a share. So there are no device paths and no streams;
- no part whose name up to the first dot, without spaces at its end, is a device, in upper or lower case: `CON`, `PRN`, `AUX`, `NUL`, `CONIN$`, `CONOUT$`, `COM` or `LPT` with one digit or one of `¹ ² ³`;
- no `@` in the server, the spelling that tells Windows to use HTTP, and no share named `pipe`, `mailslot` or `IPC$`, in upper or lower case.

The rule about `@` refuses only that spelling. A plain name such as `\\server\DavWWWRoot\…` is accepted, and Windows may still reach it through HTTP (WebDAV), which cannot be seen from the text; it is a path on a server like any other.

Every rule for a part holds for the server and the share as well. So `\\.\UNC\…`, `\\.\GLOBALROOT\…` and `\\?\…` are refused as servers named `.` and `?`.

Whoever is about to touch a path from a request on **a server that is not in use** asks the user first, because reaching it already sends a sign-in. That holds for every action, also when it only looks whether something is there or reads its identity. Actions that answer without a window do not ask and do not touch it: `status` says `unknown` unless it can tell from what it has noted, and for `moved` a tab that belongs to `from`, or may, does not follow and counts as kept. This is decided from the text and from the list of connections on this computer, without touching the server. A mapped drive letter counts as its server. A link on this computer that leads to a server cannot be seen from the text. A receiver that can see where a link leads before it touches the file, without using the network (by opening the path part by part without following links), treats such a path as being on that server. Where this is not done, the limit remains: touching the path may reach the server without the user having been asked.

Nothing from a request ever becomes part of a command line.

## 7. The pipe

`\\.\pipe\Fast.1.<program>.<SID>.<session>.<integrity>`, for example `\\.\pipe\Fast.1.FastPdf.S-1-5-21-1-2-3-1001.1.8192`. The number behind `Fast` is the version of this section. `integrity` is the last number of the integrity level of the token.

**The receiver** makes the pipe
- as the first one of that name, and gives up when there already is one;
- with remote clients rejected; the current user set as its owner, not left to Windows, which takes the group of administrators for some accounts; access for the current user only, and denied for NETWORK;
- with an integrity label of its own level, which lets no lower level write;
- with at most 4 connections at a time, off the thread of its window;
- and reads the integrity level from the token of the caller, as soon as the length of the request has come and before any of its text. Another level than its own gets no answer, and the connection ends without the text being read.

It does not check which program the caller is.

Before it takes a request, it asks Windows for the process id of the caller (`GetNamedPipeClientProcessId`) and gives no answer when it gets none. The number only serves to compare with the window in front: it proves nothing and protects nothing, and once that process has ended it may be given to another, so a receiver that keeps it opens a handle to the process before it answers.

**The caller**, before it sends the first byte,
- opens the pipe so that the receiver may identify but not act as the user (`SECURITY_SQOS_PRESENT | SECURITY_IDENTIFICATION`);
- checks that the owner of the pipe is the current user and that the integrity label of the pipe is not lower than its own level; a pipe without a label counts as medium;
- compares the program file of the receiver with the one it means, by volume and file id from `FileIdInfo` (section 5) when both are known, and then by nothing else. When either identity cannot be told, as some file systems such as FAT may not give one, it compares the final paths of the two instead, each from `GetFinalPathNameByHandleW` on an open handle, normalized and with a drive letter, where only the case of `A` to `Z` does not count; they are the same only when both paths can be told and are equal. Otherwise nothing is sent. This avoids mistakes and is no protection;
- lets that process take the front (`AllowSetForegroundWindow`).

**A program raised by User Account Control** (token of type `TokenElevationTypeFull`, or a type that cannot be read) makes no pipe, sends nothing and takes no request. It starts no other program either, also not to ask `--capabilities`; the same holds when who it runs as cannot be told. Started with `--request`, it answers a request that it would otherwise take with code 7. Where User Account Control is switched off the type is `Default` and everything works as usual.

The other program is found by the full path the user has set, or in the same installation folder. Never through PATH or the current folder. It is started with its own folder as the current one. It inherits every handle of the caller that is marked inheritable, as the standard libraries used here have no stable way to hand over only some. So a program that starts another must not leave an inheritable handle open: the other one would hold on to that pipe or file.

**What this does not protect against:** another program of the same user. It can start these programs with a path anyway and can, with effort, pretend to be one of them. Safety comes from actions that do no harm and from distrusting everything that is received, not from knowing who sent it.

Nor does it keep the name free: another user of the computer can make a pipe of that name first. Nothing is sent to it, but the program cannot be asked while that pipe is there.

## 8. The samples

- `cases/requests.json`: texts, each with the code a receiver must give that offers every action. `text` is the request as it is; `hex` is used where the bytes are not valid text. `repeat` puts a text together from `before`, `count` times `part`, and `after`.
- `cases/answers.json`: the same for answers to the request `q1`, with `valid`.
- `cases/paths.json`: paths, with `accepted`. `units` is used where the path is not valid UTF-16, and `repeat` as above for long ones.
