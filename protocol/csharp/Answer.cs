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
    public byte[] ToText(string requestId)
    {
        var fields = new JsonObject { ["version"] = 1, ["request_id"] = requestId, ["code"] = (uint)Code };
        if (Message.Length > 0) fields["message"] = Message;
        if (Result is { Count: > 0 }) fields["result"] = Result.DeepClone();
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
        const int most = 1000;
        var shown = new System.Text.StringBuilder();
        foreach (var rune in text.EnumerateRunes().Take(most))
        {
            var steers = System.Text.Rune.IsControl(rune) || rune.Value is 0x61C or 0x200E or 0x200F or >= 0x2028 and <= 0x202E or >= 0x2066 and <= 0x206F;
            shown.Append((steers ? System.Text.Rune.ReplacementChar : rune).ToString());
        }
        return shown.ToString();
    }

    private static long? Number(JsonNode? node) => node?.GetValueKind() == JsonValueKind.Number ? node.GetValue<long>() : null;

    private static string? Text(JsonNode? node) => node?.GetValueKind() == JsonValueKind.String ? node.GetValue<string>() : null;
}
