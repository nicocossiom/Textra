using System.IO.Compression;
using System.Xml.Linq;
using Textra.Engine;
using Xunit;

namespace Textra.Engine.Tests;

/// <summary>Help &amp; Manual projects: a manual exported as one and imported back keeps its topics and what they say.</summary>
public sealed class HelpAndManualProjectsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "hmp-" + Guid.NewGuid().ToString("N"));

    public HelpAndManualProjectsTests() => TestCulture.SetSpanish();

    public void Dispose()
    {
        if (!Directory.Exists(_root)) return;
        foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }

    private const string Rich = """
        ---
        id: todo
        status: review
        keywords:
          - prueba
        ---

        # Todo junto {#inicio}

        Texto con **negrita**, *cursiva*, `codigo` y la variable {{PRODUCTO}}.

        Un [enlace](01-introduccion/01-objeto.md) y otro a [un sitio](https://www.example.org).

        ![Ventana principal](images/ventana.png "width=50%")

        - Uno
        - Dos
          - Dos y medio
        - Tres

        1. Primero
        2. Segundo

        | A | B | C |
        | --- | --- | --- |
        | ancha | < | c |
        | alta | b | c |
        | ^ | b | c |

        > [!WARNING] Cuidado
        > No pulse el botón rojo.

        <!-- if: pda -->

        Solo con PDA.

        <!-- else -->

        Sin PDA.

        <!-- end if -->

        Final <!-- if not: pda -->sin PDA<!-- end if --> del texto.

        ## Sección

        <a id="ancla"></a>Punto al que se llega.

        """;

    [Fact]
    public void A_manual_exported_and_imported_back_keeps_its_topics_and_text()
    {
        var source = Path.Combine(_root, "source");
        var project = ProjectTemplate.Create(source, "Prueba", "Guía");
        var docs = Path.Combine(source, "manuals", "guia", "docs");
        File.WriteAllText(Path.Combine(docs, "03-todo.md"), Rich);
        File.WriteAllText(Path.Combine(docs, "04-oculto.md"), "---\nhidden: true\nconditions: [pda]\n---\n\n# Oculto\n\nSe enlaza desde fuera.\n");
        var yml = Path.Combine(source, "manuals", "guia", "manual.yml");
        var config = Manual.ReadConfig(project, "guia");
        config.Variables["PRODUCTO"] = "Sample";
        File.WriteAllText(yml, Yaml.Write(config));
        var manual = Project.Open(source).Load("guia");

        var hmxz = Path.Combine(_root, "hm", "guia.hmxz");
        var exported = HelpAndManual.Export(manual, hmxz);
        Assert.Equal(manual.Topics.Count, exported.Topics);
        Assert.Contains("pda", exported.Conditions);
        Assert.True(File.Exists(Path.Combine(_root, "hm", "Images", "ventana.png")));
        using (var zip = ZipFile.OpenRead(hmxz))
        {
            var names = zip.Entries.Select(e => e.FullName).ToList();
            Assert.Contains("project.hmxp", names);
            Assert.Contains("Maps/table_of_contents.xml", names);
            Assert.Contains("Topics/todo.xml", names);
            var map = XDocument.Load(zip.GetEntry("Maps/table_of_contents.xml")!.Open());
            // the hidden topic is in the project, not in the contents
            Assert.DoesNotContain(map.Descendants("topicref"), r => (string?)r.Attribute("href") == "oculto");
            Assert.Contains("Topics/oculto.xml", names);
            var topic = XDocument.Load(zip.GetEntry("Topics/todo.xml")!.Open());
            Assert.Equal("Needs Review", (string?)topic.Root!.Attribute("status"));
            Assert.Contains(topic.Descendants("conditional-text"), c => (string?)c.Attribute("type") == "IFNOT");
            Assert.Contains(topic.Descendants("td"), td => (string?)td.Attribute("colspan") == "2");
            Assert.Contains(topic.Descendants("td"), td => (string?)td.Attribute("rowspan") == "2");
            Assert.Contains(topic.Descendants("text"), t => t.Value.Contains("<%PRODUCTO%>"));
            var image = topic.Descendants("image").Single();
            Assert.Equal("ventana.png", (string?)image.Attribute("src"));
            Assert.StartsWith("Figura <%HMFIGURECOUNTER%>: Ventana principal", image.Element("caption")!.Value);
            var project2 = XDocument.Load(zip.GetEntry("project.hmxp")!.Open());
            Assert.Contains(project2.Descendants("variable"), v => (string?)v.Attribute("id") == "PRODUCTO" && v.Value == "Sample");
        }

        var target = Path.Combine(_root, "imported");
        var imported = HelpAndManual.Import(hmxz, target, "guia");
        Assert.Equal(0, imported.Warnings.Count(w => w.Contains("imagen", StringComparison.OrdinalIgnoreCase)));
        var back = Project.Open(target).Load("guia");
        Assert.Equal("Sample", back.Variables["PRODUCTO"]);
        // the same topics in the same order (the import adds its own cover)
        Assert.Equal(manual.Topics.Select(t => t.Title), back.Topics.Skip(1).Select(t => t.Title));
        Assert.True(back.Topics.Single(t => t.Title == "Oculto").Data.Hidden);
        Assert.Equal(["pda"], back.Topics.Single(t => t.Title == "Oculto").Data.Conditions);

        var todo = back.Topics.Single(t => t.Title == "Todo junto");
        Assert.Equal("todo", todo.Data.Id);
        Assert.Equal(Statuses.Review, todo.Data.Status);
        Assert.Equal(["prueba"], todo.Data.Keywords);
        var md = todo.SourceText.Body;
        foreach (var expected in new[]
        {
            "**negrita**", "*cursiva*", "`codigo`", "{{PRODUCTO}}", "https://www.example.org", "01-objeto.md)", "\"width=50%\")",
            "- Uno", "  - Dos y medio", "1. Primero", "| ancha | < |", "| ^ |", "> [!WARNING] Cuidado", "<!-- if: pda -->",
            "<!-- else -->", "<!-- if not: pda -->sin PDA<!-- end if -->", "## Sección", "<a id=\"ancla\"></a>", "# Todo junto {#inicio}",
        })
            Assert.Contains(expected, md);
        Assert.Contains("![Ventana principal]", md);

        // what it says is still whole: no broken links nor images
        var problems = back.Check();
        Assert.DoesNotContain(problems, p => p.Kind is ProblemKinds.BrokenLink or ProblemKinds.MissingImage or ProblemKinds.BrokenAnchor);
    }

    [Fact]
    public void Conditions_that_close_in_a_list_item_and_addresses_that_are_their_own_text_are_imported()
    {
        var source = Path.Combine(_root, "hm");
        Directory.CreateDirectory(Path.Combine(source, "Topics"));
        Directory.CreateDirectory(Path.Combine(source, "Maps"));
        File.WriteAllText(Path.Combine(source, "project.hmxp"), """
            <?xml version="1.0" encoding="UTF-8"?>
            <helpproject xmlns:xi="http://www.w3.org/2001/XInclude">
              <config><config-group name="project"><config-value name="title">Prueba</config-value><config-value name="lcid">es</config-value>
                <config-group name="custombuilds"><config-value name="ADMIN"/></config-group></config-group></config>
              <xi:include href="Maps/table_of_contents.xml"/>
            </helpproject>
            """);
        File.WriteAllText(Path.Combine(source, "Maps", "table_of_contents.xml"), """
            <?xml version="1.0" encoding="UTF-8"?>
            <map><topicref type="topic" id="1" href="Tema"><caption>Tema</caption></topicref></map>
            """);
        File.WriteAllText(Path.Combine(source, "Topics", "Tema.xml"), """
            <?xml version="1.0" encoding="UTF-8"?>
            <topic template="Default" status="Complete"><title>Tema</title><body>
              <header><para styleclass="Heading1">Tema</para></header>
              <para><conditional-text type="IF" value="ADMIN"/>Solo administradores.</para>
              <list type="ul" level="0"><li>Uno</li><li>Dos<conditional-text type="END"/></li></list>
              <para>Web <link type="weblink" href="&lt;%LINK_CAPTION%&gt;" target="_blank">https://www.example.org</link>,
                correo <link type="weblink" href="mailto:&lt;%LINK_CAPTION%&gt;">ayuda@example.org</link>.</para>
            </body></topic>
            """);

        var target = Path.Combine(_root, "imported");
        HelpAndManual.Import(Path.Combine(source, "project.hmxp"), target, "prueba");
        var back = Project.Open(target).Load("prueba");
        var md = back.Topics.Single(t => t.Title == "Tema").SourceText.Body;
        Assert.Contains("- Dos\n\n<!-- end if -->", md);
        Assert.Contains("[https://www.example.org](https://www.example.org)", md);
        Assert.Contains("[ayuda@example.org](mailto:ayuda@example.org)", md);
        Assert.DoesNotContain(back.Check(), p => p.Kind is ProblemKinds.Condition or ProblemKinds.BrokenLink);
    }

    [Fact]
    public void Impict_screenshots_are_imported_as_png()
    {
        var source = Path.Combine(_root, "source");
        ProjectTemplate.Create(source, "Prueba", "Guía");
        var docs = Path.Combine(source, "manuals", "guia", "docs");
        File.WriteAllText(Path.Combine(docs, "03-capturas.md"),
            "# Capturas\n\n![Dibujada](images/dibujada.png)\n\n![Sin llamadas](images/sin-llamadas.png)\n\n![Solo BMP](images/solo-bmp.png)\n");
        var hmxz = Path.Combine(_root, "hm", "guia.hmxz");
        HelpAndManual.Export(Project.Open(source).Load("guia"), hmxz);

        // the topic points at .ipp files instead: one with its picture drawn (callouts included), one with only its
        // objects (a screenshot and a callout), and one that is only a BMP file
        var images = Path.Combine(_root, "hm", "Images");
        File.WriteAllBytes(Path.Combine(images, "dibujada.ipp"), [
            1, .. Impict(
                Delphi("TPIImage", ("PaintDIB.DIB", Bmp(3, 2, (200, 10, 10), true)), ("Width", 3), ("Height", 2)),
                Delphi("TPIBitmap", ("DrawDIB.DIB", Bmp(3, 2, (10, 10, 200), true)), ("Left", 0), ("Top", 0)))]);
        File.WriteAllBytes(Path.Combine(images, "sin-llamadas.ipp"), [
            1, .. Impict(
                Delphi("TPIImage", ("Width", 4), ("Height", 3)),
                Delphi("TPIBitmap", ("DrawDIB.DIB", Bmp(4, 3, (10, 200, 10), true))),
                Delphi("TPIText", ("DrawDIB.DIB", Bmp(2, 1, (0, 0, 0), true))))]);
        File.WriteAllBytes(Path.Combine(images, "solo-bmp.ipp"), Bmp(2, 2, (10, 10, 200), false));
        using (var zip = ZipFile.Open(hmxz, ZipArchiveMode.Update))
        {
            var entry = zip.Entries.Single(e => e.FullName.StartsWith("Topics/") && e.FullName.Contains("captura"));
            string xml;
            using (var reader = new StreamReader(entry.Open())) xml = reader.ReadToEnd();
            entry.Delete();
            using var writer = new StreamWriter(zip.CreateEntry(entry.FullName).Open());
            writer.Write(xml.Replace(".png\"", ".ipp\""));
        }

        var imported = HelpAndManual.Import(hmxz, Path.Combine(_root, "imported"), "guia");
        Assert.Equal(3, Directory.EnumerateFiles(images, "*.ipp").Count());
        Assert.Equal(["sin-llamadas.ipp: la captura de Impict no tiene la imagen con sus llamadas; solo se conserva la captura."],
            imported.Warnings.Where(w => w.Contains("imagen", StringComparison.OrdinalIgnoreCase)));
        var back = Project.Open(Path.Combine(_root, "imported")).Load("guia");
        var md = back.Topics.Single(t => t.Title == "Capturas").SourceText.Body;
        Assert.Contains("images/dibujada.png)", md);
        Assert.DoesNotContain(".ipp", md);
        Assert.DoesNotContain(back.Check(), p => p.Kind == ProblemKinds.MissingImage);
        var output = Path.Combine(_root, "imported", "manuals", "guia", "docs", "images");
        Assert.False(Directory.EnumerateFiles(output, "*.ipp").Any());
        // the drawn picture, not the screenshot under it
        Assert.Equal("3x2 c80a0a", Pixels(Path.Combine(output, "dibujada.png")));
        Assert.Equal("4x3 0ac80a", Pixels(Path.Combine(output, "sin-llamadas.png")));
        Assert.Equal("2x2 0a0ac8", Pixels(Path.Combine(output, "solo-bmp.png")));
    }

    /// <summary>A 32-bit BMP file of one colour; Impict's own compresses its pixels (a byte 1, then zlib).</summary>
    private static byte[] Bmp(int width, int height, (byte R, byte G, byte B) colour, bool impict)
    {
        var pixels = Enumerable.Range(0, width * height).SelectMany(_ => new byte[] { colour.B, colour.G, colour.R, 255 }).ToArray();
        if (impict)
        {
            var z = new MemoryStream();
            z.WriteByte(1);
            using (var zlib = new ZLibStream(z, CompressionLevel.Optimal, true)) zlib.Write(pixels);
            pixels = z.ToArray();
        }
        var bmp = new MemoryStream();
        var w = new BinaryWriter(bmp);
        w.Write("BM"u8);
        w.Write(54 + width * height * 4);
        w.Write(0);
        w.Write(54);
        w.Write(40);
        w.Write(width);
        w.Write(height);
        w.Write((short)1);
        w.Write((short)32);
        w.Write(0);
        w.Write(width * height * 4);
        w.Write(new byte[16]);
        w.Write(pixels);
        return bmp.ToArray();
    }

    /// <summary>An object in Delphi's binary component format: its class, no name, its properties (binary or integer), no children.</summary>
    private static byte[] Delphi(string type, params (string Name, object Value)[] properties)
    {
        var s = new MemoryStream();
        var w = new BinaryWriter(s);
        void Short(string text)
        {
            w.Write((byte)text.Length);
            w.Write(System.Text.Encoding.Latin1.GetBytes(text));
        }
        Short(type);
        Short("");
        foreach (var (name, value) in properties)
        {
            Short(name);
            if (value is byte[] bytes)
            {
                w.Write((byte)10);
                w.Write(bytes.Length);
                w.Write(bytes);
            }
            else
            {
                w.Write((byte)4);
                w.Write((int)value);
            }
        }
        w.Write((byte)0);
        w.Write((byte)0);
        return s.ToArray();
    }

    /// <summary>An .ipp file's streams: the picture, then each of its objects, each after eight bytes.</summary>
    private static byte[] Impict(byte[] picture, params byte[][] objects) =>
        [.. "TPF0"u8, .. picture, .. objects.SelectMany(o => (byte[])[0, 0, 0, 0, 1, 0, 0, 0, .. "TPF0"u8, .. o])];

    /// <summary>A PNG file's size and its colours, as 3x2 c80a0a (8-bit RGB, rows filtered with none, sub or up).</summary>
    private static string Pixels(string file)
    {
        var png = File.ReadAllBytes(file);
        Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G'], png[..4]);
        int width = 0, height = 0;
        var idat = new MemoryStream();
        for (var at = 8; at < png.Length;)
        {
            var length = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(at));
            var type = System.Text.Encoding.ASCII.GetString(png, at + 4, 4);
            if (type == "IHDR")
            {
                width = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(at + 8));
                height = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(at + 12));
                Assert.Equal([8, 2], png[(at + 16)..(at + 18)]);
            }
            if (type == "IDAT") idat.Write(png, at + 8, length);
            at += 12 + length;
        }
        var raw = new MemoryStream();
        using (var z = new ZLibStream(new MemoryStream(idat.ToArray()), CompressionMode.Decompress)) z.CopyTo(raw);
        var data = raw.ToArray();
        var stride = width * 3;
        var rows = new byte[height][];
        for (var y = 0; y < height; y++)
        {
            var filter = data[y * (stride + 1)];
            var row = rows[y] = data.AsSpan(y * (stride + 1) + 1, stride).ToArray();
            for (var i = 0; i < stride; i++)
                row[i] += filter switch
                {
                    0 => (byte)0,
                    1 => i >= 3 ? row[i - 3] : (byte)0,
                    2 => y > 0 ? rows[y - 1][i] : (byte)0,
                    _ => throw new InvalidDataException("filter " + filter),
                };
        }
        var colours = rows.SelectMany(r => r.Chunk(3).Select(Convert.ToHexStringLower)).Distinct();
        return $"{width}x{height} {string.Join(" ", colours)}";
    }

    [Fact]
    public void A_table_in_a_cell_is_an_html_table_and_a_frame_around_a_table_goes()
    {
        var source = Path.Combine(_root, "hm");
        Directory.CreateDirectory(Path.Combine(source, "Topics"));
        Directory.CreateDirectory(Path.Combine(source, "Maps"));
        File.WriteAllText(Path.Combine(source, "project.hmxp"), """
            <?xml version="1.0" encoding="UTF-8"?>
            <helpproject xmlns:xi="http://www.w3.org/2001/XInclude">
              <config><config-group name="project"><config-value name="title">Prueba</config-value><config-value name="lcid">es</config-value></config-group></config>
              <xi:include href="Maps/table_of_contents.xml"/>
            </helpproject>
            """);
        File.WriteAllText(Path.Combine(source, "Maps", "table_of_contents.xml"), """
            <?xml version="1.0" encoding="UTF-8"?>
            <map><topicref type="topic" id="1" href="Tema"><caption>Tema</caption></topicref></map>
            """);
        // a 2x1 bitmap (BMP, 24 bits), as Help & Manual keeps a picture pasted into a topic
        var bmp = new byte[62];
        "BM"u8.CopyTo(bmp);
        BitConverter.GetBytes(62).CopyTo(bmp, 2);
        BitConverter.GetBytes(54).CopyTo(bmp, 10);
        BitConverter.GetBytes(40).CopyTo(bmp, 14);
        BitConverter.GetBytes(2).CopyTo(bmp, 18);
        BitConverter.GetBytes(1).CopyTo(bmp, 22);
        BitConverter.GetBytes((short)1).CopyTo(bmp, 26);
        BitConverter.GetBytes((short)24).CopyTo(bmp, 28);
        File.WriteAllText(Path.Combine(source, "Topics", "Tema.xml"), $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <topic template="Default" status="Complete"><title>Tema</title><body>
              <header><para styleclass="Heading1">Tema</para></header>
              <para><table rowcount="1" colcount="1"><tr><td><para><table rowcount="2" colcount="2">
                <thead><td><para>Puesto</para></td><td><para>Uso</para></td></thead>
                <tr><td><para>Uno</para></td><td><para>Todo</para></td></tr></table></para></td></tr></table></para>
              <para><table rowcount="2" colcount="2">
                <tr><td><para>Sigla</para></td><td><para>Significado</para></td></tr>
                <tr><td colspan="2"><para>Varias:</para><para><table rowcount="1" colcount="2"><tr><td><para>AB</para></td><td><para>Alfa beta</para></td></tr></table></para></td></tr>
              </table></para>
              <para><embedded-image width="0px" height="0px" type="xsd:base64Binary" objectclass="TBitmap">{Convert.ToBase64String(bmp)}</embedded-image></para>
            </body></topic>
            """);

        var target = Path.Combine(_root, "imported");
        HelpAndManual.Import(Path.Combine(source, "project.hmxp"), target, "prueba");
        var back = Project.Open(target).Load("prueba");
        var page = back.Pages.Single(p => p.Topic.Title == "Tema");
        var md = page.Topic.SourceText.Body;
        // the frame goes: a pipe table; the table with a table in a cell: HTML, with Markdown in its cells
        Assert.Contains("| Puesto | Uso |", md);
        Assert.Contains("<td colspan=\"2\">\n\nVarias:\n\n| AB | Alfa beta |", md);
        Assert.Equal(2, page.Blocks.Count(b => b.Block is Markdig.Extensions.Tables.Table));
        Assert.Single(Directory.GetFiles(Path.Combine(target, "manuals", "prueba", "docs", "images"), "*.png"));
        Assert.Contains("![](images/", md);
        Assert.DoesNotContain(back.Check(), p => p.Severity == Severity.Error);

        var html = Html.Body(back, page);
        Assert.Contains("colspan=\"2\"", html);
        Assert.Matches("<td[^>]*>\\s*(<p>)?Varias:(</p>)?\\s*<table", html);
        Assert.True(File.Exists(Typst.Build(back)));

        var hmxz = Path.Combine(_root, "back.hmxz");
        HelpAndManual.Export(back, hmxz);
        using var zip = ZipFile.OpenRead(hmxz);
        var topic = zip.Entries.First(e => e.FullName.StartsWith("Topics/") && e.Name != "index.xml" && XDocument.Load(e.Open()).Descendants("title").Any(t => t.Value == "Tema"));
        var cell = XDocument.Load(topic.Open()).Descendants("td").First(td => (string?)td.Attribute("colspan") == "2");
        Assert.Single(cell.Descendants("table"));
    }

    [Fact]
    public void The_size_of_images_comes_from_their_header()
    {
        Directory.CreateDirectory(_root);
        var png = Path.Combine(_root, "a.png");
        File.WriteAllBytes(png, [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R', 0, 0, 2, 128, 0, 0, 1, 224]);
        Assert.Equal((640, 480), HelpAndManual.ImageSize(png));
        var gif = Path.Combine(_root, "a.gif");
        File.WriteAllBytes(gif, [(byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'9', (byte)'a', 32, 0, 16, 0]);
        Assert.Equal((32, 16), HelpAndManual.ImageSize(gif));
    }
}
