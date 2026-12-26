using System.Buffers.Binary;
using System.IO.Compression;

namespace SE2DecalStudio.Content;

/// <summary>
/// Writes pictures as PNG on several threads at once, which for large ones takes a tenth of the time, and takes everything out of a PNG that is not the picture.
/// Nothing is lost: a decal's picture is kept as the player had it, and textures of any kind are made from that. Slow: never on the game's threads.
/// </summary>
internal static class PngFile
{
    private static ReadOnlySpan<byte> Signature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static uint Chunk(ReadOnlySpan<byte> name) => BinaryPrimitives.ReadUInt32BigEndian(name);
    private static readonly uint First = Chunk("IHDR"u8), Data = Chunk("IDAT"u8), Last = Chunk("IEND"u8);
    private static readonly uint[] Needed = [First, Chunk("PLTE"u8), Chunk("tRNS"u8), Data, Last];
    private static readonly uint[] Harmless = [.. Needed, Chunk("gAMA"u8), Chunk("cHRM"u8), Chunk("sRGB"u8), Chunk("sBIT"u8), Chunk("pHYs"u8)];
    private const int PartSize = 4 << 20;       // pixels' bytes that one thread packs

    /// <summary>
    /// Width and height of a stored picture, from its header alone. Null if it is not a PNG as the plugin writes them: nothing else can be in it, neither text
    /// nor packed data that could be of any size once it is unpacked.
    /// </summary>
    public static (int Width, int Height)? SizeOf(ReadOnlySpan<byte> png)
    {
        (int, int)? size = null;
        return Walk(png, (type, content) =>
        {
            if (!Harmless.Contains(type) || size == null != (type == First))
                return false;
            if (type != First)
                return true;
            if (content.Length != 13)
                return false;
            uint width = BinaryPrimitives.ReadUInt32BigEndian(content), height = BinaryPrimitives.ReadUInt32BigEndian(content[4..]);
            if (width > Raster.MaxSide || height > Raster.MaxSide || !Raster.IsUsable((int)width, (int)height))
                return false;
            size = ((int)width, (int)height);
            return true;
        }) ? size : null;
    }

    /// <summary>The same file without texts, camera data and whatever else programs put there. Null if it cannot be kept: more than 8 bits for each colour, or damaged.</summary>
    public static byte[]? Plain(byte[] file)
    {
        using var kept = new MemoryStream(file.Length);
        kept.Write(Signature);
        bool usable = false;
        return Walk(file, (type, content) =>
        {
            if (type == First)
                usable = content.Length == 13 && content[8] <= 8;
            if (Needed.Contains(type))
                Put(kept, type, content);
            return usable;
        }) ? kept.ToArray() : null;
    }

    private delegate bool Look(uint type, ReadOnlySpan<byte> content);

    private static bool Walk(ReadOnlySpan<byte> png, Look look)
    {
        if (!png.StartsWith(Signature))
            return false;
        for (int at = 8; at <= png.Length - 12;)
        {
            uint length = BinaryPrimitives.ReadUInt32BigEndian(png[at..]), type = Chunk(png[(at + 4)..]);
            if (length > png.Length - at - 12 || !look(type, png.Slice(at + 8, (int)length)))
                return false;
            at += (int)length + 12;
            if (type == Last)
                return at == png.Length;
        }
        return false;
    }

