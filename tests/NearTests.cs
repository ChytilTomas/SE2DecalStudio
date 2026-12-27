using SE2DecalStudio;
using SE2DecalStudio.Content;

/// <summary>Textures near the player that the game leaves out: when the plugin loads them itself, and when it lets go.</summary>
internal static class NearTests
{
    private const long MB = 1 << 20;

    /// <summary>A texture on one decal, in a game that loads it or does not.</summary>
    private sealed class Picture(string name, float side, long bytes = 12 * MB)
    {
        public float Distance;
        /// <summary>Whether the game asks for it, and whether it can be loaded at all.</summary>
        public bool Asked = true, Loadable = true, Held;
        public bool Loaded => Loadable && (Asked || Held);
        public NearTextures<Picture>.Seen Seen => new(this, Distance, NearTextures<Picture>.ReachOf(Distance, side), bytes, Loaded);
        public override string ToString() => name;
    }

    private sealed class World(long most, params Picture[] pictures)
    {
        private readonly NearTextures<Picture> _near = new(most);
        public readonly List<Picture> Shown = [.. pictures];
        public readonly List<string> Log = [];
        public long Now = 1000;
        public int Held => _near.Held;

        public World Seconds(int count)
        {
            for (int i = 0; i < count; i++, Now += 1000)
            {
                var (load, release, failed) = _near.Decide(Shown.Select(p => p.Seen).ToList(), Now);
                foreach (Picture p in release) { p.Held = false; Log.Add($"-{p}"); }
                foreach (var m in load) { m.Seen.Texture.Held = true; Log.Add($"+{m.Seen.Texture} {m.Farthest:0}"); }
                foreach (var f in failed) Log.Add($"!{f.Texture}");
            }
            return this;
        }

        public string Take() { string all = string.Join(", ", Log); Log.Clear(); return all; }
    }

