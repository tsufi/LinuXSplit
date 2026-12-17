using System.Buffers.Binary;
using System.IO.Compression;

namespace LinuxSplit.Visual;

public sealed class ImageFormatException(string message) : Exception(message);

/// <summary>A normalized rectangle (0..1 of the frame), so rules do not depend on one resolution.</summary>
public readonly record struct NormRect(double X, double Y, double W, double H)
{
    public static readonly NormRect Full = new(0, 0, 1, 1);
    public bool IsValid => W > 0 && H > 0 && X >= 0 && Y >= 0 && X + W <= 1.000001 && Y + H <= 1.000001 &&
        double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(W) && double.IsFinite(H);
    public NormRect Clamp()
    {
        double x = Math.Clamp(X, 0, 1), y = Math.Clamp(Y, 0, 1);
        return new(x, y, Math.Clamp(W, 0, 1 - x), Math.Clamp(H, 0, 1 - y));
    }
    /// <summary>Pixel rectangle in an image of the given size (at least 1×1).</summary>
    public (int X, int Y, int W, int H) ToPixels(int width, int height)
    {
        var c = Clamp();
        int x = (int)Math.Floor(c.X * width), y = (int)Math.Floor(c.Y * height);
        x = Math.Min(x, width - 1); y = Math.Min(y, height - 1);
        // Cover the whole region (edges rounded outwards; tiny epsilon so exact edges do not add a pixel).
        int x1 = (int)Math.Ceiling((c.X + c.W) * width - 1e-9), y1 = (int)Math.Ceiling((c.Y + c.H) * height - 1e-9);
        int w = Math.Max(1, Math.Min(x1, width) - x), h = Math.Max(1, Math.Min(y1, height) - y);
        return (x, y, w, h);
    }
}

/// <summary>
/// An 8-bit RGBA image (row-major, 4 bytes per pixel). Includes a small PNG codec (no third-party dependency):
/// decodes non-interlaced and Adam7 PNGs with bit depth 1–16 in every colour type; encodes lossless RGBA PNGs.
/// </summary>
public sealed class RgbaImage
{
    public const int MaxDimension = 8192;
    public const long MaxPixels = 40_000_000;

    public int Width { get; }
    public int Height { get; }
    public byte[] Pixels { get; }

    public RgbaImage(int width, int height, byte[]? pixels = null)
    {
        if (width <= 0 || height <= 0 || width > MaxDimension || height > MaxDimension || (long)width * height > MaxPixels)
            throw new ImageFormatException($"Unsupported image size {width}×{height} (maximum {MaxDimension}×{MaxDimension}).");
        Width = width; Height = height;
        Pixels = pixels ?? new byte[width * height * 4];
        if (Pixels.Length != width * height * 4) throw new ArgumentException("Pixel buffer size does not match.");
    }

    public static RgbaImage Solid(int w, int h, byte r, byte g, byte b, byte a = 255)
    {
        var img = new RgbaImage(w, h);
        for (int i = 0; i < img.Pixels.Length; i += 4) { img.Pixels[i] = r; img.Pixels[i + 1] = g; img.Pixels[i + 2] = b; img.Pixels[i + 3] = a; }
        return img;
    }

    public RgbaImage Crop(int x, int y, int w, int h)
    {
        if (x < 0 || y < 0 || w <= 0 || h <= 0 || x + w > Width || y + h > Height) throw new ArgumentOutOfRangeException(nameof(x), "Crop outside the image.");
        var o = new RgbaImage(w, h);
        for (int row = 0; row < h; row++) Buffer.BlockCopy(Pixels, ((y + row) * Width + x) * 4, o.Pixels, row * w * 4, w * 4);
        return o;
    }

    public RgbaImage Crop(NormRect r) { var p = r.ToPixels(Width, Height); return Crop(p.X, p.Y, p.W, p.H); }

    public RgbaImage Clone() => new(Width, Height, (byte[])Pixels.Clone());

