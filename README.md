# fast-common

Parts that the Fast tools share: the format they talk in, their look, and small programs that read untrusted files with as few rights as Windows allows.

全家桶工具共用的部分：溝通格式、外觀定義，以及用最低權限讀取外來檔案的小程式。

| Folder | What it is |
| --- | --- |
| [`protocol/`](protocol/SPEC.md) | how the tools ask each other for something, in Rust and C# |
| [`log/`](log/SPEC.md) | notes errors and crashes on this computer, without any contents, in Rust and C# |
| `look/` | colours, sizes and names of keys, one source for both languages |
| [`data/`](data/README.md) | what characters are equal in a search |
| `sandbox/` | starts a program in a container without rights, and checks that it really has none |
| [`read/`](read/SPEC.md) | FastRead: the text of Word, Excel, PowerPoint and plain files |
| [`ocr/`](ocr/SPEC.md) | FastOcr: the text in pictures |
| [`page/`](page/DESIGN.md) | FastPage: PDF pages, a prototype |
| [`public-check/`](public-check/README.md) | stops private things before a push, for all Fast tools |
| `probe/` | FastProbe: tells whether a computer allows the container |
| [`ui/`](ui/README.md) | fast-ui: small widgets for Windows desktop tools, and input methods for text a program draws itself |

FastRead, FastOcr and FastPage run in the *strict* container only; a tool that cannot start one there does without what it gives. Until a computer has shown that the container holds there, no tool starts them, and no tool contains their code.

A tool that takes a Rust part from here builds it with its own profile, and Cargo ignores the one in this repository. So each tool sets `overflow-checks = true` for its release build itself, as in `Cargo.toml` here. The same is true of the linker and compiler flags in `.cargo/config.toml`: a tool needs its own copy. `panic = "abort"` is the third: a program that keeps the error log must be built with it, because the log takes every panic for the end of the program. Lengths that come from outside are checked in the code and do not rely on `overflow-checks`.

Changes from outside are not accepted. The tools are made for one user, and every line is reviewed before it is used.

MIT License. 本專案採用 MIT 授權。Parts from others keep their own licences, see `data/licenses/`, `ocr/licenses/`, `sandbox/csharp/dotnet-LICENSE.txt` and `probe/licenses.txt`.
