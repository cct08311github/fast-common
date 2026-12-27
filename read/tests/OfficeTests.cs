using Xunit;
namespace Fast.Read.Tests;

public sealed class OfficeTests
{
    /// <summary>What was read, without the frame around it and the list of parts.</summary>
    private static IEnumerable<string> Content(byte[] document, string kind)
    {
        var lines = Blocks.Of(document);
        Assert.Equal("ready 1", lines[0]);
        Assert.StartsWith("document " + kind, lines[1]);
        Assert.Equal("end 1 None", lines[^1]);
        return lines[2..^1].Where(l => !l.StartsWith("part "));
    }

    [Fact]
    public void Word_paragraphs()
    {
        var styles = Make.WordPart("styles", "<w:style w:styleId='H2'><w:pPr><w:outlineLvl w:val='1'/></w:pPr></w:style><w:style w:styleId='Mine'><w:basedOn w:val='H2'/></w:style>");
        var body = """
            <w:p><w:pPr><w:pStyle w:val='Mine'/><w:rPr><w:vanish/></w:rPr></w:pPr><w:r><w:t>標</w:t></w:r><w:r><w:t>題</w:t></w:r></w:p>
            <w:p><w:pPr><w:numPr><w:ilvl w:val='1'/><w:numId w:val='3'/></w:numPr></w:pPr><w:r><w:t xml:space='preserve'>a </w:t><w:tab/><w:t>b</w:t><w:br/></w:r></w:p>
            <w:p><w:ins w:id='1'><w:r><w:t>new</w:t></w:r></w:ins><w:del w:id='2'><w:r><w:delText>old</w:delText></w:r></w:del><w:r><w:rPr><w:vanish/></w:rPr><w:t>hid</w:t></w:r><w:r><w:rPr><w:vanish w:val='0'/></w:rPr><w:t>den</w:t></w:r></w:p>
            <w:p><w:r><w:instrText>PAGE</w:instrText></w:r><w:hyperlink r:id='r9'><w:r><w:t>here</w:t></w:r></w:hyperlink><w:r><w:commentReference w:id='7'/></w:r></w:p>
            """;
        Assert.Equal(
            ["Body 0 word/document.xml", "p2.0.0 標題", "p0.2.0 a \tb\n", "p0.0.0 <Inserted:new><Deleted:old><Hidden:hid>den", "p0.0.0 <FieldCode:PAGE>here<LinkTarget:https://example.org/><Reference:7>",
             "Comments 0 word/comments.xml", "p0.0.0 <Reference:7>", "p0.0.0 why", "Outside hyperlink: https://example.org/"],
            Content(Make.Word(body, ("word/styles.xml", styles), ("word/comments.xml", Make.WordPart("comments", "<w:comment w:id='7'><w:p><w:r><w:t>why</w:t></w:r></w:p></w:comment>")),
                ("word/_rels/document.xml.rels", Make.Links("r1 styles styles.xml", "r9 hyperlink https://example.org/", "r3 comments comments.xml"))), "Word").Select(l => l));
    }

    [Fact]
    public void Word_tables_and_text_boxes()
    {
        static string P(string text) => $"<w:p><w:r><w:t>{text}</w:t></w:r></w:p>";
        var box = $"<w:p><w:r><w:t>around</w:t><mc:AlternateContent><mc:Choice Requires='wps'><w:txbxContent>{P("in the box")}</w:txbxContent></mc:Choice><mc:Fallback><w:txbxContent>{P("twice")}</w:txbxContent></mc:Fallback></mc:AlternateContent></w:r></w:p>";
        var body = $"""
            <w:tbl><w:tr><w:tc>{P("1")}{P("2")}</w:tc><w:tc><w:tbl><w:tr><w:tc>{P("x")}</w:tc><w:tc>{P("y")}</w:tc></w:tr></w:tbl>{P("z")}</w:tc></w:tr><w:tr><w:tc>{P("3")}</w:tc></w:tr></w:tbl>
            {box}<mc:AlternateContent><mc:Choice Requires='new'>{P("unknown")}</mc:Choice><mc:Fallback>{P("known")}</mc:Fallback></mc:AlternateContent>
            """;
        Assert.Equal(
            ["Body 0 word/document.xml", "tr1 1\n2 | x\ty\nz", "tr0 3", "p0.0.0 around", "TextBox 0", "p0.0.0 in the box", "Body 0 word/document.xml", "p0.0.0 known"],
            Content(Make.Word(body), "Word"));
    }

