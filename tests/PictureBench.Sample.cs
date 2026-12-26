using SE2DecalStudio.Content;

internal static partial class PictureBench
{
    /// <summary>"make-sample file.png": the picture for the test in the game. 8192 x 4096: left lettering of all sizes and a fine pattern, right a photograph and a transparent shape.</summary>
    public static void Sample(string file)
    {
        const int half = 4096;
        byte[] letters = Kinds[2].Draw(half), pattern = Kinds[1].Draw(half), photo = Kinds[0].Draw(half), soft = Kinds[3].Draw(half);
        var pixels = new byte[half * 2 * half * 4];
        for (int y = 0; y < half; y++)
        {
            Buffer.BlockCopy(y < half * 3 / 4 ? letters : pattern, y * half * 4, pixels, y * half * 8, half * 4);
            Buffer.BlockCopy(y < half / 2 ? photo : soft, (y < half / 2 ? y : (y - half / 2) * 2) * half * 4, pixels, y * half * 8 + half * 4, half * 4);
        }
        File.WriteAllBytes(file, new Raster(half * 2, half, pixels).ToPng());
    }
}
