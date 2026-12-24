using System.Text.Json;

namespace Fast.Protocol;

/// <summary>Strict reading of JSON (section 2), before anything is made of the text.</summary>
internal static class StrictJson
{
    private const int Deepest = 8;
    private const long Largest = (1L << 53) - 1;

    /// <summary>Whether the text is one object that keeps to every rule.</summary>
    public static bool IsValid(ReadOnlySpan<byte> text)
    {
        var reader = new Utf8JsonReader(text, new JsonReaderOptions { MaxDepth = Deepest });
        try
        {
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return false;
            var names = new Stack<HashSet<string>>([[]]);
            while (reader.Read())
            {
                var fine = reader.TokenType switch
                {
                    JsonTokenType.PropertyName => names.Peek().Add(reader.GetString()!),
                    JsonTokenType.String => IsText(ref reader),
                    JsonTokenType.Number => IsWhole(ref reader),
                    JsonTokenType.Null => false,
                    _ => true,
                };
                if (!fine) return false;
                if (reader.TokenType == JsonTokenType.StartObject) names.Push([]);
                if (reader.TokenType == JsonTokenType.EndObject) names.Pop();
            }
            return true;
        }
        // The second one is for bytes that are not UTF-8 and for half surrogates.
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return false; }
    }

    private static bool IsText(ref Utf8JsonReader reader) =>
        reader.ValueIsEscaped ? reader.GetString() is not null : System.Text.Unicode.Utf8.IsValid(reader.ValueSpan);

    private static bool IsWhole(ref Utf8JsonReader reader) =>
        !reader.ValueSpan.ContainsAny(".eE"u8) && !reader.ValueSpan.SequenceEqual("-0"u8)
        && reader.TryGetInt64(out var number) && number is >= -Largest and <= Largest;
}
