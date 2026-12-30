using System.Xml;
using System.Xml.Linq;

namespace Textra.Engine;

internal static class BoardViewer
{
    // Read geometry and labels only. The browser continues to render the SVG as an image.
    internal static object? Read(string path, Manual manual)
    {
        try
        {
            using var reader = XmlReader.Create(path, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = 16_000_000
            });
            reader.MoveToContent();
            if (reader.LocalName != "svg" || reader.GetAttribute("data-board") != "1") return null;
            var bounds = reader.GetAttribute("viewBox");
            var cards = new List<object>();
            var layers = new HashSet<string>();
            var pieces = new List<object>();
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element || reader.Depth != 1) continue;
                var layer = reader.GetAttribute("data-layer") ?? "";
                var end = reader.GetAttribute("data-end") ?? "";
                if (layer != "") layers.Add(layer);
                if (reader.GetAttribute("data-box") is string box)
                {
                    var label = reader.GetAttribute("data-label");
                    var target = reader.GetAttribute("data-topic");
                    var page = target == null ? null : manual.Pages.FirstOrDefault(p => p.RelativePath == target)?.Topic.HtmlPage;
                    var nested = target?.EndsWith(".canvas.svg", StringComparison.OrdinalIgnoreCase) == true ? target : null;
                    string? url=Uri.TryCreate(reader.GetAttribute("data-url"),UriKind.Absolute,out var web) &&
                        web.Scheme is "http" or "https" && web.Host.Length>0 ? web.AbsoluteUri : null;
                    cards.Add(new { box, label, page, layer, nested, url });
                }
                using var subtree = reader.ReadSubtree();
                var xml = XElement.Load(subtree).ToString(SaveOptions.DisableFormatting);
                pieces.Add(new { layer, end, xml });
            }
            return new { bounds, cards, layers, pieces = layers.Count == 0 ? null : pieces };
        }
        catch (XmlException) { return null; }
    }
}