    /// <summary>Area-averaging resize (box filter); used to bring a region to the reference size.</summary>
    public RgbaImage Resize(int w, int h)
    {
        if (w == Width && h == Height) return this;
        var o = new RgbaImage(w, h);
        double sx = (double)Width / w, sy = (double)Height / h;
        for (int y = 0; y < h; y++)
        {
            int y0 = (int)(y * sy), y1 = Math.Max(y0 + 1, Math.Min(Height, (int)Math.Ceiling((y + 1) * sy)));
            for (int x = 0; x < w; x++)
            {
                int x0 = (int)(x * sx), x1 = Math.Max(x0 + 1, Math.Min(Width, (int)Math.Ceiling((x + 1) * sx)));
                long r = 0, g = 0, b = 0, a = 0; int n = 0;
                for (int yy = y0; yy < y1; yy++)
                    for (int xx = x0; xx < x1; xx++)
                    {
                        int i = (yy * Width + xx) * 4;
                        r += Pixels[i]; g += Pixels[i + 1]; b += Pixels[i + 2]; a += Pixels[i + 3]; n++;
                    }
                int j = (y * w + x) * 4;
                o.Pixels[j] = (byte)(r / n); o.Pixels[j + 1] = (byte)(g / n); o.Pixels[j + 2] = (byte)(b / n); o.Pixels[j + 3] = (byte)(a / n);
            }
        }
        return o;
    }

    // ---------------- PNG ----------------

    private static readonly byte[] Signature = [137, 80, 78, 71, 13, 10, 26, 10];

    public static bool LooksLikePng(ReadOnlySpan<byte> data) => data.Length >= 8 && data[..8].SequenceEqual(Signature);

    /// <summary>Reads only the header (size check without decoding).</summary>
    public static (int Width, int Height) PngSize(ReadOnlySpan<byte> data)
    {
        if (!LooksLikePng(data) || data.Length < 33 || !data.Slice(12, 4).SequenceEqual("IHDR"u8)) throw new ImageFormatException("Not a PNG image.");
        return ((int)BinaryPrimitives.ReadUInt32BigEndian(data[16..]), (int)BinaryPrimitives.ReadUInt32BigEndian(data[20..]));
    }

    public static RgbaImage LoadPng(string path) => DecodePng(File.ReadAllBytes(path));

