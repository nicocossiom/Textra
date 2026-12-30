using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Textra.Engine;

/// <summary>
/// Help &amp; Manual's Impict screenshots (.ipp) as PNG. An .ipp file is a Delphi component stream ("TPF0"): a
/// <c>TPIImage</c> whose properties hold the picture as Impict draws it, callouts and shapes included
/// (<c>PaintDIB.DIB</c>), followed by one stream per object of the picture (<c>TPIBitmap</c>, <c>TPIText</c>,
/// <c>TPIShapeObject</c>…), each with its own bitmap. Every bitmap is a BMP file whose pixels, after a byte that says
/// so, are zlib-compressed. The PNG is the drawn picture; without one, it is the picture's first bitmap, without its
/// callouts. Some .ipp files are only a BMP file, which is converted as it is.
/// </summary>
internal static class Impict
{
    /// <summary>An .ipp file (or a BMP file) as PNG; null if it is neither. <paramref name="partial"/>: its callouts were left out.</summary>
    public static byte[]? ToPng(byte[] file, out bool partial)
    {
        partial = false;
        try
        {
            if (file.Length > 2 && file[0] == 'B' && file[1] == 'M') return Dib(file) is { } plain ? Png(plain) : null;
            var at = IndexOf(file, "TPF0"u8, 0);
            if (at is < 0 or > 16) return null;
            var objects = new List<Dictionary<string, object?>>();
            var reader = new Reader(file, at + 4);
            reader.Object(objects);
            if (objects[0].GetValueOrDefault("PaintDIB.DIB") is byte[] paint && Dib(paint) is { } drawn) return Png(drawn);
            // without the drawn picture, its first bitmap: the streams of the picture's objects follow, a few bytes apart
            for (var next = IndexOf(file, "TPF0"u8, reader.Position); next >= 0 && next - reader.Position <= 64; next = IndexOf(file, "TPF0"u8, reader.Position))
            {
                reader = new Reader(file, next + 4);
                reader.Object(objects);
            }
            foreach (var o in objects.Skip(1))
                foreach (var key in new[] { "DrawDIB.DIB", "OriginalDIB.DIB" })
                    if (o.GetValueOrDefault("$class") as string == "TPIBitmap" && o.GetValueOrDefault(key) is byte[] bmp && Dib(bmp) is { } bitmap)
                    {
                        partial = objects.Count > 2;
                        return Png(bitmap);
                    }
            return null;
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException or InvalidDataException or FormatException or OverflowException)
        {
            return null;
        }
    }

    private static int IndexOf(byte[] data, ReadOnlySpan<byte> what, int from)
    {
        var i = data.AsSpan(from).IndexOf(what);
        return i < 0 ? -1 : from + i;
    }

    /// <summary>A picture's pixels, top row first, three bytes (R, G, B) each.</summary>
    internal sealed record Picture(int Width, int Height, byte[] Rgb);

    /// <summary>A BMP file's picture: 1, 4, 8, 24 or 32 bits a pixel, its pixels plain or (Impict) zlib-compressed.</summary>
    internal static Picture? Dib(byte[] bmp)
    {
        if (bmp.Length < 26 || bmp[0] != 'B' || bmp[1] != 'M') return null;
        var s = bmp.AsSpan();
        var offset = BinaryPrimitives.ReadInt32LittleEndian(s[10..]);
        var headerSize = BinaryPrimitives.ReadInt32LittleEndian(s[14..]);
        int width, height, bits, compression = 0, colours = 0;
        if (headerSize == 12)
        {
            width = BinaryPrimitives.ReadInt16LittleEndian(s[18..]);
            height = BinaryPrimitives.ReadInt16LittleEndian(s[20..]);
            bits = BinaryPrimitives.ReadInt16LittleEndian(s[24..]);
        }
        else
        {
            width = BinaryPrimitives.ReadInt32LittleEndian(s[18..]);
            height = BinaryPrimitives.ReadInt32LittleEndian(s[22..]);
            bits = BinaryPrimitives.ReadInt16LittleEndian(s[28..]);
            compression = BinaryPrimitives.ReadInt32LittleEndian(s[30..]);
            colours = BinaryPrimitives.ReadInt32LittleEndian(s[46..]);
        }
        var topDown = height < 0;
        height = Math.Abs(height);
        if (width <= 0 || height <= 0 || (long)width * height > 100_000_000 || bits is not (1 or 4 or 8 or 24 or 32)
            || compression is not (0 or 3) || offset < 14 + headerSize || offset > bmp.Length) return null;
        var stride = (width * bits + 31) / 32 * 4;
        var size = stride * height;
        var pixels = bmp.AsSpan(offset).ToArray();
        if (pixels.Length != size && pixels.Length > 2 && pixels[0] == 1 && pixels[1] == 0x78)
        {
            using var z = new ZLibStream(new MemoryStream(pixels, 1, pixels.Length - 1), CompressionMode.Decompress);
            var unpacked = new MemoryStream(size);
            z.CopyTo(unpacked);
            pixels = unpacked.ToArray();
        }
        if (pixels.Length < size) return null;
        var paletteAt = 14 + headerSize + (compression == 3 && headerSize == 40 ? 12 : 0);
        var entry = headerSize == 12 ? 3 : 4;
        var paletteSize = bits <= 8 ? (colours > 0 ? colours : 1 << bits) : 0;
        var rgb = new byte[width * height * 3];
        for (var y = 0; y < height; y++)
        {
            var row = (topDown ? y : height - 1 - y) * stride;
            for (var x = 0; x < width; x++)
            {
                var o = (y * width + x) * 3;
                if (bits >= 24)
                {
                    var p = row + x * (bits / 8);
                    rgb[o] = pixels[p + 2];
                    rgb[o + 1] = pixels[p + 1];
                    rgb[o + 2] = pixels[p];
                }
                else
                {
                    var bit = x * bits;
                    var index = (pixels[row + bit / 8] >> (8 - bits - bit % 8)) & ((1 << bits) - 1);
                    var p = paletteAt + Math.Min(index, paletteSize - 1) * entry;
                    if (p + 2 >= bmp.Length) continue;
                    rgb[o] = bmp[p + 2];
                    rgb[o + 1] = bmp[p + 1];
                    rgb[o + 2] = bmp[p];
                }
            }
        }
        return new Picture(width, height, rgb);
    }

