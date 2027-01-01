using System.IO.Compression;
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
            ["Body 0 word/document.xml", "tr1 1\n2 | x\ty\nz", "tr0 3", "p0.0.0 around", "TextBox 0", "p0.0.0 in the box", "Body 0 word/document.xml", "p0.0.0 known", "UnknownForm urn:new"],
            Content(Make.Word(body), "Word"));
    }

    [Theory]
    [InlineData("<w:tbl><w:tr><w:tc>{0}</w:tc>{0}</w:tr></w:tbl>")]
    [InlineData("<w:tbl><w:tr><w:tc/>{0}</w:tr></w:tbl>")]
    [InlineData("<w:tbl>{0}<w:tr><w:tc/></w:tr></w:tbl>")]
    // A table that stands in no cell would add its cells to one that is done.
    [InlineData("<w:tbl><w:tr><w:tc>{0}</w:tc><w:tbl><w:tr><w:tc>{0}</w:tc></w:tr></w:tbl></w:tr></w:tbl>")]
    // Its list would be there twice, and each table around would double it.
    [InlineData("<w:tbl><w:tr><w:tc><w:tbl><w:tr><w:tc><w:tc>{0}</w:tc></w:tc></w:tr></w:tbl></w:tc></w:tr></w:tbl>")]
    public void Content_of_a_table_outside_its_cells_is_refused(string body) =>
        Assert.Contains("refused Damaged", Blocks.Of(Make.Word(string.Format(body, "<w:p><w:r><w:t>a</w:t></w:r></w:p>"))));

    [Theory]
    [InlineData("<w:tbl><w:tr><w:tc>{0}</w:tc><w:tr><w:tc>{0}</w:tc></w:tr></w:tr></w:tbl>")]
    [InlineData("<w:tbl><w:tr><w:tc><w:tr/></w:tc></w:tr></w:tbl>")]
    [InlineData("<w:tbl><w:tc>{0}</w:tc></w:tbl>")]
    [InlineData("<w:tbl><w:tr/><w:tc>{0}</w:tc></w:tbl>")]
    public void A_row_or_cell_out_of_its_place_is_refused(string body) =>
        Assert.Contains("refused Damaged", Blocks.Of(Make.Word(string.Format(body, "<w:p><w:r><w:t>a</w:t></w:r></w:p>"))));

    [Theory]
    [InlineData("<a:tbl><a:tr><a:tc>{0}</a:tc><a:tr/></a:tr></a:tbl>")]
    [InlineData("<a:tbl><a:tr><a:tc><a:tbl/></a:tc></a:tr></a:tbl>")]
    [InlineData("<a:tbl><a:tc>{0}</a:tc></a:tbl>")]
    [InlineData("<a:tc>{0}</a:tc>")]
    [InlineData("<a:tr><a:tc>{0}</a:tc></a:tr>")]
    [InlineData("<a:tbl><a:tr><a:tc><a:tc>{0}</a:tc></a:tc></a:tr></a:tbl>")]
    [InlineData("<a:tbl><a:tr><a:tc/>{0}</a:tr></a:tbl>")]
    public void A_table_of_a_slide_that_is_out_of_order_is_refused(string content) => Assert.Contains("refused Damaged",
        Blocks.Of(Deck("<p:sldId id='256' r:id='r1'/>", "r1 slide slides/slide1.xml", string.Format(content, "<a:p><a:r><a:t>a</a:t></a:r></a:p>"))));

    [Theory]
    [InlineData("<w:t>a<w:t>b</w:t>c</w:t>")]
    [InlineData("<w:t>a<w:txbxContent/>c</w:t>")]
    [InlineData("<w:t>a<w:tab/>c</w:t>")]
    [InlineData("<w:delText>a<new:x/>c</w:delText>")]
    [InlineData("<w:instrText>a<mc:AlternateContent><mc:Fallback><w:t>b</w:t></mc:Fallback></mc:AlternateContent>c</w:instrText>")]
    [InlineData("<m:t xmlns:m='http://schemas.openxmlformats.org/officeDocument/2006/math'>a<m:r/>c</m:t>")]
    public void An_element_inside_of_a_text_of_Word_is_refused(string text) =>
        Assert.Contains("refused Damaged", Blocks.Of(Make.Word($"<w:p><w:r>{text}</w:r></w:p>")));

    [Fact]
    public void Text_of_hidden_shapes_and_groups_of_a_slide_is_marked()
    {
        static string Shape(string text, string hidden = "") => $"<p:sp><p:nvSpPr><p:cNvPr id='1' name='s'{hidden}/></p:nvSpPr><p:txBody><a:p><a:r><a:t>{text}</a:t></a:r></a:p></p:txBody></p:sp>";
        static string Group(string content, string hidden) => $"<p:grpSp><p:nvGrpSpPr><p:cNvPr id='2' name='g'{hidden}/></p:nvGrpSpPr>{content}</p:grpSp>";
        var table = "<p:graphicFrame><p:nvGraphicFramePr><p:cNvPr id='3' name='t' hidden='true'/></p:nvGraphicFramePr>"
            + "<a:graphic><a:graphicData><a:tbl><a:tr><a:tc><a:txBody><a:p><a:r><a:t>cell</a:t></a:r></a:p></a:txBody></a:tc></a:tr></a:tbl></a:graphicData></a:graphic></p:graphicFrame>";
        var slide = "<p:cSld><p:spTree>" + Shape("own", " hidden='1'") + Shape("seen", " hidden='0'")
            + Group(Shape("in") + Group(Shape("deeper"), "") + Shape("also"), " hidden='1'") + Group(Shape("first", " hidden='1'") + Shape("next"), "")
            + table + Shape("last") + "</p:spTree></p:cSld>";
        Assert.Equal(["p0.0.0 <Hidden:own>", "p0.0.0 seen", "p0.0.0 <Hidden:in>", "p0.0.0 <Hidden:deeper>", "p0.0.0 <Hidden:also>", "p0.0.0 <Hidden:first>", "p0.0.0 next",
            "tr1 <Hidden:cell>", "p0.0.0 last"],
            Content(Deck("<p:sldId id='256' r:id='r1'/>", "r1 slide slides/slide1.xml", slide), "Slides").Where(l => l.StartsWith('p') && !l.StartsWith("part") || l.StartsWith("tr")));
    }

    [Fact]
    public void Text_stays_hidden_to_the_end_of_what_is_hidden()
    {
        static string Shape(string content, string hidden = "") => $"<p:sp><p:nvSpPr><p:cNvPr id='1' name='s'{hidden}/></p:nvSpPr><p:txBody><a:p>{content}</a:p></p:txBody></p:sp>";
        static string Text(string text) => $"<a:r><a:t>{text}</a:t></a:r>";
        static string Group(string content) => $"<p:grpSp><p:nvGrpSpPr><p:cNvPr id='2' name='g' hidden='1'/></p:nvGrpSpPr>{content}</p:grpSp>";
        // The hidden group comes first, so that no shape before it stands for it.
        var link = "<a:r><a:rPr><a:hlinkClick r:id='l1'/></a:rPr><a:t>link</a:t></a:r>";
        var slide = "<p:cSld><p:spTree>" + Group(Shape(Text("inner"), " hidden='1'") + Shape(Text("after") + "<a:br/>" + link)) + Shape(Text("seen")) + "</p:spTree></p:cSld>";
        var links = "<Relationships xmlns='http://schemas.openxmlformats.org/package/2006/relationships'><Relationship Id='l1' Type='http://schemas.openxmlformats.org/officeDocument/2006/relationships/hyperlink' Target='https://example.org/' TargetMode='External'/></Relationships>";
        Assert.Equal(["p0.0.0 <Hidden:inner>", "p0.0.0 <Hidden:after\nlink><Hidden, LinkTarget:https://example.org/>", "p0.0.0 seen"],
            Content(Deck("<p:sldId id='256' r:id='r1'/>", "r1 slide slides/slide1.xml", slide, links), "Slides").Where(l => l.StartsWith('p')));
    }

    [Fact]
    public void Hidden_counts_only_in_the_properties_of_the_shape_around()
    {
        static string Shape(string text) => $"<p:sp><p:nvSpPr><p:cNvPr id='1' name='s'/></p:nvSpPr><p:txBody><a:p><a:r><a:t>{text}</a:t></a:r></a:p></p:txBody></p:sp>";
        static string Group(string content) => $"<p:grpSp><p:nvGrpSpPr><p:cNvPr id='2' name='g'/></p:nvGrpSpPr>{content}</p:grpSp>";
        const string named = "<p:cNvPr id='3' name='x' hidden='1'/>";
        static byte[] Slide(string tree) => Deck("<p:sldId id='256' r:id='r1'/>", "r1 slide slides/slide1.xml", $"<p:cSld>{tree}</p:cSld>");
        static IEnumerable<string> Texts(string tree) => Content(Slide(tree), "Slides").Where(l => l.StartsWith('p'));
        // Not a shape, after shapes that stood deeper.
        Assert.Equal(["p0.0.0 a", "p0.0.0 b"], Texts($"<p:spTree>{Group(Group(Shape("a")))}<p:extLst>{named}</p:extLst>{Shape("b")}</p:spTree>"));
        // Properties after the shapes inside are those of the shape around them.
        var late = $"<p:grpSp>{Group(Shape("a"))}<p:nvGrpSpPr>{named}</p:nvGrpSpPr>{Shape("b")}</p:grpSp>";
        Assert.Equal(["p0.0.0 a", "p0.0.0 <Hidden:b>", "p0.0.0 c"], Texts($"<p:spTree>{late}{Shape("c")}</p:spTree>"));
        // Outside of every shape there is nothing to hide.
        Assert.Equal(["p0.0.0 a"], Texts($"<p:nvSpPr>{named}</p:nvSpPr><p:spTree>{Shape("a")}</p:spTree>"));
    }

    [Fact]
    public void Hidden_is_the_same_with_alternatives_around_it()
    {
        static string Other(string content) => $"<mc:AlternateContent xmlns:mc='http://schemas.openxmlformats.org/markup-compatibility/2006'><mc:Fallback>{content}</mc:Fallback></mc:AlternateContent>";
        static string Shape(string text, string named) => $"<p:sp><p:nvSpPr>{named}</p:nvSpPr><p:txBody><a:p><a:r><a:t>{text}</a:t></a:r></a:p></p:txBody></p:sp>";
        const string hidden = "<p:cNvPr id='1' name='x' hidden='1'/>", seen = "<p:cNvPr id='2' name='y'/>";
        // Around the name alone, around a whole shape, and both.
        var tree = Shape("a", Other(hidden)) + Shape("b", seen) + Other(Shape("c", hidden)) + Shape("d", seen) + Other(Shape("e", Other(hidden))) + Shape("f", seen);
        var file = Deck("<p:sldId id='256' r:id='r1'/>", "r1 slide slides/slide1.xml", $"<p:cSld><p:spTree>{tree}</p:spTree></p:cSld>");
        Assert.Equal(["p0.0.0 <Hidden:a>", "p0.0.0 b", "p0.0.0 <Hidden:c>", "p0.0.0 d", "p0.0.0 <Hidden:e>", "p0.0.0 f"], Content(file, "Slides").Where(l => l.StartsWith('p')));
    }

    /// <summary>As in Word: the text of a branch is read, an element there is refused like any other.</summary>
    [Fact]
    public void Alternatives_inside_of_a_text_of_a_slide_are_text_alone()
    {
        static byte[] Slide(string branch) => Deck("<p:sldId id='256' r:id='r1'/>", "r1 slide slides/slide1.xml",
            $"<a:p><a:r><a:t>A<mc:AlternateContent xmlns:mc='http://schemas.openxmlformats.org/markup-compatibility/2006'><mc:Fallback>{branch}</mc:Fallback></mc:AlternateContent>B</a:t></a:r></a:p>");
        Assert.Equal(["p0.0.0 AcB"], Content(Slide("c"), "Slides").Where(l => l.StartsWith('p')));
        Assert.Contains("refused Damaged", Blocks.Of(Slide("<a:br/>")));
    }

    [Theory]
    [InlineData("<a:t>A<a:t/>B</a:t>")]
    [InlineData("<a:t>A<a:br/>B</a:t>")]
    [InlineData("<m:t xmlns:m='http://schemas.openxmlformats.org/officeDocument/2006/math'>A<m:t/>B</m:t>")]
    public void An_element_inside_of_a_text_of_a_slide_is_refused(string text) =>
        Assert.Contains("refused Damaged", Blocks.Of(Deck("<p:sldId id='256' r:id='r1'/>", "r1 slide slides/slide1.xml", $"<a:p><a:r>{text}</a:r></a:p>")));

    [Theory]
    [InlineData("<p:text>A<p:text/>B</p:text>")]
    [InlineData("<p:text>A<a:br/>B</p:text>")]
    public void An_element_inside_of_a_text_of_a_comment_is_refused(string text)
    {
        var file = Deck("<p:sldId id='256' r:id='r1'/>", "r1 slide slides/slide1.xml", "", Make.Links("r1 comments ../comments/comment1.xml"),
            ("ppt/comments/comment1.xml", Make.Slide("cmLst", $"<p:cm>{text}</p:cm>")));
        Assert.Contains("refused Damaged", Blocks.Of(file));
    }

    [Fact]
    public void Text_of_hidden_shapes_of_a_locked_canvas_is_marked()
    {
        static string Shape(string text, string hidden = "") => $"<a:sp><a:nvSpPr><a:cNvPr id='1' name='s'{hidden}/></a:nvSpPr><a:txSp><a:txBody><a:p><a:r><a:t>{text}</a:t></a:r></a:p></a:txBody></a:txSp></a:sp>";
        static string Frame(string content, string hidden = "") => $"<p:graphicFrame><p:nvGraphicFramePr><p:cNvPr id='3' name='c'{hidden}/></p:nvGraphicFramePr><a:graphic><a:graphicData>"
            + $"<lc:lockedCanvas xmlns:lc='http://schemas.openxmlformats.org/drawingml/2006/lockedCanvas'>{content}</lc:lockedCanvas></a:graphicData></a:graphic></p:graphicFrame>";
        var group = "<a:grpSp><a:nvGrpSpPr><a:cNvPr id='2' name='g' hidden='1'/></a:nvGrpSpPr>" + Shape("grouped") + "</a:grpSp>";
        var slide = "<p:cSld><p:spTree>" + Frame(group + Shape("own", " hidden='1'") + Shape("seen")) + Frame(Shape("all"), " hidden='1'") + Frame(Shape("last")) + "</p:spTree></p:cSld>";
        Assert.Equal(["p0.0.0 <Hidden:grouped>", "p0.0.0 <Hidden:own>", "p0.0.0 seen", "p0.0.0 <Hidden:all>", "p0.0.0 last"],
            Content(Deck("<p:sldId id='256' r:id='r1'/>", "r1 slide slides/slide1.xml", slide), "Slides").Where(l => l.StartsWith('p')));
    }

    [Fact]
    public void Rows_with_something_around_them_are_read()
    {
        static string Row(string text) => $"<w:tr><w:tc><w:p><w:r><w:t>{text}</w:t></w:r></w:p></w:tc></w:tr>";
        var body = $"<w:tbl><w:sdt><w:sdtContent>{Row("a")}</w:sdtContent></w:sdt><w:customXml>{Row("b")}</w:customXml><w:ins w:id='1'>{Row("c")}</w:ins>"
            + $"<mc:AlternateContent><mc:Choice Requires='new'/><mc:Fallback>{Row("d")}</mc:Fallback></mc:AlternateContent></w:tbl>";
        Assert.Equal(["tr1 a", "tr0 b", "tr0 <Inserted:c>", "tr0 d"], Blocks.Of(Make.Word(body)).Where(l => l.StartsWith("tr")));
    }

    [Fact]
    public void Cells_with_something_around_them_are_read()
    {
        static string Cell(string text) => $"<w:tc><w:p><w:r><w:t>{text}</w:t></w:r></w:p></w:tc>";
        var body = $"<w:tbl><w:tr><w:sdt><w:sdtContent>{Cell("a")}</w:sdtContent></w:sdt><w:customXml>{Cell("b")}</w:customXml></w:tr></w:tbl>";
        Assert.Equal(["Body 0 word/document.xml", "tr1 a | b"], Content(Make.Word(body), "Word"));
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
             "row 4 0 1:Number2 f0 '2' =B3+1 ~ <A3 | 2:Truth0 f0 '1' = ~TRUE | 3:Error1 f0 '#N/A' = ~ | 4:Text1 f0 'a' =\"a\" ~",
             "Joined A2:B2", "Sheet 2 二"],
            Content(Make.Workbook(sheet, "<si><t>x</t></si><si><r><t>好</t></r><r><t>的</t></r><rPh><t>help</t></rPh></si>", styles, names: "<definedName name='total'>一!$A$1</definedName>"), "Workbook 0 0"));
    }

    private static string[] Sheet(string rows) => [.. Content(Make.Workbook($"<sheetData>{rows}</sheetData>"), "Workbook").Where(l => l.StartsWith("row ") || l.StartsWith("Formula "))];

    /// <summary>Without a range it is that of the cell alone.</summary>
    private static string Original(string place, string formula, string id = "0", string? range = null) => $"<c r='{place}'><f t='shared' ref='{range ?? place}' si='{id}'>{formula}</f><v>1</v></c>";

    private static string User(string place, string id = "0") => $"<c r='{place}'><f t='shared' si='{id}'/><v>1</v></c>";

    [Fact]
    public void A_shared_formula_says_where_it_is_taken_from()
    {
        // Not moved, and also a user with its start and end apart.
        Assert.Equal(["row 1 0 28:Number0 f0 '1' =A1+1 ~", "row 2 0 1:Number2 f0 '1' =A1+1 ~ <AB1 | 2:Number2 f0 '1' =A1+1 ~ <AB1"],
            Sheet($"<row>{Original("AB1", "A1+1", range: "A1:AB2")}</row><row>{User("A2")}<c><f t='shared' si='0'></f><v>1</v></c></row>"));
        // A second original: nobody can tell for the cells after it.
        Assert.Equal(["Formula C1 t=shared ref=C1 from=0", "Formula E1 t=shared ref=E1 from=0",
            "row 1 0 1:Number0 f0 '1' =X ~ | 2:Number2 f0 '1' =X ~ <A1 | 3:Number0 f0 '1' =Y ~ | 4:Number2 f0 '1' = ~ <? | 5:Number0 f0 '1' =Z ~ | 6:Number2 f0 '1' = ~ <?"],
            Sheet($"<row>{Original("A1", "X", range: "A1:F1")}{User("B1")}{Original("C1", "Y")}{User("D1")}{Original("E1", "Z")}{User("F1")}</row>"));
        // The original comes after its user.
        Assert.Equal(["row 1 0 1:Number2 f0 '1' = ~ <? | 2:Number0 f0 '1' =X ~"], Sheet($"<row>{User("A1")}{Original("B1", "X", range: "A1:B1")}</row>"));
        // Without an id on either side.
        Assert.Equal(["Formula A1 t=shared ref=A1 from=0", "row 1 0 1:Number0 f0 '1' =X ~ | 2:Number2 f0 '1' = ~ <?"],
            Sheet("<row><c><f t='shared' ref='A1'>X</f><v>1</v></c><c><f t='shared'/><v>1</v></c></row>"));
        // Without a value and without an original it is still a cell, whatever kind it claims.
        Assert.Equal(["row 1 0 1:Empty2 f0 '' = ~ <? | 2:Empty2 f0 '' = ~ <? | 3:Empty2 f0 '' = ~ <?"],
            Sheet("<row><c><f t='shared' si='0'/></c><c t='s'><f t='shared'/></c><c t='str'><f t='shared' si='1'/></c></row>"));
        // A text without a range is that of the cell alone.
        Assert.Equal(["Formula A1 t=shared from=0", "row 1 0 1:Number0 f0 '1' =X ~ | 2:Number2 f0 '1' = ~ <?"],
            Sheet($"<row><c><f t='shared' si='0'>X</f><v>1</v></c>{User("B1")}</row>"));
        // A range without a text claims to be the original all the same: before the real one, after it, and alone.
        const string Claim = "<c><f t='shared' ref='A1' si='0'/><v>1</v></c>";
        Assert.Equal(["Formula B1 t=shared ref=B1 from=0", "row 1 0 1:Number2 f0 '1' = ~ <? | 2:Number0 f0 '1' =X ~ | 3:Number2 f0 '1' = ~ <?"],
            Sheet($"<row>{Claim}{Original("B1", "X")}{User("C1")}</row>"));
        Assert.Equal(["row 1 0 1:Number0 f0 '1' =X ~ | 2:Number2 f0 '1' =X ~ <A1 | 3:Number2 f0 '1' = ~ <? | 4:Number2 f0 '1' = ~ <?"],
            Sheet($"<row>{Original("A1", "X", range: "A1:D1")}{User("B1")}{Claim}{User("D1")}</row>"));
    }

    [Theory]
    [InlineData("A1:B1")]
    [InlineData("A1:XFD1048576")]
    public void A_cell_in_the_range_takes_the_shared_formula(string range) =>
        Assert.Equal(["row 1 0 1:Number0 f0 '1' =X ~ | 2:Number2 f0 '1' =X ~ <A1"], Sheet($"<row>{Original("A1", "X", range: range)}{User("B1")}</row>"));

    /// <summary>Also a range that cannot be read, or without the original, leaves the formula of the others unknown.</summary>
    [Theory]
    [InlineData("A1")]
    [InlineData("a1")]
    [InlineData("a1:b1")]
    [InlineData("A1:b1")]
    [InlineData("A1:A2")]
    [InlineData("B1:C1")]
    [InlineData("A2:B2")]
    [InlineData("")]
    [InlineData("x")]
    [InlineData("A0")]
    [InlineData("A01:B1")]
    [InlineData("B2:A1")]
    [InlineData("B1:A1")]
    [InlineData("$A$1")]
    [InlineData("$A$1:$B$1")]
    [InlineData("XFE1")]
    [InlineData("A1:XFE1")]
    [InlineData("A1:AAAA1")]
    [InlineData("A1:B1048577")]
    [InlineData("A1:B4294967297")]
    [InlineData("A1:")]
    [InlineData("A1:B1:C1")]
    [InlineData("A:B")]
    [InlineData("1:1")]
    public void A_cell_outside_of_the_range_does_not_take_the_shared_formula(string range) =>
        Assert.Equal(["row 1 0 1:Number0 f0 '1' =X ~ | 2:Number2 f0 '1' = ~ <?"], Sheet($"<row>{Original("A1", "X", range: range)}{User("B1")}</row>"));

    [Fact]
    public void The_range_of_a_shared_formula_ends_at_its_last_row_and_column()
    {
        Assert.Equal(["row 1 0 1:Number0 f0 '1' =X ~", "row 2 0 1:Number2 f0 '1' =X ~ <A1", "row 3 0 1:Number2 f0 '1' = ~ <?"],
            Sheet($"<row>{Original("A1", "X", range: "A1:A2")}</row><row>{User("A2")}</row><row>{User("A3")}</row>"));
        // Left of it.
        Assert.Equal(["row 1 0 2:Number0 f0 '1' =X ~", "row 2 0 1:Number2 f0 '1' = ~ <? | 2:Number2 f0 '1' =X ~ <B1"],
            Sheet($"<row>{Original("B1", "X", range: "B1:B2")}</row><row>{User("A2")}{User("B2")}</row>"));
    }

    [Fact]
    public void A_cell_in_the_ranges_of_two_originals_takes_neither() =>
        Assert.Equal(["row 1 0 1:Empty2 f0 '' = ~ <? | 2:Number0 f0 '1' =X ~ | 3:Number2 f0 '1' = ~ <?"],
            Sheet($"<row><c><f t='shared' ref='A1:C1' si='0'/></c>{Original("B1", "X", range: "B1:C1")}{User("C1")}</row>").Where(l => l.StartsWith("row ")));

    [Fact]
    public void Workbooks_that_differ_in_a_range_alone_do_not_look_the_same() =>
        Differ(Row(Original("A1", "X", range: "A1:B1") + User("B1")), Row(Original("A1", "X") + User("B1")));

    [Fact]
    public void A_shared_formula_with_its_own_text_outside_of_the_range_is_taken_from_nowhere() =>
        Assert.Equal(["Formula B1 t=shared from=A1", "Formula C1 t=shared from=0"],
            Sheet($"<row>{Original("A1", "X", range: "A1:B1")}<c><f t='shared' si='0'>Y</f></c><c><f t='shared' si='0'>Z</f></c></row>").Where(l => l.StartsWith("Formula ")));

    [Fact]
    public void Formulas_of_a_special_kind_are_noted()
    {
        Assert.Equal(["Formula B2 t=array ref=B2:B4 aca=1", "Formula C2 t=dataTable ref=C2 dt2D=1 dtr=0 r1=A1 r2=A2 del1=0 del2=1", "row 2 0 2:Number0 f0 '1' =A1:A3 ~ | 4:Number0 f0 '1' =B ~"],
            Sheet("<row r='2'><c r='B2'><f aca='1' ref='B2:B4' t='array'>A1:A3</f><v>1</v></c><c><f del2='1' del1='0' r2='A2' r1='A1' dtr='0' dt2D='1' ref='C2' t='dataTable'/></c><c><f t='normal'>B</f><v>1</v></c></row>"));
    }

    [Theory]
    [InlineData("<c><v>1</v></c>", "<c t='str'><v>1</v></c>")]
    [InlineData("<c><f>A1</f><v>1</v></c>", "<c><f t='array' ref='A1'>A1</f><v>1</v></c>")]
    [InlineData("<c><f t='dataTable' ref='A1' r1='B1'/><v>1</v></c>", "<c><f t='dataTable' ref='A1' r1='B2'/><v>1</v></c>")]
    [InlineData("<c><f t='shared' ref='A1:C1' si='0'>X</f></c><c><f t='shared' ref='B1:C1' si='1'>X</f></c><c><f t='shared' si='0'/></c>",
        "<c><f t='shared' ref='A1:C1' si='0'>X</f></c><c><f t='shared' ref='B1:C1' si='1'>X</f></c><c><f t='shared' si='1'/></c>")]
    public void Different_cells_do_not_look_the_same(string one, string other) => Differ(Make.Workbook($"<sheetData><row>{one}</row></sheetData>"), Make.Workbook($"<sheetData><row>{other}</row></sheetData>"));

    [Fact]
    public void Different_workbooks_do_not_look_the_same()
    {
        const string sheet = "<sheetData><row><c><v>1</v></c></row></sheetData>";
        Differ(Make.Workbook(sheet), Make.Workbook(sheet, properties: "date1904='1'"));
        Differ(Make.Workbook(sheet, styles: "<cellXfs><xf numFmtId='9'/></cellXfs>"), Make.Workbook(sheet, styles: "<cellXfs><xf numFmtId='10'/></cellXfs>"));
    }

    /// <summary>Without the parts, whose sums differ anyway.</summary>
    private static void Differ(byte[] one, byte[] other)
    {
        var (a, b) = (Blocks.Of(one).Where(l => !l.StartsWith("part ")).ToList(), Blocks.Of(other).Where(l => !l.StartsWith("part ")).ToList());
        Assert.Equal(["end 1 None", "end 1 None"], [a[^1], b[^1]]);
        Assert.NotEqual(a, b);
    }

    private const string Unknowns = "<mc:AlternateContent xmlns:x='urn:x' xmlns:y='urn:y'><mc:Choice Requires='x y'><mc:AlternateContent><mc:Choice Requires='x'/></mc:AlternateContent></mc:Choice><mc:Choice Requires='gone x'/><mc:Choice/></mc:AlternateContent>";

    [Fact]
    public void Only_unknown_forms_are_noted()
    {
        const string word = "<w:p><w:r><w:t>a</w:t></w:r>" + Unknowns + "<w:r><w:t>b</w:t></w:r></w:p>";
        // Without a choice nothing was passed over.
        const string quiet = "<mc:AlternateContent/><mc:AlternateContent></mc:AlternateContent><mc:AlternateContent><mc:Fallback/></mc:AlternateContent>";
        Assert.Equal(["Body 0 word/document.xml", "UnknownForm urn:x", "UnknownForm urn:y", "UnknownForm gone", "UnknownForm ", "p0.0.0 ab"], Content(Make.Word(word + quiet), "Word"));
        Assert.Equal(["Body 0 word/document.xml", "UnknownForm urn:x", "UnknownForm urn:y", "UnknownForm gone", "UnknownForm ", "tr1 c"],
            Content(Make.Word($"<w:tbl><w:tr><w:tc>{Unknowns}<w:p><w:r><w:t>c</w:t></w:r></w:p></w:tc></w:tr></w:tbl>"), "Word"));

        var slide = Make.Slide("sld", Unknowns.Replace("<mc:AlternateContent xmlns:x", "<mc:AlternateContent xmlns:mc='http://schemas.openxmlformats.org/markup-compatibility/2006' xmlns:x"));
        var file = Make.Zip(("_rels/.rels", Make.Links("r1 officeDocument ppt/presentation.xml")),
            ("ppt/presentation.xml", Make.Slide("presentation", "<p:sldIdLst><p:sldId id='256' r:id='r1'/></p:sldIdLst>")),
            ("ppt/_rels/presentation.xml.rels", Make.Links("r1 slide slides/slide1.xml")), ("ppt/slides/slide1.xml", slide));
        Assert.Equal(["Slide 0 1", "UnknownForm urn:x", "UnknownForm urn:y", "UnknownForm gone", "UnknownForm "], Content(file, "Slides"));
    }

    [Theory]
    [InlineData((byte)1)]
    [InlineData((byte)2)]
    public void Many_cells_with_one_long_text_fill_a_block(byte mode)
    {
        var row = string.Concat(Enumerable.Repeat("<c t='s'><v>0</v></c>", 40));
        var lines = Blocks.Of(Make.Workbook($"<sheetData><row>{row}</row></sheetData>", $"<si><t>{new string('a', Limits.TextLength)}</t></si>"), mode);
        Assert.Equal("end 0 Answer", lines[^1]);
        Assert.DoesNotContain(lines, l => l.StartsWith("row "));
    }

    [Fact]
    public void A_block_has_at_most_32_MiB()
    {
        const int full = 33, frame = 9, cell = 22;
        Assert.Equal(32 * 1024 * 1024, Answer.Longest);
        var text = new byte[Limits.TextLength];
        text.AsSpan().Fill((byte)'a');
        var rest = Answer.Longest - frame - (full + 1) * cell - full * text.Length;

        List<RowCell> Row(int last) => [.. Enumerable.Range(1, full + 1).Select(c => new RowCell(c, CellKind.Text, 0, 0, text.AsMemory(0, c > full ? last : text.Length), "", ""))];

        var output = new MemoryStream();
        var answer = new Answer(output, Limits.ToShow);
        answer.Ready();
        answer.Document(DocumentKind.Workbook);
        answer.Formats(["General"]);
        answer.Section(SectionKind.Sheet, "a");
        var before = output.Length;
        Assert.Equal(Reached.Answer, Assert.Throws<ReachedException>(() => answer.SheetRow(1, false, Row(rest + 1))).Limit);
        Assert.Equal(before, output.Length);
        answer.SheetRow(1, false, Row(rest));
        Assert.Equal(before + 5 + Answer.Longest, output.Length);
        answer.End(true, Reached.None);
        Assert.Equal(full + 1, DocumentAnswer.Read(output.ToArray(), Purpose.Show, 0).OfType<SheetRowBlock>().Single().Cells.Count);
    }

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 1 })]
    [InlineData(new byte[] { 1, 1, 0, 0, 1, 0, 0 })] // one short of the head
    [InlineData(new byte[] { 2, 1, 0, 0, 1, 0, 0, 0, 7 })] // another version
    [InlineData(new byte[] { 1, 1, 0, 1, 1, 0, 0, 0, 7 })] // the byte that is 0
    [InlineData(new byte[] { 1, 1, 0, 0, 2, 0, 0, 0, 7 })] // less than claimed
    [InlineData(new byte[] { 1, 1, 0, 0, 1, 0, 0, 0, 7, 7 })] // more than claimed
    public void Wrong_input_gets_only_ready(byte[] input)
    {
        var output = new MemoryStream();
        Assert.False(Document.Read(new MemoryStream(input), output));
        Assert.Equal([1, 1, 0, 0, 0, 1], output.ToArray());
    }

    [Fact]
    public void A_document_that_claims_to_be_too_large_is_refused()
    {
        var output = new MemoryStream();
        Assert.True(Document.Read(new MemoryStream([1, 1, 0, 0, .. BitConverter.GetBytes(Limits.Document + 1)]), output));
        Assert.Equal(["ready 1", "refused TooLarge", "end 0 None"], Blocks.Lines(output.ToArray()));
    }

    /// <summary>A length whose highest bit is set is a large one, not a negative one.</summary>
    [Theory]
    [InlineData(0x8000_0000)]
    [InlineData(0xFFFF_FFFF)]
    public void A_document_that_claims_2_GB_or_more_is_refused(uint length)
    {
        var output = new MemoryStream();
        Assert.True(Document.Read(new MemoryStream([1, 1, 0, 0, .. BitConverter.GetBytes(length)]), output));
        Assert.Equal(["ready 1", "refused TooLarge", "end 0 None"], Blocks.Lines(output.ToArray()));
    }

    [Theory]
    [InlineData("0", "yyyy-mm-dd", false, "")]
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
    // Rounded to seconds before the limits are looked at.
    [InlineData("2958465.999999", "yyyy-mm-dd", false, "")]
    [InlineData("2958465.99999", "yyyy/m/d h:mm", false, "9999-12-31 23:59:59")]
    [InlineData("2957003.999999", "yyyy-mm-dd", true, "")]
    [InlineData("2957003", "yyyy-mm-dd", true, "9999-12-31")]
    [InlineData("0.999999", "yyyy-mm-dd", false, "1900-01-01")]
    [InlineData("0.99999", "yyyy-mm-dd", false, "")]
    [InlineData("59.999999", "yyyy-mm-dd", false, "")]
    [InlineData("60.999999", "yyyy-mm-dd", false, "1900-03-01")]
    [InlineData("-1462", "yyyy-mm-dd", true, "")]
    [InlineData("-1", "yyyy-mm-dd", true, "")]
    [InlineData("-0.5", "h:mm", true, "")]
    [InlineData("-0.5", "h:mm", false, "")]
    [InlineData("-0.000001", "h:mm", true, "00:00:00")]
    [InlineData("0.285", "0%", false, "29%")]
    [InlineData("0.00285", "0.0%", false, "0.3%")]
    [InlineData("-0.285", "0%", false, "-29%")]
    [InlineData("-0.001", "0%", false, "0%")]
    [InlineData("-0.000001", "0.00%", false, "0.00%")]
    [InlineData("0.5", "0.000000000000000%", false, "50.000000000000000%")]
    [InlineData("0.5", "0.0000000000000000%", false, "")]
    [InlineData("0.125", "0.00%", false, "12.50%")]
    [InlineData("0.5", "[Red]0%;[Blue]0%", false, "50%")]
    [InlineData("0.5", "[Color10]0%", false, "50%")]
    [InlineData("-0.5", "0%", false, "-50%")]
    [InlineData("-0.5", "0%;[Red]-0%", false, "")]
    [InlineData("0.5", "#,##0%", false, "")]
    [InlineData("0.5", "#%", false, "")]
    [InlineData("0.5", "?0%", false, "")]
    [InlineData("0.5", "0.00E+00%", false, "")]
    [InlineData("0.5", "0%,", false, "")]
    [InlineData("0.5", "0,%", false, "")]
    [InlineData("0.5", "0.%", false, "")]
    [InlineData("0.5", "\"up \"0%", false, "")]
    [InlineData("0.5", "[>1]0%", false, "")]
    [InlineData("45000", "dd.mm.yyyy", false, "2023-03-15")]
    [InlineData("45000", "d.m.yy", false, "2023-03-15")]
    [InlineData("45000", "0.00E+00", false, "")]
    [InlineData("45000", "0.0 e", false, "")]
    [InlineData("45000", "[Magenta]yyyy-mm-dd", false, "2023-03-15")]
    [InlineData("0.5", "[Magenta]0%", false, "50%")]
    [InlineData("1.5", "[hh]:mm", false, "")]
    [InlineData("1.5", "[mm]:ss", false, "")]
    [InlineData("1.5", "[S]", false, "")]
    // Zero has the third part, a negative number the second, and a condition decides for itself.
    [InlineData("0", "0%;-0%;\"-\"", false, "")]
    [InlineData("0", "0%;-0%;0.00%", false, "0.00%")]
    [InlineData("0", "0.00%;-0%", false, "0.00%")]
    [InlineData("0.5", "0%;-0%;\"-\"", false, "50%")]
    [InlineData("0", "yyyy-mm-dd;;\"-\"", true, "")]
    [InlineData("0", "h:mm;;\"-\"", false, "")]
    [InlineData("0", "0;0;h:mm", false, "00:00:00")]
    [InlineData("-0.000001", "h:mm;\"-\"h:mm", true, "")]
    [InlineData("45000", "[>100]yyyy-mm-dd", false, "")]
    [InlineData("45000", "[Red][<=100]yyyy;0", false, "")]
    [InlineData("45000", "0;[=0]yyyy;yyyy", false, "")]
    [InlineData("0.5", "0%;[<0]0", false, "")]
    [InlineData("45000", "[$-404]yyyy/m/d", false, "2023-03-15")]
    [InlineData("45000", "yyyy\";<\"mm;@", false, "2023-03-15")]
    [InlineData("0", "\\;0%", false, "")]
    public void Shown(string value, string format, bool from1904, string shown) => Assert.Equal(shown, NumberFormats.Show(value, format, from1904));

    [Fact]
    public void A_format_longer_than_Excel_takes_shows_nothing()
    {
        // Percentages of 255 and 256 characters, most of them colors, which are left aside.
        var colors = string.Concat(Enumerable.Repeat("[Red]", 49));
        var (most, longer) = (colors + "[Color1]0%", colors + "[Color10]0%");
        Assert.Equal((255, 256), (most.Length, longer.Length));
        Assert.Equal("50%", NumberFormats.Show("0.5", most, false));
        Assert.Equal("", NumberFormats.Show("0.5", longer, false));
    }

    [Fact]
    public void An_empty_cell_of_a_table_in_a_text_box_keeps_its_place()
    {
        var box = "<w:p><w:r><w:txbxContent><w:tbl><w:tr><w:tc><w:p/></w:tc><w:tc><w:p><w:r><w:t>b</w:t></w:r></w:p></w:tc></w:tr></w:tbl></w:txbxContent></w:r></w:p>";
        Assert.Contains("p0.0.0 \tb", Content(Make.Word(box), "Word"));
    }

    [Fact]
    public void A_text_box_that_no_paragraph_follows_is_read()
    {
        const string body = "<w:txbxContent><w:p><w:r><w:t>boxed</w:t></w:r></w:p></w:txbxContent>";
        Assert.Contains("p0.0.0 boxed", Content(Make.Word(body), "Word"));
    }

    [Fact]
    public void Empty_paragraphs_at_the_start_of_a_cell_are_lines()
    {
        const string a = "<w:p><w:r><w:t>a</w:t></w:r></w:p>";
        var body = $"<w:tbl><w:tr><w:tc><w:p/><w:p/>{a}</w:tc><w:tc><w:p/><w:tbl><w:tr><w:tc>{a}</w:tc></w:tr></w:tbl></w:tc><w:tc><w:p/></w:tc></w:tr></w:tbl>";
        Assert.Contains("tr1 \n\na | \na | ", Content(Make.Word(body), "Word"));
        var table = "<a:tbl><a:tr><a:tc><a:txBody><a:p/><a:p><a:r><a:t>a</a:t></a:r></a:p></a:txBody></a:tc></a:tr></a:tbl>";
        Assert.Contains("tr1 \na", Content(Deck("<p:sldId id='256' r:id='r1'/>", "r1 slide slides/slide1.xml", table), "Slides"));
    }

    [Theory]
    [InlineData("footnotes", "footnote")]
    [InlineData("endnotes", "endnote")]
    [InlineData("comments", "comment")]
    public void A_note_without_content_keeps_its_number(string kind, string one)
    {
        var part = Make.WordPart(kind, $"<w:{one} w:id='1'/><w:{one} w:id='2'><w:p><w:r><w:t>two</w:t></w:r></w:p></w:{one}><w:{one} w:id='3'></w:{one}>");
        var lines = Content(Make.Word("", ($"word/{kind}.xml", part), ("word/_rels/document.xml.rels", Make.Links($"r1 {kind} {kind}.xml"))), "Word");
        Assert.Equal(["p0.0.0 <Reference:1>", "p0.0.0 <Reference:2>", "p0.0.0 two", "p0.0.0 <Reference:3>"], lines.Where(l => l.StartsWith('p')));
    }

    private static string StyleOf(string id, string type, string content) => $"<w:style w:type='{type}' w:styleId='{id}'>{content}</w:style>";

    [Fact]
    public void A_style_counts_only_for_what_is_of_its_type()
    {
        const string vanish = "<w:rPr><w:vanish/></w:rPr>";
        var styles = StyleOf("P", "paragraph", vanish) + StyleOf("C", "character", vanish) + StyleOf("Based", "paragraph", "<w:basedOn w:val='C'/>")
            + StyleOf("T", "table", vanish);
        const string body = "<w:p><w:pPr><w:pStyle w:val='C'/></w:pPr><w:r><w:t>a</w:t></w:r><w:r><w:rPr><w:rStyle w:val='P'/></w:rPr><w:t>b</w:t></w:r>"
            + "<w:r><w:rPr><w:rStyle w:val='T'/></w:rPr><w:t>c</w:t></w:r></w:p><w:p><w:pPr><w:pStyle w:val='Based'/></w:pPr><w:r><w:t>d</w:t></w:r></w:p>";
        Assert.Equal(["p0.0.0 abc", "p0.0.0 d"], Styled(body, styles).Skip(1));
    }

    [Fact]
    public void Styles_of_two_types_may_have_one_id()
    {
        const string vanish = "<w:rPr><w:vanish/></w:rPr>";
        // Under A the paragraph style is hidden, under B the character style; each is based on the one of its own type.
        var styles = StyleOf("A", "paragraph", vanish) + StyleOf("A", "character", "") + StyleOf("B", "character", vanish) + StyleOf("B", "paragraph", "")
            + StyleOf("P", "paragraph", "<w:basedOn w:val='A'/>") + StyleOf("C", "character", "<w:basedOn w:val='A'/>");
        static string Of(string paragraph, string? character = null) =>
            $"<w:p><w:pPr><w:pStyle w:val='{paragraph}'/></w:pPr><w:r>{(character is null ? "" : $"<w:rPr><w:rStyle w:val='{character}'/></w:rPr>")}<w:t>a</w:t></w:r></w:p>";
        Assert.Equal(["p0.0.0 <Hidden:a>", "p0.0.0 a", "p0.0.0 <Hidden:a>", "p0.0.0 <Hidden:a>", "p0.0.0 a"],
            Styled(Of("A") + Of("B") + Of("B", "B") + Of("P") + Of("B", "C"), styles).Skip(1));
    }

    [Theory]
    [InlineData("paragraph")]
    [InlineData("character")]
    public void Two_styles_of_one_type_and_id_that_differ_are_refused(string type) => Assert.Contains("refused Damaged",
        Blocks.Of(Make.Word("", ("word/styles.xml", Make.WordPart("styles", StyleOf("A", type, "") + StyleOf("A", type, "<w:rPr><w:vanish/></w:rPr>"))),
            ("word/_rels/document.xml.rels", Make.Links("r1 styles styles.xml")))));

    [Theory]
    [InlineData("<cols><col min='x' max='2' hidden='1'/></cols><sheetData/>")]
    [InlineData("<cols><col min='1' max='' hidden='1'/></cols><sheetData/>")]
    [InlineData("<cols><col min='-1' max='2' hidden='1'/></cols><sheetData/>")]
    [InlineData("<cols><col min='1' max='99999999999' hidden='1'/></cols><sheetData/>")]
    [InlineData("<sheetData><row r='x'><c><v>1</v></c></row></sheetData>")]
    [InlineData("<sheetData><row r=''><c><v>1</v></c></row></sheetData>")]
    [InlineData("<sheetData><row r='1.0'><c><v>1</v></c></row></sheetData>")]
    public void A_number_that_is_none_is_refused(string sheet) => Assert.Contains("refused Damaged", Blocks.Of(Make.Workbook(sheet)));

    [Fact]
    public void Numbers_may_be_left_out_or_stand_in_white_space()
    {
        Assert.Equal(["row 1 0 1:Number0 f0 '1' = ~", "row 3 0 1:Number0 f0 '1' = ~", "row 4 0 1:Number0 f0 '1' = ~"],
            Sheet("<row><c><v>1</v></c></row><row r=' 3 '><c><v>1</v></c></row><row><c><v>1</v></c></row>"));
        // A range without one of its ends marks nothing, or starts at the first column.
        var lines = Blocks.Of(Make.Workbook("<cols><col min='2' hidden='1'/><col max='1' hidden='1'/></cols><sheetData><row><c><v>1</v></c><c><v>2</v></c></row></sheetData>"));
        Assert.Contains("row 1 0 1:Number1 f0 '1' = ~ | 2:Number0 f0 '2' = ~", lines);
    }

    [Fact]
    public void Styles_are_followed_as_far_as_they_go_and_once_around_a_circle()
    {
        static string Based(int id, int on, string more = "") => StyleOf($"S{id}", "paragraph", $"<w:basedOn w:val='S{on}'/>{more}");
        const int far = 200_000;
        var chain = string.Concat(Enumerable.Range(1, far).Select(i => Based(i, i - 1))) + StyleOf("S0", "paragraph", "<w:rPr><w:vanish/></w:rPr>");
        // A circle of two, a third that leads into it, and one without anything to take.
        var circle = Based(-1, -2) + Based(-2, -1, "<w:rPr><w:vanish/></w:rPr>") + Based(-3, -1) + Based(-4, -4);
        static string P(int id) => $"<w:p><w:pPr><w:pStyle w:val='S{id}'/></w:pPr><w:r><w:t>a</w:t></w:r></w:p>";
        Assert.Equal(["p0.0.0 <Hidden:a>", "p0.0.0 <Hidden:a>", "p0.0.0 <Hidden:a>", "p0.0.0 <Hidden:a>", "p0.0.0 a"],
            Styled(P(far) + P(-1) + P(-2) + P(-3) + P(-4), chain + circle).Skip(1));
    }

    private static string Times(int count, string one) => string.Concat(Enumerable.Repeat(one, count));

    private static string Numbered(int count, Func<int, string> one)
    {
        var all = new System.Text.StringBuilder();
        for (var i = 0; i < count; i++) all.Append(one(i));
        return all.ToString();
    }

    /// <summary>A small file can name more than the memory holds, so lists that are kept have a limit.</summary>
    [Theory]
    [InlineData("styles")]
    [InlineData("formats")]
    [InlineData("names")]
    [InlineData("sheets")]
    [InlineData("shared formulas")]
    [InlineData("links")]
    [InlineData("names of XML")]
    [InlineData("styles of Word")]
    [InlineData("slides")]
    public void A_list_that_is_too_long_is_refused(string of)
    {
        Assert.Equal(["refused TooLarge", "end 0 None"], Blocks.Of(WithList(of, Limits.Kept + 1))[^2..]);
        // The names of XML include those around the list. With the last one just kept, only something else can be wrong.
        if (of != "names of XML") Assert.DoesNotContain("refused TooLarge", Blocks.Of(WithList(of, Limits.Kept)));
    }

    private static byte[] WithList(string of, int many)
    {
        return of switch
        {
            "styles" => Make.Workbook("<sheetData/>", styles: $"<cellXfs>{Times(many, "<xf/>")}</cellXfs>"),
            "formats" => Make.Workbook("<sheetData/>", styles: $"<numFmts>{Numbered(many, i => $"<numFmt numFmtId='{i}'/>")}</numFmts>"),
            "names" => Make.Workbook("<sheetData/>", names: Times(many, "<definedName>a</definedName>")),
            "sheets" => Make.Zip(("_rels/.rels", Make.Links("r1 officeDocument xl/workbook.xml")),
                ("xl/workbook.xml", Make.Sheet("workbook", $"<sheets>{Times(many, "<sheet/>")}</sheets>"))),
            "shared formulas" => Make.Workbook("<sheetData>" + Numbered(many / 16_000 + 1, row =>
                $"<row>{Numbered(Math.Min(16_000, many - row * 16_000), i => $"<c><f t='shared' ref='' si='{row * 16_000 + i}'/></c>")}</row>") + "</sheetData>"),
            "links" => Make.Word("", ("word/_rels/document.xml.rels", "<Relationships xmlns='http://schemas.openxmlformats.org/package/2006/relationships'>"
                + Numbered(many, i => $"<Relationship Id='r{i}' Type='a' Target='b'/>") + "</Relationships>")),
            "names of XML" => Make.Word(Numbered(many, i => $"<n{i}/>")),
            "styles of Word" => Make.Word("", ("word/styles.xml", Make.WordPart("styles", Times(many, "<w:style/>"))),
                ("word/_rels/document.xml.rels", Make.Links("r1 styles styles.xml"))),
            // No link has this id, so that no slide is read a million times.
            _ => Deck(Times(many, "<p:sldId r:id='r2'/>"), "r1 slide slides/slide1.xml", ""),
        };
    }

    /// <summary>Also an empty shared text takes room, or millions of them would take all the memory.</summary>
    [Fact]
    public void Empty_shared_texts_count_towards_their_limit()
    {
        var fit = (int)(Limits.ToShow.SharedTexts / Limits.SharedText);
        var lines = Blocks.Of(Make.Workbook($"<sheetData><row><c t='s'><v>{fit}</v></c></row></sheetData>", Times(fit, "<si/>") + "<si><t>x</t></si>"));
        Assert.Contains("row 1 0 1:Text0 f0 '' = ~", lines);
        Assert.Equal("end 0 SharedTexts", lines[^1]);
    }

    /// <summary>What is held back until it can be written stops at what could be written, not at the end of the part.</summary>
    [Theory]
    [InlineData("cells", "Cells")]
    [InlineData("paragraphs of a cell", "Answer")]
    [InlineData("paragraphs of a text box", "Answer")]
    [InlineData("text boxes", "Answer")]
    [InlineData("empty rows of a table in a cell", "Answer")]
    [InlineData("cells of a slide", "Cells")]
    [InlineData("paragraphs of a cell of a slide", "Answer")]
    public void What_is_held_back_has_a_limit(string of, string limit)
    {
        static byte[] Slide(string row) => Deck("<p:sldId id='256' r:id='r1'/>", "r1 slide slides/slide1.xml", $"<a:tbl><a:tr>{row}</a:tr></a:tbl>");
        var file = of switch
        {
            "cells" => Make.Word($"<w:tbl><w:tr>{Times(3_000_000, "<w:tc/>")}</w:tr></w:tbl>"),
            "paragraphs of a cell" => Make.Word($"<w:tbl><w:tr><w:tc>{Times(6_000_000, "<w:p/>")}</w:tc></w:tr></w:tbl>"),
            "paragraphs of a text box" => Make.Word($"<w:p><w:txbxContent>{Times(6_000_000, "<w:p/>")}</w:txbxContent></w:p>"),
            "text boxes" => Make.Word($"<w:tbl><w:tr><w:tc><w:p>{Times(1_000_000, "<w:txbxContent/>")}</w:p></w:tc></w:tr></w:tbl>"),
            // What follows would be refused, so the limit has to stop the rows themselves.
            "empty rows of a table in a cell" => Make.Word($"<w:tbl><w:tr><w:tc><w:tbl>{Times(6_000_000, "<w:tr/>")}</w:tbl><w:p><w:r><w:t><w:tab/></w:t></w:r></w:p></w:tc></w:tr></w:tbl>"),
            "cells of a slide" => Slide(Times(3_000_000, "<a:tc/>")),
            _ => Slide($"<a:tc>{Times(6_000_000, "<a:p/>")}</a:tc>"),
        };
        var before = GC.GetAllocatedBytesForCurrentThread();
        var lines = Blocks.Of(file);
        var used = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal($"end 0 {limit}", lines[^1]);
        // Cells are counted while they are collected; for the rest it is the answer that would be too large in the end.
        Assert.True(used < (limit == "Cells" ? 50_000_000 : 1_500_000_000), $"{used}");
    }

    [Theory]
    [InlineData("", "0", true)]
    [InlineData("", "1", false)]
    [InlineData("<cellXfs><xf/><xf numFmtId='9'/></cellXfs>", "1", true)]
    [InlineData("<cellXfs><xf/><xf numFmtId='9'/></cellXfs>", "2", false)]
    [InlineData("<cellXfs><xf/></cellXfs>", "-1", false)]
    [InlineData("<cellXfs><xf/></cellXfs>", "x", false)]
    [InlineData("<cellXfs><xf/></cellXfs>", "", false)]
    [InlineData("<cellXfs><xf numFmtId='-1'/></cellXfs>", "0", false)]
    [InlineData("<cellXfs><xf numFmtId='x'/></cellXfs>", "0", false)]
    [InlineData("<numFmts><numFmt numFmtId='x' formatCode='yyyy'/></numFmts>", "0", false)]
    [InlineData("<numFmts><numFmt formatCode='yyyy'/></numFmts>", "0", false)]
    public void A_style_or_format_that_is_not_there_is_refused(string styles, string style, bool there)
    {
        var lines = Blocks.Of(Make.Workbook($"<sheetData><row><c s='{style}'><v>1</v></c></row></sheetData>", styles: styles));
        if (there) Assert.Equal("end 1 None", lines[^1]);
        else Assert.Contains("refused Damaged", lines);
    }

    [Fact]
    public void What_stands_in_a_text_box_of_hidden_text_is_hidden()
    {
        static string P(string text) => $"<w:p><w:r><w:t>{text}</w:t></w:r></w:p>";
        static string Box(string run, string content) => $"<w:r>{run}<w:txbxContent>{content}</w:txbxContent></w:r>";
        const string vanish = "<w:rPr><w:vanish/></w:rPr>";
        var inner = $"<w:p>{Box("", P("inner"))}</w:p><w:tbl><w:tr><w:tc>{P("cell")}</w:tc></w:tr></w:tbl>";
        var body = $"<w:p>{Box(vanish, P("direct") + inner)}</w:p>"
            + $"<w:p>{Box("<w:rPr><w:rStyle w:val='C'/></w:rPr>", P("character"))}</w:p>"
            + $"<w:p><w:pPr><w:pStyle w:val='P'/></w:pPr>{Box("", P("paragraph"))}</w:p>"
            + $"<w:p><w:r>{vanish}<w:t>gone</w:t></w:r>{Box("", P("after"))}</w:p>";
        var styles = Make.WordPart("styles", $"<w:style w:type='character' w:styleId='C'>{vanish}</w:style><w:style w:type='paragraph' w:styleId='P'>{vanish}</w:style>");
        var lines = Blocks.Of(Make.Word(body, ("word/styles.xml", styles), ("word/_rels/document.xml.rels", Make.Links("r1 styles styles.xml"))));
        string[] texts = ["direct", "inner", "cell", "character", "paragraph", "after"];
        Assert.Equal(["<Hidden:direct>", "<Hidden:inner>", "<Hidden:cell>", "<Hidden:character>", "<Hidden:paragraph>", "after"],
            texts.Select(t => lines.Single(l => l.Contains(t)).Split(' ')[^1]));
    }

    [Fact]
    public void A_target_above_the_root_stays_in_the_package()
    {
        var lines = Linked(OfficeType + "header", "../../../h.xml", ("h.xml", Make.WordPart("hdr", "<w:p><w:r><w:t>head</w:t></w:r></w:p>")));
        Assert.Contains("p0.0.0 head", lines);
    }

    [Theory]
    [InlineData("oleObject", "Embedded")]
    [InlineData("vbaProject", "Macros")]
    public void Something_outside_is_named_as_outside_alone(string kind, string note)
    {
        var lines = Linked(OfficeType + kind, "x", ("word/x", ""));
        var outside = Blocks.Of(Make.Word("", ("word/_rels/document.xml.rels", Make.Links($"r1 {kind} file:///x.bin"))));
        Assert.Contains($"Outside {kind}: file:///x.bin", outside);
        Assert.DoesNotContain(outside, l => l.StartsWith("Macros ") || l.StartsWith("Embedded "));
        // The same kind inside of the package is named for what it is.
        Assert.Contains($"{note} word/x", lines);
    }

    [Fact]
    public void Documents_that_are_put_into_a_Word_document_are_told_of()
    {
        const string chunk = "<w:altChunk r:id='c1'/>";
        var lines = Blocks.Of(Make.Word(chunk + chunk + "<w:p><w:subDoc r:id='s1'/></w:p>",
            ("word/_rels/document.xml.rels", Make.Links("r1 header header1.xml")), ("word/header1.xml", Make.WordPart("hdr", chunk))));
        Assert.Equal(["UnknownForm altChunk", "UnknownForm subDoc", "UnknownForm altChunk"], lines.Where(l => l.StartsWith("UnknownForm ")));
        Assert.Equal("end 1 None", lines[^1]);
    }

    [Fact]
    public void Text_of_a_hidden_row_is_hidden()
    {
        static string Row(string properties, string content) => $"<w:tr><w:trPr>{properties}</w:trPr><w:tc>{content}</w:tc></w:tr>";
        static string P(string text) => $"<w:p><w:r><w:t>{text}</w:t></w:r></w:p>";
        var box = $"<w:p><w:r><w:txbxContent>{P("boxed")}</w:txbxContent></w:r></w:p>";
        var inner = $"<w:tbl>{Row("", P("inner"))}</w:tbl>";
        var body = $"<w:tbl>{Row("<w:hidden/>", P("a") + inner + box)}{Row("<w:hidden w:val='0'/>", P("b"))}{Row("", P("c"))}</w:tbl>{P("d")}";
        var lines = Content(Make.Word(body), "Word").ToList();
        Assert.Contains("tr1 <Hidden:a>\n<Hidden:inner>\n", lines);
        Assert.Contains("p0.0.0 <Hidden:boxed>", lines);
        Assert.Contains("tr0 b", lines);
        Assert.Contains("tr0 c", lines);
        Assert.Contains("p0.0.0 d", lines);
    }

    [Fact]
    public void Text_that_is_hidden_on_the_web_alone_is_not_hidden() =>
        Assert.Contains("p0.0.0 12", Content(Make.Word("<w:p><w:r><w:rPr><w:webHidden/></w:rPr><w:t>12</w:t></w:r></w:p>"), "Word"));

    [Fact]
    public void A_part_that_several_links_lead_to_is_read_once()
    {
        var word = Blocks.Of(Make.Word("", ("word/_rels/document.xml.rels", Make.Links("r1 header header1.xml", "r2 header header1.xml")),
            ("word/header1.xml", Make.WordPart("hdr", "<w:p><w:r><w:t>head</w:t></w:r></w:p>"))));
        Assert.Single(word, "p0.0.0 head");
        const string text = "<p:sp><p:txBody><a:p><a:r><a:t>said</a:t></a:r></a:p></p:txBody></p:sp>";
        var slides = Blocks.Of(Make.Zip(("_rels/.rels", Make.Links("r1 officeDocument ppt/presentation.xml")),
            ("ppt/presentation.xml", Make.Slide("presentation", "<p:sldIdLst><p:sldId id='256' r:id='r1'/></p:sldIdLst>")),
            ("ppt/_rels/presentation.xml.rels", Make.Links("r1 slide slides/slide1.xml")), ("ppt/slides/slide1.xml", Make.Slide("sld", "")),
            ("ppt/slides/_rels/slide1.xml.rels", Make.Links("r1 notesSlide ../n.xml", "r2 notesSlide ../n.xml", "r3 comments ../c.xml", "r4 comments ../c.xml")),
            ("ppt/n.xml", Make.Slide("notes", text)), ("ppt/c.xml", Make.Slide("cmLst", "<p:cm><p:text>remark</p:text></p:cm>"))));
        Assert.Single(slides, "p0.0.0 said");
        Assert.Single(slides, "p0.0.0 remark");
        var sheet = Blocks.Of(Make.Workbook("<sheetData/>", more:
            [("xl/worksheets/_rels/sheet1.xml.rels", Make.Links("r1 comments ../comments1.xml", "r2 comments ../comments1.xml")),
            ("xl/comments1.xml", Make.Sheet("comments", "<commentList><comment ref='A1'><text><t>note</t></text></comment></commentList>"))]));
        Assert.Single(sheet, "p0.0.0 <Reference:A1>note");
    }

    [Fact]
    public void Properties_of_a_paragraph_in_a_field_do_not_change_its_level()
    {
        const string paragraph = "<p:sp><p:txBody><a:p><a:pPr lvl='1'/><a:fld id='1'><a:rPr/><a:pPr/><a:t>7</a:t></a:fld></a:p></p:txBody></p:sp>";
        Assert.Contains("p0.1.0 7", Content(Deck("<p:sldId id='256' r:id='r1'/>", "r1 slide slides/slide1.xml", paragraph), "Slides"));
    }

    [Theory]
    [InlineData("x")]
    [InlineData("N")]
    [InlineData("")]
    public void A_cell_of_an_unknown_kind_is_refused(string kind) =>
        Assert.Contains("refused Damaged", Blocks.Of(Make.Workbook($"<sheetData><row><c t='{kind}'><v>1</v></c></row></sheetData>")));

    [Fact]
    public void A_name_tells_its_sheet_and_whether_it_is_hidden()
    {
        var lines = Blocks.Of(Make.Workbook("<sheetData/>", names:
            "<definedName name='n'>A1</definedName><definedName name='n' localSheetId='0'>A1</definedName><definedName name='n' localSheetId='1' hidden='1'>A1</definedName><definedName name='n' hidden='0'>A2</definedName>"));
        Assert.Equal(["Name n = A1", "Name n localSheetId=0 = A1", "Name n localSheetId=1 hidden=1 = A1", "Name n = A2"], lines.Where(l => l.StartsWith("Name ")));
    }

    [Fact]
    public void A_name_with_other_spaces_than_those_of_XML_is_read() => Assert.Contains("Name 甲\u3000乙\u00A0丙 = A1",
        Blocks.Of(Make.Workbook("<sheetData/>", names: "<definedName name='甲\u3000乙\u00A0丙'>A1</definedName>")));

    [Fact]
    public void A_shared_text_without_a_value_is_an_empty_cell()
    {
        var lines = Blocks.Of(Make.Workbook("<sheetData><row><c t='s'><f>A2</f></c></row></sheetData>"));
        Assert.Contains("row 1 0 1:Empty0 f0 '' =A2 ~", lines);
        Assert.StartsWith("end 1 ", lines[^1]);
        // With a value that points to no text it stays refused.
        Assert.Contains("refused Damaged", Blocks.Of(Make.Workbook("<sheetData><row><c t='s'><f>A2</f><v></v></c></row></sheetData>")));
    }

    [Theory]
    [InlineData("name='n&#9;x'")]
    [InlineData("name='n&#10;x'")]
    [InlineData("name='n&#13;x'")]
    [InlineData("name='n hidden=1'")]
    [InlineData("name='n=1'")]
    [InlineData("name='n' localSheetId='0 hidden=1'")]
    public void A_name_that_could_pass_for_another_is_refused(string attributes) =>
        Assert.Contains("refused Damaged", Blocks.Of(Make.Workbook("<sheetData/>", names: $"<definedName {attributes}>A1</definedName>")));

    /// <summary>The broken cell at the end is not reached: the row is given up while it is collected.</summary>
    [Theory]
    [InlineData("<c t='str'><v>{0}</v></c>", (byte)1)]
    [InlineData("<c t='str'><v>{0}</v></c>", (byte)2)]
    [InlineData("<c><f>{0}</f></c>", (byte)2)]
    public void A_row_that_is_more_than_a_block_is_not_collected(string cell, byte mode)
    {
        var cells = string.Concat(Enumerable.Repeat(string.Format(cell, new string('a', Limits.TextLength)), 34));
        Assert.Equal("end 0 Answer", Blocks.Of(Make.Workbook($"<sheetData><row>{cells}<c r='A1'/></row></sheetData>"), mode)[^1]);
    }

    [Fact]
    public void Each_row_is_counted_on_its_own()
    {
        var row = "<row>" + string.Concat(Enumerable.Repeat($"<c t='str'><v>{new string('a', Limits.TextLength)}</v></c>", 20)) + "</row>";
        Assert.Equal("end 1 None", Blocks.Of(Make.Workbook($"<sheetData>{row}{row}</sheetData>"))[^1]);
    }

    /// <summary>As SPEC.md says: nothing of them comes, the parts that hold them are only listed.</summary>
    [Fact]
    public void Shapes_and_printed_headers_of_a_sheet_are_not_read()
    {
        var lines = Blocks.Of(Make.Workbook("<sheetData/><headerFooter><oddHeader>printed</oddHeader></headerFooter>",
            more: [("xl/drawings/drawing1.xml", "<xdr:wsDr xmlns:xdr='urn:x'><xdr:t>boxed</xdr:t></xdr:wsDr>")]));
        Assert.DoesNotContain(lines, l => l.Contains("printed") || l.Contains("boxed"));
        Assert.Contains(lines, l => l.StartsWith("part 0 ") && l.EndsWith("xl/drawings/drawing1.xml"));
        Assert.Equal("end 1 None", lines[^1]);
    }

    [Fact]
    public void A_wrapped_sheet_in_the_list_of_sheets_is_refused()
    {
        const string one = "<sheet name='一' sheetId='1' r:id='r1'/>";
        var file = Changed(Make.Workbook("<sheetData/>"), "xl/workbook.xml", content => content.Replace(one, $"<x:a {Other}>{one}</x:a>"));
        Assert.Contains("refused Damaged", Blocks.Of(file));
    }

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
        Assert.Contains("part 0 3 ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad word/vbaProject.bin", lines);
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

    /// <summary>A part of every kind that is read, each by its path.</summary>
    private static byte[] EveryPart(string kind)
    {
        var word = Make.Word("", ("word/_rels/document.xml.rels", Make.Links("r1 styles styles.xml", "r2 header header1.xml", "r3 footer footer1.xml",
                "r4 footnotes footnotes.xml", "r5 endnotes endnotes.xml", "r6 comments comments.xml")),
            ("word/styles.xml", Make.WordPart("styles", "")), ("word/header1.xml", Make.WordPart("hdr", "")), ("word/footer1.xml", Make.WordPart("ftr", "")),
            ("word/footnotes.xml", Make.WordPart("footnotes", "")), ("word/endnotes.xml", Make.WordPart("endnotes", "")),
            ("word/comments.xml", Make.WordPart("comments", "")));
        if (kind == "Word") return word;
        if (kind == "Workbook")
        {
            return Make.Workbook("<sheetData/>", links: "r9 connections connections.xml", more:
                [("xl/connections.xml", Make.Sheet("connections", "")), ("xl/comments1.xml", Make.Sheet("comments", "")),
                ("xl/worksheets/_rels/sheet1.xml.rels", Make.Links("r1 comments ../comments1.xml"))]);
        }
        return Make.Zip(("_rels/.rels", Make.Links("r1 officeDocument ppt/presentation.xml")),
            ("ppt/presentation.xml", Make.Slide("presentation", "<p:sldIdLst><p:sldId id='256' r:id='r1'/></p:sldIdLst>")),
            ("ppt/_rels/presentation.xml.rels", Make.Links("r1 slide slides/slide1.xml")),
            ("ppt/slides/slide1.xml", Make.Slide("sld", "")),
            ("ppt/slides/_rels/slide1.xml.rels", Make.Links("r1 notesSlide ../notes/n1.xml", "r2 comments ../comments/c1.xml", "r3 comments ../comments/c2.xml")
                .Replace("Id='r3' Type='http://schemas.openxmlformats.org/officeDocument/2006/relationships/comments'", $"Id='r3' Type='{Comments}'")),
            ("ppt/notes/n1.xml", Make.Slide("notes", "")), ("ppt/comments/c1.xml", Make.Slide("cmLst", "")),
            ("ppt/comments/c2.xml", "<n:cmLst xmlns:n='http://schemas.microsoft.com/office/powerpoint/2018/8/main'></n:cmLst>"));
    }

    private static byte[] Changed(byte[] file, string part, Func<string, string> change)
    {
        using var zip = new ZipArchive(new MemoryStream(file));
        var parts = zip.Entries.Select(entry =>
        {
            using var reader = new StreamReader(entry.Open());
            var content = reader.ReadToEnd();
            return (entry.FullName, entry.FullName == part ? change(content) : content);
        }).ToArray();
        Assert.Contains(parts, p => p.FullName == part);
        return Make.Zip(parts);
    }

    [Theory]
    [InlineData("Word", "_rels/.rels")]
    [InlineData("Word", "word/_rels/document.xml.rels")]
    [InlineData("Word", "word/styles.xml")]
    [InlineData("Word", "word/document.xml")]
    [InlineData("Word", "word/header1.xml")]
    [InlineData("Word", "word/footer1.xml")]
    [InlineData("Word", "word/footnotes.xml")]
    [InlineData("Word", "word/endnotes.xml")]
    [InlineData("Word", "word/comments.xml")]
    [InlineData("Workbook", "xl/workbook.xml")]
    [InlineData("Workbook", "xl/styles.xml")]
    [InlineData("Workbook", "xl/sharedStrings.xml")]
    [InlineData("Workbook", "xl/worksheets/sheet1.xml")]
    [InlineData("Workbook", "xl/comments1.xml")]
    [InlineData("Workbook", "xl/connections.xml")]
    [InlineData("Slides", "ppt/presentation.xml")]
    [InlineData("Slides", "ppt/slides/slide1.xml")]
    [InlineData("Slides", "ppt/notes/n1.xml")]
    [InlineData("Slides", "ppt/comments/c1.xml")]
    [InlineData("Slides", "ppt/comments/c2.xml")]
    public void Each_part_begins_with_the_element_of_its_kind(string kind, string part)
    {
        Assert.DoesNotContain(Blocks.Of(EveryPart(kind)), line => line.StartsWith("refused"));
        // Another namespace, as in the strict form, and another name.
        static string Space(string content)
        {
            var at = content.IndexOf("='http", StringComparison.Ordinal);
            return content.Insert(content.IndexOf('\'', at + 2), "/strict");
        }
        static string Name(string content)
        {
            var (open, close) = (content.IndexOfAny([' ', '/', '>']), content.LastIndexOf("</", StringComparison.Ordinal));
            var named = content.Insert(content.LastIndexOf('>'), close < 0 ? "" : "x");
            return named.Insert(open, "x");
        }
        foreach (var change in (Func<string, string>[])[Space, Name])
            Assert.Contains("refused Unknown", Blocks.Of(Changed(EveryPart(kind), part, change)));
    }

    [Fact]
    public void Sheets_with_a_chart_or_a_dialog_have_their_names_alone()
    {
        const string office = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        var file = Make.Zip(("_rels/.rels", Make.Links("r1 officeDocument xl/workbook.xml")),
            ("xl/workbook.xml", Make.Sheet("workbook", "<sheets><sheet name='一' sheetId='1' r:id='r1'/><sheet name='圖' sheetId='2' r:id='r2'/><sheet name='框' sheetId='3' r:id='r3'/></sheets>")),
            ("xl/_rels/workbook.xml.rels", Make.Links("r1 worksheet worksheets/sheet1.xml", "r2 chartsheet chartsheets/sheet1.xml", "r3 dialogsheet dialogsheets/sheet1.xml")),
            ("xl/worksheets/sheet1.xml", Make.Sheet("worksheet", "<sheetData><row><c><v>1</v></c></row></sheetData>")),
            ("xl/chartsheets/sheet1.xml", $"<chartsheet xmlns='http://schemas.openxmlformats.org/spreadsheetml/2006/main' xmlns:r='{office}'><sheetViews/><drawing r:id='r1'/></chartsheet>"),
            ("xl/dialogsheets/sheet1.xml", Make.Sheet("dialogsheet", "<sheetPr/>")));
        Assert.Equal(["formats General", "Sheet 0 一", "row 1 0 1:Number0 f0 '1' = ~", "Sheet 0 圖", "Sheet 0 框"], Content(file, "Workbook"));
    }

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
    [InlineData("<c><v>1</v></c>")]
    [InlineData("<row r='1'/><c r='A1'><v>1</v></c>")]
    [InlineData("<row><c/></row><c><v>1</v></c>")]
    [InlineData("<row><c><c/></c></row>")]
    [InlineData("<row><row/></row>")]
    [InlineData("<row><c><row r='5'/></c></row>")]
    [InlineData("<row><c><f>A</f><f>B</f></c></row>")]
    [InlineData("<row><c><f/><f t='shared' si='0'/></c></row>")]
    [InlineData("<row><c><v>1</v><v>2</v></c></row>")]
    [InlineData("<row><c><v/><v/></c></row>")]
    [InlineData("<row><c t='inlineStr'><is/><is/></c></row>")]
    [InlineData("<row><c t='inlineStr'><v>1</v><is><t>a</t></is></c></row>")]
    [InlineData("<row><c t='inlineStr'><is><t>a</t></is><v>1</v></c></row>")]
    [InlineData("<row><c><f t='array' ref='A1 dt2D=1'/></c></row>")]
    [InlineData("<row><c><f t='dataTable' r1='a=b'/></c></row>")]
    [InlineData("<row><c><f t='dataTable' r2='&#9;'/></c></row>")]
    [InlineData("<row><c><f t='array' aca='&#160;'/></c></row>")]
    [InlineData("<row><c><f t='a b'/></c></row>")]
    [InlineData("<row><c><t>x</t></c></row>")]
    [InlineData("<row><c t='s'><is><t>0</t></is></c></row>")]
    [InlineData("<row><c><is><t>0</t></is></c></row>")]
    [InlineData("<row><c t='str'><is><t>0</t></is></c></row>")]
    [InlineData("<row><c t='inlineStr'><is/><t/></c></row>")]
    [InlineData("<row><c t='inlineStr'><is><is/></is></c></row>")]
    [InlineData("<row><c t='inlineStr'><v>a</v><is/></c></row>")]
    [InlineData("<row><c t='inlineStr'><is/><v>a</v></c></row>")]
    [InlineData("<row><c t='inlineStr'><is><t/></is><v> </v></c></row>")]
    [InlineData("<row><c><f>A<x/></f></c></row>")]
    [InlineData("<row><c><f><a xmlns='urn:a'>B</a></f></c></row>")]
    [InlineData("<row><c><v>1<v xmlns='urn:a'/></v></c></row>")]
    [InlineData("<row><c><v><row/></v></c></row>")]
    [InlineData("<row><c t='inlineStr'><is><t>a<b/></t></is></c></row>")]
    [InlineData("<row><c t='inlineStr'><is><t><mergeCell ref='A1'/></t></is></c></row>")]
    [InlineData("<row><c t='inlineStr'><is><rPh><t><a xmlns='urn:a'/></t></rPh></is></c></row>")]
    [InlineData("<row><c><f t='shared' ref='A1 B1' si='0'>X</f></c></row>")]
    [InlineData("<row><c><f t='shared' si='0' aca='a=b'/></c></row>")]
    public void Refused_sheets(string rows) => Assert.Contains("refused Damaged", Blocks.Of(Make.Workbook($"<sheetData>{rows}</sheetData>")));

    [Theory]
    [InlineData("<v/><is><t>a</t></is>", "Text0 f0 'a'")]
    [InlineData("<is><t>a</t></is><v></v>", "Text0 f0 'a'")]
    public void One_value_beside_an_empty_one(string content, string cell) => Assert.Equal([$"row 1 0 1:{cell} = ~"], Sheet($"<row><c t='inlineStr'>{content}</c></row>"));

    private const string Compatibility = "xmlns:mc='http://schemas.openxmlformats.org/markup-compatibility/2006' xmlns:x='urn:x'";

    /// <summary>A choice that nobody here knows, with or without something to read instead.</summary>
    private static string Forms(string choice, string? fallback = null) =>
        $"<mc:AlternateContent {Compatibility}><mc:Choice Requires='x'>{choice}</mc:Choice>{(fallback is null ? "" : $"<mc:Fallback>{fallback}</mc:Fallback>")}</mc:AlternateContent>";

    [Fact]
    public void Forms_in_sheets()
    {
        Assert.Equal(["row 1 0 1:Number0 f0 '1' = ~"], Sheet(Forms("<row r='1'><c><v>9</v></c></row><row r='2'/>", "<row r='1'><c><v>1</v></c></row>")));
        var lines = Content(Make.Workbook($"<sheetData><row><c><v>1</v>{Forms("<f>A1</f>")}</c></row></sheetData>"), "Workbook");
        Assert.Equal(["formats General", "Sheet 0 一", "UnknownForm urn:x", "row 1 0 1:Number0 f0 '1' = ~", "Sheet 2 二"], lines);
    }

    [Fact]
    public void Forms_in_the_other_parts_of_a_workbook()
    {
        static string Item(string text) => $"<si><t>{text}</t></si>";
        static string Style(int format) => $"<cellXfs><xf numFmtId='{format}'/></cellXfs>";
        var comments = Make.Sheet("comments", $"<commentList><comment ref='A1'><text>{Forms("<t>no</t>")}<t>yes</t></text></comment></commentList>");
        var file = Make.Workbook("<sheetData><row><c t='s'><v>0</v></c></row></sheetData>", shared: Forms(Item("choice"), Item("fallback")) + Forms(Item("lost")),
            styles: Forms(Style(9), Style(10)) + Forms(Style(9)), links: "r9 connections connections.xml",
            more: [("xl/connections.xml", Make.Sheet("connections", Forms("<connection name='a' url='b'/>"))),
                ("xl/worksheets/_rels/sheet1.xml.rels", Make.Links("r1 comments ../comments1.xml")), ("xl/comments1.xml", comments)]);
        Assert.Equal(["UnknownForm urn:x", "UnknownForm urn:x", "formats 0.00%", "Sheet 0 一", "row 1 0 1:Text0 f0 'fallback' = ~",
            "Comments 0 一", "UnknownForm urn:x", "p0.0.0 <Reference:A1>yes", "Sheet 2 二", "UnknownForm urn:x"], Content(file, "Workbook"));
    }

    [Fact]
    public void An_element_in_a_text_of_any_part_is_refused()
    {
        Assert.Contains("refused Damaged", Blocks.Of(Make.Workbook("<sheetData/>", "<si><t>a<x/></t></si>")));
        Assert.Contains("refused Damaged", Blocks.Of(WithComments("", "<commentList><comment ref='A1'><text><t><x xmlns='urn:x'/></t></text></comment></commentList>")));
        Assert.Contains("refused Damaged", Blocks.Of(Make.Workbook("<sheetData/>", names: "<definedName name='n'>a<x xmlns='urn:x'/></definedName>")));
        Assert.Contains("refused Damaged", Blocks.Of(Make.Workbook("<sheetData/>", names: "<definedName name='n'><definedName name='m'/></definedName>")));
        // An AlternateContent is an element like any other.
        var forms = Forms("2");
        Assert.Contains("refused Damaged", Blocks.Of(Row($"<c><v>1{forms}</v></c>")));
        Assert.Contains("refused Damaged", Blocks.Of(Row($"<c><f>A{forms}</f></c>")));
        Assert.Contains("refused Damaged", Blocks.Of(Row($"<c t='inlineStr'><is><t>a{forms}</t></is></c>")));
        Assert.Contains("refused Damaged", Blocks.Of(Make.Workbook("<sheetData/>", $"<si><t>a{forms}</t></si>")));
        Assert.Contains("refused Damaged", Blocks.Of(WithComments("", $"<commentList><comment ref='A1'><text><t>a{forms}</t></text></comment></commentList>")));
        Assert.Contains("refused Damaged", Blocks.Of(Make.Workbook("<sheetData/>", names: $"<definedName name='n'>a{forms}</definedName>")));
        // The same comment without the element is read.
        Assert.Equal("end 1 None", Blocks.Of(WithComments("", "<commentList><comment ref='A1'><text><t></t></text></comment></commentList>"))[^1]);
        Assert.Equal("end 1 None", Blocks.Of(WithComments("", "<commentList><comment ref='A1'><text><t>a</t></text></comment></commentList>"))[^1]);
    }

    [Fact]
    public void Elements_in_a_text_that_is_passed_over_are_only_noted()
    {
        Assert.Equal(["formats General", "Sheet 0 一", "UnknownForm urn:x", "Sheet 2 二"],
            Content(Make.Workbook($"<sheetData>{Forms("<row><c><f><x/></f><v><x/></v></c><c t='inlineStr'><is><t><x/></t></is></c></row>")}</sheetData>"), "Workbook"));
    }

    /// <summary>A workbook whose sheet has these cells in its first row.</summary>
    private static byte[] Row(string cells) => Make.Workbook($"<sheetData><row>{cells}</row></sheetData>");

    [Theory]
    [InlineData("<c><f t='shared' si='0'>Y</f></c>", "<c><f>Y</f></c>")]
    [InlineData("<c><f t='shared' ref='A1' si='0'>X</f></c><c><f t='shared' ref='B1' si='0'>Y</f></c>", "<c><f t='shared' ref='A1' si='0'>X</f></c><c><f>Y</f></c>")]
    [InlineData("<c><f t='shared' ref='A1' si='0'>X</f></c><c><f t='shared' si='0'>Y</f></c>", "<c><f t='shared' ref='A1' si='0'>X</f></c><c><f>Y</f></c>")]
    public void A_shared_formula_with_its_own_text_is_not_like_a_plain_one(string one, string other) => Differ(Row(one), Row(other));

    [Fact]
    public void Notes_of_shared_formulas_with_their_own_text()
    {
        Assert.Equal(["Formula B1 t=shared from=A1", "Formula C1 t=shared ref=C1:C2 dt2D=1 aca=0 from=0", "Formula D1 t=shared from=0"],
            Sheet($"<row>{Original("A1", "X", range: "A1:D1")}<c><f t='shared' si='0'>Y</f></c><c><f aca='0' dt2D='1' ref='C1:C2' si='0' t='shared'>Z</f></c><c><f t='shared' si='0'>W</f></c></row>")
                .Where(l => l.StartsWith("Formula ")));
        // Before its original nobody can tell.
        Assert.Equal(["Formula A1 t=shared from=0"], Sheet($"<row><c><f t='shared' si='0'>Y</f></c>{Original("B1", "X", range: "A1:B1")}</row>").Where(l => l.StartsWith("Formula ")));
    }

    [Theory]
    [InlineData("<v>1</v><is/>")]
    [InlineData("<is><t/></is><v>1</v>")]
    public void A_value_beside_its_own_text_is_refused(string content) => Assert.Contains("refused Damaged", Blocks.Of(Row($"<c>{content}</c>")));

    /// <summary>The notes of kind 7 of a docx with this in its body; x and y are declared around it.</summary>
    private static string[] Noted(string body) => [.. Blocks.Of(Make.Word($"<w:sdt xmlns:x='urn:x' xmlns:y='urn:y'>{body}</w:sdt>")).Where(l => l.StartsWith("UnknownForm"))];

    private static string Alternate(string choices) => $"<mc:AlternateContent>{choices}</mc:AlternateContent>";

    private static string Choice(string requires, string content = "") => $"<mc:Choice Requires='{requires}'>{content}</mc:Choice>";

    [Fact]
    public void Each_unknown_namespace_is_noted_once_in_a_part()
    {
        Assert.Equal(["UnknownForm urn:x", "UnknownForm urn:y"], Noted(Alternate(Choice("x") + Choice("y"))));
        Assert.Equal(["UnknownForm urn:x"], Noted(Alternate(Choice("x x x") + Choice("x", "<y:a/>")) + Alternate(Choice("x", "<y:b/>"))));
        // In the order of the first time, and nothing of what the choices hold.
        Assert.Equal(["UnknownForm urn:y", "UnknownForm urn:x"], Noted(Alternate(Choice("y")) + Alternate(Choice("x y", Alternate(Choice("new"))))));
    }

    [Fact]
    public void A_choice_without_a_namespace_is_noted_with_no_name() =>
        Assert.Equal(["UnknownForm "], Noted(Alternate("<mc:Choice/>") + Alternate(Choice("")) + Alternate(Choice(" "))));

    [Fact]
    public void A_prefix_that_is_not_declared_stands_for_itself() =>
        Assert.Equal(["UnknownForm gone", "UnknownForm urn:x"], Noted(Alternate(Choice("gone")) + Alternate(Choice("gone x"))));

    [Fact]
    public void Of_a_choice_only_what_is_not_known_is_noted() =>
        Assert.Equal(["UnknownForm urn:x"], Noted(Alternate(Choice("wps x wps") + "<mc:Fallback/>")));

    [Fact]
    public void A_namespace_declared_again_is_the_same_one() =>
        Assert.Equal(["UnknownForm urn:again"], Noted(string.Concat(new[] { "a", "b", "a" }.Select(p => $"<w:sdt xmlns:{p}='urn:again'>{Alternate(Choice(p))}</w:sdt>"))
            + Alternate($"<mc:Choice xmlns:c='urn:again' Requires='c'/>")));

    [Fact]
    public void A_choice_requires_at_most_100_names()
    {
        static string Names(int count) => "  " + string.Join("   ", Enumerable.Range(0, count).Select(i => $"n{i}")) + "   ";
        Assert.Equal(Enumerable.Range(0, 100).Select(i => $"UnknownForm n{i}"), Noted(Alternate(Choice(Names(100)))));
        foreach (var count in new[] { 101, 102, 1000 })
            Assert.Contains("refused Damaged", Blocks.Of(Make.Word(Alternate(Choice(Names(count))))));
        // A choice after the one that is read is not looked at.
        Assert.Contains("end 1 None", Blocks.Of(Make.Word(Alternate(Choice("wps") + Choice(Names(101))))));
    }

    [Fact]
    public void A_long_namespace_is_noted_once_and_fast()
    {
        // As long as a text of an answer can be.
        var space = "urn:" + new string('a', Limits.TextLength - 4);
        var forms = string.Concat(Enumerable.Range(0, 200_000).Select(_ => Alternate(Choice("z"))));
        var document = Make.Word($"<w:sdt xmlns:z='{space}'>{forms}</w:sdt>");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var lines = Blocks.Of(document);
        // Loose on purpose: it is to catch no more than time that grows with the square.
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(30));
        Assert.Equal([$"UnknownForm {space}"], lines.Where(l => l.StartsWith("UnknownForm")));
        Assert.Equal("end 1 None", lines[^1]);
    }

    [Fact]
    public void An_empty_name_does_not_take_the_next_one() =>
        Assert.Contains("Name m = 1", Content(Make.Workbook("<sheetData/>", names: "<definedName name='n'/><definedName name='m'>1</definedName>"), "Workbook"));

    [Fact]
    public void What_an_unknown_form_holds_is_not_told_apart_so_it_is_always_noted()
    {
        static string P(string text) => $"<w:p><w:r><w:t>{text}</w:t></w:r></w:p>";
        static string Word(string choice, string fallback) => $"<mc:AlternateContent><mc:Choice Requires='new'>{choice}</mc:Choice>{fallback}</mc:AlternateContent>";
        foreach (var fallback in new[] { $"<mc:Fallback>{P("same")}</mc:Fallback>", "" })
            foreach (var text in new[] { "one", "two" })
                Assert.Contains("UnknownForm urn:new", Blocks.Of(Make.Word(Word(P(text), fallback))));
    }

    [Theory]
    [InlineData("<sheets><sheet name='三' sheetId='3' r:id='r1'/></sheets>")]
    [InlineData("<workbookPr date1904='1'/>")]
    [InlineData("<definedNames><definedName name='n'>1</definedName></definedNames>")]
    public void Unknown_forms_in_the_main_part_of_a_workbook_are_noted(string content) =>
        Differ(Make.Workbook("<sheetData/>"), Make.Workbook("<sheetData/>", before: Forms(content)));

    [Fact]
    public void A_known_choice_behind_an_unknown_one_is_read_and_noted()
    {
        const string choices = "<mc:Choice Requires='new'/><mc:Choice Requires='wps'><w:p><w:r><w:t>a</w:t></w:r></w:p></mc:Choice><mc:Choice Requires='new'/><mc:Fallback/>";
        Assert.Equal(["Body 0 word/document.xml", "p0.0.0 a", "UnknownForm urn:new"], Content(Make.Word($"<mc:AlternateContent>{choices}</mc:AlternateContent>"), "Word"));
        Assert.Equal(["Body 0 word/document.xml"], Content(Make.Word("<mc:AlternateContent><mc:Choice Requires='wps'/><mc:Choice Requires='new'/></mc:AlternateContent>"), "Word"));
    }

    [Theory]
    [InlineData("<mc:Fallback/><mc:Choice Requires='wps'/>")]
    [InlineData("<mc:Fallback/><mc:Choice Requires='new'/>")]
    [InlineData("<mc:Choice Requires='wps'/><mc:Fallback/><mc:Choice Requires='wps'/>")]
    [InlineData("<mc:Fallback/><mc:Fallback/>")]
    [InlineData("<mc:Choice Requires='wps'/><mc:Fallback/><mc:Fallback/>")]
    [InlineData("<mc:Choice Requires='new'/><mc:Fallback/><mc:Fallback><w:p/></mc:Fallback>")]
    public void Nothing_comes_behind_the_fallback(string choices) =>
        Assert.Contains("refused Damaged", Blocks.Of(Make.Word($"<mc:AlternateContent>{choices}</mc:AlternateContent>")));

    [Theory]
    [InlineData("<mc:AlternateContent><w:p/></mc:AlternateContent>")]
    [InlineData("<mc:AlternateContent><mc:Choice Requires='wps'/><x xmlns='urn:x'/></mc:AlternateContent>")]
    [InlineData("<mc:AlternateContent><mc:Fallback/><w:p/></mc:AlternateContent>")]
    [InlineData("<mc:AlternateContent><mc:Other/></mc:AlternateContent>")]
    [InlineData("<mc:AlternateContent><mc:AlternateContent/></mc:AlternateContent>")]
    public void Only_alternatives_stand_in_an_AlternateContent(string body) => Assert.Contains("refused Damaged", Blocks.Of(Make.Word(body)));

    [Theory]
    [InlineData("<mc:Choice Requires='wps'/>")]
    [InlineData("<mc:Fallback><w:p/></mc:Fallback>")]
    [InlineData("<mc:AlternateContent/><mc:Fallback/>")]
    [InlineData("<mc:AlternateContent><mc:Choice Requires='wps'><mc:Fallback/></mc:Choice></mc:AlternateContent>")]
    [InlineData("<mc:AlternateContent><mc:Choice Requires='wps'><w:p><mc:Choice Requires='wps'/></w:p></mc:Choice></mc:AlternateContent>")]
    public void An_alternative_stands_directly_in_an_AlternateContent(string body) => Assert.Contains("refused Damaged", Blocks.Of(Make.Word(body)));

    private const string Markup = "xmlns:mc='http://schemas.openxmlformats.org/markup-compatibility/2006'";

    /// <summary>A spreadsheet, a document and slides with this in an AlternateContent, each where it holds text.</summary>
    private static byte[][] Holding(string inside, string branches = "<mc:Fallback/>", string after = "")
    {
        var alternatives = $"<mc:AlternateContent {Markup} xmlns:x='urn:x'>{string.Format(branches, inside)}</mc:AlternateContent>";
        return
        [
            Row($"<c>{alternatives}<v>1</v></c>"),
            Make.Word($"<w:p><w:r><w:t>a{alternatives}{after}</w:t></w:r></w:p>"),
            Make.Zip(("_rels/.rels", Make.Links("r1 officeDocument ppt/presentation.xml")),
                ("ppt/presentation.xml", Make.Slide("presentation", "<p:sldIdLst><p:sldId id='256' r:id='r1'/></p:sldIdLst>")),
                ("ppt/_rels/presentation.xml.rels", Make.Links("r1 slide slides/slide1.xml")),
                ("ppt/slides/slide1.xml", Make.Slide("sld", $"<p:sp><p:txBody><a:p><a:r><a:t>a{alternatives}{after}</a:t></a:r></a:p></p:txBody></p:sp>"))),
        ];
    }

    [Theory]
    [InlineData("x", "{0}<mc:Fallback/>")]
    [InlineData("x", "<mc:Fallback/>{0}")]
    [InlineData("x", "<mc:Choice Requires='x'/>{0}<mc:Fallback/>")]
    [InlineData("<![CDATA[x]]>", "{0}<mc:Fallback/>")]
    [InlineData("<![CDATA[ ]]>", "<mc:Fallback/>{0}")]
    public void Text_directly_in_an_AlternateContent_is_refused(string text, string branches) =>
        Assert.All(Holding(text, branches), file => Assert.Contains("refused Damaged", Blocks.Of(file)));

    [Theory]
    [InlineData(" \n\t ", "{0}<mc:Fallback/>{0}")]
    [InlineData("x", "<mc:Choice Requires='x'>{0}</mc:Choice><mc:Fallback/>")]
    [InlineData("<![CDATA[x]]>", "<mc:Fallback/><!--{0}-->")]
    public void White_space_there_and_text_in_a_branch_that_is_not_read_are_accepted(string text, string branches) =>
        Assert.All(Holding(text, branches), file => Assert.Equal("end 1 None", Blocks.Of(file)[^1]));

    [Theory]
    [InlineData(" ")]
    [InlineData(" \n\t ")]
    public void White_space_directly_in_an_AlternateContent_is_no_part_of_a_text(string space) =>
        // The spreadsheet, the first, takes no element in a text at all.
        Assert.All(Holding(space, "{0}<mc:Fallback/>{0}", "b")[1..], file => Assert.Single(Blocks.Of(file), l => l.StartsWith('p') && l.EndsWith(" ab")));

    [Fact]
    public void An_AlternateContent_in_a_choice_is_read()
    {
        const string inner = "<mc:AlternateContent><mc:Choice Requires='wps'><w:p><w:r><w:t>a</w:t></w:r></w:p></mc:Choice><mc:Fallback/></mc:AlternateContent>";
        Assert.Equal(["Body 0 word/document.xml", "p0.0.0 a", "p0.0.0 b"],
            Content(Make.Word($"<mc:AlternateContent><mc:Choice Requires='wps'>{inner}<w:p><w:r><w:t>b</w:t></w:r></w:p></mc:Choice></mc:AlternateContent><mc:AlternateContent/>"), "Word"));
    }

    private const string PathNamespace = "xmlns:p='http://schemas.microsoft.com/office/spreadsheetml/2010/11/ac'";

    /// <summary>The namespace that Excel requires for the folder.</summary>
    private const string Excel = "http://schemas.microsoft.com/office/spreadsheetml/2010/11/main";

    /// <summary>A choice as Excel writes it around the folder, which is not known here either.</summary>
    private static string Kept(string content, string fallback = "", string requires = "x15") =>
        $"<mc:AlternateContent {Compatibility} xmlns:x15='{Excel}'><mc:Choice Requires='{requires}'>{content}</mc:Choice>{fallback}</mc:AlternateContent>";

    private static byte[] Moved(string content, string fallback = "", string requires = "x15") =>
        Make.Workbook("<sheetData/>", before: Kept(content, fallback, requires));

    [Fact]
    public void Only_the_folder_that_Excel_names_is_not_noted()
    {
        static string Folder(string url) => $"\n  <p:absPath url='{url}' {PathNamespace}/>\n";
        Assert.Equal(["formats General", "Sheet 0 一", "Sheet 2 二"], Content(Moved(Folder("C:\\a\\")), "Workbook"));
        Assert.Equal(Blocks.Of(Moved(Folder("C:\\a\\"))).Where(l => !l.StartsWith("part ")), Blocks.Of(Moved(Folder("D:\\b\\"))).Where(l => !l.StartsWith("part ")));
    }

    [Theory]
    [InlineData("<p:absPath url='a' {0}/><definedNames/>", "")]
    [InlineData("<p:absPath url='a' {0}/>text", "")]
    [InlineData("<p:absPath url='a' {0}>b</p:absPath>", "")]
    [InlineData("<absPath url='a'/>", "")]
    [InlineData("<p:absPath url='a' other='1' {0}/>", "")]
    [InlineData("<p:absPath p:url='a' {0}/>", "")]
    [InlineData("", "")]
    [InlineData("<p:absPath url='a' {0}/>", "<mc:Fallback/>")]
    public void Anything_beside_the_folder_is_noted(string content, string fallback) =>
        Assert.Contains($"UnknownForm {Excel}", Content(Moved(string.Format(content, PathNamespace), fallback), "Workbook"));

    [Theory]
    [InlineData("x", "urn:x")]
    [InlineData("gone", "gone")]
    [InlineData("", "")]
    public void The_folder_in_a_choice_for_something_else_is_noted(string requires, string noted) =>
        Assert.Contains($"UnknownForm {noted}", Content(Moved($"<p:absPath url='a' {PathNamespace}/>", requires: requires), "Workbook"));

    [Theory]
    [InlineData("x15", "<mc:Choice Requires='new'/>")]
    [InlineData("x15 new", "")]
    public void Another_unknown_namespace_beside_the_folder_is_noted(string requires, string other)
    {
        var lines = Content(Make.Workbook("<sheetData/>", before: $"<mc:AlternateContent {Compatibility} xmlns:x15='{Excel}' xmlns:new='urn:new'><mc:Choice Requires='{requires}'><p:absPath url='a' {PathNamespace}/></mc:Choice>{other}</mc:AlternateContent>"), "Workbook");
        Assert.Equal([$"UnknownForm {Excel}", "UnknownForm urn:new"], lines.Where(l => l.StartsWith("UnknownForm ")));
    }

    [Fact]
    public void The_folder_that_is_left_out_does_not_count_as_told()
    {
        var folder = Kept($"<p:absPath url='a' {PathNamespace}/>");
        var lines = Content(Make.Workbook("<sheetData/>", before: folder + Kept("<definedNames/>") + folder), "Workbook");
        Assert.Single(lines, $"UnknownForm {Excel}");
    }

    [Fact]
    public void The_folder_is_noted_outside_of_the_main_part_of_a_workbook() =>
        Assert.Contains($"UnknownForm {Excel}", Content(Make.Workbook($"<sheetData>{Kept($"<p:absPath url='a' {PathNamespace}/>")}</sheetData>"), "Workbook"));

    [Fact]
    public void A_picture_placed_by_percent_is_no_unknown_form()
    {
        const string position = "<wp:positionH><mc:AlternateContent><mc:Choice Requires='wp14'><wp14:pctPosHOffset>10000</wp14:pctPosHOffset></mc:Choice><mc:Fallback><wp:posOffset>5</wp:posOffset></mc:Fallback></mc:AlternateContent></wp:positionH>";
        const string drawing = "<w:drawing xmlns:wp='http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing' xmlns:wp14='http://schemas.microsoft.com/office/word/2010/wordprocessingDrawing'><wp:anchor>" + position + "</wp:anchor></w:drawing>";
        Assert.Equal(["Body 0 word/document.xml", "p0.0.0 ab"], Content(Make.Word($"<w:p><w:r><w:t>a</w:t></w:r><w:r>{drawing}</w:r><w:r><w:t>b</w:t></w:r></w:p>"), "Word"));
    }

    [Theory]
    [InlineData("http://schemas.microsoft.com/office/powerpoint/2010/main")]
    [InlineData("http://schemas.microsoft.com/office/powerpoint/2012/main")]
    public void A_newer_transition_of_slides_is_no_unknown_form(string space)
    {
        var transition = $"<mc:AlternateContent xmlns:mc='http://schemas.openxmlformats.org/markup-compatibility/2006' xmlns:x='{space}'><mc:Choice Requires='x'><p:transition><x:new/></p:transition></mc:Choice><mc:Fallback><p:transition/></mc:Fallback></mc:AlternateContent>";
        var file = Make.Zip(("_rels/.rels", Make.Links("r1 officeDocument ppt/presentation.xml")),
            ("ppt/presentation.xml", Make.Slide("presentation", "<p:sldIdLst><p:sldId id='256' r:id='r1'/></p:sldIdLst>")),
            ("ppt/_rels/presentation.xml.rels", Make.Links("r1 slide slides/slide1.xml")), ("ppt/slides/slide1.xml", Make.Slide("sld", transition)));
        Assert.Equal(["Slide 0 1"], Content(file, "Slides"));
    }

    [Theory]
    [InlineData("<sheetData/><cols><col min='1' max='1' hidden='1'/></cols>")]
    [InlineData("<sheetData><row r='1'><c r='A1'><v>1</v></c></row></sheetData><cols><col min='1' max='1' hidden='1'/></cols>")]
    [InlineData("<cols/><sheetData/><cols/>")]
    public void Columns_behind_the_cells_are_refused(string sheet) => Assert.Contains("refused Damaged", Blocks.Of(Make.Workbook(sheet)));

    [Fact]
    public void Forms_in_the_styles_of_a_document()
    {
        static string Style(int level) => $"<w:style w:styleId='H'><w:pPr><w:outlineLvl w:val='{level}'/></w:pPr></w:style>";
        var styles = $"<mc:AlternateContent><mc:Choice Requires='new'>{Style(0)}</mc:Choice><mc:Fallback>{Style(1)}</mc:Fallback></mc:AlternateContent>";
        Assert.Equal(["UnknownForm urn:new", "Body 0 word/document.xml", "p2.0.0 a"], Styled("<w:p><w:pPr><w:pStyle w:val='H'/></w:pPr><w:r><w:t>a</w:t></w:r></w:p>", styles));
    }

    [Fact]
    public void Forms_in_the_order_and_the_comments_of_slides()
    {
        static string Id(int number) => $"<p:sldId id='{255 + number}' r:id='r{number}'/>";
        static string Comment(string text) => $"<p:cm><p:text>{text}</p:text></p:cm>";
        var file = Make.Zip(("_rels/.rels", Make.Links("r1 officeDocument ppt/presentation.xml")),
            ("ppt/presentation.xml", Make.Slide("presentation", $"<p:sldIdLst>{Forms(Id(1), Id(2))}</p:sldIdLst>")),
            ("ppt/_rels/presentation.xml.rels", Make.Links("r1 slide slides/slide1.xml", "r2 slide slides/slide2.xml")),
            ("ppt/slides/slide1.xml", Make.Slide("sld", "")), ("ppt/slides/slide2.xml", Make.Slide("sld", "")),
            ("ppt/slides/_rels/slide2.xml.rels", Make.Links("r1 comments ../comments/c1.xml")),
            ("ppt/comments/c1.xml", Make.Slide("cmLst", Forms(Comment("choice"), Comment("fallback")))));
        Assert.Equal(["UnknownForm urn:x", "Slide 0 1", "Comments 0 1", "p0.0.0 fallback", "UnknownForm urn:x"], Content(file, "Slides"));
    }

    [Theory]
    [InlineData("<t>x</t><si><t>a</t></si>", "")]
    [InlineData("<si><t>a</t></si><t/>", "")]
    [InlineData("<si><si><t>a</t></si></si>", "")]
    [InlineData("", "<commentList><t>x</t><comment ref='A1'><text><t>a</t></text></comment></commentList>")]
    [InlineData("", "<commentList><comment ref='A1'><text/></comment><t>x</t></commentList>")]
    [InlineData("", "<commentList><comment ref='A1'><comment ref='B1'/></comment></commentList>")]
    public void Texts_outside_of_their_item_are_refused(string shared, string comments) => Assert.Contains("refused Damaged", Blocks.Of(WithComments(shared, comments)));

    [Theory]
    [InlineData("<si><t>a</t></si>", "")]
    [InlineData("", "<commentList><comment ref='A1'><text><t>a</t></text></comment></commentList>")]
    [InlineData("", "<commentList><comment ref='A1'><text/></comment></commentList>")]
    public void Texts_inside_of_their_item_are_read(string shared, string comments) => Assert.Equal("end 1 None", Blocks.Of(WithComments(shared, comments))[^1]);

    [Theory]
    [InlineData("<v>1</v>")]
    [InlineData("<v/>")]
    [InlineData("<f>A1</f>")]
    [InlineData("<f t='shared' si='0'/>")]
    [InlineData("<t>x</t>")]
    [InlineData("<t/>")]
    [InlineData("<is><t>x</t></is>")]
    [InlineData("<is/>")]
    public void Content_of_a_cell_outside_of_a_cell_is_refused(string content)
    {
        Assert.Contains("refused Damaged", Blocks.Of(Make.Workbook($"<sheetData><row><c/>{content}</row></sheetData>")));
        Assert.Contains("refused Damaged", Blocks.Of(Make.Workbook($"<sheetData/>{content}")));
    }

    private const string Other = "xmlns:x='urn:x'";

    [Theory]
    [InlineData($"<sheetData><x:a {Other}><row/></x:a></sheetData>", "")]
    [InlineData($"<sheetData><row><x:a {Other}><c/></x:a></row></sheetData>", "")]
    [InlineData($"<sheetData><row><c><x:a {Other}><v>1</v></x:a></c></row></sheetData>", "")]
    [InlineData($"<sheetData><row><c><x:a {Other}><f>A1</f></x:a></c></row></sheetData>", "")]
    [InlineData($"<sheetData><row><c t='inlineStr'><x:a {Other}><is><t>a</t></is></x:a></c></row></sheetData>", "")]
    [InlineData($"<sheetData><row><c t='inlineStr'><is><x:a {Other}><t>a</t></x:a></is></c></row></sheetData>", "")]
    [InlineData($"<sheetData><row><c t='inlineStr'><is><r><x:a {Other}><t>a</t></x:a></r></is></c></row></sheetData>", "")]
    [InlineData($"<sheetData><row><c t='inlineStr'><is><x:a {Other}><r/></x:a></is></c></row></sheetData>", "")]
    [InlineData($"<sheetData><row><c t='inlineStr'><is><r/><x:r {Other}><t>a</t></x:r></is></c></row></sheetData>", "")]
    [InlineData("<sheetData/>", $"<si><x:a {Other}><t>a</t></x:a></si>")]
    [InlineData("<sheetData/>", $"<si><x:a {Other}><r><t>a</t></r></x:a></si>")]
    [InlineData("<sheetData><row><c><x><v>1</v></x></c></row></sheetData>", "")]
    [InlineData("<sheetData/><row/>", "")]
    [InlineData("<x><sheetData><row/></sheetData></x>", "")]
    [InlineData($"<x:a {Other}><row/></x:a>", "")]
    [InlineData($"<cols><x:a {Other}><col min='1' max='1' hidden='1'/></x:a></cols><sheetData/>", "")]
    [InlineData($"<x:a {Other}><col min='1' max='1' hidden='1'/></x:a><sheetData/>", "")]
    [InlineData($"<sheetData/><mergeCells><x:a {Other}><mergeCell ref='A1:B1'/></x:a></mergeCells>", "")]
    [InlineData($"<sheetData/><x:a {Other}><mergeCell ref='A1:B1'/></x:a>", "")]
    public void Content_that_something_else_wraps_is_refused(string sheet, string shared) => Assert.Contains("refused Damaged", Blocks.Of(Make.Workbook(sheet, shared)));

    [Theory]
    [InlineData($"<x:a {Other}><text><t>a</t></text></x:a>")]
    [InlineData($"<text><x:a {Other}><t>a</t></x:a></text>")]
    [InlineData($"<text><x:a {Other}><r><t>a</t></r></x:a></text>")]
    [InlineData($"<text><r><x:a {Other}><t>a</t></x:a></r></text>")]
    [InlineData("<t>a</t>")]
    [InlineData("<r/>")]
    [InlineData("<text/><t>a</t>")]
    [InlineData("<text><t>a</t></text><text><t>b</t></text>")]
    [InlineData("<text/><text><t>b</t></text>")]
    [InlineData("<text><t>a</t></text><text/>")]
    [InlineData($"<text><t>a</t></text><mc:AlternateContent {Markup}><mc:Fallback><text/></mc:Fallback></mc:AlternateContent>")]
    public void Content_of_a_comment_that_something_else_wraps_is_refused(string content) =>
        Assert.Contains("refused Damaged", Blocks.Of(WithComments("", $"<commentList><comment ref='A1'>{content}</comment></commentList>")));

    [Fact]
    public void One_of_two_texts_in_alternatives_is_read()
    {
        var comment = $"<commentList><comment ref='A1'>{Forms("<text><t>no</t></text>", "<text><t>yes</t></text>")}</comment><comment ref='B1'><text><t>b</t></text></comment></commentList>";
        var lines = Blocks.Of(WithComments("", comment));
        Assert.Contains("p0.0.0 <Reference:A1>yes", lines);
        Assert.Contains("p0.0.0 <Reference:B1>b", lines);
        Assert.Equal("end 1 None", lines[^1]);
    }

    [Fact]
    public void A_comment_in_alternatives_keeps_its_place()
    {
        const string open = $"<mc:AlternateContent {Markup}><mc:Fallback>", close = "</mc:Fallback></mc:AlternateContent>";
        foreach (var (before, after) in new[] { ("", ""), (open, close), (open + open, close + close) })
        {
            var text = $"{before}<text>{before}<r>{before}<t>a</t>{after}</r>{after}<r><t>b</t></r></text>{after}";
            var lines = Blocks.Of(WithComments("", $"{before}<commentList>{before}<comment ref='A1'>{text}</comment>{after}</commentList>{after}"));
            Assert.Contains("p0.0.0 <Reference:A1>ab", lines);
            Assert.Equal("end 1 None", lines[^1]);
        }
    }

    [Theory]
    [InlineData($"<x:a {Other}><si><t>a</t></si></x:a>", "", "", "")]
    [InlineData("", $"<x:a {Other}><cellXfs><xf/></cellXfs></x:a>", "", "")]
    [InlineData("", $"<cellXfs><x:a {Other}><xf/></x:a></cellXfs>", "", "")]
    [InlineData("", $"<x:a {Other}><numFmts><numFmt numFmtId='170' formatCode='0'/></numFmts></x:a>", "", "")]
    [InlineData("", $"<numFmts><x:a {Other}><numFmt numFmtId='170' formatCode='0'/></x:a></numFmts>", "", "")]
    [InlineData("", "", "", $"<x:a {Other}><definedName name='n'>1</definedName></x:a>")]
    [InlineData("", "", $"<x:a {Other}><sheet name='三' r:id='r1'/></x:a>", "")]
    [InlineData("", "", $"<x:a {Other}><definedName name='n'>1</definedName></x:a>", "")]
    [InlineData("", "", $"<x:a {Other}><workbookPr date1904='1'/></x:a>", "")]
    public void Parts_of_a_workbook_that_something_else_wraps_are_refused(string shared, string styles, string before, string names) =>
        Assert.Contains("refused Damaged", Blocks.Of(Make.Workbook("<sheetData/>", shared, styles, names: names, before: before)));

    [Theory]
    [InlineData($"<commentList><x:a {Other}><comment ref='A1'/></x:a></commentList>")]
    [InlineData($"<x:a {Other}><comment ref='A1'/></x:a>")]
    public void A_wrapped_comment_is_refused(string comments) => Assert.Contains("refused Damaged", Blocks.Of(WithComments("", comments)));

    [Theory]
    [InlineData("shared")]
    [InlineData("inline")]
    [InlineData("comment")]
    public void Help_for_reading_aloud_stands_in_the_item_itself(string place)
    {
        const string help = "<rPh sb='0' eb='1'><t>help</t></rPh>";
        const string moved = $"<mc:AlternateContent {Compatibility}><mc:Choice Requires='x'/><mc:Fallback>{help}</mc:Fallback></mc:AlternateContent>";
        foreach (var content in (string[])["<t>a</t>" + help, "<t>a</t>" + moved, "<r><t>a</t></r>" + help])
        {
            var lines = Blocks.Of(In(place, content));
            Assert.Equal("end 1 None", lines[^1]);
            Assert.DoesNotContain(lines, l => l.Contains("help"));
        }
        // Anywhere else what is in it would be left out without a word.
        Assert.Contains("refused Damaged", Blocks.Of(In(place, $"<r><t>a</t>{help}</r>")));
    }

    /// <summary>A workbook with <paramref name="content"/> in one of the places of which a part has only so many.</summary>
    private static byte[] In(string place, string content) => place switch
    {
        "workbook" => Make.Workbook("<sheetData/>", before: content),
        "styles" => Make.Workbook("<sheetData/>", styles: content),
        "sheet" => Make.Workbook(content),
        "comments" => WithComments("", content),
        "shared" => Make.Workbook("<sheetData/>", $"<si>{content}</si>"),
        "inline" => Row($"<c t='inlineStr'><is>{content}</is></c>"),
        _ => WithComments("", $"<commentList><comment ref='A1'><text>{content}</text></comment></commentList>"),
    };

    [Theory]
    // Each time beside the one that the part has anyway.
    [InlineData("workbook", "<workbookPr date1904='1'/>")]
    [InlineData("workbook", "<workbookPr/>")]
    [InlineData("workbook", "<sheets/>")]
    [InlineData("workbook", "<definedNames/>")]
    [InlineData("styles", "<numFmts/><numFmts/>")]
    [InlineData("styles", "<cellXfs><xf numFmtId='0'/></cellXfs><cellXfs/>")]
    [InlineData("styles", "<numFmts><numFmt numFmtId='170' formatCode='0'/><numFmt numFmtId='170' formatCode='0.0'/></numFmts>")]
    [InlineData("styles", "<numFmts><numFmt numFmtId='170' formatCode='0'/><numFmt numFmtId='0170' formatCode='0.0'/></numFmts>")]
    [InlineData("sheet", "<sheetData/><sheetData/>")]
    [InlineData("sheet", "<sheetData><row><c><v>1</v></c></row></sheetData><sheetData/>")]
    [InlineData("sheet", "<sheetData/><mergeCells/><mergeCells/>")]
    [InlineData("comments", "<commentList/><commentList/>")]
    [InlineData("shared", "<t>a</t><t>b</t>")]
    [InlineData("shared", "<t/><t>b</t>")]
    [InlineData("shared", "<r><t>a</t><t>b</t></r>")]
    [InlineData("inline", "<t>a</t><t>b</t>")]
    [InlineData("inline", "<r><t>a</t><t/></r>")]
    [InlineData("comment", "<t>a</t><t>b</t>")]
    [InlineData("comment", "<r><t>a</t><t>b</t></r>")]
    public void A_second_one_of_what_there_is_only_one_of_is_refused(string place, string content) =>
        Assert.Contains("refused Damaged", Blocks.Of(In(place, content)));

    [Theory]
    [InlineData("styles", "<numFmts><numFmt numFmtId='170' formatCode='0'/><numFmt numFmtId='171' formatCode='0'/></numFmts><cellXfs><xf numFmtId='170'/><xf numFmtId='170'/></cellXfs>")]
    [InlineData("styles", "<numFmts><numFmt numFmtId='170' formatCode='0'/><numFmt numFmtId='170' formatCode='0'/></numFmts>")]
    [InlineData("sheet", "<cols><col min='1' max='1'/></cols><cols><col min='2' max='2'/></cols><sheetData/>")]
    [InlineData("shared", "<t>a</t><r><t>b</t></r><r><t>c</t></r><rPh><t>d</t></rPh><rPh><t>e</t></rPh>")]
    [InlineData("comment", "<r><t>a</t></r><r><t>b</t></r><t>c</t>")]
    public void What_there_may_be_several_of_is_read(string place, string content) =>
        Assert.Equal("end 1 None", Blocks.Of(In(place, content))[^1]);

    [Theory]
    [InlineData("styles", "<numFmts/>")]
    [InlineData("styles", "<cellXfs/>")]
    [InlineData("sheet", "<sheetData/>")]
    [InlineData("sheet", "<mergeCells/>")]
    [InlineData("comments", "<commentList/>")]
    [InlineData("shared", "<t>a</t>")]
    [InlineData("comment", "<r><t>a</t></r>")]
    public void One_in_each_of_two_alternatives_is_one(string place, string content) =>
        Assert.Equal("end 1 None", Blocks.Of(In(place, Forms(content, content)))[^1]);

    /// <summary>A workbook or Word document with one more link to a part of a kind that it has at most once.</summary>
    private static byte[] LinkedTwice(string document, string kind, string target)
    {
        static string Body(string content) => Make.WordPart("document", $"<w:body>{content}</w:body>");
        const string text = "<w:r><w:t>in</w:t></w:r>";
        if (kind == "officeDocument")
            return Make.Zip(("_rels/.rels", Make.Links("r1 officeDocument word/document.xml", $"r2 officeDocument word/{target}")),
                ("word/document.xml", Body($"<w:p>{text}</w:p>")), ("word/other.xml", Body("<w:p/>")));
        if (kind == "connections")
            return Make.Workbook("<sheetData/>", links: $"r9 connections connections.xml;r10 connections {target}",
                more: [("xl/connections.xml", Make.Sheet("connections", "<connection name='a'><webPr url='b'/></connection>")), ("xl/other.xml", Make.Sheet("connections", ""))]);
        if (document == "workbook")
        {
            return Make.Workbook("<sheetData><row><c t='s'><v>0</v></c></row></sheetData>", "<si><t>shared</t></si>", "<cellXfs><xf numFmtId='10'/></cellXfs>",
                links: $"r9 {kind} {target}", more: [("xl/other.xml", Make.Sheet(kind == "styles" ? "styleSheet" : "sst", ""))]);
        }
        return Make.Word($"<w:p><w:pPr><w:pStyle w:val='H'/></w:pPr>{text}</w:p>",
            ("word/styles.xml", Make.WordPart("styles", "<w:style w:styleId='H'><w:pPr><w:outlineLvl w:val='0'/></w:pPr></w:style>")),
            ("word/other.xml", Make.WordPart("styles", "")), ("word/_rels/document.xml.rels", Make.Links("r1 styles styles.xml", $"r2 {kind} {target}")));
    }

    [Theory]
    [InlineData("workbook", "styles")]
    [InlineData("workbook", "sharedStrings")]
    [InlineData("word", "styles")]
    [InlineData("workbook", "connections")]
    [InlineData("word", "officeDocument")]
    public void Two_parts_of_a_kind_that_there_is_one_of_are_refused(string document, string kind) =>
        Assert.Contains("refused Damaged", Blocks.Of(LinkedTwice(document, kind, "other.xml")));

    [Theory]
    [InlineData("workbook", "styles", "styles.xml", "formats 0.00%")]
    [InlineData("workbook", "styles", "Styles.xml", "formats 0.00%")]
    [InlineData("workbook", "sharedStrings", "./sharedStrings.xml", "row 1 0 1:Text0 f0 'shared' = ~")]
    [InlineData("word", "styles", "styles.xml", "p1.0.0 in")]
    [InlineData("workbook", "connections", "connections.xml", "Outside a, url: b")]
    [InlineData("word", "officeDocument", "document.xml", "p0.0.0 in")]
    public void Two_links_to_one_part_are_one(string document, string kind, string target, string expected)
    {
        var lines = Blocks.Of(LinkedTwice(document, kind, target));
        Assert.Equal("end 1 None", lines[^1]);
        Assert.Contains(expected, lines);
    }

    private static string Style(string id, string content = "") => $"<w:style {id}>{content}</w:style>";

    private const string Named = "w:styleId='a'", Heading = "<w:pPr><w:outlineLvl w:val='0'/></w:pPr>", Vanish = "<w:rPr><w:vanish/></w:rPr>";

    private static List<string> WithStyles(string styles, string body = "<w:p/>") =>
        Blocks.Of(Make.Word(body, ("word/styles.xml", Make.WordPart("styles", styles)), ("word/_rels/document.xml.rels", Make.Links("r1 styles styles.xml"))));

    [Theory]
    [InlineData(Heading, "<w:pPr><w:outlineLvl w:val='1'/></w:pPr>")]
    [InlineData(Heading, "")]
    [InlineData(Vanish, "<w:rPr><w:vanish w:val='0'/></w:rPr>")]
    [InlineData("<w:basedOn w:val='b'/>", "<w:basedOn w:val='c'/>")]
    public void Two_styles_of_one_id_that_say_different_things_are_refused(string one, string other) =>
        Assert.Contains("refused Damaged", WithStyles(Style(Named, one) + Style(Named, other)));

    [Fact]
    public void A_style_without_content_is_one_that_says_nothing() =>
        Assert.Contains("refused Damaged", WithStyles($"<w:style {Named}/>" + Style(Named, Vanish)));

    [Theory]
    [InlineData(Named, Heading, Named, Heading + "<w:name w:val='x'/>", "p1.0.0 styled")]
    [InlineData(Named, "", Named, "<w:name w:val='x'/>", "p0.0.0 styled")]
    [InlineData("", Heading, "", Vanish, "p0.0.0 styled")]
    [InlineData("w:styleId=''", Heading, "w:styleId=''", Vanish, "p0.0.0 styled")]
    public void Styles_that_read_one_way_are_read(string id, string one, string otherId, string other, string expected)
    {
        var styles = Style(id, one) + Style(otherId, other) + $"<w:style {Named.Replace('a', 'z')}/><w:style {Named.Replace('a', 'z')}/><w:style/>";
        var lines = WithStyles(styles, "<w:p><w:pPr><w:pStyle w:val='a'/></w:pPr><w:r><w:t>styled</w:t></w:r></w:p>");
        Assert.Equal("end 1 None", lines[^1]);
        Assert.Contains(expected, lines);
    }

    [Fact]
    public void A_format_outside_of_the_list_is_not_one_of_the_cells()
    {
        static string Format(string code) => $"<numFmt numFmtId='170' formatCode='{code}'/>";
        var styles = $"<numFmts>{Format("yyyy")}</numFmts><cellXfs><xf numFmtId='170'/></cellXfs><dxfs><dxf>{Format("0.00")}</dxf></dxfs>"
            + $"<extLst><ext uri='u'><x14:dxfs xmlns:x14='http://schemas.microsoft.com/office/spreadsheetml/2009/9/main'><x14:dxf>{Format("0%")}</x14:dxf></x14:dxfs></ext></extLst>";
        Assert.Contains("formats yyyy", Content(Make.Workbook("<sheetData/>", styles: styles), "Workbook"));
    }

    [Theory]
    [InlineData("{0}<sheetData><row><c><v>1</v></c></row></sheetData>{1}")]
    [InlineData("<sheetData>{0}<row><c><v>1</v></c></row>{1}</sheetData>")]
    [InlineData("<sheetData><row>{0}<c><v>1</v></c>{1}</row></sheetData>")]
    [InlineData("<sheetData><row><c>{0}<v>1</v>{1}</c></row></sheetData>")]
    public void Content_in_alternatives_keeps_its_place(string sheet)
    {
        const string open = $"<mc:AlternateContent {Markup}><mc:Fallback>", close = "</mc:Fallback></mc:AlternateContent>";
        foreach (var (before, after) in new[] { (open, close), (open + open, close + close) })
            Assert.Equal(["formats General", "Sheet 0 一", "row 1 0 1:Number0 f0 '1' = ~", "Sheet 2 二"], Content(Make.Workbook(string.Format(sheet, before, after)), "Workbook"));
    }

    [Fact]
    public void Texts_in_alternatives_keep_their_place()
    {
        const string open = $"<mc:AlternateContent {Markup}><mc:Fallback>", close = "</mc:Fallback></mc:AlternateContent>";
        var item = $"{open}<r>{open}<t>a</t>{close}</r>{close}<r><t>b</t></r>{open}<t>c</t>{close}";
        Assert.Equal(["row 1 0 1:Text0 f0 'abc' = ~ | 2:Text0 f0 'abc' = ~"],
            Content(Make.Workbook($"<sheetData><row><c t='s'><v>0</v></c><c t='inlineStr'><is>{item}</is></c></row></sheetData>", $"{open}<si>{item}</si>{close}"), "Workbook").Where(l => l.StartsWith("row ")));
    }

    [Fact]
    public void A_sheet_with_extensions_is_read()
    {
        const string extensions = "<extLst><ext uri='u' xmlns:x14='http://schemas.microsoft.com/office/spreadsheetml/2009/9/main' xmlns:xm='http://schemas.microsoft.com/office/excel/2006/main'>"
            + "<x14:conditionalFormattings><x14:conditionalFormatting><x14:cfRule><xm:f>A1</xm:f></x14:cfRule><xm:sqref>A1</xm:sqref></x14:conditionalFormatting></x14:conditionalFormattings>"
            + "<x14:sparklineGroups><x14:sparklineGroup><x14:sparklines><x14:sparkline><xm:f>A1</xm:f><xm:sqref>B1</xm:sqref></x14:sparkline></x14:sparklines></x14:sparklineGroup></x14:sparklineGroups></ext></extLst>";
        Assert.Equal(["formats General", "Sheet 0 一", "row 1 0 1:Number0 f0 '1' = ~", "Sheet 2 二"],
            Content(Make.Workbook($"<sheetData><row><c><v>1</v>{extensions}</c>{extensions}</row>{extensions}</sheetData>{extensions}"), "Workbook"));
    }

    [Theory]
    [InlineData("<is><v>1</v></is>")]
    [InlineData("<is><r><f>A1</f></r></is>")]
    public void A_value_or_formula_inside_of_the_own_text_is_refused(string content) =>
        Assert.Contains("refused Damaged", Blocks.Of(Row($"<c t='inlineStr'>{content}</c>")));

    [Fact]
    public void A_formula_after_the_own_text_is_read() =>
        Assert.Equal(["row 1 0 1:Text0 f0 'a' =A1 ~"], Sheet("<row><c t='inlineStr'><is><t>a</t></is><f>A1</f></c></row>"));

    [Fact]
    public void The_id_of_a_shared_formula_is_a_number()
    {
        static string Claim(string place, string id, string? range = null) => $"<c r='{place}'><f t='shared' ref='{range ?? place}' si='{id}'>X</f></c>";
        // One id, however it is written: the second claim is noted and the user after it knows nothing.
        Assert.Equal(["Formula B1 t=shared ref=B1 from=0", "row 1 0 1:Empty0 f0 '' =X ~ | 2:Empty0 f0 '' =X ~ | 3:Empty2 f0 '' = ~ <?"],
            Sheet($"<row>{Claim("A1", "0", "A1:C1")}{Claim("B1", "00")}<c><f t='shared' si='0'/></c></row>"));
        Assert.Equal(["row 1 0 1:Empty0 f0 '' =X ~ | 2:Empty2 f0 '' =X ~ <A1"],
            Sheet($"<row>{Claim("A1", " &#9;4294967295&#13;&#10;", "A1:B1")}<c><f t='shared' si='4294967295'/></c></row>"));
        // Without one nothing is known, also with a range.
        Assert.Equal(["row 1 0 1:Empty2 f0 '' = ~ <? | 2:Empty2 f0 '' = ~ <?"], Sheet("<row><c><f t='shared' ref='A1'/></c><c><f t='shared'/></c></row>"));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("a")]
    [InlineData("-1")]
    [InlineData("+1")]
    [InlineData("1.0")]
    [InlineData("1 2")]
    [InlineData("&#160;1")]
    [InlineData("4294967296")]
    public void An_id_that_is_no_number_is_refused(string id) => Assert.Contains("refused Damaged", Blocks.Of(Row($"<c><f t='shared' si='{id}'/></c>")));

    [Fact]
    public void A_cell_before_a_second_claim_keeps_its_place() =>
        Assert.Equal(["row 1 0 1:Number0 f0 '1' =X ~ | 2:Number2 f0 '1' =X ~ <A1", "Formula A2 t=shared ref=A2 from=0", "row 2 0 1:Number0 f0 '1' =Y ~"],
            Sheet($"<row>{Original("A1", "X", range: "A1:B2")}{User("B1")}</row><row>{Original("A2", "Y")}</row>"));

    [Fact]
    public void Rich_texts_in_all_three_places()
    {
        const string rich = "<r><rPr><b/></rPr><t>a</t></r><r><t>b</t></r><rPh sb='0' eb='1'><t>help</t></rPh>";
        var lines = Blocks.Of(WithComments($"<si>{rich}</si>", $"<commentList><comment ref='A1'><text>{rich}</text></comment></commentList>",
            $"<row><c t='s'><v>0</v></c><c t='inlineStr'><is>{rich}</is></c></row>"));
        Assert.Contains("row 1 0 1:Text0 f0 'ab' = ~ | 2:Text0 f0 'ab' = ~", lines);
        Assert.Contains("p0.0.0 <Reference:A1>ab", lines);
        Assert.Equal("end 1 None", lines[^1]);
    }

    private static byte[] WithComments(string shared, string comments, string rows = "") => Make.Workbook($"<sheetData>{rows}</sheetData>", shared,
        more: [("xl/worksheets/_rels/sheet1.xml.rels", Make.Links("r1 comments ../comments1.xml")), ("xl/comments1.xml", Make.Sheet("comments", comments))]);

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

    [Fact]
    public void Word_equations_outside_a_paragraph_stand_on_their_own()
    {
        var body = """
            <w:p><w:pPr><w:pStyle w:val='H'/></w:pPr><w:r><w:t>title</w:t></w:r></w:p>
            <m:oMathPara xmlns:m='http://schemas.openxmlformats.org/officeDocument/2006/math'>
              <m:oMath><m:r><m:t>x</m:t></m:r></m:oMath><m:oMath><m:r><m:t>+1</m:t></m:r></m:oMath>
            </m:oMathPara>
            <w:p><w:r><w:t>next</w:t></w:r></w:p>
            <m:oMath xmlns:m='http://schemas.openxmlformats.org/officeDocument/2006/math'><m:r><m:t>y</m:t></m:r></m:oMath>
            """;
        Assert.Equal(["Body 0 word/document.xml", "p1.0.0 <Hidden:title>", "p0.0.0 x+1", "p0.0.0 next", "p0.0.0 y"],
            Styled(body, "<w:style w:type='paragraph' w:styleId='H'><w:pPr><w:outlineLvl w:val='0'/></w:pPr><w:rPr><w:vanish/></w:rPr></w:style>"));
    }

    [Fact]
    public void Word_equations_inside_a_paragraph_leave_it_open()
    {
        var body = """
            <w:p xmlns:m='http://schemas.openxmlformats.org/officeDocument/2006/math'>
              <w:r><w:t>before</w:t></w:r>
              <m:oMathPara><m:oMath><m:r><m:t>x</m:t></m:r></m:oMath></m:oMathPara>
              <w:r><w:t>after</w:t></w:r>
            </w:p>
            """;
        Assert.Equal(["Body 0 word/document.xml", "p0.0.0 beforexafter"], Content(Make.Word(body), "Word"));
    }

    [Fact]
    public void Word_equations_at_the_end_are_subject_to_the_text_limit()
    {
        var text = new string('x', Limits.TextLength);
        var body = $"<m:oMath xmlns:m='http://schemas.openxmlformats.org/officeDocument/2006/math'><m:r><m:t>{text}y</m:t></m:r></m:oMath>";
        var lines = Blocks.Of(Make.Word(body));
        Assert.Equal("end 0 Text", lines[^1]);
        Assert.Equal("p0.0.0 " + text, lines[3]);
    }

    [Fact]
    public void Word_equations_stay_in_their_cell_or_text_box()
    {
        var body = """
            <w:tbl xmlns:m='http://schemas.openxmlformats.org/officeDocument/2006/math'>
              <w:tr><w:trPr><w:hidden/></w:trPr>
                <w:tc><w:p/><m:oMath><m:r><m:t>x</m:t></m:r></m:oMath></w:tc>
                <w:tc><w:p><w:r><w:t>next</w:t></w:r></w:p></w:tc>
              </w:tr>
            </w:tbl>
            <w:p xmlns:m='http://schemas.openxmlformats.org/officeDocument/2006/math'>
              <w:r><w:t>a</w:t><w:txbxContent><m:oMathPara><m:oMath><m:r><m:t>boxed</m:t></m:r></m:oMath></m:oMathPara></w:txbxContent></w:r>
              <m:oMath><m:r><m:t>+b</m:t></m:r></m:oMath><w:r><w:t>=c</w:t></w:r>
            </w:p>
            """;
        Assert.Equal(["Body 0 word/document.xml", "tr1 \n<Hidden:x> | <Hidden:next>", "p0.0.0 a+b=c", "TextBox 0", "p0.0.0 boxed", "Body 0 word/document.xml"],
            Content(Make.Word(body), "Word"));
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

    [Theory]
    [InlineData("<w:rPr><w:rPrChange><w:rPr><w:vanish/></w:rPr></w:rPrChange></w:rPr>", "p0.0.0 a")]
    [InlineData("<w:rPr><w:vanish/><w:rPrChange><w:rPr><w:vanish w:val='0'/></w:rPr></w:rPrChange></w:rPr>", "p0.0.0 <Hidden:a>")]
    [InlineData("<w:pPr><w:pPrChange><w:pPr><w:outlineLvl w:val='0'/></w:pPr></w:pPrChange></w:pPr>", "p0.0.0 a")]
    [InlineData("<w:pPr><w:outlineLvl w:val='0'/><w:pPrChange><w:pPr><w:outlineLvl w:val='1'/></w:pPr></w:pPrChange></w:pPr>", "p1.0.0 a")]
    [InlineData("<w:pPr><w:pPrChange><w:pPr/></w:pPrChange></w:pPr><w:rPr><w:vanish/></w:rPr>", "p0.0.0 <Hidden:a>")]
    [InlineData("<w:pPr><w:pPrChange><w:pPr/></w:pPrChange></w:pPr><w:basedOn w:val='V'/>", "p0.0.0 <Hidden:a>")]
    [InlineData("<w:rPr><w:rPrChange/><w:vanish/></w:rPr>", "p0.0.0 <Hidden:a>")]
    public void Properties_of_a_style_before_a_tracked_change_are_not_its_own(string style, string shown) => Assert.Equal(["Body 0 word/document.xml", shown],
        Styled("<w:p><w:pPr><w:pStyle w:val='T'/></w:pPr><w:r><w:t>a</w:t></w:r></w:p>",
            $"<w:style w:styleId='V'><w:rPr><w:vanish/></w:rPr></w:style><w:style w:styleId='T'>{style}</w:style>"));

    [Fact]
    public void Styles_of_one_id_may_differ_in_what_they_were_before()
    {
        static string Before(int level) => $"<w:pPr><w:pPrChange><w:pPr><w:outlineLvl w:val='{level}'/></w:pPr></w:pPrChange></w:pPr>";
        Assert.Equal("end 1 None", WithStyles(Style(Named, Before(0)) + Style(Named, Before(1)))[^1]);
    }

    private static IEnumerable<string> Styled(string body, string styles) => Content(Make.Word(body, ("word/styles.xml", Make.WordPart("styles", styles)), ("word/_rels/document.xml.rels", Make.Links("r1 styles styles.xml"))), "Word");

    [Fact]
    public void Long_texts_in_cells_are_cut()
    {
        var text = "b" + new string('a', Limits.TextLength - 1) + "z";
        var shared = Blocks.Of(Make.Workbook("<sheetData><row><c t='s'><v>0</v></c></row></sheetData>", $"<si><t>{text}</t></si>"), mode: 2);
        var own = Blocks.Of(Make.Workbook($"<sheetData><row><c t='inlineStr'><is><t>{text}</t></is></c></row></sheetData>"), mode: 2);
        foreach (var lines in new[] { shared, own })
        {
            Assert.Contains($"row 1 0 1:Text0 f0 '{text[..^1]}' = ~", lines);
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
        var ranges = string.Concat(Enumerable.Range(1, 16_384).Select(i => $"<col min='{i}' max='{i}' hidden='1'/>"));
        var row = "<row>" + string.Concat(Enumerable.Repeat("<c><v>1</v></c>", 16_000)) + "</row>";
        var sheet = Make.Workbook($"<cols>{ranges}</cols><sheetData>{string.Concat(Enumerable.Repeat(row, 50))}</sheetData>");
        var named = Make.Workbook("<sheetData/>", names: $"<definedName name='n'>{string.Concat(Enumerable.Repeat("a<![CDATA[b]]>", 200_000))}</definedName>");
        byte[] text = [.. Enumerable.Repeat((byte)0xFF, 4_000_000)];
        // Only the reading is timed, not the making of the files.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var cells = Blocks.Of(sheet, mode: 2);
        var names = Blocks.Of(named);
        var bytes = Blocks.Of(text);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), $"{clock.Elapsed}");
        // Quick because all was read, not because it was refused.
        Assert.Equal(["end 1 None", "end 1 None", "end 0 Text"], [cells[^1], names[^1], bytes[^1]]);
        Assert.Equal(50, cells.Count(l => l.StartsWith("row ")));
        Assert.Contains($"Name n = {string.Concat(Enumerable.Repeat("ab", 200_000))}", names);
    }

    private static List<string> Linked(string type, string target, params (string Name, string Content)[] more) => Blocks.Of(Make.Word("",
        [("word/_rels/document.xml.rels", $"<Relationships xmlns='http://schemas.openxmlformats.org/package/2006/relationships'><Relationship Id='r1' Type='{type}' Target='{target}'/></Relationships>"), .. more]));

    private const string OfficeType = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/", MicrosoftType = "http://schemas.microsoft.com/office/2006/relationships/";

    [Theory]
    [InlineData(OfficeType + "header", "p0.0.0 head")]
    [InlineData("urn:x/header", null)]
    [InlineData("http://example.org/relationships/header", null)]
    public void Only_a_known_type_is_a_known_kind(string type, string? read)
    {
        var lines = Linked(type, "h.xml", ("word/h.xml", Make.WordPart("hdr", "<w:p><w:r><w:t>head</w:t></w:r></w:p>")));
        Assert.Equal("end 1 None", lines[^1]);
        if (read is null) Assert.DoesNotContain("p0.0.0 head", lines);
        else Assert.Contains(read, lines);
    }

    [Theory]
    [InlineData("Type='a' Target='b'")]
    [InlineData("Id='r1' Type='a'")]
    [InlineData("Id='r1' Target='b'")]
    public void A_link_without_id_target_or_type_is_refused(string attributes) => Assert.Contains("refused Damaged",
        Blocks.Of(Make.Word("", ("word/_rels/document.xml.rels", $"<Relationships xmlns='http://schemas.openxmlformats.org/package/2006/relationships'><Relationship {attributes}/></Relationships>"))));

    [Theory]
    [InlineData("h%201.xml", "word/h 1.xml")]
    [InlineData("h%201.xml", "word/h%201.xml")]
    [InlineData("%E5%AD%97.xml", "word/字.xml")]
    public void A_target_is_found_as_it_stands_or_decoded(string target, string name)
    {
        var lines = Linked(OfficeType + "header", target, (name, Make.WordPart("hdr", "<w:p><w:r><w:t>head</w:t></w:r></w:p>")));
        Assert.Equal("end 1 None", lines[^1]);
        Assert.Contains("p0.0.0 head", lines);
    }

    [Theory]
    // Both are there.
    [InlineData("h%201.xml", "word/h 1.xml", "word/h%201.xml")]
    // Decoding would make another path, or no text.
    [InlineData("a%2Fh.xml", "word/a/h.xml", null)]
    [InlineData("%2e%2e/h.xml", "h.xml", null)]
    [InlineData("a%5Ch.xml", "word/a/h.xml", null)]
    [InlineData("h%09.xml", "word/h\t.xml", null)]
    [InlineData("h%FF.xml", "word/h\u00ff.xml", null)]
    [InlineData("h%2.xml", "word/h.xml", null)]
    public void A_target_that_could_be_two_parts_or_none_is_refused(string target, string name, string? another)
    {
        var header = Make.WordPart("hdr", "");
        Assert.Contains("refused Damaged", Linked(OfficeType + "header", target, another is null ? [(name, header)] : [(name, header), (another, header)]));
    }

    [Theory]
    [InlineData("header")]
    [InlineData("footer")]
    [InlineData("footnotes")]
    [InlineData("endnotes")]
    [InlineData("comments")]
    [InlineData("styles")]
    public void A_link_of_a_document_to_a_part_that_is_not_there_is_refused(string kind) => Assert.Contains("refused Damaged", Linked(OfficeType + kind, "gone.xml"));

    [Theory]
    [InlineData("<sheet name='a' r:id='r7'/>")]
    [InlineData("<sheet name='a'/>")]
    [InlineData("<sheet name='a' r:id='r5'/>")]
    [InlineData("<sheet name='a' r:id='r6'/>")]
    public void A_sheet_whose_part_cannot_be_found_is_refused(string sheet)
    {
        var file = Make.Zip(("_rels/.rels", Make.Links("r1 officeDocument xl/workbook.xml")), ("xl/workbook.xml", Make.Sheet("workbook", $"<sheets>{sheet}</sheets>")),
            ("xl/_rels/workbook.xml.rels", Make.Links("r5 worksheet gone.xml", "r6 chartsheet gone.xml")));
        Assert.Contains("refused Damaged", Blocks.Of(file));
    }

    [Fact]
    public void A_sheet_of_another_kind_has_no_cells()
    {
        var file = Make.Zip(("_rels/.rels", Make.Links("r1 officeDocument xl/workbook.xml")), ("xl/workbook.xml", Make.Sheet("workbook", "<sheets><sheet name='a' r:id='r1'/></sheets>")),
            ("xl/_rels/workbook.xml.rels", Make.Links("r1 chartsheet c.xml")), ("xl/c.xml", "<chartsheet/>"));
        Assert.Contains("Sheet 0 a", Content(file, "Workbook"));
    }

    [Theory]
    [InlineData("<p:sldId id='256'/>", "r1 slide slides/slide1.xml")]
    [InlineData("<p:sldId id='256' r:id='r1'/>", "r1 slide slides/gone.xml")]
    [InlineData("<p:sldId id='256' r:id='r2'/>", "r1 slide slides/slide1.xml")]
    public void A_slide_whose_part_cannot_be_found_is_refused(string id, string link) => Assert.Contains("refused Damaged", Blocks.Of(Deck(id, link, "")));

    private static byte[] Deck(string ids, string link, string slide, string? slideLinks = null, params (string, string)[] more) => Make.Zip(
        [("_rels/.rels", Make.Links("r1 officeDocument ppt/presentation.xml")), ("ppt/presentation.xml", Make.Slide("presentation", $"<p:sldIdLst>{ids}</p:sldIdLst>")),
            ("ppt/_rels/presentation.xml.rels", Make.Links(link)), ("ppt/slides/slide1.xml", Make.Slide("sld", slide)),
            .. slideLinks is null ? [] : (ReadOnlySpan<(string, string)>)[("ppt/slides/_rels/slide1.xml.rels", slideLinks)], .. more]);

    [Fact]
    public void Macros_and_objects_are_told_of_under_any_name()
    {
        string[] types = [MicrosoftType + "vbaProject", OfficeType + "oleObject", OfficeType + "package", OfficeType + "control", MicrosoftType + "activeXControlBinary", MicrosoftType + "xlMacrosheet", "urn:x/oleObject"];
        var links = string.Concat(types.Select((t, i) => $"<Relationship Id='r{i}' Type='{t}' Target='p{i}.bin'/>"))
            // The same part once more, and one that the name tells of already.
            + $"<Relationship Id='s0' Type='{OfficeType}oleObject' Target='p0.bin'/><Relationship Id='s1' Type='{OfficeType}oleObject' Target='embeddings/a.bin'/>";
        var lines = Blocks.Of(Make.Word("", [("word/_rels/document.xml.rels", $"<Relationships xmlns='http://schemas.openxmlformats.org/package/2006/relationships'>{links}</Relationships>"),
            ("word/embeddings/a.bin", ""), .. types.Select((_, i) => ($"word/p{i}.bin", ""))]));
        Assert.Equal(["Macros word/p0.bin", "Macros word/p5.bin"], lines.Where(l => l.StartsWith("Macros ")).Order());
        Assert.Equal(["Embedded word/embeddings/a.bin", "Embedded word/p1.bin", "Embedded word/p2.bin", "Embedded word/p3.bin", "Embedded word/p4.bin"],
            lines.Where(l => l.StartsWith("Embedded ")).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Only_a_link_of_a_text_is_attached_to_text()
    {
        static string Link(int id) => $"<a:hlinkClick r:id='r{id}'/>";
        var shape = $"<p:sp><p:nvSpPr><p:cNvPr id='2' name='s'>{Link(1)}</p:cNvPr></p:nvSpPr><p:txBody><a:p><a:r><a:t>a</a:t></a:r><a:br><a:rPr>{Link(2)}</a:rPr></a:br>"
            + $"<a:r><a:rPr>{Link(3)}</a:rPr><a:t>b</a:t></a:r><a:endParaRPr>{Link(4)}</a:endParaRPr></a:p><a:p><a:r><a:t>c</a:t></a:r></a:p>"
            + $"<a:p><a:fld id='1'><a:rPr>{Link(5)}</a:rPr><a:t>d</a:t></a:fld></a:p></p:txBody></p:sp>";
        var links = Make.Links([.. Enumerable.Range(1, 5).Select(i => $"r{i} hyperlink https://example.org/{i}")]);
        Assert.Equal(["p0.0.0 a\nb<LinkTarget:https://example.org/3>", "p0.0.0 c", "p0.0.0 d<LinkTarget:https://example.org/5>"],
            Content(Deck("<p:sldId id='256' r:id='r1'/>", "r1 slide slides/slide1.xml", shape, links), "Slides").Where(l => l.StartsWith("p0")));
    }

    private static List<string> Hidden(string styles, string run = "<w:r><w:t>a</w:t></w:r>", string properties = "") =>
        [.. Styled($"<w:p>{properties}{run}</w:p>", styles).Skip(1)];

    private const string AllHidden = "<w:docDefaults><w:rPrDefault><w:rPr><w:vanish/></w:rPr></w:rPrDefault></w:docDefaults>";

    private static string Default(string type, string content) => $"<w:style w:type='{type}' w:default='1' w:styleId='D{type}'>{content}</w:style>";

    [Fact]
    public void Text_is_hidden_by_what_no_style_is_named_for()
    {
        const string shown = "<w:rPr><w:vanish w:val='0'/></w:rPr>";
        Assert.Equal(["p0.0.0 <Hidden:a>"], Hidden(AllHidden));
        Assert.Equal(["p0.0.0 <Hidden:a>"], Hidden(Default("paragraph", Vanish)));
        Assert.Equal(["p0.0.0 <Hidden:a>"], Hidden(Default("character", Vanish)));
        // A style that is not there is the default one.
        Assert.Equal(["p0.0.0 <Hidden:a>"], Hidden(Default("paragraph", Vanish), properties: "<w:pPr><w:pStyle w:val='gone'/></w:pPr>"));
        // Another style of paragraphs takes its place.
        Assert.Equal(["p0.0.0 a"], Hidden(Default("paragraph", Vanish) + "<w:style w:styleId='O'/>", properties: "<w:pPr><w:pStyle w:val='O'/></w:pPr>"));
        // What is said for all holds, also against a style that says otherwise or hides as well; the text itself decides.
        Assert.Equal(["p0.0.0 <Hidden:a>"], Hidden(AllHidden + Default("paragraph", shown)));
        Assert.Equal(["p0.0.0 <Hidden:a>"], Hidden(AllHidden + Default("paragraph", Vanish)));
        Assert.Equal(["p0.0.0 <Hidden:a>"], Hidden(AllHidden + Default("character", Vanish)));
        Assert.Equal(["p0.0.0 a"], Hidden(AllHidden, "<w:r><w:rPr><w:vanish w:val='0'/></w:rPr><w:t>a</w:t></w:r>"));
        // Two styles that hide turn each other around.
        Assert.Equal(["p0.0.0 a"], Hidden(Default("paragraph", Vanish) + Default("character", Vanish)));
        // A named style of characters takes the place of the default one.
        Assert.Equal(["p0.0.0 a"], Hidden(Default("character", Vanish) + "<w:style w:type='character' w:styleId='N'/>", "<w:r><w:rPr><w:rStyle w:val='N'/></w:rPr><w:t>a</w:t></w:r>"));
        // The level comes from the default style too.
        Assert.Equal(["p1.0.0 a"], Hidden(Default("paragraph", Heading)));
    }

    [Fact]
    public void Two_default_styles_that_say_different_things_are_refused() =>
        Assert.Contains("refused Damaged", WithStyles("<w:style w:type='paragraph' w:default='1' w:styleId='a'/>" + $"<w:style w:type='paragraph' w:default='1' w:styleId='b'>{Vanish}</w:style>"));

    [Theory]
    [InlineData((byte)1)]
    [InlineData((byte)2)]
    public void All_limits_that_were_reached_are_told(byte mode)
    {
        // One shared text too long for its limit, then more bytes in one row than a block has.
        var texts = $"<si><t>{new string('a', Limits.TextLength)}</t></si>";
        var row = string.Concat(Enumerable.Repeat("<c t='s'><v>0</v></c>", 40));
        var shared = texts + string.Concat(Enumerable.Repeat(texts, (int)((mode == 1 ? Limits.ToShow : Limits.OnlyCells).SharedTexts / Limits.TextLength)));
        Assert.Equal("end 0 SharedTexts, Answer", Blocks.Of(Make.Workbook($"<sheetData><row>{row}</row></sheetData>", shared), mode)[^1]);
    }

    [Fact]
    public void More_ranges_of_hidden_columns_than_columns_are_refused()
    {
        static List<string> Ranges(int count) => Blocks.Of(Make.Workbook($"<cols>{string.Concat(Enumerable.Repeat("<col min='1' max='1' hidden='1'/>", count))}</cols><sheetData/>"));
        Assert.Equal("end 1 None", Ranges(16_384)[^1]);
        Assert.Contains("refused Damaged", Ranges(16_385));
    }

    [Theory]
    [InlineData("<v>1</v>", "'1' = ~TRUE")]
    [InlineData("<v>0</v>", "'0' = ~FALSE")]
    [InlineData("<v>2</v>", "'2' = ~")]
    [InlineData("<v>true</v>", "'true' = ~")]
    [InlineData("<v/>", "'' = ~")]
    [InlineData("<f>A1</f>", "'' =A1 ~")]
    public void Yes_or_no_is_shown_for_0_and_1_alone(string content, string cell) =>
        Assert.Equal([$"row 1 0 1:Truth0 f0 {cell}"], Sheet($"<row><c t='b'>{content}</c></row>").Select(l => l.TrimEnd()));

    [Theory]
    [InlineData("<mc:Other/>")]
    [InlineData("<mc:Other>a</mc:Other>")]
    [InlineData("<mc:AlternateContent><mc:Fallback><mc:Other/></mc:Fallback></mc:AlternateContent>")]
    public void Another_element_of_the_alternatives_is_refused(string content) => Assert.Contains("refused Damaged", Blocks.Of(Make.Word(content)));
}
