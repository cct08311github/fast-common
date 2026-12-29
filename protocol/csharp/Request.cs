using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Fast.Protocol;

/// <summary>
/// One request (section 3). <c>Equals</c> compares the lists in the action by reference, so it does not tell whether the
/// same request came again: compare the texts that were read, or the fields one by one.
/// </summary>
public sealed record Request(string Id, RequestAction Action)
{
    /// <summary>With a new id.</summary>
    public Request(RequestAction action) : this(Guid.NewGuid().ToString("N"), action) { }

    private static readonly Dictionary<string, JsonTypeInfo> Actions = new()
    {
        ["open"] = Fields.Default.OpenAction,
        ["compare"] = Fields.Default.CompareAction,
        ["merge"] = Fields.Default.MergeAction,
        ["word"] = Fields.Default.WordAction,
        ["batch"] = Fields.Default.BatchAction,
        ["find"] = Fields.Default.FindAction,
        ["results"] = Fields.Default.ResultsAction,
        ["replace"] = Fields.Default.ReplaceAction,
        ["table"] = Fields.Default.TableAction,
        ["workspace"] = Fields.Default.WorkspaceAction,
        ["status"] = Fields.Default.StatusAction,
        ["moved"] = Fields.Default.MovedAction,
        ["reveal"] = Fields.Default.RevealAction,
        ["collect"] = Fields.Default.CollectAction,
        ["search"] = Fields.Default.SearchAction,
        ["show_results"] = Fields.Default.ShowResultsAction,
        ["open_item"] = Fields.Default.OpenItemAction,
        ["capture"] = Fields.Default.CaptureAction,
        ["hide_results"] = Fields.Default.HideResultsAction,
        ["quick_note"] = Fields.Default.QuickNoteAction,
        ["lock"] = Fields.Default.LockAction,
        ["show"] = Fields.Default.ShowAction,
    };

    /// <summary>The request, or null and the code to answer with. The id is empty when it could not be read.</summary>
    /// <param name="offered">Says for each name of an action whether the receiver takes it now.</param>
    public static (Request? Request, string Id, Code Code) Read(byte[] text, Func<string, bool> offered)
    {
        if (text.Length > Format.MostWithCapture || (text.Length > Format.Most && !offered("capture"))) return (null, "", Code.TooLarge);
        if (!StrictJson.IsValid(text)) return (null, "", Code.Malformed);
        using var fields = JsonDocument.Parse(text);
        if (Text(fields, "request_id") is not { } id || !id.IsId(64)) return (null, "", Code.Malformed);
        if (!fields.RootElement.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number) return (null, id, Code.Malformed);
        if (version.GetInt64() != 1) return (null, id, Code.Version);
        if (Text(fields, "action") is not { } name) return (null, id, Code.Malformed);
        if (!Actions.TryGetValue(name, out var type) || !offered(name)) return (null, id, Code.Action);
        if (text.Length > Format.Most && name != "capture") return (null, id, Code.TooLarge);
        try
        {
            var action = (RequestAction)fields.Deserialize(type)!;
            return Check(action) is not Code.Taken and var code ? (null, id, code) : (new(id, action), id, Code.Taken);
        }
        catch (JsonException) { return (null, id, Code.Malformed); }
    }

    /// <summary>The text to send, or null and the code the receiver would answer with. So nothing is sent that would be refused.</summary>
    public (byte[]? Text, Code Code) ToText()
    {
        // The id first, as it is read first.
        if (!Id.IsId(64)) return (null, Code.Malformed);
        var wrong = Check(Action);
        var (name, type) = Actions.First(a => a.Value.Type == Action.GetType());
        JsonObject fields;
        try { fields = JsonSerializer.SerializeToNode(Action, type)!.AsObject(); }
        // What is wrong may also be what cannot be written, such as a comparison that has no name.
        catch (Exception e) when (wrong is not Code.Taken || e is EncoderFallbackException) { return (null, wrong is Code.Taken ? Code.Malformed : wrong); }
        fields["version"] = 1;
        fields["request_id"] = Id;
        fields["action"] = name;
        var text = Format.ToText(fields);
        var code = Read(text, _ => true).Code;
        // Its size is looked at before the fields and the paths, as in what is read.
        if (wrong is not Code.Taken && code is not Code.TooLarge) code = wrong;
        return code is Code.Taken ? (text, code) : (null, code);
    }

    private static Code Check(RequestAction action) =>
        !action.IsWellFormed ? Code.Malformed : action.Paths.All(Paths.IsAccepted) ? Code.Taken : Code.Path;

    private static string? Text(JsonDocument fields, string name) =>
        fields.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

/// <summary>Half a surrogate pair is an error. .NET would send another sign instead.</summary>
internal sealed class WholeText : JsonConverter<string>
{
    private static readonly UTF8Encoding Strict = new(false, true);

    public override string? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String ? reader.GetString() : throw new JsonException();

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(Strict.GetBytes(value));
}

[JsonSourceGenerationOptions(
    Converters = [typeof(WholeText)],
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    RespectRequiredConstructorParameters = true,
    RespectNullableAnnotations = true)]
[JsonSerializable(typeof(OpenAction))]
[JsonSerializable(typeof(CompareAction))]
[JsonSerializable(typeof(MergeAction))]
[JsonSerializable(typeof(WordAction))]
[JsonSerializable(typeof(BatchAction))]
[JsonSerializable(typeof(FindAction))]
[JsonSerializable(typeof(ResultsAction))]
[JsonSerializable(typeof(ReplaceAction))]
[JsonSerializable(typeof(TableAction))]
[JsonSerializable(typeof(WorkspaceAction))]
[JsonSerializable(typeof(StatusAction))]
[JsonSerializable(typeof(MovedAction))]
[JsonSerializable(typeof(RevealAction))]
[JsonSerializable(typeof(CollectAction))]
[JsonSerializable(typeof(SearchAction))]
[JsonSerializable(typeof(ShowResultsAction))]
[JsonSerializable(typeof(OpenItemAction))]
[JsonSerializable(typeof(CaptureAction))]
[JsonSerializable(typeof(HideResultsAction))]
[JsonSerializable(typeof(QuickNoteAction))]
[JsonSerializable(typeof(LockAction))]
[JsonSerializable(typeof(ShowAction))]
internal sealed partial class Fields : JsonSerializerContext;
