using SE2DecalStudio;
using static Scenarios;

/// <summary>A PC that never had Decal Studio: nothing of its own is there yet, and nothing has to be.</summary>
static class FirstStart
{
    public static void All(string root)
    {
        string own = Path.Combine(root, "DecalStudio"), file = Path.Combine(own, "decal-studio.json"), fresh = new TestDecalSettings().ToString();
        Console.WriteLine("-- settings");
        Is("no folder at all: the defaults", Directory.Exists(own) + ", " + (TestDecalSettings.Load().ToString() == fresh), "False, True");
        Directory.CreateDirectory(own);     // as the log does when the plugin starts
        Is("an empty folder: the defaults", TestDecalSettings.Load().ToString(), fresh);
        Is("and a file to change", File.Exists(file) + "", "True");
        TestDecalSettings.Load().Remember(s => s.Projection = DecalProjection.Wrap);
        Is("a choice is remembered", TestDecalSettings.Load().Projection + "", "Wrap");
        File.WriteAllText(file, "{ \"Depth\": 1, // mine\n }");
        Is("a file with only one value", $"{TestDecalSettings.Load().Depth}, {TestDecalSettings.Load().RecoveryCopies}", "1, 10");
        File.WriteAllText(file, "{ \"Depth\": 99, \"MaxDistance\": -1 }");
        Is("values that make no sense", $"{TestDecalSettings.Load().Depth}, {TestDecalSettings.Load().MaxDistance}", "5, 1");
        File.WriteAllText(file, "not a settings file");
        Is("a broken file: the defaults, and it stays", $"{TestDecalSettings.Load().ToString() == fresh}, {File.ReadAllText(file)}", "True, not a settings file");
    }
}