    [Fact]
    public void Cells()
    {
        const string styles = "<numFmts><numFmt numFmtId='170' formatCode='yyyy\"年\"m\"月\"'/></numFmts><cellStyleXfs><xf numFmtId='4'/></cellStyleXfs><cellXfs><xf numFmtId='0'/><xf numFmtId='170'/><xf numFmtId='10'/><xf numFmtId='0'/></cellXfs>";
        const string sheet = """
            <cols><col min='3' max='4' hidden='1'/></cols><sheetData>
            <row r='2' hidden='1'><c r='A2' t='s'><v>1</v></c><c r='C2' s='1'><v>45000</v></c><c r='E2' s='2'><f>1/8</f><v>0.125</v></c></row>
            <row r='3'><c r='A3' s='3'><f t='shared' ref='A3:A4' si='0'>B3+1</f><v>1</v></c><c t='inlineStr'><is><t>own</t></is></c><c r='F3' s='1'/></row>
            <row r='4'><c r='A4'><f t='shared' si='0'/><v>2</v></c><c r='B4' t='b'><v>1</v></c><c r='C4' t='e'><v>#N/A</v></c><c r='D4' t='str'><f>"a"</f><v>a</v></c></row>
            </sheetData><mergeCells><mergeCell ref='A2:B2'/></mergeCells>
            """;
        Assert.Equal(
            ["formats General | yyyy\"年\"m\"月\" | 0.00%", "Name total = 一!$A$1", "Sheet 0 一",
             "row 2 1 1:Text0 f0 '好的' = ~ | 3:Number1 f1 '45000' = ~2023-03-15 | 5:Number0 f2 '0.125' =1/8 ~12.50%",
             "row 3 0 1:Number0 f0 '1' =B3+1 ~ | 2:Text0 f0 'own' = ~",
             "row 4 0 1:Number2 f0 '2' =B3+1 ~ | 2:Truth0 f0 '1' = ~TRUE | 3:Error1 f0 '#N/A' = ~ | 4:Text1 f0 'a' =\"a\" ~",
             "Joined A2:B2", "Sheet 2 二"],
            Content(Make.Workbook(sheet, "<si><t>x</t></si><si><r><t>好</t></r><r><t>的</t></r><rPh><t>help</t></rPh></si>", styles, names: "<definedName name='total'>一!$A$1</definedName>"), "Workbook 0 0"));
    }

    [Theory]
    [InlineData("0", "1900-01-00", false, "")]
    [InlineData("1", "yyyy-mm-dd", false, "1900-01-01")]
    [InlineData("59", "yyyy-mm-dd", false, "1900-02-28")]
    [InlineData("61", "yyyy-mm-dd", false, "1900-03-01")]
    [InlineData("60", "yyyy-mm-dd", false, "")]
    [InlineData("0", "yyyy-mm-dd", true, "1904-01-01")]
    [InlineData("0.5", "h:mm", false, "12:00:00")]
    [InlineData("0.5", "yyyy/m/d h:mm", false, "")]
    [InlineData("45000", "0e+0", false, "")]
    [InlineData("45000", "e/m/d", false, "2023-03-15")]
    [InlineData("45000.5", "yyyy/m/d h:mm", false, "2023-03-15 12:00:00")]
    [InlineData("1.5", "[h]:mm", false, "")]
    [InlineData("0.5", "0.0%", false, "50.0%")]
    [InlineData("12", "\"day\" 0", false, "")]
    [InlineData("12", "#,##0.00;[Red]-0.00", false, "")]
    [InlineData("12", "General", false, "")]
    [InlineData("1e999", "yyyy", false, "")]
    public void Shown(string value, string format, bool from1904, string shown) => Assert.Equal(shown, NumberFormats.Show(value, format, from1904));

