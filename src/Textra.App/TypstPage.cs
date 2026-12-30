using System.Buffers;
using System.Globalization;
using System.Xml;
using SkiaSharp;
using Svg.Skia;

namespace Textra.App;

// Only for generated Typst pages. Stream the common subset directly with XmlReader so
// hundreds of references to the same glyph share one parsed path without building an XML DOM.
// Delegate any other SVG to Svg.Skia.
internal static class TypstPage
{
    private const string XlinkNamespace = "http://www.w3.org/1999/xlink";
    private static readonly XmlReaderSettings ReaderSettings = new()
    {
        IgnoreComments = true,
        IgnoreWhitespace = true,
        IgnoreProcessingInstructions = true,
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
    };

    internal static SKPicture Read(byte[] data)
    {
        try { return Record(data); }
        catch (NotSupportedException)
        {
            using var stream = new MemoryStream(data, writable: false);
            using var svg = new SKSvg();
            var picture = svg.Load(stream) ?? throw new InvalidDataException("Invalid preview page");
            using var recorder = new SKPictureRecorder();
            recorder.BeginRecording(picture.CullRect).DrawPicture(picture);
            return recorder.EndRecording();
        }
    }

    private static float Number(ReadOnlySpan<char> value) =>
        float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && float.IsFinite(n)
            ? n : throw new NotSupportedException();

