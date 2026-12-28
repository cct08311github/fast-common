namespace Fast.Read;

// The numbers of SPEC.md, for the reader and for the programs that ask it.

public enum Purpose : byte { Show = 1, OnlyCells = 2 }

public enum TextEncoding : byte { None = 0, Utf8 = 1, Utf16 = 2, Utf16BigEndian = 3, Big5 = 4, Gb18030 = 5 }

public enum DocumentKind : byte { Text = 1, Word = 2, Workbook = 3, Slides = 4 }

[Flags]
public enum DocumentMarks : byte { None = 0, ByteOrderMark = 1, Guessed = 2, From1904 = 4 }

public enum SectionKind : byte { Body = 1, Header, Footer, Footnotes, Endnotes, Comments, TextBox, Sheet, Slide, SlideNotes }

/// <summary>Very hidden is a mark of its own; ask <see cref="SectionBlock.IsHidden"/> for both.</summary>
[Flags]
public enum SectionMarks : byte { None = 0, Hidden = 1, VeryHidden = 2 }

public enum LineEnd : byte { None = 0, Lf = 1, CrLf = 2, Cr = 3 }

/// <remarks>
/// <see cref="UnknownForm"/> names, once for each part and namespace, a form the reader does not know, or an element
/// whose content it does not read. With one of it two documents are never to be called equal, nor their cells alone: it
/// says neither where the form stands nor what is in it.
/// </remarks>
public enum NoteKind : byte { Outside = 1, Macros, Embedded, Joined, Name, Formula, UnknownForm }

[Flags]
public enum RunMarks : ushort { None = 0, Inserted = 1, Deleted = 2, Hidden = 4, FieldCode = 8, LinkTarget = 16, Unreadable = 32, Reference = 64 }

public enum CellKind : byte { Empty, Number, Text, Truth, Error, Date }

[Flags]
public enum CellMarks : byte { None = 0, HiddenColumn = 1, SharedFormula = 2 }

/// <summary>Why a document is not read.</summary>
public enum Refusal : byte { Damaged = 1, Locked = 2, Unknown = 3, TooLarge = 4 }

/// <summary>A limit that makes the answer incomplete.</summary>
[Flags]
public enum Reached : uint { None = 0, SharedTexts = 1, Answer = 2, Blocks = 4, Text = 8, Cells = 16 }

/// <summary>How much an answer may have (section 5). The reader stops there, and the programs that ask it take no more.</summary>
public sealed record AnswerLimits(long Bytes, int Blocks, int Cells)
{
    /// <summary>Of one row, in a table as in a sheet.</summary>
    public const int Columns = 16_384;

    public static readonly AnswerLimits ToShow = new(100_000_000, 3_000_000, 2_000_000);
    public static readonly AnswerLimits OnlyCells = new(2_000_000_000, 20_000_000, 100_000_000);

    public static AnswerLimits Of(Purpose purpose) => purpose == Purpose.OnlyCells ? OnlyCells : ToShow;
}

public readonly record struct Run(RunMarks Marks, string Text);

/// <summary>Do not use <c>==</c> to tell whether two cells are the same: see "What may be called equal" in SPEC.md.</summary>
/// <param name="Column">From 1.</param>
/// <param name="Format">An index into the last <see cref="FormatsBlock"/>, which is checked.</param>
/// <param name="Shown">Empty when <paramref name="Value"/> is shown as it is. Never compare this.</param>
/// <param name="TakenFrom">
/// The cell the formula is taken from. Null without <see cref="CellMarks.SharedFormula"/>, and with it when that cell cannot
/// be told: such a cell is equal to none, also not to one that looks the same.
/// </param>
public readonly record struct Cell(int Column, CellKind Kind, CellMarks Marks, int Format, string Value, string Formula, string Shown, (int Row, int Column)? TakenFrom);

/// <summary>One block of the answer. All of it comes from the document and is as untrusted as that.</summary>
public abstract record Block;

public sealed record DocumentBlock(DocumentKind Kind, TextEncoding Encoding, DocumentMarks Marks) : Block;
public sealed record SectionBlock(SectionKind Kind, SectionMarks Marks, string Name) : Block
{
    public bool IsHidden => Marks != SectionMarks.None;
}
public sealed record ParagraphBlock(int Level, int Depth, LineEnd End, IReadOnlyList<Run> Runs) : Block;
public sealed record TableRowBlock(bool First, IReadOnlyList<IReadOnlyList<Run>> Cells) : Block;
public sealed record SheetRowBlock(int Number, bool Hidden, IReadOnlyList<Cell> Cells) : Block;
public sealed record FormatsBlock(IReadOnlyList<string> Formats) : Block;
public sealed record PartBlock(bool Read, long Size, string Sha256, string Name) : Block;
public sealed record NoteBlock(NoteKind Kind, string Text) : Block;
/// <summary>May come after content, when only then something turned out to be wrong. That content is then not to be used.</summary>
public sealed record RefusedBlock(Refusal Reason) : Block;

/// <summary>Always the last one. Only a complete answer says anything about two documents being equal.</summary>
public sealed record EndBlock(bool Complete, Reached Reached) : Block;