    [Fact]
    public void Slides()
    {
        static string Text(string text, string more = "") => $"<p:sp><p:nvSpPr><p:nvPr>{more}</p:nvPr></p:nvSpPr><p:txBody><a:p><a:pPr lvl='1'/><a:r><a:t>{text}</a:t></a:r></a:p></p:txBody></p:sp>";
        const string table = "<a:tbl><a:tr><a:tc><a:txBody><a:p><a:r><a:t>1</a:t></a:r></a:p></a:txBody></a:tc><a:tc><a:txBody><a:p/></a:txBody></a:tc></a:tr></a:tbl>";
        var file = Make.Zip(("_rels/.rels", Make.Links("r1 officeDocument ppt/presentation.xml")),
            ("ppt/presentation.xml", Make.Slide("presentation", "<p:sldIdLst><p:sldId id='256' r:id='r2'/><p:sldId id='257' r:id='r1'/></p:sldIdLst>")),
            ("ppt/_rels/presentation.xml.rels", Make.Links("r1 slide slides/slide1.xml", "r2 slide slides/slide2.xml")),
            ("ppt/slides/slide1.xml", Make.Slide("sld", Text("second") + table).Replace("<p:sld ", "<p:sld show='0' ")),
            ("ppt/slides/slide2.xml", Make.Slide("sld", Text("first", "<p:ph type='title'/>"))),
            ("ppt/slides/_rels/slide2.xml.rels", Make.Links("r1 notesSlide ../notesSlides/n1.xml")),
            ("ppt/notesSlides/n1.xml", Make.Slide("notes", Text("say this"))));
        Assert.Equal(["Slide 0 1", "p1.1.0 first", "SlideNotes 0 1", "p0.1.0 say this", "Slide 1 2", "p0.1.0 second", "tr1 1 | "], Content(file, "Slides"));
    }

    [Fact]
    public void Everything_is_listed()
    {
        var lines = Blocks.Of(Make.Word("", ("word/vbaProject.bin", "abc"), ("word/embeddings/a.bin", ""), ("word/media/p.png", "png")));
        Assert.Contains("part 0 3 ba7816bf word/vbaProject.bin", lines);
        Assert.Contains("Macros word/vbaProject.bin", lines);
        Assert.Contains("Embedded word/embeddings/a.bin", lines);
        Assert.Equal(5, lines.Count(l => l.StartsWith("part ")));
        Assert.Contains(lines, l => l.StartsWith("part 1 ") && l.EndsWith("word/document.xml"));
    }

    [Fact]
    public void Only_cells()
    {
        var lines = Blocks.Of(Make.Workbook("<sheetData><row><c><v>1</v></c></row></sheetData>"), mode: 2);
        Assert.Equal(["ready 1", "document Workbook 0 0", "formats General", "Sheet 0 一", "row 1 0 1:Number0 f0 '1' = ~", "Sheet 2 二", "end 1 None"], lines.Select(l => l.TrimEnd()));
        Assert.Contains("refused Unknown", Blocks.Of(Make.Word(""), mode: 2));
    }

    [Theory]
    [InlineData("<!DOCTYPE x [<!ENTITY a 'b'>]><w:document xmlns:w='http://schemas.openxmlformats.org/wordprocessingml/2006/main'/>", "Damaged")]
    [InlineData("<w:document xmlns:w='http://schemas.openxmlformats.org/wordprocessingml/2006/main'><w:body>", "Damaged")]
    [InlineData("<w:document xmlns:w='http://purl.oclc.org/ooxml/wordprocessingml/main'/>", "Unknown")]
    public void Refused_parts(string part, string reason) =>
        Assert.Equal($"refused {reason}", Blocks.Of(Make.Zip(("_rels/.rels", Make.Links("r1 officeDocument word/document.xml")), ("word/document.xml", part)))[^2]);

    [Fact]
    public void Too_deep() =>
        Assert.Contains("refused TooLarge", Blocks.Of(Make.Word(string.Concat(Enumerable.Repeat("<w:sdt>", 300)) + string.Concat(Enumerable.Repeat("</w:sdt>", 300)))));

    [Theory]
    [InlineData("<row r='2'/><row r='2'/>")]
    [InlineData("<row r='2'><c r='B2'/><c r='A2'/></row>")]
    [InlineData("<row r='2'><c r='B3'/></row>")]
    [InlineData("<row r='2'><c r='A2' t='s'><v>9</v></c></row>")]
    [InlineData("<row r='2'><c r='ZZZ2'/></row>")]
    [InlineData("<row r='9999999'/>")]
    public void Refused_sheets(string rows) => Assert.Contains("refused Damaged", Blocks.Of(Make.Workbook($"<sheetData>{rows}</sheetData>")));

    private const string Comments = "http://schemas.microsoft.com/office/2018/10/relationships/comments";