    /// <summary>A picture as a PNG file (8-bit RGB), each row filtered as it compresses best.</summary>
    internal static byte[] Png(Picture picture)
    {
        var (w, h) = (picture.Width, picture.Height);
        var rowBytes = w * 3;
        var raw = new MemoryStream();
        using (var z = new ZLibStream(raw, CompressionLevel.SmallestSize, true))
        {
            var filtered = new byte[3][];
            for (var f = 0; f < 3; f++) filtered[f] = new byte[rowBytes + 1];
            for (var y = 0; y < h; y++)
            {
                var row = picture.Rgb.AsSpan(y * rowBytes, rowBytes);
                var above = y > 0 ? picture.Rgb.AsSpan((y - 1) * rowBytes, rowBytes) : default;
                var best = 0;
                var bestSum = long.MaxValue;
                for (var f = 0; f < 3; f++)
                {
                    var o = filtered[f];
                    o[0] = (byte)f; // 0 none, 1 sub, 2 up
                    long sum = 0;
                    for (var i = 0; i < rowBytes; i++)
                    {
                        var v = f switch
                        {
                            1 => (byte)(row[i] - (i >= 3 ? row[i - 3] : 0)),
                            2 => (byte)(row[i] - (y > 0 ? above[i] : 0)),
                            _ => row[i],
                        };
                        o[i + 1] = v;
                        sum += v < 128 ? v : 256 - v;
                    }
                    if (sum < bestSum) (best, bestSum) = (f, sum);
                }
                z.Write(filtered[best]);
            }
        }
        var png = new MemoryStream();
        png.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, w);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), h);
        header[8] = 8; // bits a sample
        header[9] = 2; // RGB
        Chunk(png, "IHDR", header);
        Chunk(png, "IDAT", raw.ToArray());
        Chunk(png, "IEND", []);
        return png.ToArray();
    }

    private static void Chunk(Stream png, string type, byte[] data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        png.Write(number);
        var typed = new byte[4 + data.Length];
        Encoding.ASCII.GetBytes(type, typed);
        data.CopyTo(typed, 4);
        png.Write(typed);
        BinaryPrimitives.WriteUInt32BigEndian(number, Crc(typed));
        png.Write(number);
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        var c = (uint)n;
        for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    private static uint Crc(byte[] data)
    {
        var c = 0xFFFFFFFFu;
        foreach (var b in data) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }

    /// <summary>Delphi's binary component format (TReader): objects with their properties and children.</summary>
    private sealed class Reader(byte[] data, int position)
    {
        public int Position => position;

        private byte Byte() => data[position++];

        private int Int32()
        {
            var v = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(position, 4));
            position += 4;
            return v;
        }

        private byte[] Bytes(int n)
        {
            if (n < 0 || n > data.Length - position) throw new InvalidDataException();
            var v = data.AsSpan(position, n).ToArray();
            position += n;
            return v;
        }

        private string Short() => Encoding.Latin1.GetString(Bytes(Byte()));

        /// <summary>An object, then its children, each added to <paramref name="objects"/>.</summary>
        public void Object(List<Dictionary<string, object?>> objects)
        {
            var flags = data[position];
            if ((flags & 0xF0) == 0xF0)
            {
                position++;
                if ((flags & 2) != 0) Value(Byte()); // its position among its parent's children
            }
            var o = new Dictionary<string, object?> { ["$class"] = Short(), ["$name"] = Short() };
            objects.Add(o);
            while (data[position] != 0) o[Short()] = Value(Byte());
            position++;
            while (data[position] != 0) Object(objects);
            position++;
        }

        /// <summary>A value of the type given: numbers, strings and binary data are kept, the rest only read past.</summary>
        private object? Value(byte type)
        {
            switch (type)
            {
                case 0 or 8 or 9 or 13: return type == 9;
                case 1: // list
                    var list = new List<object?>();
                    while (data[position] != 0) list.Add(Value(Byte()));
                    position++;
                    return list;
                case 2: return (int)(sbyte)Byte();
                case 3: return (int)BinaryPrimitives.ReadInt16LittleEndian(Bytes(2));
                case 4: return Int32();
                case 5: return Bytes(10);
                case 6 or 7: return Short();
                case 10: return Bytes(Int32());
                case 11: // set
                    while (Byte() is var n && n != 0) position += n;
                    return null;
                case 12 or 20: return Encoding.UTF8.GetString(Bytes(Int32()));
                case 14: // collection: items, each maybe with its order, then its properties
                    while (data[position] != 0)
                    {
                        if (data[position] is 2 or 3 or 4) Value(Byte());
                        if (Byte() != 1) throw new InvalidDataException();
                        while (data[position] != 0)
                        {
                            Short();
                            Value(Byte());
                        }
                        position++;
                    }
                    position++;
                    return null;
                case 15: return Bytes(4);
                case 16 or 17 or 19 or 21: return Bytes(8);
                case 18: return Encoding.Unicode.GetString(Bytes(Int32() * 2));
                default: throw new InvalidDataException();
            }
        }
    }
}
