using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Media.Imaging;
using Textra.Engine;

namespace Textra.App;

/// <summary>
/// Bounded LRU cache of decoded image thumbnails keyed by file path, last write time, length and target width.
/// Avoids repeated synchronous disk reads and Skia bitmap decoding during scrolling, filtering and panel refreshes.
/// </summary>
internal static class ThumbnailCache
{
    private const int MaxEntries = 256;
    private const long MaxBytes = 16 * 1024 * 1024;
    private const int MaxSizeEntries = 1024;

    private readonly record struct Key(string Path, long WriteTicks, long Length, int Width);
    private sealed record Entry(Key Key, Bitmap? Bitmap, long Bytes);
    private readonly record struct CachedSize(long WriteTicks, long Length, Size Size);

    private static readonly object Gate = new();
    private static readonly Dictionary<Key, LinkedListNode<Entry>> Map = [];
    private static readonly LinkedList<Entry> Order = [];
    private static long _totalBytes;
    private static readonly ConcurrentDictionary<string, CachedSize> ImageSizes = new(StringComparer.OrdinalIgnoreCase);

    internal static bool TryGetCachedSize(string file, out Size size)
    {
        if (ImageSizes.TryGetValue(file, out var entry) && entry.Size.Width > 0 && entry.Size.Height > 0)
        {
            size = entry.Size;
            return true;
        }
        size = default;
        return false;
    }

    internal static Size ReadImageSize(string file, long writeTicks, long length)
    {
        if (ImageSizes.TryGetValue(file, out var cached) && cached.WriteTicks == writeTicks && cached.Length == length)
            return cached.Size;
        var original = HelpAndManual.ImageSize(file);
        var size = original is { Width: > 0, Height: > 0 } s ? new Size(s.Width, s.Height) : default;
        if (size.Width > 0 && size.Height > 0)
        {
            if (ImageSizes.Count >= MaxSizeEntries) ImageSizes.Clear();
            ImageSizes[file] = new(writeTicks, length, size);
        }
        return size;
    }

    internal static Bitmap? DecodeFitted(string file, int maxWidth, out Size naturalSize)
    {
        naturalSize = default;
        var info = new FileInfo(file);
        if (!info.Exists) return null;
        naturalSize = ReadImageSize(file, info.LastWriteTimeUtc.Ticks, info.Length);
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            Bitmap bitmap;
            int clampedW = Math.Max(1, maxWidth);
            int maxHeight = clampedW <= 1024 ? clampedW * 4 : Math.Min(8192, clampedW * 2);
            if (naturalSize.Width <= 0 || naturalSize.Height <= 0)
            {
                // Some formats (e.g. WebP) have no fast header reader. Never upscale
                // a small image to the viewer's maximum decode width.
                using var codec = SkiaSharp.SKCodec.Create(file);
                if (codec != null) naturalSize = new Size(codec.Info.Width, codec.Info.Height);
            }
            if (naturalSize.Height > maxHeight && naturalSize.Height * clampedW > naturalSize.Width * maxHeight)
                bitmap = Bitmap.DecodeToHeight(stream, maxHeight);
            else if (naturalSize.Width <= clampedW)
                bitmap = new Bitmap(stream);
            else
                bitmap = Bitmap.DecodeToWidth(stream, clampedW);
            if (naturalSize.Width <= 0 || naturalSize.Height <= 0)
                naturalSize = bitmap.Size;
            return bitmap;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    internal static Bitmap? TryGet(string file, int width, out long fileLength)
    {
        fileLength = 0;
        var info = new FileInfo(file);
        if (!info.Exists) return null;
        fileLength = info.Length;
        var key = new Key(file, info.LastWriteTimeUtc.Ticks, fileLength, width);
        lock (Gate)
        {
            if (!Map.TryGetValue(key, out var node)) return null;
            Order.Remove(node);
            Order.AddFirst(node);
            return node.Value.Bitmap;
        }
    }

    internal static Bitmap? GetOrDecode(string file, int width)
    {
        var info = new FileInfo(file);
        if (!info.Exists) return null;
        var key = new Key(file, info.LastWriteTimeUtc.Ticks, info.Length, width);
        lock (Gate)
        {
            if (Map.TryGetValue(key, out var existing))
            {
                Order.Remove(existing);
                Order.AddFirst(existing);
                return existing.Value.Bitmap;
            }
        }
        var bitmap = DecodeFitted(file, width, out _);
        return Store(key, bitmap);
    }

    internal static Task<Bitmap?> GetOrDecodeAsync(string file, int width, CancellationToken cancellation = default)
    {
        var info = new FileInfo(file);
        if (!info.Exists) return Task.FromResult<Bitmap?>(null);
        var key = new Key(file, info.LastWriteTimeUtc.Ticks, info.Length, width);
        lock (Gate)
        {
            if (Map.TryGetValue(key, out var existing))
            {
                Order.Remove(existing);
                Order.AddFirst(existing);
                return Task.FromResult(existing.Value.Bitmap);
            }
        }
        return Task.Run(() =>
        {
            if (cancellation.IsCancellationRequested) return null;
            var bitmap = DecodeFitted(file, width, out _);
            return Store(key, bitmap);
        }, cancellation);
    }

    private static Bitmap? Store(Key key, Bitmap? bitmap)
    {
        bool disposeDuplicate = false;
        Bitmap? canonical;
        lock (Gate)
        {
            if (Map.TryGetValue(key, out var existing))
            {
                Order.Remove(existing);
                Order.AddFirst(existing);
                canonical = existing.Value.Bitmap;
                disposeDuplicate = bitmap != null && !ReferenceEquals(bitmap, canonical);
            }
            else
            {
                // Drop stale cached versions for the same file and target width.
                for (var cur = Order.First; cur != null;)
                {
                    var next = cur.Next;
                    var k = cur.Value.Key;
                    if (k.Width == key.Width && string.Equals(k.Path, key.Path, StringComparison.OrdinalIgnoreCase))
                    {
                        Order.Remove(cur);
                        Map.Remove(k);
                        _totalBytes -= cur.Value.Bytes;
                    }
                    cur = next;
                }
                long bytes = bitmap == null ? 0 : (long)bitmap.PixelSize.Width * bitmap.PixelSize.Height * 4;
                var node = new LinkedListNode<Entry>(new Entry(key, bitmap, bytes));
                Order.AddFirst(node);
                Map[key] = node;
                _totalBytes += bytes;
                while ((Map.Count > MaxEntries || _totalBytes > MaxBytes) && Order.Last is { } oldest)
                {
                    Order.RemoveLast();
                    Map.Remove(oldest.Value.Key);
                    _totalBytes -= oldest.Value.Bytes;
                }
                canonical = bitmap;
            }
        }
        if (disposeDuplicate) bitmap!.Dispose();
        return canonical;
    }

    internal static int Count
    {
        get { lock (Gate) return Map.Count; }
    }

    internal static long TotalBytes
    {
        get { lock (Gate) return _totalBytes; }
    }

    internal static void Clear()
    {
        lock (Gate)
        {
            Map.Clear();
            Order.Clear();
            _totalBytes = 0;
        }
    }
}
