using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SE2DecalStudio;
using SE2DecalStudio.Content;
using SE2DecalStudio.Ui;

/// <summary>The studio's window without the game: the game's own Avalonia, no screen, real mouse and key events.</summary>
internal static class WindowTests
{
    private sealed class App : Application
    {
        public override void Initialize()
        {
            RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
            Styles.Add(new Avalonia.Themes.Fluent.FluentTheme());
        }
    }

    private sealed class Picture(string id, Raster raster, uint? tint = null) : IImage
    {
        public uint? Tint => tint;
        public string Id => id;
        public Raster Raster => raster;
        public Size Size => new(raster.Width, raster.Height);
        public void Draw(DrawingContext context, Rect source, Rect target) { }
    }

    private sealed class Host(string root) : IStudioHost
    {
        private readonly PreviewAdjust _adjust = new();
        private readonly Dictionary<string, Raster> _written = [];
        public string? Browse;
        public bool? Closed;
        public readonly List<string> Logged = [];
        public PictureLibrary Library { get; } = new(root, p => { if (Directory.Exists(p)) Directory.Delete(p, true); else File.Delete(p); });
        public ContentRequest Wanted { get; private set; } = new();
        public PreparedContent? Latest => Shown;
        public PreparedContent? Shown { get; private set; }
        public string? Error { get; private set; }
        public bool Busy => false;
        public int Version { get; private set; }
        public (float Width, float Height) Size => (_adjust.Width, _adjust.Height);
        public int SizeVersion => _adjust.Version;
        public float Factor => _adjust.Factor;
        public void SetSize(float width, float height) => _adjust.SetSize(width, height);
        public void RestoreShape() => _adjust.RestoreShape();
        public void ResetSize() => _adjust.ResetSize();
        public void WriteForWindow(Raster picture) { lock (_written) _written[picture.Id] = picture; }
        public IImage? ForWindow(string id) { lock (_written) return NoRoom ? null : new Picture(id, _written[id]); }
        /// <summary>The game cannot take any more textures.</summary>
        public bool NoRoom;
        public int Files { get { lock (_written) return _written.Count; } }
        public IImage? Tinted(string id, uint color) { lock (_written) return CanTint ? new Picture(id, _written[id], color) : null; }
        public bool CanTint = true;
        /// <summary>Making a decal takes long.</summary>
        public bool Slow;
        /// <summary>Several files at once, instead of the one.</summary>
        public string[]? Several;
        public string? Showed;
        public Task<IReadOnlyList<string>> BrowsePictures() => Task.FromResult<IReadOnlyList<string>>(Several ?? (Browse is { } one ? [one] : []));
        public void ShowFolder(string path) => Showed = path;
        public bool InFront { get; set; } = true;
        public void Close(bool place) => Closed = place;
        public bool Editing { get; set; }
        public void Log(string text) => Logged.Add(text);

        public bool CanRecover { get; set; }
        public bool RecoverOffered { get; set; }
        public RecoveryView? Recovery { get; set; }
        /// <summary>What a search finds.</summary>
        public RecoveryView Found = new();
        public readonly List<(RecoveryEntry Entry, int[] Decals, bool Replace)> Recovered = [];
        public void OpenRecovery() => (Recovery, RecoverOffered) = (new RecoveryView { Busy = true }, false);
        public int Looked;
        public void LookForRecovery() => (Recovery, Looked) = (null, Looked + 1);
        public void Recover(RecoveryEntry entry, IReadOnlyList<int> decals, bool replace) => Recovered.Add((entry, decals.ToArray(), replace));
        public readonly List<RecoveryEntry> DismissedOnes = [];
        public void Dismiss(RecoveryEntry entry) => DismissedOnes.Add(entry);

        public void Want(ContentRequest request, int delay)
        {
            (Wanted, Error) = (request, null);
            Version++;
            if (Slow)
                return;
            try
            {
                PreparedContent made = ContentBuilder.Build(request, _ => { }, Library);
                WriteForWindow(made.Preview);
                if (made.Masks is { } masks)
                {
                    WriteForWindow(masks.Fill);
                    if (masks.Outline != null)
                        WriteForWindow(masks.Outline);
                }
                if (Shown is { } before)
                    _adjust.Take(before, made);
                else
                    _adjust.Start(made.Content.Width, made.Content.Height);
                Shown = made;
            }
            catch (ContentException ex) { Error = ex.Message; }
        }
    }

    /// <summary>One session of the player from start to end. In four parts, which can run at the same time in processes of their own: all start with the text.</summary>
    /// <param name="part">0: text, colours, size, icons. 1: the library. 2: saved decals. 3: opening again.</param>
    public static void Run(Action<string, bool> check, string temp, string? drawTo, int part)
    {
        if (Application.Current == null)        // only once in a process
            AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions()).SetupWithoutStarting();
        var host = new Host(Path.Combine(temp, "WindowLibrary" + part));
        var state = new StudioState(host.WriteForWindow, l => { lock (host.Logged) host.Logged.Add(l); });
        StudioView view = null!;
        Window window = null!;
        void Open()
        {
            window?.Close();
            view = new StudioView(host, state);
            window = new Window { Width = 1700, Height = 900, Background = new SolidColorBrush(Color.FromUInt32(0xFF1B2730)), Content = new Border { Child = view, Padding = new Thickness(StudioView.Edge), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
            view.FitTo(new Size(1700, 900));
            window.Show();
            Frames();
        }
        void Frames(int count = 12)
        {
            for (int i = 0; i < count; i++)
            {
                view.Tick();
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Thread.Sleep(10);
            }
        }
        IEnumerable<T> All<T>() where T : Visual => view.GetVisualDescendants().OfType<T>().Where(v => v.IsEffectivelyVisible);
        PushButton Button(string name) => All<PushButton>().Last(b => ToolTip.GetTip(b) as string == name || b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == name));
        bool HasButton(string word) => All<PushButton>().Any(b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == word));
        bool Has(string text) => All<TextBlock>().Any(t => t.Text == text);
        Border Tile(string name) => All<Border>().First(b => b is not PushButton && ToolTip.GetTip(b) as string == name);
        Point Middle(Visual v) => v.TranslatePoint(new Point(v.Bounds.Width / 2, v.Bounds.Height / 2), window)!.Value;
        void Click(Visual v) { Point p = Middle(v); window.MouseMove(p); window.MouseDown(p, MouseButton.Left); window.MouseUp(p, MouseButton.Left); Frames(); }
        void DragTo(Visual from, Visual to, string? draw = null)
        {
            Point a = Middle(from), b = Middle(to);
            window.MouseMove(a); window.MouseDown(a, MouseButton.Left);
            for (int i = 1; i <= 5; i++) window.MouseMove(a + (b - a) * i / 5, RawInputModifiers.LeftMouseButton);     // like the game
            Frames(2);
            if (draw != null) Draw(draw);
            window.MouseUp(b, MouseButton.Left); Frames();
        }
        void Type(TextBox box, string text) { box.Focus(); box.SelectAll(); if (text.Length > 0) window.KeyTextInput(text); else box.Text = ""; Frames(); }
        TextBox Search() => All<TextBox>().First(t => t.Watermark == "Search");
        TextBox DialogField() => All<TextBox>().Last();
        void Draw(string name) { if (drawTo != null) Dump(window, Path.Combine(drawTo, name)); }

