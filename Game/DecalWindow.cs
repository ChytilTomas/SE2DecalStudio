using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Keen.Game2.Client.UI.Library;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Platform;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Utils;
using Keen.VRage.UI.Screens;
using Keen.VRage.UI.Shared.Controls.BeveledBorder;
using SE2Core;
using SE2DecalStudio.Content;
using SE2DecalStudio.Ui;
using PictureDialog = SE2DecalStudio.Content.FileDialog;

namespace SE2DecalStudio.Game;

/// <summary>The window's life in the game's screen system: the game gets no input while it is open.</summary>
internal sealed class DecalWindowModel : InputExclusiveScreenViewModel
{
    public event Action? Ticked;
    /// <summary>Asked first when the player presses Escape: true if something inside the window was closed instead.</summary>
    public Func<bool>? Escape;

    public DecalWindowModel()
    {
        NeedsBackground = false;
        CanHaveFocus = true;
        InitializeInputContext();       // Escape closes it
        OnTick += () => Ticked?.Invoke();
    }

    /// <summary>It only fades out: the game has the input again.</summary>
    public bool IsClosing { get; private set; }

    public void Close() => SignalWantsClose();

    protected override void OnCloseRequested()
    {
        if (Escape?.Invoke() != true)
            base.OnCloseRequested();
    }

    public override void OnClosing()
    {
        base.OnClosing();
        IsClosing = true;
    }

    public override void OnClose()
    {
        base.OnClose();
        DecalWindow.HasClosed();
    }
}

/// <summary>
/// The studio in a window of the game. Nothing shows on the ship while it is open. Place goes on to the live preview with
/// what the window shows; closing it in any other way brings back what was in the player's hands before. Runs on the game's main thread, like the scene tick.
/// </summary>
internal sealed class DecalWindow : ScreenView
{
    private static readonly StudioState Studio = new(DecalTexture.WriteForWindow, Log.Write);
    private static DecalWindowModel? _model;
    private static bool _place;
    private static (CurrentContent.Kept Content, PreviewAdjust.State Size, Action Studio)? _before;

    public static bool IsOpen => _model != null;
    /// <summary>The game gets nothing below it.</summary>
    public static bool HasInput => _model is { IsClosing: false };

    public static void Open(Session client)
    {
        if (_model != null)
            return;
        _place = false;
        _before = CurrentContent.Keep() is { } content ? (content, DecalPreview.KeepSize(), Studio.Remember()) : null;
        _model = new DecalWindowModel();
        WorldStore.LookAhead(client);       // the studio looks for decals to recover as soon as it is there
        try { client.Get<SharedUIComponent>().CreateScreen<DecalWindow>(_model, showCursor: true); }
        catch
        {
            _model = null;
            GoBack();
            throw;
        }
        Log.Write("Window: opened.");
    }

    /// <summary>A colour chosen on the paint gun's wheel, so that the window opens with it.</summary>
    public static void ContentChanged(ContentRequest request) => Studio.Changed(request);

    /// <summary>The content of a placed decal that was copied.</summary>
    public static void PickedUp(ContentRequest request) => Studio.PickedUp(request);

    /// <summary>What the studio has chosen now, to go back to.</summary>
    public static Action Remember() => Studio.Remember();

    public static void CloseNow() => _model?.Close();

    /// <summary>If the window is open or just closing, it does not bring back what was there before it: that has already happened.</summary>
    public static void ForgetBefore()
    {
        _before?.Content.Pin.Dispose();
        _before = null;
    }

    public static void HasClosed()
    {
        if (_model == null)
            return;
        _model = null;
        Log.Write($"Window: closed{(_place ? " to place" : ", back to what was there before")}.");
        try
        {
            if (_place)
            {
                _before?.Content.Pin.Dispose();
                DecalPreview.TakeOut();
            }
            else
                GoBack();
        }
        catch (Exception ex) { Log.Write($"Window: unexpected error: {ex}"); }
        _before = null;
        WorldStore.CloseRecovery();
    }

