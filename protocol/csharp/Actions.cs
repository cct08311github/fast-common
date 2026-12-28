using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fast.Protocol;

/// <summary>
/// What a request asks for (section 5). The types say which fields there are; the two methods say what else must hold.
/// </summary>
public abstract record RequestAction
{
    internal abstract bool IsWellFormed { get; }
    internal virtual IEnumerable<string> Paths => [];
}

/// <param name="Volume">The serial number of the volume, 16 hexadecimal digits.</param>
/// <param name="FileId">32 hexadecimal digits.</param>
public record FileRef(string Path, string? Volume = null, string? FileId = null)
{
    /// <summary>The volume and the id, when both are known. Only then may they be compared.</summary>
    [JsonIgnore]
    public (string Volume, string Id)? Identity => Volume is { } volume && FileId is { } id && IsKnown(volume) && IsKnown(id) ? (volume, id) : null;

    internal virtual bool IsWellFormed => IsHex(Volume, 16) && IsHex(FileId, 32);

    private static bool IsKnown(string id) => id.AsSpan().ContainsAnyExcept('0') && id.AsSpan().ContainsAnyExcept('f');

    private static bool IsHex(string? text, int length) => text is null || (text.Length == length && text.All(char.IsAsciiHexDigitLower));
}

/// <summary>A file and where in it.</summary>
/// <param name="Column">Counted in Unicode code points.</param>
public sealed record Place(string Path, string? Volume = null, string? FileId = null, long? Line = null, long? Column = null, long? Page = null)
    : FileRef(Path, Volume, FileId)
{
    internal override bool IsWellFormed => base.IsWellFormed && Line is null or > 0 && Column is null or > 0 && Page is null or > 0;
}

public abstract record FilesAction(IReadOnlyList<FileRef> Files) : RequestAction
{
    internal override bool IsWellFormed => Files.AreFiles();
    internal override IEnumerable<string> Paths => Files.Select(f => f.Path);
}

/// <param name="Temporary">Keeps the files out of recent files, history and the next restore.</param>
public sealed record OpenAction(IReadOnlyList<Place> Files, bool Temporary = false) : RequestAction
{
    internal override bool IsWellFormed => Files.AreFiles();
    internal override IEnumerable<string> Paths => Files.Select(f => f.Path);
}

/// <summary>The older file first.</summary>
public sealed record CompareAction(IReadOnlyList<FileRef> Files) : FilesAction(Files)
{
    internal override bool IsWellFormed => Files.Count == 2 && base.IsWellFormed;
}

public sealed record MergeAction(IReadOnlyList<FileRef> Files) : FilesAction(Files);

public sealed record WordAction(IReadOnlyList<FileRef> Files) : FilesAction(Files);

public sealed record BatchAction(IReadOnlyList<FileRef> Files) : FilesAction(Files);

public sealed record StatusAction(IReadOnlyList<FileRef> Files) : FilesAction(Files);

public sealed record CollectAction(IReadOnlyList<FileRef> Files) : FilesAction(Files);

public sealed record FindAction(string? Text = null, string? Folder = null) : RequestAction
{
    internal override bool IsWellFormed => Text is null || Text.IsTerm();
    internal override IEnumerable<string> Paths => Folder is null ? [] : [Folder];
}

public sealed record Hit(string Path, long Line, long Column, string Text);

public sealed record ResultsAction(string Text, IReadOnlyList<Hit> Hits, long Total, bool Truncated) : RequestAction
{
    internal override bool IsWellFormed =>
        Text.IsTerm() && Hits.IsList() && Hits.All(h => h is { Line: > 0, Column: > 0 } && h.Text.IsShort()) && Total >= Hits.Count;
    internal override IEnumerable<string> Paths => Hits.Select(h => h.Path);
}

public sealed record ReplaceAction(
    IReadOnlyList<FileRef> Files, string Search, string Replacement, bool Regex = false, bool MatchCase = false, bool WholeWord = false)
    : FilesAction(Files)
{
    internal override bool IsWellFormed => base.IsWellFormed && Search.IsTerm() && Replacement.IsShort();
}

[JsonConverter(typeof(ComparisonNames))]
public enum Comparison { Equal, Different, Contains, Starts, Greater, Less }

public sealed record Filter(long Column, Comparison Is, string Value);

public sealed record TableAction(string Path, string? Sheet = null, IReadOnlyList<Filter>? Filters = null) : RequestAction
{
    internal override bool IsWellFormed =>
        (Sheet is null || Sheet.IsTerm()) && (Filters is null || (Filters.IsList() && Filters.All(f => f is { Column: > 0 } && Enum.IsDefined(f.Is) && f.Value.IsShort())));
    internal override IEnumerable<string> Paths => [Path];
}