    private static SKColor Color(ReadOnlySpan<char> value)
    {
        if (value.Length == 7 && value[0] == '#' &&
            uint.TryParse(value[1..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
            return new SKColor(0xFF000000u | rgb);
        if (value.Length == 9 && value[0] == '#' &&
            uint.TryParse(value[1..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgba))
            return new SKColor(((rgba & 0xFFu) << 24) | (rgba >> 8));
        throw new NotSupportedException();
    }

    private static SKPath PathOf(string? d) =>
        SKPath.ParseSvgPathData(d ?? "") ?? throw new NotSupportedException();

    private static Dictionary<string, SKPath> ReadSymbols(byte[] data)
    {
        var glyphs = new Dictionary<string, SKPath>(StringComparer.Ordinal);
        int defsStart = data.AsSpan().IndexOf("<defs"u8);
        if (defsStart < 0) return glyphs;
        int defsEnd = data.AsSpan(defsStart).IndexOf("</defs>"u8);
        if (defsEnd < 0) return glyphs;
        int sliceLength = defsEnd + "</defs>".Length;
        try
        {
            using var stream = new MemoryStream(data, defsStart, sliceLength, writable: false);
            using var reader = XmlReader.Create(stream, ReaderSettings);
            while (reader.ReadToFollowing("symbol"))
            {
                string? id = reader.GetAttribute("id");
                if (id == null || reader.IsEmptyElement) throw new NotSupportedException();
                int symbolDepth = reader.Depth;
                SKPath? path = null;
                while (reader.Read() && reader.Depth > symbolDepth)
                {
                    if (reader.NodeType != XmlNodeType.Element) continue;
                    if (path != null || reader.LocalName != "path") throw new NotSupportedException();
                    string? d = null;
                    if (reader.MoveToFirstAttribute())
                    {
                        do
                        {
                            if (reader.LocalName == "d") d = reader.Value;
                            else if (!IsNamespaceAttr(reader)) throw new NotSupportedException();
                        } while (reader.MoveToNextAttribute());
                        reader.MoveToElement();
                    }
                    path = PathOf(d);
                }
                if (path == null) throw new NotSupportedException();
                glyphs.Add("#" + id, path);
            }
            return glyphs;
        }
        catch (XmlException)
        {
            foreach (var p in glyphs.Values) p.Dispose();
            throw new NotSupportedException();
        }
        catch
        {
            foreach (var p in glyphs.Values) p.Dispose();
            throw;
        }
    }

    private static bool IsNamespaceAttr(XmlReader reader) =>
        reader.Prefix == "xmlns" || reader.Name == "xmlns";

    private static bool TryApplyTransform(SKCanvas canvas, string transform)
    {
        ReadOnlySpan<char> span = transform.AsSpan().Trim();
        int open = span.IndexOf('(');
        if (open <= 0 || span[^1] != ')') throw new NotSupportedException();
        ReadOnlySpan<char> fn = span[..open];
        ReadOnlySpan<char> args = span[(open + 1)..^1];
        if (fn.SequenceEqual("translate"))
        {
            Span<float> v = stackalloc float[2];
            int count = ParseNumbers(args, v);
            if (count == 2) { canvas.Translate(v[0], v[1]); return true; }
            if (count == 1) { canvas.Translate(v[0], 0); return true; }
            throw new NotSupportedException();
        }
        if (fn.SequenceEqual("matrix"))
        {
            Span<float> v = stackalloc float[6];
            if (ParseNumbers(args, v) != 6) throw new NotSupportedException();
            canvas.Concat(new SKMatrix(v[0], v[2], v[4], v[1], v[3], v[5], 0, 0, 1));
            return true;
        }
        if (fn.SequenceEqual("scale"))
        {
            Span<float> v = stackalloc float[2];
            int count = ParseNumbers(args, v);
            if (count == 2) { canvas.Scale(v[0], v[1]); return true; }
            if (count == 1) { canvas.Scale(v[0], v[0]); return true; }
            throw new NotSupportedException();
        }
        throw new NotSupportedException();
    }

    private static int ParseNumbers(ReadOnlySpan<char> span, Span<float> dest)
    {
        int count = 0;
        int i = 0;
        while (i < span.Length)
        {
            while (i < span.Length && (span[i] is ' ' or ',' or '\t' or '\r' or '\n')) i++;
            if (i >= span.Length) break;
            int start = i;
            while (i < span.Length && span[i] is not (' ' or ',' or '\t' or '\r' or '\n')) i++;
            if (count >= dest.Length) throw new NotSupportedException();
            dest[count++] = Number(span[start..i]);
        }
        return count;
    }

    private static SKImage DecodeDataImage(string href)
    {
        const string prefix = "data:image/";
        if (!href.StartsWith(prefix, StringComparison.Ordinal)) throw new NotSupportedException();
        int marker = href.IndexOf(";base64,", prefix.Length, StringComparison.Ordinal);
        if (marker < 0) throw new NotSupportedException();
        ReadOnlySpan<char> base64 = href.AsSpan(marker + 8);
        int maxBytes = (base64.Length * 3) / 4 + 4;
        byte[] rented = ArrayPool<byte>.Shared.Rent(maxBytes);
        try
        {
            if (!Convert.TryFromBase64Chars(base64, rented, out int written))
                throw new NotSupportedException();
            using var data = SKData.CreateCopy(rented.AsSpan(0, written));
            return SKImage.FromEncodedData(data) ?? throw new NotSupportedException();
        }
        finally { ArrayPool<byte>.Shared.Return(rented); }
    }

    private static SKPicture Record(byte[] data)
    {
        var glyphs = ReadSymbols(data);
        try
        {
            using var stream = new MemoryStream(data, writable: false);
            using var reader = XmlReader.Create(stream, ReaderSettings);
            if (!reader.ReadToFollowing("svg")) throw new NotSupportedException();
            string? viewBox = reader.GetAttribute("viewBox");
            if (viewBox == null) throw new NotSupportedException();
            Span<float> box = stackalloc float[4];
            if (ParseNumbers(viewBox.AsSpan(), box) != 4 || box[0] != 0 || box[1] != 0)
                throw new NotSupportedException();

            using var recorder = new SKPictureRecorder();
            var canvas = recorder.BeginRecording(SKRect.Create(box[2], box[3]));
            using var paint = new SKPaint { IsAntialias = true };
            var savedDepths = new Stack<int>(16);

            if (!reader.IsEmptyElement)
            {
                bool advanced = reader.Read();
                while (advanced)
                {
                    if (reader.NodeType == XmlNodeType.EndElement)
                    {
                        if (savedDepths.Count > 0 && savedDepths.Peek() == reader.Depth)
                        {
                            savedDepths.Pop();
                            canvas.Restore();
                        }
                        advanced = reader.Read();
                        continue;
                    }
                    if (reader.NodeType != XmlNodeType.Element)
                    {
                        advanced = reader.Read();
                        continue;
                    }
                    if (reader.LocalName == "defs")
                    {
                        reader.Skip();
                        advanced = !reader.EOF;
                        continue;
                    }
                    ProcessElement(reader, canvas, paint, glyphs, savedDepths);
                    advanced = reader.Read();
                }
            }
            return recorder.EndRecording();
        }
        finally
        {
            foreach (var path in glyphs.Values) path.Dispose();
        }
    }

    private static bool ProcessElement(XmlReader reader, SKCanvas canvas, SKPaint paint,
        Dictionary<string, SKPath> glyphs, Stack<int> savedDepths)
    {
        string local = reader.LocalName;
        if (local == "defs") { reader.Skip(); return false; }
        bool isEmpty = reader.IsEmptyElement;
        int depth = reader.Depth;

        string? transform = null, fill = null, fillRule = null, stroke = null, strokeWidth = null,
            strokeLinecap = null, strokeLinejoin = null, strokeMiterlimit = null,
            d = null, href = null, x = null, y = null, width = null, height = null, preserveAspectRatio = null;

        if (reader.MoveToFirstAttribute())
        {
            do
            {
                if (IsNamespaceAttr(reader)) continue;
                switch (reader.LocalName)
                {
                    case "transform": transform = reader.Value; break;
                    case "fill": fill = reader.Value; break;
                    case "fill-rule": fillRule = reader.Value; break;
                    case "stroke": stroke = reader.Value; break;
                    case "stroke-width": strokeWidth = reader.Value; break;
                    case "stroke-linecap": strokeLinecap = reader.Value; break;
                    case "stroke-linejoin": strokeLinejoin = reader.Value; break;
                    case "stroke-miterlimit": strokeMiterlimit = reader.Value; break;
                    case "d": d = reader.Value; break;
                    case "href":
                        if (reader.NamespaceURI is "" or XlinkNamespace) href = reader.Value;
                        else throw new NotSupportedException();
                        break;
                    case "x": x = reader.Value; break;
                    case "y": y = reader.Value; break;
                    case "width": width = reader.Value; break;
                    case "height": height = reader.Value; break;
                    case "preserveAspectRatio": preserveAspectRatio = reader.Value; break;
                    default: throw new NotSupportedException();
                }
            } while (reader.MoveToNextAttribute());
            reader.MoveToElement();
        }

        if (fillRule is not (null or "nonzero" or "evenodd")) throw new NotSupportedException();

        bool saved = false;
        if (transform != null)
        {
            canvas.Save();
            saved = true;
            TryApplyTransform(canvas, transform);
        }

        switch (local)
        {
            case "g":
            case "a":
                if (fill != null || stroke != null) throw new NotSupportedException();
                if (saved)
                {
                    if (isEmpty) canvas.Restore();
                    else savedDepths.Push(depth);
                }
                return true;

            case "use":
                if (href == null || !glyphs.TryGetValue(href, out var glyph)) throw new NotSupportedException();
                float ux = x != null ? Number(x.AsSpan()) : 0;
                float uy = y != null ? Number(y.AsSpan()) : 0;
                bool translated = ux != 0 || uy != 0;
                if (translated)
                {
                    if (!saved) { canvas.Save(); saved = true; }
                    canvas.Translate(ux, uy);
                }
                paint.Style = SKPaintStyle.Fill;
                paint.Color = Color(fill.AsSpan());
                canvas.DrawPath(glyph, paint);
                if (saved)
                {
                    if (isEmpty) canvas.Restore();
                    else savedDepths.Push(depth);
                }
                return true;

            case "path":
                using (var path = PathOf(d))
                {
                    if (fillRule == "evenodd") path.FillType = SKPathFillType.EvenOdd;
                    if (fill != "none")
                    {
                        paint.Style = SKPaintStyle.Fill;
                        paint.Color = Color(fill.AsSpan());
                        canvas.DrawPath(path, paint);
                    }
                    if (stroke is not (null or "none"))
                    {
                        paint.Style = SKPaintStyle.Stroke;
                        paint.StrokeCap = strokeLinecap switch
                        {
                            null or "butt" => SKStrokeCap.Butt,
                            "round" => SKStrokeCap.Round,
                            "square" => SKStrokeCap.Square,
                            _ => throw new NotSupportedException()
                        };
                        paint.StrokeJoin = strokeLinejoin switch
                        {
                            null or "miter" => SKStrokeJoin.Miter,
                            "round" => SKStrokeJoin.Round,
                            "bevel" => SKStrokeJoin.Bevel,
                            _ => throw new NotSupportedException()
                        };
                        paint.StrokeWidth = Number(strokeWidth.AsSpan());
                        paint.StrokeMiter = strokeMiterlimit != null ? Number(strokeMiterlimit.AsSpan()) : 4f;
                        paint.Color = Color(stroke.AsSpan());
                        canvas.DrawPath(path, paint);
                    }
                }
                if (saved)
                {
                    if (isEmpty) canvas.Restore();
                    else savedDepths.Push(depth);
                }
                return true;

            case "rect" when fill == "none" && stroke == "none":
                if (saved)
                {
                    if (isEmpty) canvas.Restore();
                    else savedDepths.Push(depth);
                }
                return true;

            case "image":
                if (href == null || preserveAspectRatio != "none") throw new NotSupportedException();
                using (var image = DecodeDataImage(href))
                    canvas.DrawImage(image, SKRect.Create(Number(width.AsSpan()), Number(height.AsSpan())),
                        new SKSamplingOptions(SKFilterMode.Linear));
                if (saved)
                {
                    if (isEmpty) canvas.Restore();
                    else savedDepths.Push(depth);
                }
                return true;

            default:
                throw new NotSupportedException();
        }
    }
}