    private static void GoBack()
    {
        if (_before is not var (content, size, studio))
            return;
        _before = null;
        studio();
        CurrentContent.Restore(content);
        DecalPreview.RestoreSize(size);
    }

    public DecalWindow()
    {
        var studio = new StudioView(new Host(), Studio);
        var panel = new BeveledBorder
        {
            Child = new Border { Child = studio, Padding = new Thickness(StudioView.Edge) },
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        panel.Classes.Add("PrimaryPanel");
        Content = new ScrollViewer
        {
            Content = panel, Margin = new Thickness(20), HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        PropertyChanged += (_, e) =>
        {
            if (e.Property == BoundsProperty && Bounds.Width > 0)
                studio.FitTo(Bounds.Size);
        };
        AttachedToVisualTree += (_, _) =>
        {
            // The same look as the game's own dialogs, or something readable if a later version renames it.
            panel.Background = this.TryFindResource("Border-Background", out object? back) && back is IBrush brush ? brush : Palette.Brush(0xF0182028);
            if (this.TryFindResource("Decorative-Border-Brush", out object? edge) && edge is IBrush line)
                panel.BorderBrush = line;
        };
        if (DataContext is DecalWindowModel model)
        {
            model.Ticked += studio.Tick;
            model.Escape = studio.Escape;
        }
    }

    private sealed class Host : IStudioHost
    {
        public PictureLibrary Library => CurrentContent.Library;
        public ContentRequest Wanted => CurrentContent.Wanted;
        public PreparedContent? Latest => CurrentContent.Latest;
        public PreparedContent? Shown => CurrentContent.Shown?.Prepared;
        public string? Error => CurrentContent.Error;
        public bool Busy => CurrentContent.Busy;
        public int Version => CurrentContent.Version;
        public void Want(ContentRequest request, int delay)
        {
            if (IsOpen)         // not from a window that is just closing
                CurrentContent.Want(request, delay);
        }
        public (float Width, float Height) Size => DecalPreview.Size;
        public int SizeVersion => DecalPreview.SizeVersion;
        public float Factor => DecalPreview.Factor;
        public void SetSize(float width, float height) => DecalPreview.SetSize(width, height);
        public void RestoreShape() => DecalPreview.RestoreShape();
        public void ResetSize() => DecalPreview.ResetSize();
        public void WriteForWindow(Raster picture) => DecalTexture.WriteForWindow(picture);
        public IImage? ForWindow(string id) => DecalTexture.ForWindow(id);
        public IImage? Tinted(string id, uint color) => Tint.Of(id, color);
        public Task<IReadOnlyList<string>> BrowsePictures() => PictureDialog.OpenPictures(Singleton<VRageCore>.Instance.Engine.Single<IPlatformWindows>().Window.WindowHandle);
        public bool InFront => Singleton<VRageCore>.Instance.Engine.Single<IPlatformWindows>().Window.IsActive;
        public void ShowFolder(string path)
        {
            // With the separator Windows cannot take it for a program of that name.
            try { Process.Start(new ProcessStartInfo(Path.TrimEndingDirectorySeparator(path) + Path.DirectorySeparatorChar) { UseShellExecute = true })?.Dispose(); }
            catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException) { throw new ContentException("The folder could not be opened.", ex); }
        }
        public bool CanRecover => !Editing && Hooks.SaveFeature.On && WorldStore.CanRecover;       // it could take away the very decal
        public bool RecoverOffered => !Editing && WorldStore.Offered;
        public RecoveryView? Recovery => WorldStore.Recovery;
        public void OpenRecovery() => WorldStore.OpenRecovery();
        public void LookForRecovery() => WorldStore.LookForRecovery();
        public void Recover(RecoveryEntry entry, IReadOnlyList<int> decals, bool replace) => WorldStore.Recover(entry, decals, replace);
        public void Dismiss(RecoveryEntry entry) => WorldStore.Dismiss(entry);
        public bool Editing => DecalPreview.Editing;
        public void Log(string text) => SE2Core.Log.Write(text);

        public void Close(bool place)
        {
            _place = place;
            _model?.Close();
        }
    }
}
