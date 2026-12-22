// parents: @.frostline/graph/m-screen.xml
using System.IO.Compression;

namespace E2E;

// Minimal PNG reader (8-bit RGB/RGBA, non-interlaced) so the suite can compare
// saved screenshots pixel by pixel without an image library.
public sealed record Png
{
    public int Width { get; private init; }
    public int Height { get; private init; }
    public int Channels { get; private init; }
    public byte[] Pixels { get; private init; } = [];
    public byte[] Raw { get; private init; } = [];

    public static Png Load(string path)
    {
        byte[] file = File.ReadAllBytes(path);
        var png = new Png { Raw = file };
        if (file.Length < 24 || file[0] != 0x89 || file[1] != 0x50 || file[2] != 0x4E || file[3] != 0x47) throw new InvalidDataException($"{path}: not a PNG");
        int pos = 8; var idat = new MemoryStream();
        while (pos + 12 <= file.Length)
        {
            int len = Bee(file, pos); string type = System.Text.Encoding.ASCII.GetString(file, pos + 4, 4);
            byte[] data = file[(pos + 8)..(pos + 8 + len)];
            if (type == "IHDR")
            {
                png = png with { Width = Bee(data, 0), Height = Bee(data, 4), Channels = data[9] == 6 ? 4 : data[9] == 2 ? 3 : throw new InvalidDataException($"{path}: unsupported color type {data[9]}") };
                if (data[8] != 8 || data[12] != 0) throw new InvalidDataException($"{path}: unsupported bit depth/interlace");
            }
            else if (type == "IDAT") idat.Write(data);
            else if (type == "IEND") break;
            pos += 12 + len;
        }
        idat.Position = 0;
        using var zlib = new ZLibStream(idat, CompressionMode.Decompress);
        using var inflated = new MemoryStream(); zlib.CopyTo(inflated);
        byte[] src = inflated.ToArray();
        int stride = png.Width * png.Channels, bpp = png.Channels;
        if (src.Length < (stride + 1) * png.Height) throw new InvalidDataException($"{path}: truncated PNG data");
        var dst = new byte[stride * png.Height];
        for (int y = 0; y < png.Height; y++)
        {
            int filter = src[y * (stride + 1)];
            for (int x = 0; x < stride; x++)
            {
                int i = y * (stride + 1) + 1 + x, v = src[i];
                int a = x >= bpp ? dst[y * stride + x - bpp] : 0, b = y > 0 ? dst[(y - 1) * stride + x] : 0, c = x >= bpp && y > 0 ? dst[(y - 1) * stride + x - bpp] : 0;
                dst[y * stride + x] = filter switch
                {
                    0 => (byte)v,
                    1 => (byte)(v + a),
                    2 => (byte)(v + b),
                    3 => (byte)(v + (a + b) / 2),
                    4 => (byte)(v + Paeth(a, b, c)),
                    _ => throw new InvalidDataException($"{path}: filter {filter}")
                };
            }
        }
        return png with { Pixels = dst };
    }

    static int Bee(byte[] b, int o) => (b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3];
    static int Paeth(int a, int b, int c) { int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c); return pa <= pb && pa <= pc ? a : pb <= pc ? b : c; }

    public (byte R, byte G, byte B, byte A) At(int x, int y)
    {
        if (x < 0 || y < 0 || x >= Width || y >= Height) throw new ArgumentOutOfRangeException(nameof(x), $"pixel {x},{y} outside {Width}x{Height}");
        int i = y * Width * Channels + x * Channels;
        return (Pixels[i], Pixels[i + 1], Pixels[i + 2], Channels == 4 ? Pixels[i + 3] : (byte)255);
    }

    // Compare every pixel of a crop against the same region of a full frame.
    public static int CountDifferences(Png crop, Png full, int ox, int oy)
    {
        if (crop.Width + ox > full.Width || crop.Height + oy > full.Height) throw new InvalidDataException("crop exceeds full frame");
        int diff = 0;
        for (int y = 0; y < crop.Height; y++)
            for (int x = 0; x < crop.Width; x++)
                if (crop.At(x, y) != full.At(x + ox, y + oy)) diff++;
        return diff;
    }
}