    public static RgbaImage DecodePng(byte[] data)
    {
        if (!LooksLikePng(data)) throw new ImageFormatException("Not a PNG image.");
        int pos = 8, width = 0, height = 0, depth = 0, colorType = 0, interlace = 0;
        byte[]? palette = null, trns = null;
        using var idat = new MemoryStream();
        bool header = false, end = false;
        while (pos + 12 <= data.Length && !end)
        {
            int len = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos));
            if (len < 0 || pos + 12 + (long)len > data.Length) throw new ImageFormatException("Truncated PNG chunk.");
            var type = data.AsSpan(pos + 4, 4);
            var body = data.AsSpan(pos + 8, len);
            if (type.SequenceEqual("IHDR"u8))
            {
                if (len != 13) throw new ImageFormatException("Invalid PNG header.");
                width = (int)BinaryPrimitives.ReadUInt32BigEndian(body); height = (int)BinaryPrimitives.ReadUInt32BigEndian(body[4..]);
                depth = body[8]; colorType = body[9]; interlace = body[12];
                if (body[10] != 0 || body[11] != 0 || interlace > 1) throw new ImageFormatException("Unsupported PNG compression/filter/interlace method.");
                bool ok = colorType switch { 0 => depth is 1 or 2 or 4 or 8 or 16, 3 => depth is 1 or 2 or 4 or 8, 2 or 4 or 6 => depth is 8 or 16, _ => false };
                if (!ok) throw new ImageFormatException($"Unsupported PNG colour type {colorType} / bit depth {depth}.");
                header = true;
            }
            else if (type.SequenceEqual("PLTE"u8)) palette = body.ToArray();
            else if (type.SequenceEqual("tRNS"u8)) trns = body.ToArray();
            else if (type.SequenceEqual("IDAT"u8)) { if (idat.Length + len > 256L * 1024 * 1024) throw new ImageFormatException("PNG data too large."); idat.Write(body); }
            else if (type.SequenceEqual("IEND"u8)) end = true;
            pos += 12 + len;
        }
        if (!header) throw new ImageFormatException("PNG has no header.");
        if (colorType == 3 && palette is null) throw new ImageFormatException("Palette PNG without palette.");
        var img = new RgbaImage(width, height); // validates the size limits
        int channels = colorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, _ => 4 };
        int bitsPerPixel = channels * depth;
        int bpp = Math.Max(1, bitsPerPixel / 8);

        idat.Position = 0;
        using var z = new ZLibStream(idat, CompressionMode.Decompress);
        var passes = interlace == 0
            ? new[] { (0, 0, 1, 1) }
            : new[] { (0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2) };
        foreach (var (x0, y0, dx, dy) in passes)
        {
            int pw = (width - x0 + dx - 1) / dx, ph = (height - y0 + dy - 1) / dy;
            if (pw <= 0 || ph <= 0) continue;
            int stride = (pw * bitsPerPixel + 7) / 8;
            var prev = new byte[stride];
            var cur = new byte[stride];
            for (int row = 0; row < ph; row++)
            {
                int filter = z.ReadByte();
                if (filter < 0) throw new ImageFormatException("Truncated PNG image data.");
                z.ReadExactly(cur);
                Unfilter(filter, cur, prev, bpp);
                for (int i = 0; i < pw; i++)
                    WritePixel(img, x0 + i * dx, y0 + row * dy, cur, i, colorType, depth, palette, trns);
                (prev, cur) = (cur, prev);
            }
        }
        return img;
    }

    private static void Unfilter(int filter, byte[] cur, byte[] prev, int bpp)
    {
        switch (filter)
        {
            case 0: break;
            case 1: for (int i = bpp; i < cur.Length; i++) cur[i] += cur[i - bpp]; break;
            case 2: for (int i = 0; i < cur.Length; i++) cur[i] += prev[i]; break;
            case 3: for (int i = 0; i < cur.Length; i++) cur[i] += (byte)(((i >= bpp ? cur[i - bpp] : 0) + prev[i]) / 2); break;
            case 4:
                for (int i = 0; i < cur.Length; i++)
                {
                    int a = i >= bpp ? cur[i - bpp] : 0, b = prev[i], c = i >= bpp ? prev[i - bpp] : 0;
                    int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
                    cur[i] += (byte)(pa <= pb && pa <= pc ? a : pb <= pc ? b : c);
                }
                break;
            default: throw new ImageFormatException($"Invalid PNG filter {filter}.");
        }
    }

    private static int Sample(byte[] row, int index, int depth)
    {
        if (depth == 8) return row[index];
        if (depth == 16) return row[index * 2]; // high byte
        int perByte = 8 / depth, b = row[index / perByte], shift = 8 - depth * (index % perByte + 1);
        int v = (b >> shift) & ((1 << depth) - 1);
        return v * 255 / ((1 << depth) - 1);
    }

    private static int RawSample(byte[] row, int index, int depth)
    {
        if (depth == 16) return (row[index * 2] << 8) | row[index * 2 + 1];
        if (depth == 8) return row[index];
        int perByte = 8 / depth, b = row[index / perByte], shift = 8 - depth * (index % perByte + 1);
        return (b >> shift) & ((1 << depth) - 1);
    }

    private static void WritePixel(RgbaImage img, int x, int y, byte[] row, int i, int colorType, int depth, byte[]? palette, byte[]? trns)
    {
        int o = (y * img.Width + x) * 4;
        var p = img.Pixels;
        switch (colorType)
        {
            case 0:
                {
                    int g = Sample(row, i, depth);
                    p[o] = p[o + 1] = p[o + 2] = (byte)g;
                    p[o + 3] = trns is { Length: >= 2 } && RawSample(row, i, depth) == ((trns[0] << 8) | trns[1]) ? (byte)0 : (byte)255;
                    break;
                }
            case 2:
                p[o] = (byte)Sample(row, i * 3, depth); p[o + 1] = (byte)Sample(row, i * 3 + 1, depth); p[o + 2] = (byte)Sample(row, i * 3 + 2, depth);
                p[o + 3] = trns is { Length: >= 6 } && RawSample(row, i * 3, depth) == ((trns[0] << 8) | trns[1]) &&
                    RawSample(row, i * 3 + 1, depth) == ((trns[2] << 8) | trns[3]) && RawSample(row, i * 3 + 2, depth) == ((trns[4] << 8) | trns[5]) ? (byte)0 : (byte)255;
                break;
            case 3:
                {
                    int idx = RawSample(row, i, depth);
                    if (idx * 3 + 2 >= palette!.Length) throw new ImageFormatException("PNG palette index out of range.");
                    p[o] = palette[idx * 3]; p[o + 1] = palette[idx * 3 + 1]; p[o + 2] = palette[idx * 3 + 2];
                    p[o + 3] = trns is not null && idx < trns.Length ? trns[idx] : (byte)255;
                    break;
                }
            case 4:
                p[o] = p[o + 1] = p[o + 2] = (byte)Sample(row, i * 2, depth); p[o + 3] = (byte)Sample(row, i * 2 + 1, depth);
                break;
            default:
                p[o] = (byte)Sample(row, i * 4, depth); p[o + 1] = (byte)Sample(row, i * 4 + 1, depth);
                p[o + 2] = (byte)Sample(row, i * 4 + 2, depth); p[o + 3] = (byte)Sample(row, i * 4 + 3, depth);
                break;
        }
    }

    /// <summary>Lossless RGBA PNG (Up filter, optimal deflate).</summary>
    public byte[] EncodePng()
    {
        using var ms = new MemoryStream();
        ms.Write(Signature);
        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr, (uint)Width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr[4..], (uint)Height);
        ihdr[8] = 8; ihdr[9] = 6; ihdr[10] = 0; ihdr[11] = 0; ihdr[12] = 0;
        WriteChunk(ms, "IHDR"u8, ihdr);
        using (var raw = new MemoryStream())
        {
            using (var z = new ZLibStream(raw, CompressionLevel.Optimal, leaveOpen: true))
            {
                int stride = Width * 4;
                var line = new byte[stride + 1];
                for (int y = 0; y < Height; y++)
                {
                    line[0] = (byte)(y == 0 ? 0 : 2);
                    for (int i = 0; i < stride; i++)
                        line[i + 1] = (byte)(Pixels[y * stride + i] - (y == 0 ? 0 : Pixels[(y - 1) * stride + i]));
                    z.Write(line);
                }
            }
            WriteChunk(ms, "IDAT"u8, raw.ToArray());
        }
        WriteChunk(ms, "IEND"u8, []);
        return ms.ToArray();
    }

    public void SavePng(string path) => Storage.WriteAtomic(path, EncodePng());

    private static void WriteChunk(Stream s, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(len, (uint)data.Length);
        s.Write(len);
        s.Write(type);
        s.Write(data);
        uint crc = Crc32(type, 0xFFFFFFFF);
        crc = Crc32(data, crc) ^ 0xFFFFFFFF;
        BinaryPrimitives.WriteUInt32BigEndian(len, crc);
        s.Write(len);
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        uint c = (uint)n;
        for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    private static uint Crc32(ReadOnlySpan<byte> data, uint crc)
    {
        foreach (byte b in data) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }
}