        // Two clicks without a pause.
        void DoubleClick(Visual v) { Point p = Middle(v); window.MouseMove(p); for (int i = 0; i < 2; i++) { window.MouseDown(p, MouseButton.Left); window.MouseUp(p, MouseButton.Left); } Frames(); }
        void Slowly() => Thread.Sleep(550);

        void Recover()
        {
            check("recover: the button is gray while there is nothing to recover", Has("Recover") && !Button("Recover").IsEnabled && host.Looked == 1);
            Click(Button("Recover"));
            check("recover: and does nothing then", !Has("RECOVER DECALS"));
            (host.CanRecover, host.RecoverOffered) = (true, true); Frames(2);
            check("recover: the button lights up while there is something to look at", Button("Recover").On);
            Click(Button("Recover"));
            check("recover: searching, nothing can be started", Has("RECOVER DECALS") && !Has("DECAL STUDIO") && !Has("Library") && Has("Searching...") && !Button("Recover").IsEnabled && !host.RecoverOffered);
            SavedWorld five = SafetyTests.World([.. Enumerable.Range(1, 5).Select(i => SafetyTests.Decal(1, i, i % 4))]), one = SafetyTests.World(SafetyTests.Decal(2, 1));
            FitResult Fit(DecalFit f) => new(f, []);
            var mixed = new RecoveryItem(new RecoveryEntry("My World", new DateTime(2026, 12, 23, 9, 30, 0, DateTimeKind.Utc), five, RecoverySource.Copy, WorldRelation.Same),
                [Fit(DecalFit.Fits), Fit(DecalFit.Fits), Fit(DecalFit.Partly), Fit(DecalFit.Here), Fit(DecalFit.OtherShip)]);
            var none = new RecoveryItem(new RecoveryEntry("Copy of it", new DateTime(2026, 12, 24, 9, 30, 0, DateTimeKind.Utc), one, RecoverySource.OtherSave, WorldRelation.Copy), [Fit(DecalFit.ShipGone)]);
            host.Recovery = new RecoveryView { Entries = [none, mixed], Here = 3 }; Frames(30);
            RecoveryItem Of(params DecalFit[] fits) => new(mixed.Entry, fits.Select(Fit).ToArray());
            bool Use(int here, params RecoveryItem[] items) => new RecoveryView { Entries = items, Here = here }.HasUse;
            check("recover: gray for nothing found, nothing that fits, or all here already", !Use(3) && !Use(3, none) && !Use(2, Of(DecalFit.Here, DecalFit.Here)) && !Use(1, Of(DecalFit.Here, DecalFit.BlocksGone), none));
            check("recover: not gray if one could come back, others could go, or it failed", Use(3, none, mixed) && Use(1, Of(DecalFit.Partly)) && Use(3, Of(DecalFit.Here, DecalFit.Here)) && new RecoveryView { Failed = true }.HasUse);
            check("recover: both states with name, time, number and whether they fit", Has("My World \u00b7 Recovery copy") && Has("Copy of it \u00b7 Another save") && Has(mixed.Entry.Time.ToLocalTime().ToString("d MMM yyyy, HH:mm", System.Globalization.CultureInfo.InvariantCulture))
                && Has("5 decals") && Has("1 decal") && Has("3 of 5 fit") && Has("None fits"));
            check("recover: the newest that fits is chosen, with what fits for certain", Has("Recover 2") && Has("d1") && Has("d5") && Has("Some blocks changed") && Has("Another ship now") && Has("Already here"));
            check("recover: every decal has its picture", All<Image>().Count(i => i is { Width: 90, Source: not null }) == 5);
            Draw("recover");
            Border Decal(string name) => All<Border>().First(b => (ToolTip.GetTip(b) as string)?.StartsWith(name + ":") == true);
            Click(Decal("d5")); Click(Decal("d4"));
            check("recover: what does not fit cannot be chosen", Has("Recover 2"));
            Click(Decal("d3")); Click(Decal("d1"));
            check("recover: single decals can be chosen and left out", Has("Recover 2"));
            Click(Button("Recover 2"));
            check("recover: it asks first and says what stays", host.Recovered.Count == 0 && Has("Recover 2 decals? The current 3 decals stay."));
            Click(Button("Cancel"));
            check("recover: Cancel does nothing", host.Recovered.Count == 0 && Has("RECOVER DECALS"));
            Click(Button("Recover 2")); Click(Button("Recover"));
            check("recover: only the chosen ones, the others stay", host.Recovered is [{ Replace: false, Decals: [1, 2] } done] && ReferenceEquals(done.Entry, mixed.Entry));
            Click(Button("Replace all"));
            check("recover: replacing warns with the numbers", All<TextBlock>().Any(t => t.Text?.StartsWith("Replace all 3 decals of this world with 3 decals from ") == true && t.Text.EndsWith("A safety copy is made first.")));
            Draw("recover-ask");
            Click(Button("Replace"));
            check("recover: those that are here already belong to the new state", host.Recovered is [_, { Replace: true, Decals: [1, 2, 3] }]);
            host.Recovery = host.Recovery with { Busy = true }; Frames(2);
            check("recover: while it works nothing can be started", !Button("Recover 2").IsEnabled);
            host.Recovery = new RecoveryView { Entries = [none], Here = 3, Result = "Recovered 3 decals." }; Frames(4);
            check("recover: the result shows, and nothing that fits means nothing to press", Has("Recovered 3 decals.") && !Button("Recover").IsEnabled);
            var back = new RecoveryItem(mixed.Entry, [Fit(DecalFit.Here), Fit(DecalFit.Here), Fit(DecalFit.BlocksGone), Fit(DecalFit.ShipGone), Fit(DecalFit.OtherShip)]);
            host.Recovery = new RecoveryView { Entries = [back], Here = 3 }; Frames(4);
            check("recover: with everything that fits here already, the others can still go", !Button("Recover").IsEnabled && Button("Replace all").IsEnabled);
            Click(Button("Replace all"));
            check("recover: that asks too", All<TextBlock>().Any(t => t.Text?.StartsWith("Replace all 3 decals of this world with 2 decals from ") == true));
            Click(Button("Replace"));
            check("recover: and keeps those of the state", host.Recovered[^1] is { Replace: true, Decals: [0, 1] });
            host.Recovery = new RecoveryView { Entries = [back], Here = 2 }; Frames(4);
            check("recover: nothing to do when it is like that already", !Button("Recover").IsEnabled && !Button("Replace all").IsEnabled);
            for (int again = 0; again < 3; again++)
            {
                view.Escape(); Frames(2);
                Click(Button("Recover"));
                host.Recovery = new RecoveryView { Entries = [none, mixed], Here = 3 }; Frames(4);
                check($"recover: opened again ({again + 1}), it shows the same", Has("RECOVER DECALS") && Has("Recover 2") && Has("3 of 5 fit") && Has("d5") && Button("Replace all").IsEnabled);
            }

            // Decals of blueprints for ships that have none.
            RecoveryItem Of1(string title, int lost, bool suggested, double? away, string ship, params DecalFit[] fits) => new(new RecoveryEntry(title, new DateTime(2026, 12, 20, 9, 30, 0, DateTimeKind.Utc),
                SafetyTests.World([.. fits.Select((_, i) => SafetyTests.Decal(77, i, i % 4))]), RecoverySource.Blueprint, WorldRelation.Same, Lost: lost) { Ship = new(77, ship, [0, 0, 0], "f", suggested, away) }, [.. fits.Select(Fit)]);
            RecoveryItem aimed = Of1("DS Test", 0, false, null, "Miner {1}", DecalFit.Fits, DecalFit.Fits, DecalFit.Fits), far = Of1("Hauler", 2, true, 34.6, "", DecalFit.Fits, DecalFit.Partly, DecalFit.Here);
            far = far with { Entry = far.Entry with { Ship = far.Entry.Ship! with { Number = 99 } } };
            check("blueprints: they count as something to recover, but not as a state that others could be reduced to", Use(9, aimed) && !Use(9, Of1("x", 0, true, 1, "", DecalFit.Here)));
            view.Escape(); Frames(2);
            Click(Button("Recover"));
            host.Recovery = new RecoveryView { Entries = [aimed, far, none, mixed], Here = 3 }; Frames(30);
            check("blueprints: the row says the blueprint's name, how many decals, for which ship, and whether they fit", Has("DS Test") && Has("3 decals") && Has("Blueprint \u00b7 for the aimed ship \"Miner {1}\"") && Has("All fit")
                && Has("Hauler") && Has("Blueprint \u00b7 for a ship, 35 m away") && Has("2 of 5 fit"));
            check("blueprints: the ship that is aimed at comes first, with everything that fits", Has("Recover 3") && Button("Recover 3").IsEnabled);
            check("blueprints: they replace nothing, and only what was suggested can be dismissed", !HasButton("Replace all") && !HasButton("Dismiss"));
            Draw("recover-blueprint");
            int asked = host.Recovered.Count;
            Click(Button("Recover 3"));
            check("blueprints: it asks, with the blueprint, the number and the ship", host.Recovered.Count == asked && Has("Put 3 decals of the blueprint \"DS Test\" on the aimed ship \"Miner {1}\"? You can undo this."));
            Draw("recover-blueprint-ask");
            Click(Button("Cancel"));
            check("blueprints: Cancel does nothing", host.Recovered.Count == asked && Has("RECOVER DECALS"));
            Click(Decal("d1")); Click(Button("Recover 2"));
            check("blueprints: it asks for the chosen ones, not for all", Has("Put 2 decals of the blueprint \"DS Test\" on the aimed ship \"Miner {1}\"? You can undo this."));
            Click(Button("Recover"));
            check("blueprints: only the chosen ones, once it is confirmed", host.Recovered.Count == asked + 1 && host.Recovered[^1] is { Replace: false, Decals: [0, 2] } put && ReferenceEquals(put.Entry, aimed.Entry));
            Click(All<TextBlock>().First(t => t.Text == "Hauler"));
            check("blueprints: a suggestion can be dismissed; what is there or only fits in part is not chosen by itself", Button("Dismiss").IsVisible && Has("Recover 1") && Has("Some blocks changed") && Has("Already here"));
            Draw("recover-suggested");
            Click(Button("Dismiss"));
            check("blueprints: Dismiss says which one", host.DismissedOnes is [var gone] && ReferenceEquals(gone, far.Entry));
            host.Recovery = host.Recovery with { Entries = [aimed, none, mixed], Result = "This ship will not be suggested again." }; Frames(4);
            check("blueprints: then it is gone, and the next one is chosen", !Has("Hauler") && Has("Recover 3") && Has("This ship will not be suggested again.") && !HasButton("Dismiss"));
            Click(All<TextBlock>().First(t => t.Text == "Copy of it \u00b7 Another save"));
            check("blueprints: a state of the world still has its own buttons", HasButton("Replace all"));
            host.Recovery = host.Recovery with { Busy = true }; Frames(2);
            host.Recovery = new RecoveryView { Entries = [far], Busy = true }; Frames(2);
            check("blueprints: nothing can be dismissed while it works", !Button("Dismiss").IsEnabled);

            // They can come later than the states of the world.
            view.Escape(); Frames(2);
            Click(Button("Recover"));
            host.Recovery = new RecoveryView { Entries = [], Comparing = true }; Frames(4);
            check("blueprints: while they are compared nobody says that there is nothing", !Has("Nothing here") && Has("Comparing blueprints..."));
            host.Recovery = host.Recovery with { Entries = [none, mixed], Here = 3 }; Frames(4);
            check("blueprints: the states of the world do not wait for them", Has("3 of 5 fit") && Has("Comparing blueprints...") && Button("Recover 2").IsEnabled);
            Click(Decal("d1"));
            host.Recovery = host.Recovery with { Entries = [aimed, none, mixed], Comparing = false }; Frames(4);
            check("blueprints: when they come, what the player has clicked on stays", Has("DS Test") && Has("d5") && Has("Recover 1") && !Has("Comparing blueprints..."));
            Click(Button("Recover 1")); Click(Button("Recover"));
            check("blueprints: and is what is recovered", ReferenceEquals(host.Recovered[^1].Entry, mixed.Entry) && host.Recovered[^1].Decals is [_]);

            // It is looked for again: the same rows are found anew.
            RecoveryItem Anew(RecoveryItem item, params DecalFit[] fits) => new(item.Entry with { }, fits.Length > 0 ? [.. fits.Select(Fit)] : [.. item.Fits]);
            Click(All<TextBlock>().First(t => t.Text == "DS Test")); Click(Decal("d0")); Click(Decal("d1"));
            RecoveryItem next = Anew(aimed);
            host.Recovery = host.Recovery with { Entries = [far, next, none, mixed] }; Frames(4);
            check("blueprints: found anew, decals that the player has taken out stay out", Has("Recover 1"));
            Click(Button("Recover 1")); Click(Button("Recover"));
            check("blueprints: and the new row is the one that is used", ReferenceEquals(host.Recovered[^1].Entry, next.Entry) && host.Recovered[^1].Decals is [2]);
            host.Recovery = host.Recovery with { Entries = [far, Anew(aimed, DecalFit.Here, DecalFit.Fits, DecalFit.Fits), none, mixed] }; Frames(4);
            check("blueprints: if others can come back now, it starts with all of these", Has("Recover 2") && Has("Already here"));

            // Ships that were placed from one blueprint have the same name.
            RecoveryItem[] twins = [Of1("DS Test", 0, true, 12.2, "Miner", DecalFit.Fits, DecalFit.Fits), Of1("DS Test", 0, true, 47, "Miner", DecalFit.Fits, DecalFit.Fits)];
            twins[1] = twins[1] with { Entry = twins[1].Entry with { Ship = twins[1].Entry.Ship! with { Number = 78 }, Elsewhere = 1 } };
            host.Recovery = new RecoveryView { Entries = twins }; Frames(4);
            check("blueprints: the question tells ships with the same name apart", string.Join(" | ", twins.Select(t =>
            {
                Click(All<TextBlock>().First(b => b.Text == t.Where)); Click(Button("Recover 2"));
                string asks = All<TextBlock>().First(b => b.Text?.StartsWith("Put ") == true).Text!;
                Click(Button("Cancel"));
                return asks;
            })) == "Put 2 decals of the blueprint \"DS Test\" on \"Miner\", 12 m away? You can undo this. | Put 2 decals of the blueprint \"DS Test\" on \"Miner\", 47 m away? You can undo this.");
            string Tip(RecoveryItem item) => (string)ToolTip.GetTip(All<TextBlock>().First(b => b.Text == item.Where))!;
            check("blueprints: the row's tip says if there are more decals on other parts", !Tip(twins[0]).Contains("more") && Tip(twins[1]).EndsWith("\n1 decal more on other parts of the blueprint"));

            // As in the game: a dismissed ship goes at once, and the next one is chosen in its place.
            Click(All<TextBlock>().First(b => b.Text == twins[0].Where));
            int had = host.DismissedOnes.Count;
            Click(Button("Dismiss"));
            host.Recovery = new RecoveryView { Entries = [twins[1]] }; Frames(1);
            Click(Button("Dismiss"));
            check("blueprints: a double click on Dismiss takes only one of two ships", host.DismissedOnes.Count == had + 1 && ReferenceEquals(host.DismissedOnes[^1], twins[0].Entry));
            Thread.Sleep(550);
            Click(Button("Dismiss"));
            check("blueprints: later the other one can be dismissed too", host.DismissedOnes.Count == had + 2 && ReferenceEquals(host.DismissedOnes[^1], twins[1].Entry));
            host.Recovery = new RecoveryView { Entries = [] }; Frames(4);
            check("blueprints: then an empty list says so", Has("Nothing here"));

            host.Recovery = new RecoveryView { Failed = true, Result = "No." }; Frames(4);
            check("recover: an empty list says so", Has("Nothing here") && Has("No."));
            check("recover: Escape goes back to the studio, then out", view.Escape() && !Has("RECOVER DECALS") && Has("DECAL STUDIO") && Has("Library") && host.Recovery == null && !view.Escape());
            check("recover: no error in the window", !host.Logged.Any(l => l.Contains("rror")));
        }

