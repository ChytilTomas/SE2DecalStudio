using SE2DecalStudio.Content;

internal static partial class PictureBench
{
    /// <summary>"bench-compare file.png": the same small part of pictures of 4096 x 4096, enlarged: the original, as it was shown before Phase 8 (2048 x 2048), and as it is now.</summary>
    public static void Compare(string file)
    {
        const int part = 120, times = 3, gap = 12, cell = part * times + gap;
        var kinds = new[] { (2, 2000, 1000), (1, 1000, 1000), (3, 3750, 1990), (4, 1050, 1800) };
        var sheet = new byte[(cell * 3 + gap) * (cell * kinds.Length + gap) * 4];
        Array.Fill(sheet, (byte)255);
        for (int row = 0; row < kinds.Length; row++)
        {
            var (kind, left, top) = kinds[row];
            var original = new Raster(4096, 4096, Kinds[kind].Draw(4096));
            using var texture = new MemoryStream();
            Dds.Write(texture, original);
            var now = Bc7Reader.Picture(texture.ToArray(), 4096, 4096);
            Raster before = original.Resized(2048, 2048);
            Raster[] shown = [original, before, now];
            for (int column = 0; column < 3; column++)
                for (int y = 0; y < part * times; y++)
                    for (int x = 0; x < part * times; x++)
                    {
                        // As the graphics card mixes neighbours when it comes close.
                        double scale = shown[column].Width / 4096.0, u = (left + (x + 0.5) / times) * scale - 0.5, v = (top + (y + 0.5) / times) * scale - 0.5;
                        int iu = (int)u, iv = (int)v, to = ((gap + row * cell + y) * (cell * 3 + gap) + gap + column * cell + x) * 4;
                        double fu = u - iu, fv = v - iv;
                        for (int c = 0; c < 3; c++)
                        {
                            double At(int dx, int dy)
                            {
                                int i = ((iv + dy) * shown[column].Width + iu + dx) * 4;
                                double a = shown[column].Pixels[i + 3] / 255.0;
                                return shown[column].Pixels[i + c] * a + 90 * (1 - a);
                            }
                            sheet[to + c] = (byte)Math.Round((At(0, 0) * (1 - fu) + At(1, 0) * fu) * (1 - fv) + (At(0, 1) * (1 - fu) + At(1, 1) * fu) * fv);
                        }
                    }
        }
        File.WriteAllBytes(file, new Raster(cell * 3 + gap, cell * kinds.Length + gap, sheet).ToPng());
    }
}