    public static void Run(Action<string, bool> report)
    {
        // The player's logo: 1.95 m, away for 640 m, and the game does not load it when they are back.
        var logo = new Picture("logo", 1.95f) { Distance = 5 };
        var world = new World(256 * MB, logo);
        report("near: what the game loads is left to it", world.Seconds(10).Take() == "");
        (logo.Distance, logo.Asked) = (640, false);
        report("near: nor is anything done about what is far away", world.Seconds(30).Take() == "" && !logo.Loaded);
        logo.Distance = 5;
        report("near: left out up close: not at once, the game may be loading it", world.Seconds(2).Take() == "" && !logo.Loaded);
        report("... after two seconds it is loaded, and the log says how far the player was", world.Seconds(1).Take() == "+logo 640" && logo.Loaded);
        report("... and stays so while the player is there", world.Seconds(600).Take() == "" && logo.Loaded);
        logo.Distance = 100;
        report("... also a bit further away", world.Seconds(60).Take() == "" && logo.Loaded);
        logo.Distance = 118;
        report("... until they are gone", world.Seconds(5).Take() == "-logo" && !logo.Loaded && world.Held == 0);
        logo.Distance = 25;
        report("... and again when they are back", world.Seconds(5).Take() == "+logo 118" && logo.Loaded);
        world.Shown.Clear();
        report("near: a decal that is removed lets go of its texture", world.Seconds(1).Take() == "-logo" && world.Held == 0);

        // No room on the card: gone although the player never left.
        var full = new Picture("full", 1f) { Distance = 3 };
        world = new World(256 * MB, full).Seconds(5);
        full.Asked = false;
        report("near: gone without having left: the log tells the two causes apart", world.Seconds(5).Take() == "+full 3");
        full.Asked = true;
        report("... it does not come and go when the game asks for it again", world.Seconds(30).Take() == "" && full.Loaded);

        // A game that is just slow.
        var slow = new Picture("slow", 1f) { Distance = 3, Asked = false };
        world = new World(256 * MB, slow);
        bool quiet = true;
        for (int i = 0; i < 20; i++)
        {
            (slow.Asked, slow.Distance) = (i % 3 == 2, 3 + i % 2);
            quiet &= world.Seconds(1).Take() == "";
        }
        report("near: one that the game loads within two seconds is left to it, every time", quiet);
        var passing = new Picture("passing", 1f) { Asked = false };
        world = new World(256 * MB, passing);
        for (int i = 0; i < 20; i++)
        {
            passing.Distance = i % 2 == 0 ? 10 : 40;
            quiet &= world.Seconds(1).Take() == "";
        }
        report("... and so is one that the player only passes", quiet);

        // How far near goes.
        bool Rescued(float side, float distance) => new World(256 * MB, new Picture("p", side) { Distance = distance, Asked = false }).Seconds(5).Take() != "";
        report("near: up to 15 times the longer side", Rescued(1.95f, 29) && !Rescued(1.95f, 30) && Rescued(.2f, 2.9f) && !Rescued(.2f, 3.1f));
        report("... but never as far as where the game stops loading on purpose", Rescued(50f, 149) && !Rescued(50f, 151) && !Rescued(500f, 201));
        report("... and a decal without any size is no trouble", !Rescued(0f, 1) && float.IsFinite(NearTextures<Picture>.ReachOf(1, 0)));

        report("near: not those that the game may only show as their small copy", !Dds.Streams(112, 112, false) && !Dds.Streams(1, 1, false) && !Dds.Streams(115, 20, false) && Dds.Streams(116, 20, false) && Dds.Streams(3840, 2176, true));

        // Room.
        Picture[] many = Enumerable.Range(0, 100).Select(i => new Picture($"m{i}", 1f) { Distance = 1 + i * .1f, Asked = false }).ToArray();
        world = new World(256 * MB, many.Reverse().ToArray()).Seconds(5);
        report("near: 256 MB at the same time, the nearest first", world.Held == 21 && many.Take(21).All(p => p.Held) && many.Skip(21).All(p => !p.Held));
        world.Take();
        report("... which do not take turns", world.Seconds(60).Take() == "" && world.Held == 21);
        for (int i = 0; i < 100; i++)
            many[i].Distance = 1 + (99 - i) * .1f;
        world.Seconds(5);
        report("... and change once when the player walks to the others", world.Held == 21 && many.TakeLast(21).All(p => p.Held) && world.Log.Count == 42 && world.Seconds(60).Log.Count == 42);
        Picture left = new("left", 4f, 150 * MB) { Asked = false }, right = new("right", 4f, 150 * MB) { Asked = false };
        world = new World(256 * MB, left, right);
        (left.Distance, right.Distance) = (10, 11);
        world.Seconds(5).Take();
        for (int i = 0; i < 40; i++)
        {
            (left.Distance, right.Distance) = i % 8 < 4 ? (12, 10) : (10, 12);
            world.Seconds(1);
        }
        report("... two large ones do not take turns when the player walks between them", world.Take() == "" && left.Held);
        (left.Distance, right.Distance) = (30, 3);
        report("... but the one that the player goes up to gets the room", world.Seconds(3).Take() == "-left, +right 12");
        var huge = new Picture("huge", 5f, 300 * MB) { Distance = 1, Asked = false };
        world = new World(256 * MB, huge, new Picture("small", 1f) { Distance = 5, Asked = false });
        report("... one that is too large does not keep the others out", world.Seconds(60).Take() == "+small 5");

        // A texture that cannot be loaded at all.
        var broken = new Picture("broken", 1f) { Distance = 2, Asked = false, Loadable = false };
        world = new World(256 * MB, broken);
        report("near: one that does not get loaded at all is told once", world.Seconds(120).Take() == "+broken 2, !broken");

        // Anything at random: never more than allowed, and what is held is what was told.
        var random = new Random(3);
        bool within = true, matches = true;
        for (int n = 0; n < 50; n++)
        {
            Picture[] some = Enumerable.Range(0, 30).Select(i => new Picture($"r{i}", .1f + random.NextSingle() * 8, random.Next(1, 90) * MB)).ToArray();
            world = new World(256 * MB, some);
            for (int s = 0; s < 60; s++)
            {
                foreach (Picture p in some)
                    if (random.Next(5) == 0)
                        (p.Distance, p.Asked) = (random.NextSingle() * 300, random.Next(2) == 0);
                world.Shown.Clear();
                world.Shown.AddRange(some.Where(_ => random.Next(20) != 0));
                world.Seconds(1);
                within &= some.Where(p => p.Held).Sum(p => p.Seen.Bytes) <= 256 * MB;
                matches &= some.Count(p => p.Held) == world.Held;
            }
        }
        report("near: anything at random: never more than 256 MB, and nothing is forgotten", within && matches);
    }
}