    [Fact]
    public void Comments_and_equations_on_slides()
    {
        var old = Make.Slide("cmLst", "<p:cm><p:text>an <![CDATA[old]]> one</p:text></p:cm>");
        const string text = "<n:txBody><a:bodyPr/><a:p><a:r><a:t>{0}</a:t></a:r><a:br/><a:r><a:t>more</a:t></a:r></a:p><a:p/></n:txBody>";
        var recent = $"<n:cmLst xmlns:n='http://schemas.microsoft.com/office/powerpoint/2018/8/main' xmlns:a='http://schemas.openxmlformats.org/drawingml/2006/main'><n:cm id='1'><n:replyLst><n:reply>{string.Format(text, "reply")}</n:reply></n:replyLst>{string.Format(text, "new")}</n:cm></n:cmLst>";
        const string equation = "<mc:AlternateContent xmlns:mc='http://schemas.openxmlformats.org/markup-compatibility/2006'><mc:Choice xmlns:a14='http://schemas.microsoft.com/office/drawing/2010/main' Requires='a14'><p:sp><p:txBody><a:p><a:r><a:t>so </a:t></a:r><a14:m><m:oMath xmlns:m='http://schemas.openxmlformats.org/officeDocument/2006/math'><m:r><m:t>a=b</m:t></m:r></m:oMath></a14:m></a:p></p:txBody></p:sp></mc:Choice><mc:Fallback><p:sp><p:txBody><a:p><a:r><a:t>picture</a:t></a:r></a:p></p:txBody></p:sp></mc:Fallback></mc:AlternateContent>";
        var file = Make.Zip(("_rels/.rels", Make.Links("r1 officeDocument ppt/presentation.xml")),
            ("ppt/presentation.xml", Make.Slide("presentation", "<p:sldIdLst><p:sldId id='256' r:id='r1'/></p:sldIdLst>")),
            ("ppt/_rels/presentation.xml.rels", Make.Links("r1 slide slides/slide1.xml")),
            ("ppt/slides/slide1.xml", Make.Slide("sld", equation)),
            ("ppt/slides/_rels/slide1.xml.rels", Make.Links("r1 comments ../comments/c1.xml", "r2 comments ../comments/c2.xml").Replace("Id='r2' Type='http://schemas.openxmlformats.org/officeDocument/2006/relationships/comments'", $"Id='r2' Type='{Comments}'")),
            ("ppt/comments/c1.xml", old), ("ppt/comments/c2.xml", recent));
        Assert.Equal(["Slide 0 1", "p0.0.0 so a=b", "Comments 0 1", "p0.0.0 an old one", "Comments 0 1", "p0.0.0 reply\nmore", "p0.0.0 new\nmore"], Content(file, "Slides"));
    }

    [Fact]
    public void Equations_and_what_was_before_a_change()
    {
        var body = """
            <w:p><w:r><w:t>so </w:t></w:r><m:oMath xmlns:m='http://schemas.openxmlformats.org/officeDocument/2006/math'><m:sSup><m:e><m:r><m:rPr><m:sty m:val='p'/></m:rPr><m:t>x</m:t></m:r></m:e><m:sup><m:r><m:t>2</m:t></m:r></m:sup></m:sSup></m:oMath></w:p>
            <w:p><w:pPr><w:pStyle w:val='H'/><w:pPrChange w:id='1'><w:pPr><w:pStyle w:val='N'/><w:numPr><w:ilvl w:val='2'/><w:numId w:val='1'/></w:numPr></w:pPr></w:pPrChange></w:pPr><w:r><w:rPr><w:b/><w:rPrChange w:id='2'><w:rPr><w:vanish/></w:rPr></w:rPrChange></w:rPr><w:t>title</w:t></w:r></w:p>
            """;
        Assert.Equal(["Body 0 word/document.xml", "p0.0.0 so x2", "p1.0.0 title"], Styled(body, "<w:style w:styleId='H'><w:pPr><w:outlineLvl w:val='0'/></w:pPr></w:style>"));
    }

