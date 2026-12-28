using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fast.Protocol;

/// <summary>What an answer says (section 4). A number that is not named here is a failure like any other.</summary>
public enum Code : uint
{
    /// <summary>Taken over and handed to the window; never "done".</summary>
    Taken = 0,
    Malformed = 1,
    TooLarge = 2,
    Version = 3,
    Action = 4,
    Path = 5,
    Cancelled = 6,
    Busy = 7,
    CheckFailed = 8,

    /// <summary>Passed on to the open program, which gave no answer: it may have been taken over.</summary>
    NoAnswer = 9,
}

/// <param name="Message">Shown as plain text only. One that was read is safe to show, see <see cref="Shown"/>.</param>
public sealed record Answer(Code Code, string Message = "", JsonObject? Result = null)
{
    private const int LongestMessage = 1000;

    /// <summary>
    /// A long message is cut, and half a surrogate pair in it becomes U+FFFD. What the caller would still refuse, such as
    /// null or too much in the result, is not sent: the answer then keeps its code and goes without message and result.
    /// The code says whether the request was taken over, and that stays true. So does a result with half a surrogate
    /// pair, which .NET would send as another sign.
    /// </summary>
    public byte[] ToText(string requestId)
    {
        // Runes, so that no surrogate pair is cut apart.
        var message = string.Concat(Message.EnumerateRunes().Take(LongestMessage));
        try
        {
            var text = Write(requestId, Code, message, Result);
            if (text.Length <= Format.Most && StrictJson.IsValid(text) && IsUnicode(Result)) return text;
        }
        // For what cannot be written at all, such as a number that is none.
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or NotSupportedException or JsonException) { }
        return Write(requestId, Code, "", null);
    }

    /// <summary>Whether no name and no text in it holds half a surrogate pair.</summary>
    private static bool IsUnicode(JsonNode? node) => node switch
    {
        JsonObject fields => fields.All(f => Paths.IsUnicode(f.Key) && IsUnicode(f.Value)),
        JsonArray list => list.All(IsUnicode),
        JsonValue value when value.TryGetValue<string>(out var text) => Paths.IsUnicode(text),
        JsonValue value when value.TryGetValue<char>(out var sign) => !char.IsSurrogate(sign),
        _ => true,
    };

    private static byte[] Write(string requestId, Code code, string message, JsonObject? result)
    {
        var fields = new JsonObject { ["version"] = 1, ["request_id"] = requestId, ["code"] = (uint)code };
        if (message.Length > 0) fields["message"] = message;
        if (result is { Count: > 0 }) fields["result"] = result.DeepClone();
        return Format.ToText(fields);
    }

    /// <summary>
    /// The answer of a program that was started with the request. Null also for <see cref="Code.NoAnswer"/>: the
    /// program then says that the open one, to which it passed the request on, gave none.
    /// </summary>
    internal static Answer? ReadFromStarted(ReadOnlySpan<byte> text, string requestId) =>
        Read(text, requestId) is { } answer && answer.Code != Code.NoAnswer ? answer : null;

    /// <summary>Null when it is not a proper answer to that request.</summary>
    public static Answer? Read(ReadOnlySpan<byte> text, string requestId)
    {
        if (!StrictJson.IsValid(text)) return null;
        var fields = JsonNode.Parse(text)!.AsObject();
        if (Number(fields["version"]) != 1 || Number(fields["code"]) is not (>= 0 and <= uint.MaxValue and var code)) return null;
        if (Text(fields["request_id"]) is not { } id) return null;
        if (id != requestId && (id.Length > 0 || code == 0)) return null;
        var message = fields.ContainsKey("message") ? Text(fields["message"]) : "";
        if (message is null || (fields.ContainsKey("result") && fields["result"] is not JsonObject)) return null;
        var result = fields["result"] as JsonObject;
        fields.Remove("result");
        return new((Code)code, Shown(message), result);
    }

    /// <summary>
    /// A text of another program as it may be shown, such as the name of something found: at most 1,000 characters, and a
    /// sign in place of each one that would steer the text instead of standing in it.
    /// </summary>
    public static string Shown(string text)
    {
        var shown = new System.Text.StringBuilder();
        foreach (var rune in text.EnumerateRunes().Take(LongestMessage))
        {
            var steers = System.Text.Rune.IsControl(rune) || rune.Value is 0x61C or 0x200E or 0x200F or >= 0x2028 and <= 0x202E or >= 0x2066 and <= 0x206F;
            shown.Append((steers ? System.Text.Rune.ReplacementChar : rune).ToString());
        }
        return shown.ToString();
    }

    private static long? Number(JsonNode? node) => node?.GetValueKind() == JsonValueKind.Number ? node.GetValue<long>() : null;

    private static string? Text(JsonNode? node) => node?.GetValueKind() == JsonValueKind.String ? node.GetValue<string>() : null;
}
