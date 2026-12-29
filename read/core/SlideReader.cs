using System.Xml;

namespace Fast.Read;

/// <summary>The text of a pptx, slide by slide in the order they are shown.</summary>
internal sealed class SlideReader(Package package, Limits limits, Answer answer)
{
    private const string P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private const string A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    /// <summary>That of the comments since 2021.</summary>
    private const string P2018 = "http://schemas.microsoft.com/office/powerpoint/2018/8/main";

    // PowerPoint uses the last two for the changes between slides and for ink; without them, ordinary presentations
    // would be noted as having a form that is not known.
    private Alternatives Forms() => new(text => answer.Note(NoteKind.UnknownForm, text), "http://schemas.microsoft.com/office/drawing/2010/main",
        "http://schemas.microsoft.com/office/powerpoint/2010/main", "http://schemas.microsoft.com/office/powerpoint/2012/main");

    public void Read(string main)
    {
        // The caller (Document.cs) has sent the document block already, so notes can go out as they come.
        var links = Links.Of(package, main, limits);
        var order = new List<string>();
        var forms = Forms();
        Xml.Read(package, main, limits, root => root.Is("presentation", P), reader =>
        {
            if (forms.Skips(reader) || reader.NodeType != XmlNodeType.Element) return;
            if (!reader.Is("sldId", P)) return;
            Limits.Keep(order.Count);
            order.Add(reader.GetAttribute("id", Xml.Office) ?? throw RefusedException.Damaged);
        });
        var slides = links.Inside(package, "slide").ToDictionary(l => l.Id, l => l.Part);
        for (var i = 0; i < order.Count; i++)
        {
            if (!slides.TryGetValue(order[i], out var part)) throw RefusedException.Damaged;
            ReadPart(SectionKind.Slide, part, (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
            var more = Links.Of(package, part, limits);
            // Several links can lead to one part, which is read once.
            foreach (var notes in more.Inside(package, "notesSlide").Select(l => l.Part).Distinct(StringComparer.OrdinalIgnoreCase)) ReadPart(SectionKind.SlideNotes, notes, $"{i + 1}");
            foreach (var comments in more.Inside(package, "comments").Select(l => l.Part).Distinct(StringComparer.OrdinalIgnoreCase)) ReadComments(comments, $"{i + 1}");
        }
    }

    private void ReadComments(string part, string name)
    {
        answer.Section(SectionKind.Comments, name);
        var (inText, runs) = (false, new Runs());
        var forms = Forms();
        Xml.Read(package, part, limits, root => root.Is("cmLst", P) || root.Is("cmLst", P2018), reader =>
        {
            if (forms.Skips(reader)) return;
            // Comments are a plain text, or since 2021 paragraphs as on a slide.
            var start = reader.NodeType == XmlNodeType.Element;
            // As in Word: what follows an element inside of a text would be lost.
            if (inText && start) throw RefusedException.Damaged;
            if (reader.Is("text", P) || reader.Is("t", A)) inText = start && !reader.IsEmptyElement;
            else if (start && reader.Is("br", A)) runs.Add("\n");
            else if (inText && reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace) runs.Add(reader.Value);
            if (!start && (reader.Is("text", P) || reader.Is("p", A)) && !runs.IsEmpty) answer.Paragraph(runs.Take());
        });
    }

    private void ReadPart(SectionKind kind, string part, string name)
    {
        var links = Links.Of(package, part, limits);
        var forms = Forms();
        var runs = new Runs();
        List<List<Run>>? cells = null;
        List<Run>? cell = null;
        // Whether the cell has had a paragraph, and what the row takes when written.
        var (lines, held) = (false, 0L);
        // A row is read in a table, cells and their paragraphs in a row. Elsewhere in a table they would be lost or moved.
        var inTable = false;

        void Hold(long more)
        {
            if ((held += more) > Answer.Longest) throw new ReachedException(Reached.Answer);
        }

        var (inText, first, depth, begun, title) = (false, false, (byte)0, false, false);
        string? target = null;
        // A link is that of a text only in the properties of its run; a shape or the end of a paragraph has links too.
        var (inRun, inProperties) = (false, false);
        // The depths of the shapes around, of the properties that hold the name of one, and of the hidden shape that all up
        // to its end stands in, or -1.
        var shapes = new Stack<int>();
        var (naming, hidden) = (-1, -1);
        RunMarks Hidden() => hidden < 0 ? RunMarks.None : RunMarks.Hidden;
        Xml.Read(package, part, limits, root => root.Is(kind == SectionKind.Slide ? "sld" : "notes", P), reader =>
        {
            var start = reader.NodeType == XmlNodeType.Element;
            if (!begun && start)
            {
                begun = true;
                answer.Section(kind, name, reader.GetAttribute("show") is "0" or "false" ? SectionMarks.Hidden : 0);
            }
            if (forms.Skips(reader)) return;
            // As in Word: what follows an element inside of a text would be lost.
            if (inText && start) throw RefusedException.Damaged;
            if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace)
            {
                if (inText) runs.Add(reader.Value, Hidden());
                return;
            }
            // As deep as it would stand without the alternatives around it.
            var level = reader.Depth - forms.Added;
            // A locked canvas has shapes of its own, under the same names in DrawingML.
            if (reader.NamespaceURI is P or A)
            {
                // What a shape is called and whether it is hidden stands in its non-visual properties; a cNvPr elsewhere
                // says nothing of a shape.
                if (start && !reader.IsEmptyElement)
                {
                    if (reader.LocalName is "spTree" or "grpSp" or "sp" or "graphicFrame" or "cxnSp" or "pic" or "contentPart") shapes.Push(level);
                    else if (reader.LocalName is "nvSpPr" or "nvGrpSpPr" or "nvGraphicFramePr" or "nvCxnSpPr" or "nvPicPr" or "nvContentPartPr") naming = level;
                }
                if (start && reader.LocalName == "cNvPr" && level == naming + 1 && hidden < 0 && Xml.IsTrue(reader.GetAttribute("hidden"))) hidden = shapes.TryPeek(out var around) ? around : -1;
                else if (reader.NodeType == XmlNodeType.EndElement)
                {
                    if (level == naming) naming = -1;
                    if (shapes.TryPeek(out var shape) && level == shape) shapes.Pop();
                    if (level == hidden) hidden = -1;
                }
            }
            if (reader.NamespaceURI == P)
            {
                if (start && reader.LocalName == "sp") title = false;
                else if (start && reader.LocalName == "ph") title = reader.GetAttribute("type") is "title" or "ctrTitle";
                return;
            }
            // Of an equation only the characters are read, not how they stand.
            if (reader.NamespaceURI != A && !reader.Is("t", Xml.Math)) return;
            var ends = !start || reader.IsEmptyElement;
            switch (reader.LocalName)
            {
                case "t": inText = !ends; break;
                case "br" when start: runs.Add("\n", Hidden()); break;
                // A field has properties of a paragraph too, which are not those of the paragraph it stands in.
                case "pPr" when start && !inRun: depth = (byte)Math.Clamp(Xml.Number(reader.GetAttribute("lvl")), 0, 8); break;
                case "rPr": inProperties = !ends; break;
                case "hlinkClick" when start && inRun && inProperties: target = links.Target(reader.GetAttribute("id", Xml.Office)); break;
                case "r" or "fld" when !ends: inRun = true; break;
                case "r" or "fld" when ends:
                    if (!string.IsNullOrEmpty(target)) runs.Add(target, RunMarks.LinkTarget | Hidden());
                    target = null;
                    inRun = false;
                    break;
                case "tbl":
                    if (start && inTable) throw RefusedException.Damaged;
                    (first, inTable) = (start, !ends);
                    break;
                case "tr" when start:
                    if (!inTable || cells is not null) throw RefusedException.Damaged;
                    (cells, held) = ([], 0);
                    break;
                case "tc" when start:
                    if (cells is null || cell is not null) throw RefusedException.Damaged;
                    (cell, lines) = ([], false);
                    break;
            }
            if (!ends) return;
            switch (reader.LocalName)
            {
                case "p":
                    var done = runs.Take();
                    if (cell is null && inTable) throw RefusedException.Damaged;
                    if (cell is null) { if (done.Count > 0) answer.Paragraph(done, title ? (byte)1 : (byte)0, depth); }
                    else
                    {
                        if (lines) cell.Add(new(RunMarks.None, "\n"));
                        cell.AddRange(done);
                        lines = true;
                        Hold(Runs.Size(done) + 7);
                    }
                    depth = 0;
                    break;
                case "tc" when cell is not null && cells is not null:
                    if (cells.Count >= AnswerLimits.Columns) throw new ReachedException(Reached.Cells);
                    Hold(4);
                    cells.Add(cell);
                    cell = null;
                    break;
                case "tr" when cells is not null:
                    answer.TableRow(cells, first);
                    (first, cells) = (false, null);
                    break;
            }
        });
    }
}
