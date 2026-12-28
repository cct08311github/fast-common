namespace Fast.Read;

/// <summary>Collects the pieces of a paragraph and joins neighbours with the same marks: how a document is cut into runs says nothing.</summary>
internal sealed class Runs
{
    private List<Run> _list = [];
    /// <summary>The least that the runs of the list take when written.</summary>
    private long _size;
    private readonly System.Text.StringBuilder _open = new();
    private RunMarks _marks;

    public void Add(string text, RunMarks marks = RunMarks.None)
    {
        if (text.Length == 0) return;
        // Places that point somewhere stay on their own.
        const RunMarks alone = RunMarks.LinkTarget | RunMarks.Reference;
        if (_open.Length > 0 && (marks != _marks || (marks & alone) != 0)) Close();
        _marks = marks;
        _open.Append(text);
    }

    /// <summary>The least that runs take when written.</summary>
    public static long Size(List<Run> runs)
    {
        var size = 0L;
        foreach (var run in runs) size += 6 + Math.Min(run.Text.Length, Limits.TextLength);
        return size;
    }

    public bool IsEmpty => _open.Length == 0 && _list.Count == 0;

    public List<Run> Take()
    {
        Close();
        var all = _list;
        (_list, _size) = ([], 0);
        return all;
    }

    private void Close()
    {
        if (_open.Length == 0) return;
        // Marks and length, then the text, which is cut: a paragraph that could be written is not refused.
        _size += 6 + Math.Min(_open.Length, Limits.TextLength);
        if (_size > Answer.Longest) throw new ReachedException(Reached.Answer);
        _list.Add(new(_marks, _open.ToString()));
        _open.Clear();
    }
}