    [Theory]
    [InlineData("<w:p><w:r><w:rPr><w:rStyle w:val='C'/></w:rPr><w:t>a</w:t></w:r><w:r><w:t>b</w:t></w:r></w:p>", "<Hidden:a>b")]
    [InlineData("<w:p><w:r><w:rPr><w:rStyle w:val='D'/></w:rPr><w:t>a</w:t></w:r></w:p>", "<Hidden:a>")]
    [InlineData("<w:p><w:r><w:rPr><w:rStyle w:val='C'/><w:vanish w:val='0'/></w:rPr><w:t>a</w:t></w:r></w:p>", "a")]
    [InlineData("<w:p><w:pPr><w:pStyle w:val='P'/><w:rPr><w:rStyle w:val='C'/></w:rPr></w:pPr><w:r><w:t>a</w:t></w:r><w:r><w:rPr><w:rStyle w:val='C'/></w:rPr><w:t>b</w:t></w:r></w:p>", "<Hidden:a>b")]
    public void Hidden_by_a_style(string body, string shown) => Assert.Equal(["Body 0 word/document.xml", "p0.0.0 " + shown], Styled(body,
        "<w:style w:styleId='C'><w:rPr><w:vanish/></w:rPr></w:style><w:style w:styleId='D'><w:basedOn w:val='C'/></w:style><w:style w:styleId='P'><w:rPr><w:vanish/></w:rPr></w:style>"));

    [Theory]
    [InlineData("<w:tblStylePr w:type='firstRow'><w:pPr><w:outlineLvl w:val='0'/></w:pPr><w:rPr><w:vanish/></w:rPr></w:tblStylePr>", "a")]
    [InlineData("<w:rPr><w:vanish/></w:rPr><w:tblStylePr w:type='firstRow'><w:rPr><w:vanish w:val='0'/></w:rPr></w:tblStylePr>", "<Hidden:a>")]
    public void A_part_of_a_table_style_is_not_the_whole_style(string style, string shown) => Assert.Equal(["Body 0 word/document.xml", "p0.0.0 " + shown],
        Styled("<w:p><w:pPr><w:pStyle w:val='T'/></w:pPr><w:r><w:t>a</w:t></w:r></w:p>", $"<w:style w:styleId='T'>{style}</w:style>"));

    private static IEnumerable<string> Styled(string body, string styles) => Content(Make.Word(body, ("word/styles.xml", Make.WordPart("styles", styles)), ("word/_rels/document.xml.rels", Make.Links("r1 styles styles.xml"))), "Word");

    [Fact]
    public void Long_texts_in_cells_are_cut()
    {
        var text = new string('a', Limits.TextLength + 1);
        var shared = Blocks.Of(Make.Workbook("<sheetData><row><c t='s'><v>0</v></c></row></sheetData>", $"<si><t>{text}</t></si>"), mode: 2);
        var own = Blocks.Of(Make.Workbook($"<sheetData><row><c t='inlineStr'><is><t>{text}</t></is></c></row></sheetData>"), mode: 2);
        foreach (var lines in new[] { shared, own })
        {
            Assert.Contains($"row 1 0 1:Text0 f0 '{text[1..]}' = ~", lines);
            Assert.Equal("end 0 Text", lines[^1]);
        }
    }

    [Fact]
    public void Connections_of_a_workbook()
    {
        const string connections = "<connection id='1' name='sales'><dbPr connection='DSN=x' command='select 1'/></connection><connection id='2' name='web'><webPr url='https://example.org/'/></connection>";
        var file = Make.Workbook("<sheetData/>", more: ("xl/connections.xml", Make.Sheet("connections", connections)), links: "r9 connections connections.xml");
        Assert.Equal(["Outside sales, connection: DSN=x", "Outside sales, command: select 1", "Outside web, url: https://example.org/"], Blocks.Of(file).Where(l => l.StartsWith("Outside")));
        Assert.DoesNotContain(Blocks.Of(file, mode: 2), l => l.StartsWith("Outside"));
    }

    /// <summary>Small files that would take long if every cell, piece or byte cost more than the one before.</summary>
    [Fact]
    public void Small_files_are_quick()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var ranges = string.Concat(Enumerable.Range(1, 16_384).Select(i => $"<col min='{i}' max='{i}' hidden='1'/>"));
        var row = "<row>" + string.Concat(Enumerable.Repeat("<c><v>1</v></c>", 16_000)) + "</row>";
        Blocks.Of(Make.Workbook($"<cols>{ranges}</cols><sheetData>{string.Concat(Enumerable.Repeat(row, 50))}</sheetData>"), mode: 2);
        Blocks.Of(Make.Workbook("<sheetData/>", names: $"<definedName name='n'>{string.Concat(Enumerable.Repeat("a<![CDATA[b]]>", 200_000))}</definedName>"));
        Blocks.Of([.. Enumerable.Repeat((byte)0xFF, 4_000_000)]);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), $"{clock.Elapsed}");
    }
}
