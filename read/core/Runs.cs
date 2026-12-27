namespace Fast.Read;

/// <summary>Collects the pieces of a paragraph and joins neighbours with the same marks: how a document is cut into runs says nothing.</summary>
internal sealed class Runs
{
    private readonly List<Run> _list = [];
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

    public bool IsEmpty => _open.Length == 0 && _list.Count == 0;

    public List<Run> Take()
    {
        Close();
        var all = _list.ToList();
        _list.Clear();
        return all;
    }

    private void Close()
    {
        if (_open.Length > 0) _list.Add(new(_marks, _open.ToString()));
        _open.Clear();
    }
}
