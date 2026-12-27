using System.Buffers.Binary;
using System.Reflection;
using Keen.VRage.Core.Utils;
using Keen.VRage.Render.Textures;
using SE2DecalStudio.Content;

/// <summary>
/// What the game makes of the plugin's texture files: how many steps it can load, and so from how far away a decal can be seen. It unloads a texture of which it wants a smaller step than there is.
/// </summary>
static class TextureSteps
{
    public static void All()
    {
        // The game's own rule, a local function of FileTexture.RequestInit.
        MethodInfo? rule = Assembly.Load("VRage.Render12").GetType("Keen.VRage.Render12.Resources.ManagedResources.FileTexture")?.GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
            .SingleOrDefault(m => m.Name.Contains("GetStreamableMipLevels"));
        Scenarios.Is("textures: the game still has its rule for the steps of a texture", rule != null ? "yes" : "no", "yes");
        if (rule == null)
            return;
        int Steps(byte[] file, out ImageMetadata read)
        {
            read = ImageMetadataBlobExtractor.Extract(new MemoryStream(file));
            return (int)rule.Invoke(null, [read])!;
        }
        // Which textures near the player are looked after (NearTextures): those of which the game loads something with every quality; the lowest leaves out two steps.
        var wrong = new List<string>();
        foreach (var (width, height, compress) in new[] { (1, 1, false), (40, 200, false), (111, 112, false), (112, 112, false), (113, 113, false), (115, 60, false), (116, 60, false), (116, 116, false), (300, 20, false), (1024, 1536, false), (2049, 2049, true), (8192, 600, true) })
        {
            var output = new MemoryStream();
            Dds.Write(output, new Raster(width, height, new byte[width * height * 4]), compress);
            if (Steps(output.ToArray(), out _) > 2 != Dds.Streams(width, height, compress))
                wrong.Add($"{width} x {height}");
        }
        Scenarios.Is("textures: it is known which ones the game only shows as their small copy with the lowest quality", string.Join(", ", wrong), "");
        Type texture = rule.DeclaringType!;
        FieldInfo? Field(string name) => texture.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        Scenarios.Is("textures: the renderer still tells which are loaded", $"{Field("_resourceHandle")?.FieldType.Name} {Field("_fullyLoadedTexture") != null} {texture.Assembly.GetType("Keen.VRage.Render12.Resources.ManagedResources.ManagedTextureManagerComponent")?.GetField("_textures", BindingFlags.Instance | BindingFlags.NonPublic)?.FieldType.IsArray}", "ResourceHandle True True");
        // Sizes of pictures that players have placed, and the largest one that is stored exactly.
        foreach (var (width, height) in new[] { (8192, 1344), (4096, 1184), (3840, 2176), (2048, 2048) })
        {
            var output = new MemoryStream();
            Dds.Write(output, new Raster(width, height, new byte[width * height * 4]));
            byte[] file = output.ToArray();
            int steps = Steps(file, out ImageMetadata read);
            int left = Math.Min(read.Dimensions.X, read.Dimensions.Y) >> steps;
            Scenarios.Is($"textures: {width} x {height} as {read.Dimensions.X} x {read.Dimensions.Y} has {steps} steps, it is unloaded when it is {left} pixels large on the screen; at most {Dds.Speck}", left <= Dds.Speck ? "yes" : "no", "yes");
            if (width == 8192)
            {
                // As version 0.1.0 made it.
                BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(12), 1360);
                BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(16), 8208);
                Scenarios.Is("textures: steps of the same one with 8208 x 1360, which was gone from afar", Steps(file, out _).ToString(), "3");
            }
        }
    }
}
