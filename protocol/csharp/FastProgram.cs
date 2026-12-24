using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fast.Protocol;

/// <summary>The programs that take part. Their names are used in the names of the pipes and in --capabilities.</summary>
public enum FastProgram { FastEdit, FastFiles, FastHub, FastNotes, FastPdf, FastRemote, FastVault }

/// <summary>How the Fast tools talk to each other. The description is protocol/SPEC.md; section numbers refer to it.</summary>
public static class Format
{
    /// <summary>The most bytes of a request or an answer (section 2).</summary>
    public const int Most = 1024 * 1024;

    /// <summary>The most bytes for a program that offers capture.</summary>
    public const int MostWithCapture = 32 * Most;

    /// <summary>The line that --capabilities prints (section 1).</summary>
    public static string Capabilities(FastProgram program, string version, params string[] actions) =>
        new JsonObject
        {
            ["version"] = 1,
            ["program"] = program.ToString(),
            ["program_version"] = version,
            ["actions"] = new JsonArray([.. actions.Select(a => (JsonNode)a)]),
        }.ToJsonString();

    /// <summary>The actions in such a line. Null when it is not a proper one of that program.</summary>
    internal static IReadOnlyList<string>? ActionsIn(byte[] line, FastProgram program)
    {
        if (!StrictJson.IsValid(line)) return null;
        using var fields = JsonDocument.Parse(line);
        JsonElement? Field(string name, JsonValueKind kind) => fields.RootElement.TryGetProperty(name, out var value) && value.ValueKind == kind ? value : null;
        if (Field("version", JsonValueKind.Number)?.GetInt64() != 1 || Field("program", JsonValueKind.String)?.GetString() != program.ToString()) return null;
        if (Field("actions", JsonValueKind.Array) is not { } actions || actions.EnumerateArray().Any(a => a.ValueKind != JsonValueKind.String)) return null;
        return [.. actions.EnumerateArray().Select(a => a.GetString()!)];
    }

    /// <summary>Leaves letters of all languages as they are. The text never becomes part of a web page.</summary>
    internal static readonly JsonWriterOptions Writing = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    internal static byte[] ToText(JsonObject fields)
    {
        using var text = new MemoryStream();
        using (var writer = new Utf8JsonWriter(text, Writing)) fields.WriteTo(writer);
        return text.ToArray();
    }
}
