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
}

/// <param name="Message">Shown as plain text only.</param>
public sealed record Answer(Code Code, string Message = "", JsonObject? Result = null)
{
    public byte[] ToText(string requestId)
    {
        var fields = new JsonObject { ["version"] = 1, ["request_id"] = requestId, ["code"] = (uint)Code };
        if (Message.Length > 0) fields["message"] = Message;
        if (Result is { Count: > 0 }) fields["result"] = Result.DeepClone();
        return Format.ToText(fields);
    }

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
        return new((Code)code, message, result);
    }

    private static long? Number(JsonNode? node) => node?.GetValueKind() == JsonValueKind.Number ? node.GetValue<long>() : null;

    private static string? Text(JsonNode? node) => node?.GetValueKind() == JsonValueKind.String ? node.GetValue<string>() : null;
}