    private static void Put(Stream output, uint type, ReadOnlySpan<byte> content)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, content.Length);
        output.Write(number);
        BinaryPrimitives.WriteUInt32BigEndian(number, type);
        output.Write(number);
        uint sum = Crc(Crc(uint.MaxValue, number), content);
        output.Write(content);
        BinaryPrimitives.WriteUInt32BigEndian(number, ~sum);
        output.Write(number);
    }

    /// <summary>The same picture always becomes the same file.</summary>
    public static byte[] Of(Raster picture)
    {
        int row = picture.Width * 4, rows = Math.Max(1, PartSize / row), parts = (picture.Height + rows - 1) / rows;
        var packed = new byte[parts][];
        var sums = new (uint Sum, long Length)[parts];
        Crew.For(parts, part =>
        {
            int first = part * rows, count = Math.Min(rows, picture.Height - first);
            var lines = new byte[count * (row + 1)];
            var best = new byte[row];
            var tried = new byte[row];
            for (int i = 0; i < count; i++)
                Filter(picture.Pixels, first + i, row, lines.AsSpan(i * (row + 1), row + 1), ref best, ref tried);
            sums[part] = (Adler(lines), lines.Length);
            // Each part ends on a whole byte and does not say that it is the last one: then they can simply follow each other.
            var output = new MemoryStream(lines.Length / 3);
            var deflate = new DeflateStream(output, CompressionLevel.Optimal, true);
            deflate.Write(lines);
            deflate.Flush();
            long length = output.Length;
            deflate.Dispose();
            packed[part] = output.GetBuffer().AsSpan(0, (int)(part == parts - 1 ? output.Length : length)).ToArray();
        });

        using var file = new MemoryStream(packed.Sum(p => p.Length + 12) + 100);
        file.Write(Signature);
        Span<byte> header = stackalloc byte[13];
        header.Clear();
        BinaryPrimitives.WriteInt32BigEndian(header, picture.Width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], picture.Height);
        (header[8], header[9]) = (8, 6);        // red, green, blue and opacity, 8 bits each
        Put(file, First, header);
        Put(file, Data, [0x78, 0x9C]);
        uint sum = 1;
        foreach (byte[] part in packed)
            Put(file, Data, part);
        foreach (var (own, length) in sums)
            sum = Joined(sum, own, length);
        BinaryPrimitives.WriteUInt32BigEndian(header, sum);
        Put(file, Data, header[..4]);
        Put(file, Last, []);
        return file.ToArray();
    }

    /// <summary>One line as the difference from what is around it, in the way that leaves the smallest numbers.</summary>
    private static void Filter(byte[] pixels, int y, int row, Span<byte> line, ref byte[] best, ref byte[] tried)
    {
        ReadOnlySpan<byte> own = pixels.AsSpan(y * row, row), above = y == 0 ? default : pixels.AsSpan((y - 1) * row, row);
        long least = long.MaxValue;
        for (int kind = 0; kind <= 4; kind++)
        {
            if (kind == 3 || (y == 0 && kind > 1))
                continue;
            Span<byte> to = tried;
            switch (kind)
            {
                case 0:
                    own.CopyTo(to);
                    break;
                case 1:
                    own[..4].CopyTo(to);
                    for (int i = 4; i < row; i++)
                        to[i] = (byte)(own[i] - own[i - 4]);
                    break;
                case 2:
                    for (int i = 0; i < row; i++)
                        to[i] = (byte)(own[i] - above[i]);
                    break;
                case 4:
                    for (int i = 0; i < 4; i++)
                        to[i] = (byte)(own[i] - above[i]);
                    for (int i = 4; i < row; i++)
                    {
                        int left = own[i - 4], up = above[i], corner = above[i - 4], a = Math.Abs(up - corner), b = Math.Abs(left - corner), c = Math.Abs(left + up - 2 * corner);
                        to[i] = (byte)(own[i] - (a <= b && a <= c ? left : b <= c ? up : corner));
                    }
                    break;
            }
            long size = 0;
            foreach (byte value in to)
                size += value < 128 ? value : 256 - value;
            if (kind == 0)
                size += size / 4;       // drawings pack better with it than this sum tells, photographs do not
            if (size >= least)
                continue;
            (least, line[0]) = (size, (byte)kind);
            (best, tried) = (tried, best);
        }
        best.CopyTo(line[1..]);
    }

    private const uint Prime = 65521;

    private static uint Adler(ReadOnlySpan<byte> data)
    {
        uint a = 1, b = 0;
        while (data.Length > 0)
        {
            ReadOnlySpan<byte> some = data[..Math.Min(data.Length, 5552)];
            foreach (byte value in some)
                b += a += value;
            (a, b) = (a % Prime, b % Prime);
            data = data[some.Length..];
        }
        return b << 16 | a;
    }

    /// <summary>The sum of two parts one after the other.</summary>
    private static uint Joined(uint first, uint second, long length)
    {
        ulong a = first & 0xFFFF, b = first >> 16, c = second & 0xFFFF, d = second >> 16, n = (ulong)(length % Prime);
        ulong low = (a + c + Prime - 1) % Prime, high = (b + d + n * (a + Prime - 1)) % Prime;
        return (uint)(high << 16 | low);
    }

    private static readonly uint[][] Tables = MakeTables();

    private static uint[][] MakeTables()
    {
        uint[][] tables = [.. Enumerable.Range(0, 8).Select(_ => new uint[256])];
        for (uint i = 0; i < 256; i++)
        {
            uint value = i;
            for (int bit = 0; bit < 8; bit++)
                value = (value & 1) != 0 ? 0xEDB88320 ^ value >> 1 : value >> 1;
            tables[0][i] = value;
        }
        for (int table = 1; table < 8; table++)
            for (int i = 0; i < 256; i++)
                tables[table][i] = tables[table - 1][i] >> 8 ^ tables[0][tables[table - 1][i] & 0xFF];
        return tables;
    }

    private static uint Crc(uint sum, ReadOnlySpan<byte> data)
    {
        uint[][] t = Tables;
        for (; data.Length >= 8; data = data[8..])
        {
            uint low = BinaryPrimitives.ReadUInt32LittleEndian(data) ^ sum, high = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
            sum = t[7][low & 0xFF] ^ t[6][low >> 8 & 0xFF] ^ t[5][low >> 16 & 0xFF] ^ t[4][low >> 24] ^ t[3][high & 0xFF] ^ t[2][high >> 8 & 0xFF] ^ t[1][high >> 16 & 0xFF] ^ t[0][high >> 24];
        }
        foreach (byte value in data)
            sum = t[0][(sum ^ value) & 0xFF] ^ sum >> 8;
        return sum;
    }
}
