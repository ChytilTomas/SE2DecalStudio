using System.Buffers.Binary;
using SE2DecalStudio.Content;

/// <summary>Reads the largest copy of a texture file again. Only what the plugin writes; checked against the decoder of another program, see tests/check-bc7.py.</summary>
internal static class Bc7Reader
{
    private static readonly int[] Steps16 = [0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64], Steps8 = [0, 9, 18, 27, 37, 46, 55, 64];

    public static (int Width, int Height, int Format, int Mips, byte[] Pixels) Read(byte[] dds)
    {
        int At(int offset) => BinaryPrimitives.ReadInt32LittleEndian(dds.AsSpan(offset));
        int height = At(12), width = At(16), format = At(128);
        if (format == 29)
            return (width, height, format, At(28), dds.AsSpan(148, width * height * 4).ToArray());
        var pixels = new byte[width * height * 4];
        Parallel.For(0, height / 4, by =>
        {
            for (int bx = 0; bx < width / 4; bx++)
                Block(dds.AsSpan(148 + (by * (width / 4) + bx) * 16, 16), pixels, width * 4, by * 4, bx * 4);
        });
        return (width, height, format, At(28), pixels);
    }

    /// <summary>The picture in a texture, without the border that <see cref="Dds"/> gives it.</summary>
    public static Raster Picture(byte[] dds, int width, int height)
    {
        var (wide, _, _, _, all) = Read(dds);
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
            all.AsSpan(((y + Dds.Border) * wide + Dds.Border) * 4, width * 4).CopyTo(pixels.AsSpan(y * width * 4));
        return new Raster(width, height, pixels);
    }

    private static void Block(ReadOnlySpan<byte> block, byte[] to, int row, int y, int x)
    {
        UInt128 bits = BinaryPrimitives.ReadUInt128LittleEndian(block);
        int Take(int count)
        {
            int value = (int)(uint)(bits & ((UInt128.One << count) - 1));
            bits >>= count;
            return value;
        }
        if ((block[0] & 0x7F) == 0x40)
        {
            Take(7);
            var ends = new int[2, 4];
            for (int c = 0; c < 4; c++)
                (ends[0, c], ends[1, c]) = (Take(7) << 1, Take(7) << 1);
            for (int e = 0; e < 2; e++)
            {
                int shared = Take(1);
                for (int c = 0; c < 4; c++)
                    ends[e, c] |= shared;
            }
            for (int i = 0; i < 16; i++)
            {
                int w = Steps16[Take(i == 0 ? 3 : 4)];
                for (int c = 0; c < 4; c++)
                    to[(y + i / 4) * row + (x + i % 4) * 4 + c] = (byte)((ends[0, c] * (64 - w) + ends[1, c] * w + 32) >> 6);
            }
            return;
        }
        if ((block[0] & 3) != 2)
            throw new InvalidDataException("not a mode the plugin writes");
        Take(2);
        int shape = Take(6);
        var four = new int[4, 3];
        for (int c = 0; c < 3; c++)
            for (int e = 0; e < 4; e++)
                four[e, c] = Take(6) << 1;
        for (int half = 0; half < 2; half++)
        {
            int shared = Take(1);
            for (int e = half * 2; e < half * 2 + 2; e++)
                for (int c = 0; c < 3; c++)
                    four[e, c] = (four[e, c] | shared) << 1 | (four[e, c] | shared) >> 6;
        }
        for (int i = 0; i < 16; i++)
        {
            int half = Bc7.Shapes[shape] >> i & 1, w = Steps8[Take(i == 0 || i == Bc7.Anchors[shape] ? 2 : 3)];
            for (int c = 0; c < 3; c++)
                to[(y + i / 4) * row + (x + i % 4) * 4 + c] = (byte)((four[half * 2, c] * (64 - w) + four[half * 2 + 1, c] * w + 32) >> 6);
            to[(y + i / 4) * row + (x + i % 4) * 4 + 3] = 255;
        }
    }
}