public sealed record WorkspaceAction(
    string Name, IReadOnlyList<string>? Folders = null, IReadOnlyList<FileRef>? Files = null, string? HostGroup = null) : RequestAction
{
    internal override bool IsWellFormed =>
        Name.IsTerm() && (Folders is null || (Folders.IsList() && Folders.All(f => f is not null))) && (Files is null || Files.AreFiles()) && (HostGroup is null || HostGroup.IsId(128));
    internal override IEnumerable<string> Paths => (Folders ?? []).Concat((Files ?? []).Select(f => f.Path));
}

public sealed record MovedAction(FileRef From, FileRef To) : RequestAction
{
    internal override bool IsWellFormed => From.IsWellFormed && To.IsWellFormed;
    internal override IEnumerable<string> Paths => [From.Path, To.Path];
}

public sealed record RevealAction(string Path) : RequestAction
{
    internal override bool IsWellFormed => true;
    internal override IEnumerable<string> Paths => [Path];
}

public sealed record SearchAction(string Text, long Limit) : RequestAction
{
    internal override bool IsWellFormed => Text.IsTerm() && Limit is >= 1 and <= 20;
}

/// <summary>A place on the whole desktop, in pixels. X and Y may be negative; no number is beyond 1,000,000.</summary>
public sealed record ShowResultsAction(string Text, long X, long Y, long Width, long Height) : RequestAction
{
    private const long Farthest = 1_000_000;

    internal override bool IsWellFormed =>
        Text.IsTerm() && X is >= -Farthest and <= Farthest && Y is >= -Farthest and <= Farthest
        && Width is > 0 and <= Farthest && Height is > 0 and <= Farthest;
}

public sealed record OpenItemAction(string Id) : RequestAction
{
    internal override bool IsWellFormed => Id.IsId(128);
}

public sealed record CaptureSource(string Program, string? Title = null, string? Path = null);

/// <param name="Pixels">Base64 of three bytes for each pixel: blue, green, red.</param>
public sealed record CaptureImage(long Width, long Height, string Pixels)
{
    /// <summary>The pixels, three bytes each. Null when their number does not fit the size.</summary>
    public byte[]? Bytes()
    {
        const long most = Format.MostWithCapture;
        if (Width is <= 0 or > most || Height is <= 0 or > most || Width * Height * 3 > most) return null;
        var length = (int)(Width * Height * 3);
        // With this number of letters, everything that is not a letter of base64 leaves too few bytes.
        if (Pixels.Length != length / 3 * 4) return null;
        var bytes = new byte[length];
        return Convert.TryFromBase64String(Pixels, bytes, out var count) && count == length ? bytes : null;
    }
}

public sealed record CaptureAction(CaptureSource Source, string? Text = null, CaptureImage? Image = null, IReadOnlyList<FileRef>? Files = null)
    : RequestAction
{
    internal override bool IsWellFormed =>
        (Text ?? Image ?? (object?)Files) is not null && (Text is null || (Text.Length > 0 && Text.HasAtMost(1_000_000)))
        && (Image is null || Image.Bytes() is not null) && (Files is null || Files.AreFiles())
        && Source.Program.IsTerm() && (Source.Title is null || Source.Title.IsShort());
    internal override IEnumerable<string> Paths => (Source.Path is { } path ? [path] : Array.Empty<string>()).Concat((Files ?? []).Select(f => f.Path));
}

public sealed record HideResultsAction : RequestAction
{
    internal override bool IsWellFormed => true;
}

public sealed record QuickNoteAction : RequestAction
{
    internal override bool IsWellFormed => true;
}

public sealed record LockAction : RequestAction
{
    internal override bool IsWellFormed => true;
}

public sealed record ShowAction : RequestAction
{
    internal override bool IsWellFormed => true;
}

internal static class Rules
{
    public static bool IsId(this string id, int longest) => id.Length >= 1 && id.Length <= longest && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');

    /// <summary>Counted in Unicode code points, of which a surrogate pair is one.</summary>
    public static bool HasAtMost(this string text, int most) => text.Length <= most || text.Length - text.Count(char.IsLowSurrogate) <= most;

    public static bool IsShort(this string text) => text.HasAtMost(1_000);

    /// <summary>Something to look for, or a name: short and not empty.</summary>
    public static bool IsTerm(this string text) => text.Length > 0 && text.IsShort();

    public static bool IsList<T>(this IReadOnlyList<T> list) => list.Count is >= 1 and <= 10_000;

    public static bool AreFiles(this IReadOnlyList<FileRef> files) => files.IsList() && files.All(f => f is { IsWellFormed: true });
}

/// <summary>Only the exact names; the converter that comes with .NET also takes other spellings and numbers.</summary>
internal sealed class ComparisonNames : JsonConverter<Comparison>
{
    private static readonly string[] Names = ["equal", "different", "contains", "starts", "greater", "less"];

    public override Comparison Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String && Array.IndexOf(Names, reader.GetString()) is >= 0 and var i ? (Comparison)i : throw new JsonException();

    public override void Write(Utf8JsonWriter writer, Comparison value, JsonSerializerOptions options) => writer.WriteStringValue(Names[(int)value]);
}
