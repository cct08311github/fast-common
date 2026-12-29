using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Fast.Protocol.Tests;

/// <summary>The samples that every implementation must pass.</summary>
public sealed class Cases
{
    private static JsonElement[] Read(string file)
    {
        var text = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "cases", file + ".json"));
        JsonElement[] cases = [.. JsonDocument.Parse(text).RootElement.GetProperty("cases").EnumerateArray()];
        // A file that has lost its samples must not pass for one that is kept to.
        Assert.NotEmpty(cases);
        return cases;
    }

    private static byte[] Text(JsonElement one)
    {
        if (one.TryGetProperty("text", out var text)) return Encoding.UTF8.GetBytes(text.GetString()!);
        if (one.TryGetProperty("hex", out var hex)) return Convert.FromHexString(hex.GetString()!);
        var repeat = one.GetProperty("repeat");
        string Part(string name) => repeat.GetProperty(name).GetString()!;
        var middle = string.Concat(Enumerable.Repeat(Part("part"), repeat.GetProperty("count").GetInt32()));
        return Encoding.UTF8.GetBytes(Part("before") + middle + Part("after"));
    }

    private static string Name(JsonElement one) => one.GetProperty("name").GetString()!;

    /// <summary>Fields of the samples that no action has; they are ignored.</summary>
    private static readonly string[] Unknown = ["x", "Action", "reason"];

    /// <summary>
    /// What was read has the values of the text: each field that is written again is the one of the text, or false, which
    /// is what a field that was left out means. And each field of the text that is known is written again.
    /// </summary>
    private static void AssertFrom(JsonNode? again, JsonNode? original, string name)
    {
        if (again is JsonObject fields && original is JsonObject from)
        {
            foreach (var (field, _) in from)
                Assert.True(fields.ContainsKey(field) || Unknown.Contains(field), $"{name}: {field} is lost");
            foreach (var (field, value) in fields)
            {
                if (from.TryGetPropertyValue(field, out var expected)) AssertFrom(value, expected, name);
                else Assert.True(value?.GetValueKind() == JsonValueKind.False, $"{name}: {field}");
            }
        }
        else if (again is JsonArray list && original is JsonArray items)
        {
            Assert.Equal(items.Count, list.Count);
            for (var i = 0; i < list.Count; i++) AssertFrom(list[i], items[i], name);
        }
        else Assert.True(JsonNode.DeepEquals(again, original), name);
    }

    [Fact]
    public void Requests()
    {
        var wrong = new List<string>();
        foreach (var one in Read("requests"))
        {
            var (request, id, code) = Request.Read(Text(one), _ => true);
            if (code != (Code)one.GetProperty("code").GetUInt32()) wrong.Add($"{Name(one)}: {code}");
            Assert.Equal(code == Code.Taken, request is not null);
            if (request is null) continue;
            // What was read can be sent again and means the same.
            Assert.Equal(id, request.Id);
            var (text, failed) = request.ToText();
            Assert.True(text is not null, $"{Name(one)}: {failed}");
            Assert.Equal(text, Request.Read(text, _ => true).Request!.ToText().Text);
            AssertFrom(JsonNode.Parse(text), JsonNode.Parse(Text(one)), Name(one));
        }
        Assert.Empty(wrong);
    }

    [Fact]
    public void CodeNineOfAStartedProgramIsNoAnswer()
    {
        static Code? Read(Code code) => Answer.ReadFromStarted(new Answer(code).ToText("q1"), "q1")?.Code;
        Assert.Null(Read(Code.NoAnswer));
        foreach (var code in new[] { Code.Taken, Code.Busy, Code.CheckFailed, (Code)10 }) Assert.Equal(code, Read(code));
        Assert.NotNull(Answer.Read(new Answer(Code.NoAnswer).ToText("q1"), "q1"));
    }

    [Fact]
    public void Answers()
    {
        foreach (var one in Read("answers"))
        {
            var answer = Answer.Read(Text(one), "q1");
            Assert.True(one.GetProperty("valid").GetBoolean() == answer is not null, Name(one));
            if (answer is null) continue;
            var original = JsonNode.Parse(Text(one))!.AsObject();
            var message = one.TryGetProperty("shown", out var shown) ? shown.GetString() : original["message"]?.GetValue<string>() ?? "";
            Assert.True(message == answer.Message, Name(one));
            Assert.True((long)answer.Code == original["code"]!.GetValue<long>(), Name(one));
            Assert.True(JsonNode.DeepEquals(original["result"], answer.Result), Name(one));
            var again = Answer.Read(answer.ToText("q1"), "q1")!;
            Assert.Equal((answer.Code, answer.Message), (again.Code, again.Message));
            if (answer.Result is { Count: > 0 }) Assert.Equal(answer.Result.ToJsonString(), again.Result!.ToJsonString());
        }
    }

    [Fact]
    public void LongMessagesAreCut()
    {
        var text = string.Concat(Enumerable.Repeat("😀", 1001));
        Assert.Equal(text[..2000], Answer.Read(new Answer(Code.Busy, text).ToText("q1"), "q1")!.Message);
    }

    [Fact]
    public void WhatTheCallerWouldRefuseIsNotSent()
    {
        JsonNode deep = 1;
        for (var i = 0; i < 8; i++) deep = new JsonArray(deep);
        foreach (var (name, value) in new (string, JsonNode?)[]
        {
            ("null", null), ("a fraction", 1.5), ("not a number", double.NaN), ("a number too large", 1L << 53),
            ("too deep", deep), ("too long", new string('a', Format.Most)),
        })
        {
            // The code stays, as it says whether the request was taken over.
            foreach (var code in new[] { Code.Taken, Code.CheckFailed })
            {
                var text = new Answer(code, "no", new JsonObject { ["a"] = value?.DeepClone() }).ToText("q1");
                var read = Answer.Read(text, "q1");
                Assert.True(read is { Message: "", Result: null } && read.Code == code, name);
            }
        }
        // A long message is cut before it is sent, and never inside a character.
        var sent = JsonNode.Parse(new Answer(Code.Busy, string.Concat(Enumerable.Repeat("😀", 300_000))).ToText("q1"))!;
        Assert.Equal(string.Concat(Enumerable.Repeat("😀", 1000)), sent["message"]!.GetValue<string>());
    }

    [Fact]
    public void HalfASurrogatePairIsNotSentAsSomethingElse()
    {
        foreach (var result in new JsonObject[]
        {
            new() { ["a"] = "x\ud800" }, new() { ["a"] = '\udc00' }, new() { ["x\ud800"] = 1 },
            new() { ["a"] = new JsonArray(new JsonObject { ["b"] = "\udc00x" }) },
        })
        {
            var read = Answer.Read(new Answer(Code.CheckFailed, "no", result).ToText("q1"), "q1")!;
            Assert.Equal(new Answer(Code.CheckFailed), read);
        }
        // In a message it becomes the sign that stands for what cannot be read, as Rust makes it of such a name.
        var sent = Answer.Read(new Answer(Code.Busy, "a\ud800b\udc00", new JsonObject { ["a"] = "😀" }).ToText("q1"), "q1")!;
        Assert.Equal("a\ufffdb\ufffd", sent.Message);
        Assert.Equal("😀", sent.Result!["a"]!.GetValue<string>());
    }

    [Fact]
    public void PathsOfEveryKind()
    {
        foreach (var one in Read("paths"))
        {
            var path = one.TryGetProperty("path", out var text) ? text.GetString()!
                : one.TryGetProperty("units", out var units) ? new string([.. units.EnumerateArray().Select(u => (char)u.GetUInt16())])
                : Encoding.UTF8.GetString(Text(one));
            Assert.True(Paths.IsAccepted(path) == one.GetProperty("accepted").GetBoolean(), one.ToString());
        }
    }

    [Fact]
    public void WhatIsNotOfferedIsRefused()
    {
        var search = "{\"version\":1,\"request_id\":\"q1\",\"action\":\"search\",\"text\":\"a\",\"limit\":1}"u8.ToArray();
        Assert.Equal(Code.Action, Request.Read(search, name => name != "search").Code);
        // Without capture, more than 1 MiB is refused before it is read.
        Assert.Equal(Code.TooLarge, Request.Read(new byte[Format.Most + 1], name => name != "capture").Code);
    }

    [Fact]
    public void NothingIsSentThatWouldBeRefused()
    {
        static Code Send(RequestAction action) => new Request(action).ToText().Code;
        Assert.Equal(Code.Taken, Send(new OpenAction([new Place(@"C:\報告\一.pdf", Page: 3)], Temporary: true)));
        Assert.Equal(Code.Malformed, Send(new OpenAction([])));
        Assert.Equal(Code.Path, Send(new RevealAction(@"C:\a.")));
        // Half a surrogate pair must not turn into another name.
        Assert.Equal(Code.Path, Send(new RevealAction("C:\\a\ud800b")));
        Assert.Equal(Code.Malformed, Send(new FindAction("a\ud800b")));
        Assert.Equal(Code.Malformed, Send(new WorkspaceAction("\udc00")));
        Assert.Equal(Code.Malformed, new Request("a b", new LockAction()).ToText().Code);
        // The id is looked at before the fields and the paths, as in what is read.
        Assert.Equal(Code.Malformed, new Request("a b", new RevealAction(@"C:\a.")).ToText().Code);
        // Its size too: too much is told before a wrong field or path, as Rust tells it.
        var much = new string('a', Format.Most);
        Assert.Equal(Code.TooLarge, Send(new RevealAction(@"C:\a" + much + ".")));
        Assert.Equal(Code.TooLarge, Send(new FindAction(much)));
        Assert.Equal(Code.TooLarge, Send(new ReplaceAction([], much, "")));
        // What only this program can put there is refused like any wrong field.
        Assert.Equal(Code.Malformed, Send(new OpenAction([null!])));
        Assert.Equal(Code.Malformed, Send(new MergeAction([null!])));
        Assert.Equal(Code.Malformed, Send(new WorkspaceAction("a", Folders: [null!])));
        Assert.Equal(Code.Malformed, Send(new TableAction(@"C:\a", Filters: [null!])));
        Assert.Equal(Code.Malformed, Send(new TableAction(@"C:\a", Filters: [new(1, (Comparison)6, "")])));
        var text = System.Text.Encoding.UTF8.GetString(new Request("q1", new OpenAction([new Place(@"C:\報告")])).ToText().Text!);
        Assert.Equal("""{"files":[{"path":"C:\\報告"}],"temporary":false,"version":1,"request_id":"q1","action":"open"}""", text);
    }

    [Fact]
    public void UnknownIdentityIsNeverCompared()
    {
        static bool Known(char volume, char id) => new FileRef(@"C:\a", new string(volume, 16), new string(id, 32)).Identity is not null;
        Assert.True(Known('1', '2'));
        Assert.False(Known('0', '2'));
        Assert.False(Known('1', 'f'));
        Assert.Null(new FileRef(@"C:\a").Identity);
    }
}