        // ---- Text
        Open();
        check("window: opens with the text tab and its picture", All<TextBox>().Any(t => t.Text == "TEXT") && host.Shown?.Content.Name == "TEXT" && Has("DECAL STUDIO"));
        check("window: every button's icon was made", All<PushButton>().Where(b => b.Icon != null).All(b => b.Icon!.Source != null) && All<PushButton>().Count() > 10);
        Type(All<TextBox>().First(t => t.Text == "TEXT"), "Ahoj");
        check("window: typing changes the decal", host.Shown!.Content.Text!.Text == "Ahoj");
        Click(Button("Bold")); Click(Button("Right"));
        check("window: bold and alignment", host.Shown!.Content.Text is { Bold: true, Align: TextAlign.Right } && Button("Bold").On && Button("Right").On && !Button("Center").On);
        int colors = All<PushButton>().Count(b => ToolTip.GetTip(b) as string == "More colors");
        All<Slider>().Last().Value = 12; Frames();
        check("window: an outline shows its colours", Math.Abs(host.Shown!.Content.Text!.Outline - 0.12f) < 1e-4f && colors == 1 && All<PushButton>().Count(b => ToolTip.GetTip(b) as string == "More colors") == 2);
        Draw("text");
        ComboBox fonts = All<ComboBox>().First();
        fonts.IsDropDownOpen = true; Frames(2);
        check("window: Escape closes the list of fonts first", view.Escape() && !fonts.IsDropDownOpen && !view.Escape());

        if (part == 4)
        {
            Recover();
            window.Close();
            return;
        }
        if (part > 0)
        {
            Click(Button("Icon")); Type(Search(), "rocket lau"); Frames(20); Click(Tile("Rocket launch"));     // as the part before leaves it
            goto Library;
        }
        // ---- Colour wheel
        uint start = host.Shown!.Content.Text!.Color;
        Click(All<PushButton>().First(b => ToolTip.GetTip(b) as string == "More colors"));
        ColorWheel wheel = All<ColorWheel>().Single();
        Point corner = wheel.TranslatePoint(default, window)!.Value;
        Point red = corner + new Point(ColorWheel.Side - 2, ColorWheel.Side / 2.0), green = corner + new Point(ColorWheel.Side * 0.25, ColorWheel.Side * (0.5 - Math.Sqrt(3) / 4));
        window.MouseMove(red); window.MouseDown(red, MouseButton.Left); Frames(2);
        uint first = host.Shown!.Content.Text!.Color;
        window.MouseMove(green, RawInputModifiers.LeftMouseButton); window.MouseUp(green, MouseButton.Left); Frames();
        uint second = host.Shown!.Content.Text!.Color;
        check($"window: the colour wheel follows the mouse (#{first:X8}, #{second:X8})", Hsv.From(first) is { S: > 0.95, V: 1, H: < 3 or > 357 } && Hsv.From(second) is { S: > 0.95, V: 1, H: > 115 and < 125 });
        List<Picture> Layers() => All<Image>().Select(i => i.Source).OfType<Picture>().Where(p => p.Tint != null).ToList();
        {
            PreparedContent before = host.Shown!;
            host.Slow = true;
            window.MouseMove(green); window.MouseDown(green, MouseButton.Left); window.MouseMove(red, RawInputModifiers.LeftMouseButton); view.Tick();
            List<Picture> held = Layers();
            check("window: the result has the colour at once, before the decal is made", ReferenceEquals(host.Shown, before) && host.Wanted.Text!.Color == first
                && held.Count == 2 && held[1].Tint == first && held[0].Tint == before.Content.Text!.OutlineColor);
            window.MouseUp(red, MouseButton.Left);
            host.CanTint = false; window.MouseMove(green); window.MouseDown(green, MouseButton.Left); window.MouseUp(green, MouseButton.Left); view.Tick();
            check("window: without tinting it shows the finished picture", Layers().Count == 0 && All<Image>().Any(i => i.Source is Picture p && p.Id == before.Preview.Id));
            (host.Slow, host.CanTint) = (false, true);
            window.MouseMove(green); window.MouseDown(green, MouseButton.Left); window.MouseUp(green, MouseButton.Left); Frames();
            check("window: and the finished decal has that colour", host.Shown!.Content.Text!.Color == second && Layers()[1].Tint == second);
        }
        window.MouseMove(red); Frames(2);
        check("window: not without the button held", host.Shown!.Content.Text!.Color == second);
        Point half = corner + new Point(ColorWheel.Side + 16 + 14, ColorWheel.Side / 2.0);
        window.MouseMove(half); window.MouseDown(half, MouseButton.Left); window.MouseUp(half, MouseButton.Left); Frames();
        check("window: brightness beside it", Hsv.From(host.Shown!.Content.Text!.Color) is { V: > 0.48 and < 0.52, H: > 115 and < 125 });
        Draw("colors");
        Type(DialogField(), "#7E3FB0");
        check("window: or a typed colour", host.Shown!.Content.Text!.Color == 0xFF7E3FB0 && Has("#7E3FB0"));
        Point outside = Middle(Button("Reset size"));
        window.MouseMove(outside); window.MouseDown(outside, MouseButton.Left); window.MouseUp(outside, MouseButton.Left); Frames();
        check("window: a click elsewhere closes it and the old colour is back", !All<ColorWheel>().Any() && host.Shown!.Content.Text!.Color == start && !Has("#7E3FB0"));
        void Pick() => Click(All<PushButton>().First(b => ToolTip.GetTip(b) as string == "More colors"));
        Pick();
        window.MouseMove(red); window.MouseDown(red, MouseButton.Left); view.Tick();
        bool followed = host.Wanted.Text!.Color == first, closed = view.Escape();
        window.MouseMove(green, RawInputModifiers.LeftMouseButton); window.MouseUp(green, MouseButton.Left); Frames();
        check("window: Escape while choosing also brings it back", followed && closed && !All<ColorWheel>().Any() && host.Shown!.Content.Text!.Color == start);
        Pick();
        int version = host.Version;
        Click(Button("OK"));
        check("window: OK without a choice changes nothing", !All<ColorWheel>().Any() && host.Version == version && host.Shown!.Content.Text!.Color == start);
        Pick();
        window.MouseMove(green); window.MouseDown(green, MouseButton.Left); window.MouseUp(green, MouseButton.Left); Frames();
        Click(Button("OK"));
        check("window: OK keeps the colour", !All<ColorWheel>().Any() && host.Shown!.Content.Text!.Color == second && Has(TextSpec.FormatColor(second)));
        Pick();
        Type(DialogField(), "#7E3FB0");
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); Frames();
        check("window: and so does Enter", !All<ColorWheel>().Any() && host.Shown!.Content.Text!.Color == 0xFF7E3FB0 && !view.Escape());

        // ---- Size
        float shape = host.Size.Width / host.Size.Height;
        TextBox width = All<TextBox>().First(t => t.Text == host.Size.Width.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
        Type(width, "3");
        check("window: with Aspect ratio the height follows", host.Size.Width == 3f && Math.Abs(host.Size.Width / host.Size.Height - shape) < 0.01f);
        Click(Button("Aspect ratio")); Type(width, "5");
        check("window: without it only the width changes", host.Size.Width == 5f && Math.Abs(host.Size.Height - 3f / shape) < 0.01f);
        Click(Button("Aspect ratio"));
        check("window: Aspect ratio again goes back", Math.Abs(host.Size.Width - 3f) < 0.01f && Math.Abs(host.Size.Width / host.Size.Height - shape) < 0.01f);
        check("window: the size fields show the real size again", width.Text == "3.00");
        Click(Button("Reset size"));
        check("window: original size", Math.Abs(host.Factor - 1f) < 1e-4f);

        // ---- Icons
        Click(Button("Icon")); Frames(40);
        check("window: icons are shown, the chosen one is the decal", Tile("Star") != null && host.Shown!.Content is { Kind: ContentKind.Icon, Name: "Star" } && All<Image>().Count(i => i.Width == 40 && i.Source != null) > 30);
        Draw("icons");
        Type(Search(), "rocket lau"); Frames(20);
        check("window: search finds an icon", All<Image>().Count(i => i.Width == 40) is > 0 and < 10);
        Click(Tile("Rocket launch"));
        check("window: click chooses it", host.Shown!.Content.Icon!.Id == "rocket-launch");
        Type(Search(), "qqqq"); Frames(20);
        check("window: nothing found", Has("Nothing here"));
        Type(Search(), "arrow"); Frames(20);
        int few = All<Image>().Count(i => i.Width == 40);
        ScrollViewer list = All<ScrollViewer>().First(s => s.Content is WrapPanel);
        list.Offset = new Vector(0, list.Extent.Height); Frames(20);
        check($"window: more icons come while scrolling ({few} -> {All<Image>().Count(i => i.Width == 40)})", All<Image>().Count(i => i.Width == 40) > few);

        window.Close();
        MiddleOfWheel(check, drawTo);
        return;

        // ---- Library
        Library:
        Click(Button("Library"));
        check("window: an empty library, nothing to place", Has("Nothing here") && !Button("Place").IsEnabled && !All<PushButton>().Any(b => b.Has("Save")));
        foreach (var (name, color) in new[] { ("red", 200), ("green", 100), ("blue", 50) }.Take(part == 1 ? 3 : 1))
        {
            var pixels = new byte[40 * 30 * 4];
            for (int i = 0; i < pixels.Length; i += 4) (pixels[i], pixels[i + 1], pixels[i + 3]) = ((byte)color, (byte)(i / 40), 255);
            File.WriteAllBytes(host.Browse = Path.Combine(temp, name + ".png"), new Raster(40, 30, pixels).ToPng());
            Click(Button("Add pictures"));
        }
        if (part == 2)
            goto Saved;
        if (part == 3)
            goto Again;
        check("window: three pictures were added, the last is chosen", host.Library.All().Count == 3 && Path.GetFileName(state.Picture) == "blue.png" && Has("blue") && Button("Place").IsEnabled);
        Click(Tile("red"));
        check("window: click chooses a picture, which cannot be edited", host.Shown!.Content.Name == "red.png" && !All<PushButton>().Any(b => b.Has("Edit")));
        Click(Button("New folder"));
        Draw("new-folder");
        Click(Button("Create"));
        check("window: a folder needs a name, the question stays open", Has("Enter a name.") && host.Library.Folders().Count == 0);
        Type(DialogField(), "Frakce"); window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); Frames();
        check("window: Enter makes the folder and selects it", host.Library.Folders() is ["Frakce"] && state.Folder == null && !Has("New folder") && Tile("Frakce") != null && Button("Delete") != null);
        DragTo(Tile("green"), Tile("Frakce"), "drag");
        check("window: a picture dragged onto a folder is moved", host.Library.Pictures("Frakce") is [{ Name: "green" }] && host.Library.Pictures(null).Count == 2);
        check("window: dragging does not choose it", host.Shown!.Content.Name == "red.png");
        DragTo(Tile("blue"), All<PushButton>().First(b => b.Icon != null));
        check("window: dropped anywhere else nothing happens", host.Library.Pictures(null).Count == 2);
        Point lost = Middle(Tile("blue"));
        window.MouseDown(lost, MouseButton.Left); window.MouseMove(lost + new Point(20, 0), RawInputModifiers.LeftMouseButton);
        bool moving = All<Image>().Any(i => i.Opacity == 0.8);
        window.MouseMove(lost, RawInputModifiers.None); window.MouseUp(new Point(1, 1), MouseButton.Left); Frames();
        window.MouseMove(lost); Frames();
        check("window: a drag that ended outside leaves nothing behind", moving && !All<Image>().Any(i => i.Opacity == 0.8));
        Click(Tile("Frakce")); Slowly(); Click(Tile("Frakce"));
        check("window: one click, or two slow ones, only select a folder", state.Folder == null);
        Slowly(); DoubleClick(Tile("Frakce"));
        check("window: a double click opens it", state.Folder == "Frakce" && Tile("green") != null);
        Click(Tile("green"));
        Draw("folder");
        Click(Button("Rename"));
        Type(DialogField(), "Znak"); Click(All<PushButton>().Last());
        check("window: rename a picture", host.Library.Pictures("Frakce") is [{ Name: "Znak" }] && Path.GetFileName(state.Picture) == "Znak.png");
        Click(Button("Back"));
        Slowly(); Click(Tile("Frakce")); Click(Button("Rename"));
        Type(DialogField(), "Moje"); Click(All<PushButton>().Last());
        check("window: rename a folder, the chosen picture goes along", host.Library.Folders() is ["Moje"] && state.Folder == null && File.Exists(state.Picture) && Tile("Moje") != null);
        Slowly(); DoubleClick(Tile("Moje"));
        DragTo(Tile("Znak"), Button("Back"));
        check("window: dragged onto Back it leaves the folder", host.Library.Pictures("Moje").Count == 0 && host.Library.Pictures(null).Count == 3);
        Click(Button("Back"));
        Type(Search(), "zna");
        check("window: search by name", All<Image>().Count(i => i.Width == 90) == 1);
        Click(Tile("Znak")); Click(Button("Delete"));
        Draw("delete");
        check("window: Escape closes the question first", view.Escape() && !view.Escape() && host.Library.All().Count == 3);
        Click(Button("Delete")); Click(All<PushButton>().Last()); Frames(20);
        check("window: delete asks, then deletes", host.Library.All().Count == 2 && host.Library.All("zna").Count == 0);
        host.Browse = Path.Combine(temp, "missing.png"); Click(Button("Add pictures"));
        check("window: a file that cannot be used gives a reason", Has("The file does not exist."));
        Type(Search(), ""); Click(Tile("red"));
        check("window: and the reason goes away", !Has("The file does not exist."));

        // Several at once
        string[] Files(string name, int count) => Enumerable.Range(1, count).Select(i =>
        {
            var pixels = new byte[60 * 40 * 4];
            for (int p = 0; p < pixels.Length; p += 4) (pixels[p], pixels[p + 1], pixels[p + 2], pixels[p + 3]) = ((byte)(i * 25), (byte)(p / 60), (byte)(name[0] * 3), 255);
            string path = Path.Combine(temp, $"{name}{i}.png");
            File.WriteAllBytes(path, new Raster(60, 40, pixels).ToPng());
            return path;
        }).ToArray();
        void Until(Func<bool> done) { for (int i = 0; i < 200 && !done(); i++) Frames(2); }
        string shownBefore = host.Shown!.Content.Name;
        Type(Search(), "red");
        host.Several = Files("nose", 5); Click(Button("Add pictures")); Until(() => state.Adding == null); Frames();
        check("window: several pictures are added and shown, the chosen one stays", host.Library.All("nose").Count == 5 && Tile("nose1") != null && Tile("nose5") != null && Has("5 pictures added.")
            && Search().Text == "" && host.Shown!.Content.Name == shownBefore);
        Draw("several");
        Type(Search(), "nose3"); Click(Tile("nose3"));
        check("window: one of them is chosen, the message is gone", host.Shown!.Content.Name == "nose3.png" && !Has("5 pictures added."));
        Type(Search(), "");
        host.Several = [.. Files("wing", 1), Path.Combine(temp, "missing.png")]; Click(Button("Add pictures")); Until(() => state.Adding == null); Frames();
        check("window: it says which one was not added, and why", host.Library.All("wing").Count == 1 && Has("1 of 2 not added: missing.png: The file does not exist."));
        window.Close(); state.Add(host.Library, Files("tail", 6)); state.Adding!.Work.Wait(); Open(); Until(() => state.Adding == null); Frames();
        check("window: closed meanwhile it goes on, and says so when it is open again", host.Library.All("tail").Count == 6 && Has("6 pictures added.") && Button("Add pictures").IsEnabled);
        host.Several = []; Click(Button("Add pictures"));
        check("window: nothing chosen, nothing happens", state.Adding == null && host.Library.All().Count == 14);

        // The folder in Windows
        Slowly(); DoubleClick(Tile("Moje")); Click(Button("Open folder")); Until(() => host.Showed != null);
        check("window: Open folder opens the one that is shown", host.Showed == Path.Combine(temp, "WindowLibrary1", "Moje") && Directory.Exists(host.Showed));
        {
            // The folder is in front now. Clicks that bring the game back come where the mouse was before: on "Open folder".
            string there = host.Showed!;
            Point old = Middle(Button("Open folder"));
            void ClickOld() { window.MouseDown(old, MouseButton.Left); window.MouseUp(old, MouseButton.Left); window.MouseMove(old); Frames(20); }
            host.Showed = null;
            ClickOld();
            check("window: a second click without moving the mouse opens it again", host.Showed == there);
            (host.InFront, host.Showed) = (false, null);
            Frames(2);
            host.InFront = true;
            ClickOld(); ClickOld();
            check("window: but not when another program was in front in between", host.Showed == null);
            Click(Button("Text"));
            check("window: once the mouse has moved everything can be clicked", state.Tab == StudioTab.Text);
            Click(Button("Library")); Click(Button("Open folder")); Until(() => host.Showed != null);
            check("window: ... Open folder too", host.Showed == Path.GetDirectoryName(there));       // the library is at the chosen picture again
        }
        Frames(130);
        File.Copy(Files("copied", 1)[0], Path.Combine(host.Showed!, "copied.png")); Until(() => All<TextBlock>().Any(t => t.Text == "copied"));
        check("window: a picture copied there in Windows appears by itself", Has("copied"));
        File.Delete(Path.Combine(host.Showed!, "copied.png")); Until(() => !Has("copied"));
        check("window: and goes when it is deleted there", !Has("copied") && host.Logged.All(l => !l.Contains("error")));

        window.Close();
        return;

        // ---- Saved decals
        Saved:
        Click(Button("Text"));
        width = All<TextBox>().First(t => t.Text == host.Size.Width.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
        Click(Button("Aspect ratio")); Type(width, "4"); Click(Button("Aspect ratio"));      // off: stretched. On again would undo it
        Click(Button("Aspect ratio")); Type(width, "4");
        var stretched = host.Size;
        Click(Button("Save"));
        Draw("save");
        check("window: Save suggests the text as the name", DialogField().Text == "Ahoj");
        Click(All<PushButton>().Last());
        check("window: Save keeps the text in the library", host.Library.All("Ahoj") is [{ Editable: true }] && Has("Saved in the library as \"Ahoj\".") && state.Tab == StudioTab.Text);
        Type(All<TextBox>().First(t => t.Text == "Ahoj"), "Nazdar");
        check("window: editing goes on without changing it", SavedDesign.Load(host.Library.All("Ahoj")[0].Path).Text!.Text == "Ahoj" && !Has("Saved in the library as \"Ahoj\"."));
        Click(Button("Library"));
        Click(Tile("Ahoj"));
        Draw("library");
        check($"window: chosen in the library it is as it was saved ({host.Size} {stretched})", host.Shown!.Content.Text!.Text == "Ahoj" && host.Size == stretched && Button("Edit") != null);
        Click(Button("Edit"));
        check("window: Edit opens it in the Text tab in the same size", state.Tab == StudioTab.Text && All<TextBox>().Any(t => t.Text == "Ahoj") && host.Size == stretched && Button("Bold").On);
        Type(All<TextBox>().First(t => t.Text == "Ahoj"), "Ahoj 2");
        Type(All<TextBox>().First(t => t.Text == "Ahoj 2"), "");
        check("window: nothing to save without text", !Button("Save").IsEnabled);
        Type(All<TextBox>().First(t => t.AcceptsReturn), "Ahoj 2");
        Click(Button("Save"));
        bool warned = All<PushButton>().Last().Has("Replace");
        Type(DialogField(), "Other");
        check("window: the button says when a saved decal would be replaced", warned && All<PushButton>().Last().Has("Save"));
        Type(DialogField(), "Ahoj"); Click(All<PushButton>().Last());
        check("window: saved again under its name it is replaced", host.Library.All("Ahoj") is [var one] && SavedDesign.Load(one.Path).Text!.Text == "Ahoj 2");
        Click(Button("Icon")); Click(Button("Save")); Type(DialogField(), "Raketa"); Click(All<PushButton>().Last());
        Click(Button("Library")); Click(Tile("Raketa")); Click(Button("Edit")); Frames(20);
        check("window: the same with an icon", state.Tab == StudioTab.Icon && host.Shown!.Content.Icon!.Id == "rocket-launch" && !host.Shown.FromLibrary && state.IconFile != null);
        Type(Search(), "skull"); Frames(20); Click(Tile("Skull"));
        check("window: another icon does not replace the saved one", state.IconFile == null);

        // One that cannot be read must not get the content of the one chosen before.
        Click(Button("Library")); Click(Tile("Ahoj"));
        File.WriteAllText(host.Library.All("Raketa")[0].Path, "{}");
        Click(Tile("Raketa"));
        string? editing = state.TextFile;
        Click(Button("Edit"));
        check("window: a damaged decal is not opened", state.Tab == StudioTab.Library && Has("This decal cannot be read.") && state.IconFile == null && state.TextFile == editing);
        Click(Tile("Ahoj")); Click(Button("Delete")); Click(All<PushButton>().Last()); Frames(20);
        Click(Button("Text")); Click(Button("Library"));
        check("window: a deleted decal can still be placed", host.Shown!.Content.Text!.Text == "Ahoj 2" && Button("Place").IsEnabled && state.TextFile == null);

        window.Close();
        return;

        // ---- Again
        Again:
        Click(Button("Library")); Click(Tile("red"));
        Open();
        check("window: opened again it shows the same", state.Tab == StudioTab.Library && host.Shown!.Content.Name == "red.png" && Has("red"));
        // Closed without Place: what the game puts back is what the window shows the next time.
        {
            Click(Button("Text")); Type(All<TextBox>().First(), "Before"); Frames();
            Action back = state.Remember();
            var (text, tab, file) = (state.Text, state.Tab, state.TextFile);
            ContentRequest wanted = host.Wanted;
            Type(All<TextBox>().First(), "After"); Click(Button("Bold")); Click(Button("Icon")); Click(Tile("Star")); Click(Button("Library")); Click(Tile("red"));
            bool changed = state.Text != text && state.Tab != tab;
            back();
            host.Want(wanted, 0);
            Open();
            check("window: after closing without Place it shows what was there before", changed && state.Tab == StudioTab.Text && state.Text == text && state.TextFile == file
                && All<TextBox>().Any(t => t.Text == "Before") && Button("Bold").On == text.Bold && host.Shown!.Content.Text! == text.Clean());
            Click(Button("Library")); Click(Tile("red"));
        }

        // With a placed decal that was picked up.
        void PickUp(ContentRequest request) { host.Want(request, 0); state.PickedUp(request); Open(); }
        PreparedContent picture = host.Shown!;
        state.TextFile = "some.decal";
        PickUp(new ContentRequest { Text = new TextSpec { Text = "Hull 9" }, Size = (3f, 1f), Fit = true });
        check("window: opens with a text that was picked up, in its size, not as one from the library", state.Tab == StudioTab.Text && All<TextBox>().Any(t => t.Text == "Hull 9")
            && host.Shown!.Content.Text!.Text == "Hull 9" && host.Size == (3f, 1f) && state.TextFile == null);
        PickUp(new ContentRequest { Icon = new IconSpec { Id = "skull" }, Size = (2f, 2f), Fit = true });
        check("window: the same with an icon that was picked up", state.Tab == StudioTab.Icon && host.Shown!.Content.Icon!.Id == "skull" && host.Size == (2f, 2f));
        PickUp(new ContentRequest { Existing = picture.Content, Size = (2f, 2f) });
        check("window: and with a picture", state.Tab == StudioTab.Library && host.Shown!.Content.Name == "red.png" && host.Size == (2f, 2f) && Button("Place").IsEnabled);

        view.FitTo(new Size(1920, 1080)); Frames();
        double wide = view.Bounds.Width;
        view.FitTo(new Size(1280, 720)); Frames();
        check($"window: as wide as the screen allows ({wide} and {view.Bounds.Width})", wide > 1600 && view.Bounds.Width < 1120 && view.Bounds.Width > 1000);
        Draw("small");
        Click(Button("Place"));
        check("window: Place", host.Closed == true);
        Click(Button("Close"));
        check("window: Close", host.Closed == false);

        // A placed decal is being changed: its own picture, until something about the text is changed.
        {
            var spec = new TextSpec { Text = "R-7", Color = 0xFF224466 };
            PreparedContent made = ContentBuilder.Build(new ContentRequest { Text = spec, Scale = 2f }, _ => { });
            var placed = new SavedDecal { Asset = made.Content.Asset.Id, Kind = ContentKind.Text, Name = "R-7", Text = spec, Size = [3f, 1.5f, 0.3f] };
            host.Editing = true;
            host.Want(ContentRequest.ForEdit(placed, made.Content.Asset), 0);
            state.PickedUp(ContentRequest.For(placed, made.Content.Asset));
            Open();
            check("window: a decal that is being changed opens with its text, its own picture and its size, and the button says Done", state.Tab == StudioTab.Text && All<TextBox>().Any(t => t.Text == "R-7")
                && ReferenceEquals(host.Shown!.Content.Asset, made.Content.Asset) && host.Size == (3f, 1.5f) && Button("Done").IsEnabled && !All<TextBlock>().Any(t => t.Text == "Place"));
            Type(All<TextBox>().First(), "R-77"); Frames();
            check("window: ... and its text can be changed", host.Shown!.Content.Text!.Text == "R-77" && !ReferenceEquals(host.Shown.Content.Asset, made.Content.Asset));
            host.Editing = false;
        }

        // The small pictures share files. When the game cannot take any more, the window works without them.
        {
            Click(Button("Icon")); Frames(60);
            int icons = All<Image>().Count(i => i.Source is SheetImage), files = All<Image>().Select(i => i.Source).OfType<SheetImage>().Select(i => i.Sheet).OfType<Picture>().Select(p => p.Id).Distinct().Count();
            check($"window: {icons} icons from {files} files", icons > 60 && files is > 0 and <= 12);
            host.NoRoom = true;
            Open();
            check("window: opens and works also when the game cannot take any more pictures", !All<Image>().Any(i => i.Source is SheetImage) && Button("Library").IsEnabled);
            Click(Button("Library")); Click(Tile("red"));
            check("window: ... a picture can still be chosen", host.Shown!.Content.Name == "red.png");
            host.NoRoom = false;
        }
        check($"window: no unexpected errors ({string.Join(" | ", host.Logged)})", !host.Logged.Any(l => l.Contains("error:")));
        window.Close();
    }

    /// <summary>Any colour, on the paint gun's wheel.</summary>
    private static void MiddleOfWheel(Action<string, bool> check, string? drawTo)
    {
        Image Shown(Raster raster) => new() { Source = new Picture(raster.Id, raster) };
        var chosen = new List<uint>();
        int done = 0, behind = 0, back = 0;
        var middle = new WheelColors(Shown(ColorWheel.Wheel()), Shown(ColorWheel.Shade()), 0xFF3366CC, chosen.Add, () => done++);
        var menu = new Grid { Width = WheelColors.Outside, Height = WheelColors.Outside, Background = Brushes.Transparent };
        menu.Children.Add(new Border { Width = 832, Height = 832, CornerRadius = new CornerRadius(416), Background = new SolidColorBrush(Color.FromArgb(255, 80, 100, 110)), IsHitTestVisible = false });
        menu.Children.Add(middle);
        var screen = new Border { Background = Brushes.Transparent, Child = menu };
        screen.PointerReleased += (_, e) => { if (e.InitialPressMouseButton == MouseButton.Left) behind++; else back++; };
        var window = new Window { Width = 1440, Height = 1080, Background = new SolidColorBrush(Color.FromUInt32(0xFF1B2730)), Content = screen };
        window.Show();
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        var center = new Point(720, 540);
        void Click(Point at, MouseButton button = MouseButton.Left) { window.MouseMove(at); window.MouseDown(at, button); window.MouseUp(at, button); }
        const double radius = WheelColors.Inside / 2.0;

        check("wheel: nothing is chosen before the player does", chosen.Count == 0);
        Point red = center + new Point(radius - 3, 0), green = center + new Point(-radius / 2 + 1, -radius * Math.Sqrt(3) / 2 + 2);
        window.MouseMove(red); window.MouseDown(red, MouseButton.Left);
        window.MouseMove(green, RawInputModifiers.LeftMouseButton);
        check("wheel: the colours fill the circle and follow every movement", chosen.Count == 2 && Hsv.From(chosen[0]) is { S: > 0.95, H: < 3 or > 357 } && Hsv.From(chosen[1]) is { S: > 0.95, H: > 115 and < 125 });
        window.MouseUp(center + new Point(-300, 0), MouseButton.Left);
        check("wheel: letting go over a slice chooses no slice", behind == 0 && done == 0);
        Click(center + new Point(radius - 20, radius - 20));
        check("wheel: a slice in the corner beside the circle still gets its click", behind == 1 && chosen.Count == 2);
        Click(red, MouseButton.Right);
        check("wheel: the right button still goes back", back == 1 && chosen.Count == 2);

        ColorWheel wheel = middle.GetVisualDescendants().OfType<ColorWheel>().Single();
        Canvas bar = middle.GetVisualDescendants().OfType<Canvas>().Single(v => !wheel.IsVisualAncestorOf(v));
        PushButton ok = middle.GetVisualDescendants().OfType<PushButton>().Single();
        Rect Place(Visual v) => new(v.TranslatePoint(default, window)!.Value, v.Bounds.Size);
        Border square = middle.GetVisualDescendants().OfType<Border>().Single(b => b.Width == 110);
        uint Square() => ((ISolidColorBrush)square.Background!).Color.ToUInt32();
        check("wheel: the square shows the chosen colour", Square() == chosen[1]);
        check($"wheel: brightness, square and OK are right of the whole wheel, also on a 4:3 screen ({Place(bar)}, {Place(ok)})",
            new[] { Place(bar), Place(square), Place(ok) }.All(r => r.X > center.X + 416 && r.Right < 1440 && r.Y > 540 - 416 && r.Bottom < 540 + 416) && Place(square).X > Place(bar).Right && Place(ok).Y > Place(square).Bottom);
        Click(Place(bar).Center);
        check("wheel: half the brightness", chosen.Count == 3 && Square() == chosen[2] && Hsv.From(chosen[2]) is { V: > 0.48 and < 0.52, H: > 115 and < 125 });
        if (drawTo != null) Dump(window, Path.Combine(drawTo, "wheel"));
        Click(Place(ok).Center);
        check("wheel: OK is the end of it", done == 1 && behind == 1);
        window.Close();
    }

    private static bool Has(this PushButton button, string word) => button.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == word);

    /// <summary>What is where, for tools\draw-window.py: there is no renderer without the game.</summary>
    private static void Dump(Window window, string path)
    {
        Directory.CreateDirectory(path);
        var items = new List<object>();
        void Visit(Visual v, Rect clip, double opacity)
        {
            if (!v.IsVisible || v.TranslatePoint(default, window) is not { } at)
                return;
            var box = new Rect(at, v.Bounds.Size);
            opacity *= v.Opacity;
            if (v.ClipToBounds) clip = clip.Intersect(box);
            string? Color(IBrush? b) => b is ISolidColorBrush { Color: var c, Opacity: var o } ? $"#{c.R:X2}{c.G:X2}{c.B:X2}{(int)(c.A * o * opacity):X2}" : null;
            object? item = v switch
            {
                Border b => new { back = Color(b.Background), line = Color(b.BorderBrush), thick = b.BorderThickness.Left },
                TextPresenter t => new { text = t.Text, size = t.FontSize, color = Color(t.Foreground) },
                TextBlock t => new { text = t.Text, size = t.FontSize, color = Color(t.Foreground), center = t.TextAlignment == TextAlignment.Center },
                Image { Source: SheetImage { Sheet: Picture p, Part: var part } } => new { image = Save(new Picture($"{p.Id}-{part.X}-{part.Y}", Cropped(p.Raster, part))), tint = (string?)null },
                Image { Source: Picture p } => new { image = Save(p), tint = p.Tint is { } t ? $"#{t & 0xFFFFFF:X6}{t >> 24:X2}" : null },
                Thumb => new { back = "#6FD0FFFF" },
                _ => null,
            };
            if (item != null && clip.Width > 0 && clip.Height > 0)
                items.Add(new { x = box.X, y = box.Y, w = box.Width, h = box.Height, cx = clip.X, cy = clip.Y, cr = clip.Right, cb = clip.Bottom, opacity, item });
            foreach (Visual child in v.GetVisualChildren())
                Visit(child, clip, opacity);
        }
        static Raster Cropped(Raster from, Texels part)
        {
            var pixels = new byte[part.Width * part.Height * 4];
            for (int y = 0; y < part.Height; y++)
                from.Pixels.AsSpan(((part.Y + y) * from.Width + part.X) * 4, part.Width * 4).CopyTo(pixels.AsSpan(y * part.Width * 4));
            return new Raster(part.Width, part.Height, pixels);
        }
        string Save(Picture p) { string file = Path.Combine(path, p.Id + ".png"); File.WriteAllBytes(file, p.Raster.ToPng()); return file; }
        Visit(window, new Rect(window.Bounds.Size), 1);
        File.WriteAllText(Path.Combine(path, "window.json"), JsonSerializer.Serialize(new { w = window.Bounds.Width, h = window.Bounds.Height, items }));
    }
}
