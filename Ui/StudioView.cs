using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using SE2DecalStudio.Content;

namespace SE2DecalStudio.Ui;

/// <summary>
/// The studio: what the next decal shows, with a large picture of it. Three tabs (text, icons, library) on the left,
/// the result on the right. Call <see cref="Tick"/> every frame. UI thread only.
/// </summary>
internal sealed partial class StudioView : Panel
{
    private const int TypingDelay = 300, LookEvery = 1000, LeftWidth = 560, StageMargin = 24;
    private const int IconBatch = 72, DoubleClick = 500;
    /// <summary>The free space a window should leave around the view.</summary>
    public const int Edge = 24;
    private static readonly uint[] Colors =
        [0xFFFFFFFF, 0xFFB4B4B4, 0xFF000000, 0xFFD6322B, 0xFFF07F1E, 0xFFF5CC2A, 0xFF4CAF50, 0xFF2FA8C9, 0xFF2B5FC4, 0xFF7E3FB0];

    private readonly IStudioHost _host;
    private readonly StudioState _state;
    private readonly Dictionary<StudioTab, (PushButton Button, Decorator Body)> _tabs = [];

    // Pictures that are made in the background.
    private readonly List<(object Key, Func<Raster> Make)> _wants = [];
    private readonly List<(object Key, Image Image)> _pending = [];

    // The result
    private readonly Image _result = new() { Stretch = Stretch.Fill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Image _outline = new() { Stretch = Stretch.Fill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private (uint Fill, uint Outline) _shownColors;
    private readonly TextBlock _message = Word("");
    private readonly TextBox _width = Field(84), _height = Field(84);
    private readonly Panel _stage = new() { ClipToBounds = true };
    private readonly PushButton _place, _save;
    private Size _stageSize;
    private PreparedContent? _shownResult;
    private int _shownSize = -1, _shownVersion = -1;
    private TextBox? _typedSize;    // keeps what the player is typing until the size changes in another way
    private string? _problem, _info;        // of the window itself, until the next thing the player does

    private ComboBox? _font;

    // Icons
    private readonly WrapPanel _iconTiles = new();
    private readonly ScrollViewer _iconScroll = Scroll();
    private readonly Border _iconPaint = new();
    private readonly Dictionary<string, Border> _iconFrames = [];
    private IReadOnlyList<Icon> _icons = [];
    private Task<IReadOnlyList<Icon>>? _searching;
    private string? _nextSearch = "";

    // Library
    private readonly TextBox _pictureSearch = Field(double.NaN, clear: true);
    private readonly WrapPanel _tiles = new();
    private readonly ScrollViewer _tileScroll = Scroll();
    private readonly Dictionary<string, Border> _frames = new(StringComparer.OrdinalIgnoreCase), _folderFrames = [];
    private readonly List<(Border Target, string? Folder)> _dropTargets = [];
    private readonly StackPanel _folderBar;
    private readonly DockPanel _selectedBar;
    private readonly TextBlock _folderName = Word("", 400), _selectedName = Word("");
    private readonly PushButton _back, _edit, _add;
    private string? _selectedFolder;        // else the picture is what the buttons are for
    private (string Folder, long At) _clicked;
    private int _shownLibrary = -1;
    private Task? _working;
    private bool _oldPointer;       // where the game believes the mouse to be is from before another program was in front
    private Task<IReadOnlyList<string>>? _browsing;
    private long _shownAt, _lookedAt = -LookEvery;
    private Task<int>? _looking;        // for changes from outside
    private int? _seen;

    // Dragging a picture into a folder
    private readonly Canvas _dragLayer = new() { IsHitTestVisible = false };
    private (LibraryPicture Picture, Point Start, bool Moving)? _drag;
    private Border? _dropTarget;

    private Border? _dialog;
    private Action? _takeBack;          // what to do when the dialog is closed without OK
    private bool _filling;          // the code changes a control, not the player

    public StudioView(IStudioHost host, StudioState state)
    {
        (_host, _state) = (host, state);
        state.Pictures.ForgetFailures();
        TextBlock title = Word("DECAL STUDIO");
        title.Classes.Add("DialogHeader");
        PushButton close = IconButton("close", "Close", () => _host.Close(false));
        _recoverButton = new PushButton(UiIcon("history"), "Recover", null, () => Safely(OpenRecover));
        // Around it, because a gray button does not show what it is for.
        var recover = new Border { Child = _recoverButton, Background = Brushes.Transparent };
        ToolTip.SetTip(recover, "Bring back lost decals of this world.\nA ship without the decals of its blueprint: aim at it, then open the studio.");
        StackPanel corner = Row(recover, close);
        corner.HorizontalAlignment = HorizontalAlignment.Right;
        var header = new Panel { Children = { title, corner } };

        _back = IconButton("arrow-left", "Back", () => OpenFolder(null));
        _folderBar = Row(_back, _folderName);
        _edit = new PushButton(UiIcon("pencil"), "Edit", null, () => Safely(Edit));
        _selectedBar = Sides(_selectedName, _edit, IconButton("form-textbox", "Rename", RenameSelected), IconButton("delete", "Delete", DeleteSelected));
        _add = new PushButton(UiIcon("plus"), "Add pictures", null, () => Safely(() => _browsing ??= _host.BrowsePictures()));
        var tabs = new UniformGrid { Rows = 1, Columns = 3, Margin = new Thickness(0, 0, -6, 0) };       // the last one has no gap after it
        var bodies = new Panel();
        foreach (var (tab, icon, body) in new[] { (StudioTab.Text, "format-text", TextTab()), (StudioTab.Icon, "star", IconTab()), (StudioTab.Library, "image-multiple", LibraryTab()) })
        {
            var button = new PushButton(UiIcon(icon), tab.ToString(), null, () => Safely(() => Choose(tab))) { Margin = new Thickness(0, 0, 6, 0) };
            var holder = new Border { Child = body };
            _tabs.Add(tab, (button, holder));
            tabs.Children.Add(button);
            bodies.Children.Add(holder);
        }
        // Dark enough to read whatever is behind the window; the result is on nothing at all.
        var left = new Border
        {
            Child = Rows("Auto,*", 14, tabs, bodies), Width = LeftWidth, Padding = new Thickness(14), Background = Palette.Brush(0xE8121B22), CornerRadius = new CornerRadius(4),
        };

        PushButton keep = null!;
        keep = new PushButton(UiIcon("lock"), "Aspect ratio", null, () =>
        {
            keep.On = _state.KeepShape = !_state.KeepShape;
            if (_state.KeepShape)
                _host.RestoreShape();
        });
        keep.On = _state.KeepShape;
        Changed(_width, TextBox.TextProperty, () => Resize(true));
        Changed(_height, TextBox.TextProperty, () => Resize(false));
        _save = new PushButton(UiIcon("content-save"), "Save", null, () => Safely(Save));
        _place = new PushButton(UiIcon("check"), _host.Editing ? "Done" : "Place", null, () => Safely(() => _host.Close(true)), Palette.On) { Width = 170 };
        _stage.Children.Add(_outline);
        _stage.Children.Add(_result);
        _message.TextTrimming = TextTrimming.CharacterEllipsis;
        _message.Height = 22;
        Grid right = Rows("*,Auto,Auto", 12, _stage,
            Row(_width, Word("x"), _height, Word("m"), keep, new PushButton(null, "Reset size", null, _host.ResetSize)), Sides(_message, _save, _place));

        var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        right.Margin = new Thickness(Edge, 0, 0, 0);
        Grid.SetColumn(right, 1);
        columns.Children.Add(left);
        columns.Children.Add(right);
        Children.Add(Rows("Auto,*", 14, header, columns));
        Children.Add(_dragLayer);
        IgnoreOldPointer();
        FitTo(new Size(1600, 900));
        Choose(_state.Tab);
        _host.LookForRecovery();
        Tick();
    }

    /// <summary>
    /// The game does not follow the mouse while another program is in front, and the click that brings it back counts where the mouse was before.
    /// After "Open folder" that opened the folder again, with every click. So nothing is clicked until the mouse has moved.
    /// </summary>
    private void IgnoreOldPointer()
    {
        Point last = default;
        bool ignored = false;
        AddHandler(PointerMovedEvent, (_, e) =>
        {
            // The game also reports the same place again, after each click.
            Point now = e.GetPosition(this);
            if (now != last)
                (last, _oldPointer) = (now, false);
        }, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, (_, e) => e.Handled = ignored = _oldPointer, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, (_, e) => e.Handled = ignored, RoutingStrategies.Tunnel);
    }

    /// <summary>Takes most of a window of this size.</summary>
    public void FitTo(Size window)
    {
        Width = Math.Clamp(window.Width * 0.88, 1160, 1700) - Edge * 2;
        Height = Math.Clamp(window.Height * 0.82, 600, 900) - Edge * 2;
    }

    // ---- Tabs

    private Control TextTab()
    {
        TextBox text = Field(double.NaN);
        (text.AcceptsReturn, text.TextWrapping, text.Height, text.MaxLength) = (true, TextWrapping.NoWrap, 170, TextSpec.MaxLength);
        (text.VerticalContentAlignment, text.Padding, text.LineHeight) = (VerticalAlignment.Top, new Thickness(10), 24);
        ScrollViewer.SetVerticalScrollBarVisibility(text, ScrollBarVisibility.Auto);
        text.Text = _state.Text.Text;
        Changed(text, TextBox.TextProperty, () => EditText(_state.Text with { Text = text.Text ?? "" }));

        IReadOnlyList<string> fonts = TextRaster.Fonts;
        ComboBox font = _font = new ComboBox
        {
            ItemsSource = fonts, Width = 284, IsTextSearchEnabled = true, VerticalAlignment = VerticalAlignment.Center,
            SelectedItem = fonts.FirstOrDefault(f => f.Equals(_state.Text.Font, StringComparison.OrdinalIgnoreCase)),
        };
        font.Classes.Add("Bevelled");
        Changed(font, SelectingItemsControl.SelectedItemProperty, () => EditText(_state.Text with { Font = font.SelectedItem as string ?? _state.Text.Font }));
        PushButton bold = null!, italic = null!;
        bold = IconButton("format-bold", "Bold", () => EditText(_state.Text with { Bold = bold.On = !bold.On }));
        italic = IconButton("format-italic", "Italic", () => EditText(_state.Text with { Italic = italic.On = !italic.On }));
        (bold.On, italic.On) = (_state.Text.Bold, _state.Text.Italic);
        StackPanel style = Row(font, bold, italic);
        var aligns = new Dictionary<TextAlign, PushButton>();
        foreach (var (align, icon, tip) in new[] { (TextAlign.Left, "format-align-left", "Left"), (TextAlign.Center, "format-align-center", "Center"), (TextAlign.Right, "format-align-right", "Right") })
        {
            PushButton button = IconButton(icon, tip, () =>
            {
                foreach (var (other, b) in aligns)
                    b.On = other == align;
                EditText(_state.Text with { Align = align });
            });
            button.On = _state.Text.Align == align;
            aligns.Add(align, button);
            style.Children.Add(button);
        }
        return Column(16, text, style,
            Paint(_state.Text.Color, _state.Text.Outline, _state.Text.OutlineColor,
                c => EditText(_state.Text with { Color = c }), o => EditText(_state.Text with { Outline = o }), c => EditText(_state.Text with { OutlineColor = c })));
    }

    private Control IconTab()
    {
        TextBox search = Field(double.NaN, clear: true);
        search.Watermark = "Search";
        Changed(search, TextBox.TextProperty, () => _nextSearch = search.Text ?? "");
        _iconScroll.Content = _iconTiles;
        _iconPaint.Child = IconPaint();
        return Rows("Auto,*,Auto", 12, Search(search), Framed(_iconScroll), _iconPaint);
    }

    private StackPanel IconPaint() => Paint(_state.Icon.Color, _state.Icon.Outline, _state.Icon.OutlineColor,
        c => EditIcon(_state.Icon with { Color = c }), o => EditIcon(_state.Icon with { Outline = o }), c => EditIcon(_state.Icon with { OutlineColor = c }));

    private Control LibraryTab()
    {
        _pictureSearch.Watermark = "Search";
        Changed(_pictureSearch, TextBox.TextProperty, () => _shownLibrary = -1);
        _tileScroll.Content = _tiles;
        return Rows("Auto,Auto,*,Auto", 12,
            Sides(Search(_pictureSearch), IconButton("folder-plus", "New folder", NewFolder),
                IconButton("folder-open", "Open folder", () =>
                {
                    string place = _host.Library.Place(_state.Folder);
                    InBackground(() => _host.ShowFolder(place));
                }), _add),
            _folderBar, Framed(_tileScroll), _selectedBar);
    }

    private static StudioTab TabOf(DecalContent content, bool fromLibrary) =>
        fromLibrary ? StudioTab.Library : content.Kind == ContentKind.Icon ? StudioTab.Icon : StudioTab.Text;

    /// <summary>The content, if it belongs to the open tab.</summary>
    private PreparedContent? Mine(PreparedContent? content) => content != null && TabOf(content.Content, content.FromLibrary) == _state.Tab ? content : null;

    private bool WantedHere => _state.Tab switch
    {
        StudioTab.Library => _host.Wanted.FromLibrary,
        StudioTab.Text => _host.Wanted is { FromLibrary: false, Text: not null },
        _ => _host.Wanted is { FromLibrary: false, Icon: not null },
    };

    private void Show(StudioTab tab)
    {
        _state.Tab = tab;
        foreach (var (other, (button, body)) in _tabs)
            button.On = body.IsVisible = other == tab;
        _save.IsVisible = tab != StudioTab.Library;
        _shownVersion = -1;
    }

    private void Choose(StudioTab tab)
    {
        Show(tab);
        if (WantedHere)
            return;         // opened again: what was chosen is still there, or on its way
        if (tab == StudioTab.Text)
            EditText(_state.Text, 0);
        else if (tab == StudioTab.Icon)
            EditIcon(_state.Icon);
        else if (_state.Picture is { } path && File.Exists(path))
            _host.Want(new ContentRequest { ImagePath = path }, 0);
        else if (_state.PictureContent is { } picture)
            _host.Want(new ContentRequest { Existing = picture }, 0);
    }

    /// <summary>Opens a saved text or icon in its own tab.</summary>
    private void Edit()
    {
        if (Selected is not { } file)
            return;
        // From the file, never from what is shown: that may still be, or have stayed, the decal chosen before.
        SavedDesign content = SavedDesign.Load(file);
        bool shown = !_host.Busy && _host.Error == null && Mine(_host.Latest)?.Content is { } now && now.Text == content.Text?.Clean() && now.Icon == content.Icon?.Clean();
        var request = new ContentRequest
        {
            Text = content.Text, Icon = content.Icon, Scale = shown ? _host.Factor : content.Scale, Size = shown ? _host.Size : (content.Width, content.Height),
        };
        if (content.Text is { } text)
        {
            (_state.Text, _state.TextFile) = (text, file);
            _tabs[StudioTab.Text].Body.Child = TextTab();
            Show(StudioTab.Text);
        }
        else
        {
            (_state.Icon, _state.IconFile) = (content.Icon!, file);
            _iconPaint.Child = IconPaint();
            MarkIcon();
            Show(StudioTab.Icon);
        }
        _host.Want(request, 0);
    }

    /// <summary>Keeps the text or the icon in the library.</summary>
    private void Save()
    {
        bool isText = _state.Tab == StudioTab.Text;
        string? file = isText ? _state.TextFile : _state.IconFile;
        if (!File.Exists(file))
            file = null;
        string? folder = file != null ? _host.Library.FolderOf(file) : _host.Library.Folders().Contains(_state.Folder) ? _state.Folder : null;
        string name = file != null ? Path.GetFileNameWithoutExtension(file) : _host.Library.Suggest(isText ? ContentBuilder.TextName(_state.Text.Text) : IconPack.Find(_state.Icon.Id)?.Name ?? "", folder);
        Ask("Save decal", name, "Save", chosen =>
        {
            if (isText && string.IsNullOrWhiteSpace(_state.Text.Text))
                throw new ContentException("Enter some text.");
            var (width, height) = _host.Size;
            var design = new SavedDesign { Text = isText ? _state.Text.Clean() : null, Icon = isText ? null : _state.Icon.Clean(), Width = width, Height = height, Scale = _host.Factor };
            _state.Picture = _host.Library.Save(design, chosen!, folder, file);
            _info = $"Saved in the library as \"{Path.GetFileNameWithoutExtension(_state.Picture)}\".";
            Message(_info, false);
        }, chosen => file != null && chosen.Trim().Equals(Path.GetFileNameWithoutExtension(file), StringComparison.OrdinalIgnoreCase) ? "Replace" : "Save");
    }

    private void EditText(TextSpec text, int delay = TypingDelay)
    {
        _state.Text = text;
        _host.Want(new ContentRequest { Text = text, Scale = KeptScale(ContentKind.Text) }, delay);
    }

    private void EditIcon(IconSpec icon)
    {
        _state.Icon = icon;
        _host.Want(new ContentRequest { Icon = icon, Scale = KeptScale(ContentKind.Icon) }, 100);
        MarkIcon();
    }

    /// <summary>Another icon is another decal: saving it does not replace the one that was opened.</summary>
    private void Pick(string icon)
    {
        if (icon != _state.Icon.Id)
            _state.IconFile = null;
        EditIcon(_state.Icon with { Id = icon });
    }

    private float KeptScale(ContentKind kind) => Mine(_host.Shown)?.Content.Kind == kind ? _host.Factor : 1f;

    private void Resize(bool byWidth)
    {
        if (!float.TryParse(((byWidth ? _width : _height).Text ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out float value)
            || value is not (>= PreviewAdjust.MinSize and <= PreviewAdjust.MaxSize))
            return;         // still typing
        var (width, height) = _host.Size;
        _typedSize = byWidth ? _width : _height;
        if (byWidth)
            _host.SetSize(value, _state.KeepShape ? height * value / width : height);
        else
            _host.SetSize(_state.KeepShape ? width * value / height : width, value);
    }

    // ---- Every frame

    public void Tick() => Safely(() =>
    {
        _oldPointer |= !_host.InFront;
        if (_wants.Count > 0)
        {
            _state.Pictures.Want(_wants.ToArray());
            _wants.Clear();
        }
        _pending.RemoveAll(p =>
        {
            if (!_state.Pictures.TryGet(p.Key, out SheetPart? part))
                return false;
            p.Image.Source = Shown(part);
            return true;
        });
        if (_browsing is { IsCompleted: true } chosen)
        {
            _browsing = null;
            if (chosen.Exception?.InnerException is { } failed)
                Say(failed);
            else if (chosen.Result is [var path])
                _host.Want(new ContentRequest { ImagePath = path, Folder = _state.Folder }, 0);
            else if (chosen.Result.Count > 1 && _state.Adding is not { Running: true })
            {
                Fill(() => _pictureSearch.Text = "");       // so that they can be seen
                _shownLibrary = -1;
                _state.Add(_host.Library, chosen.Result);
            }
        }
        if (_working is { IsCompleted: true } done)
        {
            _working = null;
            _shownLibrary = -1;
            if (done.Exception?.InnerException is { } failed)
                Say(failed);
        }
        if (_state.Tab == StudioTab.Icon)
            TickIcons();
        ShowResult();
        TickRecover();
        TickAdding();
        LookOutside();
        if (_state.Tab == StudioTab.Library && _shownLibrary != _host.Library.Version && _drag == null
            // Not again for each of many pictures.
            && (_shownLibrary < 0 || _state.Adding is not { Running: true } || Environment.TickCount64 - _shownAt >= LookEvery))
        {
            _shownAt = Environment.TickCount64;
            _shownLibrary = _host.Library.Version;      // also when it fails: not again every frame
            ShowLibrary();
        }
    });

    /// <summary>What was chosen last, also while the decal is still being made in these colours.</summary>
    private (uint Fill, uint Outline) ColorsNow(PreparedContent? ready)
    {
        ContentRequest? wanted = WantedHere ? _host.Wanted : null;
        return ready?.Content switch
        {
            { Text: { } text } => ((wanted?.Text ?? text).Color, (wanted?.Text ?? text).OutlineColor),
            { Icon: { } icon } => ((wanted?.Icon ?? icon).Color, (wanted?.Icon ?? icon).OutlineColor),
            _ => default,
        };
    }

    private void ShowResult()
    {
        PreparedContent? ready = Mine(_host.Shown);
        var colors = ColorsNow(ready);
        if (ready != _shownResult || colors != _shownColors)
        {
            (_shownResult, _shownColors) = (ready, colors);
            IImage? tinted = ready?.Masks is { } masks ? _host.Tinted(masks.Fill.Id, colors.Fill) : null;
            _result.Source = tinted ?? (ready == null ? null : _host.ForWindow(ready.Preview.Id));
            _outline.Source = tinted != null && ready!.Masks!.Outline is { } outline ? _host.Tinted(outline.Id, colors.Outline) : null;
        }
        if (_shownSize != _host.SizeVersion || _stageSize != _stage.Bounds.Size)
        {
            (_shownSize, _stageSize) = (_host.SizeVersion, _stage.Bounds.Size);
            var (width, height) = _host.Size;
            double scale = Math.Max(0, Math.Min((_stageSize.Width - StageMargin) / width, (_stageSize.Height - StageMargin) / height));
            (_result.Width, _result.Height) = (_outline.Width, _outline.Height) = (width * scale, height * scale);
            Fill(() =>
            {
                if (_typedSize != _width)
                    _width.Text = width.ToString("0.00", CultureInfo.InvariantCulture);
                if (_typedSize != _height)
                    _height.Text = height.ToString("0.00", CultureInfo.InvariantCulture);
            });
            _typedSize = null;
        }
        if (_shownVersion == _host.Version)
            return;
        if (_shownVersion >= 0)
            (_problem, _info) = (null, null);
        _shownVersion = _host.Version;
        PreparedContent? latest = Mine(_host.Latest);
        if (latest != null && _state.Tab == StudioTab.Library)
        {
            _state.PictureContent = latest.Content;
            bool redrawn = latest.Content.Drawn && latest.Size == null;      // the same in finer detail
            if (latest != _state.Imported && !redrawn && latest.LibraryPath is { } kept && File.Exists(kept))
            {
                (_state.Imported, _state.Picture, _selectedFolder) = (latest, kept, null);
                if (!_frames.ContainsKey(kept))
                {
                    _state.Folder = _host.Library.FolderOf(kept);       // show where it is
                    Fill(() => _pictureSearch.Text = "");
                }
                _shownLibrary = -1;
            }
        }
        _place.IsEnabled = _save.IsEnabled = latest != null || (_host.Busy && WantedHere);
        string? error = WantedHere ? _host.Error : null;
        _save.IsEnabled &= error == null;
        Message(error ?? _problem ?? _info ?? (_host.Busy ? null : latest?.Note), (error ?? _problem) != null);
    }

    private void Message(string? text, bool error)
    {
        _message.Text = text ?? "";
        _message.Foreground = Palette.Brush(error ? Palette.Error : Palette.Faint);
    }

    // ---- Icons

    private void TickIcons()
    {
        if (_searching is { IsCompleted: true } found)
        {
            _searching = null;
            _icons = found.Result;
            _iconTiles.Children.Clear();
            _iconFrames.Clear();
            _iconScroll.Offset = default;
            MoreIcons();
            if (_icons.Count == 0)
                _iconTiles.Children.Add(Nothing());
        }
        if (_searching == null && _nextSearch is { } text)
        {
            _nextSearch = null;
            _searching = Task.Run(() => IconPack.Search(text));     // the first time reads the pack
        }
        if (_iconFrames.Count < _icons.Count && _iconScroll.Viewport.Height > 0
            && _iconScroll.Offset.Y + _iconScroll.Viewport.Height * 2 > _iconScroll.Extent.Height)
            MoreIcons();
    }

    private void MoreIcons()
    {
        foreach (Icon icon in _icons.Skip(_iconFrames.Count).Take(IconBatch).ToList())
        {
            var image = new Image { Width = 40, Height = 40 };
            Later(image, ("icon", icon.Id), () => IconRaster.Square(icon.Path, 80, Palette.Text));
            var frame = new Border
            {
                Child = image, Padding = new Thickness(6), Margin = new Thickness(1), BorderThickness = new Thickness(2),
                Background = Brushes.Transparent, CornerRadius = new CornerRadius(3),
            };
            ToolTip.SetTip(frame, icon.Name);
            frame.PointerPressed += (_, _) => Safely(() => Pick(icon.Id));
            _iconFrames.Add(icon.Id, frame);
            _iconTiles.Children.Add(frame);
        }
        MarkIcon();
    }

    private void MarkIcon()
    {
        foreach (var (id, frame) in _iconFrames)
            Mark(frame, id == _state.Icon.Id);
    }

    // ---- The picture library

    /// <summary>Says how far adding pictures is, and how it went.</summary>
    private void TickAdding()
    {
        _add.IsEnabled = _state.Adding is not { Running: true };
        if (_state.Adding is not { } adding || _state.Tab != StudioTab.Library)
            return;
        if (adding.Running)
        {
            string now = $"Adding pictures: {adding.Done} of {adding.Total}";
            if (_message.Text != now)
                Message(now, false);
            return;
        }
        _state.Adding = null;
        _shownLibrary = -1;
        var (text, problem) = adding.Result();
        (_problem, _info) = (problem ? text : null, problem ? null : text);
        Message(text, problem);
    }

    /// <summary>Pictures can be copied into the library in Windows while the window is open.</summary>
    private void LookOutside()
    {
        if (_looking is { IsCompleted: true } look)
        {
            _looking = null;
            // In error, such as when a folder is just being deleted: again the next time.
            if (look.Exception == null)
            {
                if (_seen is { } before && before != look.Result)
                {
                    _state.Pictures.ForgetFailures();       // one that was still being copied
                    _shownLibrary = -1;
                }
                _seen = look.Result;
            }
        }
        if (_looking != null || _state.Tab != StudioTab.Library || Environment.TickCount64 - _lookedAt < LookEvery)
            return;
        _lookedAt = Environment.TickCount64;
        _looking = Task.Run(_host.Library.Look);
    }

    private void OpenFolder(string? folder)
    {
        (_state.Folder, _selectedFolder) = (folder, null);
        _shownLibrary = -1;
    }

    private void ShowLibrary()
    {
        IReadOnlyList<string> folders = _host.Library.Folders();
        if (!folders.Contains(_state.Folder))
            _state.Folder = null;
        if (_selectedFolder != null && !folders.Contains(_selectedFolder))
            _selectedFolder = null;
        string search = (_pictureSearch.Text ?? "").Trim();
        bool searching = search.Length > 0;
        IReadOnlyList<LibraryPicture> pictures = searching ? _host.Library.All(search) : _host.Library.Pictures(_state.Folder);
        _tiles.Children.Clear();
        _frames.Clear();
        _folderFrames.Clear();
        _dropTargets.Clear();
        _folderBar.IsVisible = !searching && _state.Folder != null;
        _folderName.Text = _state.Folder ?? "";
        if (_folderBar.IsVisible)
            _dropTargets.Add((_back, null));
        else
            foreach (string folder in folders.Where(f => f.Contains(search, StringComparison.CurrentCultureIgnoreCase)))
                _tiles.Children.Add(FolderTile(folder));
        foreach (LibraryPicture picture in pictures)
            _tiles.Children.Add(PictureTile(picture));
        if (_tiles.Children.Count == 0)
            _tiles.Children.Add(Nothing());
        MarkSelected();
    }

    private Border FolderTile(string folder)
    {
        var image = new Image { Width = 60, Height = 60 };
        Later(image, "folder", () => IconRaster.Square(IconPack.Find("folder")!.Path, 120, 0xFFF5CC2A));
        Border tile = Tile(image, folder);
        tile.PointerReleased += (_, e) => Safely(() =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left)
                return;
            long now = Environment.TickCount64;
            if (_clicked.Folder == folder && now - _clicked.At < DoubleClick)
            {
                _clicked = default;
                Fill(() => _pictureSearch.Text = "");
                OpenFolder(folder);
                return;
            }
            (_clicked, _selectedFolder) = ((folder, now), folder);
            MarkSelected();
        });
        _folderFrames.Add(folder, tile);
        _dropTargets.Add((tile, folder));
        return tile;
    }

    private Border PictureTile(LibraryPicture picture)
    {
        var image = new Image { Width = 90, Height = 60 };
        Later(image, (picture.Path, picture.Length, picture.Changed), () => SavedDesign.Thumbnail(picture.Path, 180, 120));
        Border tile = Tile(new Border { Child = image, Background = Palette.Brush(0xFF46545F) }, picture.Name);     // light and dark ones both show
        tile.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(tile).Properties.IsLeftButtonPressed)
                _drag = (picture, e.GetPosition(this), false);
        };
        tile.PointerMoved += (_, e) => Safely(() =>
        {
            if (e.GetCurrentPoint(tile).Properties.IsLeftButtonPressed)
                Drag(image, e.GetPosition(this));
            else
                EndDrag();      // released where nobody told us
        });
        tile.PointerReleased += (_, _) => Safely(() => Drop(picture));
        tile.PointerCaptureLost += (_, _) => EndDrag();
        _frames[picture.Path] = tile;
        return tile;
    }

    private void Drag(Image image, Point at)
    {
        if (_drag is not { } drag)
            return;
        if (!drag.Moving)
        {
            if (Math.Abs(at.X - drag.Start.X) + Math.Abs(at.Y - drag.Start.Y) < 8)
                return;
            _drag = drag with { Moving = true };
            _dragLayer.Children.Add(new Image { Source = image.Source, Width = 90, Height = 60, Opacity = 0.8 });
        }
        Canvas.SetLeft(_dragLayer.Children[0], at.X + 14);       // beside the pointer: the folder under it stays visible
        Canvas.SetTop(_dragLayer.Children[0], at.Y + 14);
        Border? over = _dropTargets.Where(t => IsOver(t.Target, at) && (t.Folder == null || IsOver(_tileScroll, at))).Select(t => t.Target).FirstOrDefault();
        if (over == _dropTarget)
            return;
        if (_dropTarget != null)
            Mark(_dropTarget, false);
        if (over != null)
            Mark(over, true);
        _dropTarget = over;
    }

    private void Drop(LibraryPicture picture)
    {
        bool moved = _drag?.Moving == true;
        Border? target = _dropTarget;
        if (_drag == null)
            return;
        EndDrag();
        if (!moved)
        {
            (_state.Picture, _selectedFolder) = (picture.Path, null);
            _host.Want(new ContentRequest { ImagePath = picture.Path }, 0);
            MarkSelected();
        }
        else if (target != null)
        {
            string now = _host.Library.Move(picture.Path, _dropTargets.First(t => t.Target == target).Folder);
            Renamed(picture.Path, now);
        }
    }

    private void EndDrag()
    {
        if (_dropTarget != null)
            Mark(_dropTarget, false);
        (_drag, _dropTarget) = (null, null);
        _dragLayer.Children.Clear();
        MarkSelected();
    }

    private bool IsOver(Control control, Point at) =>
        control.TranslatePoint(default, this) is { } corner && new Rect(corner, control.Bounds.Size).Contains(at);

    private void MarkSelected()
    {
        foreach (var (path, frame) in _frames)
            Mark(frame, _selectedFolder == null && path.Equals(_state.Picture, StringComparison.OrdinalIgnoreCase));
        foreach (var (folder, frame) in _folderFrames)
            Mark(frame, folder == _selectedFolder);
        string? picture = Selected;
        _selectedBar.IsVisible = _selectedFolder != null || picture != null;
        _edit.IsVisible = picture != null && picture.EndsWith(SavedDesign.Extension, StringComparison.OrdinalIgnoreCase);
        _selectedName.Text = _selectedFolder ?? Path.GetFileNameWithoutExtension(picture) ?? "";
    }

    /// <summary>The chosen picture, if the player can see it and no folder is selected.</summary>
    private string? Selected => _selectedFolder == null && _state.Picture is { } chosen && _frames.ContainsKey(chosen) ? chosen : null;

    private void Renamed(string from, string to) => _state.Moved(p => p.Equals(from, StringComparison.OrdinalIgnoreCase) ? to : p);

    private void NewFolder() => Ask("New folder", "", "Create", name =>
    {
        string folder = _host.Library.CreateFolder(name!);
        Fill(() => _pictureSearch.Text = "");
        OpenFolder(null);
        _selectedFolder = folder;       // where pictures can be dragged onto it
    });

    private void RenameSelected()
    {
        if (_selectedFolder is { } folder)
            Ask("Rename folder", folder, "Rename", name =>
            {
                string now = _host.Library.RenameFolder(folder, name!);
                _state.Moved(p => _host.Library.FolderOf(p) == folder ? _host.Library.PathIn(now, p) : p);
                _selectedFolder = now;
            });
        else if (Selected is { } picture)
            Ask("Rename", Path.GetFileNameWithoutExtension(picture), "Rename", name => Renamed(picture, _host.Library.Rename(picture, name!)));
    }

    private void DeleteSelected()
    {
        if (_selectedFolder is { } folder)
        {
            int count = _host.Library.Pictures(folder).Count;
            Ask(count == 0 ? $"Delete \"{folder}\"?" : $"Delete \"{folder}\" and {(count == 1 ? "the 1 item" : $"the {count} items")} in it?", null, "Delete",
                _ =>
                {
                    _state.Forget(f => _host.Library.FolderOf(f) == folder);
                    InBackground(() => _host.Library.RemoveFolder(folder));
                });
        }
        else if (Selected is { } picture)
            Ask($"Delete \"{Path.GetFileNameWithoutExtension(picture)}\"?", null, "Delete", _ =>
            {
                _state.Forget(f => f.Equals(picture, StringComparison.OrdinalIgnoreCase));
                InBackground(() => _host.Library.Remove(picture));
            });
    }

    private void InBackground(Action action) => _working ??= Task.Run(action);

    // ---- A small window for a name or a question

    /// <param name="text">What the player can change, or null for a question.</param>
    /// <param name="answerFor">What the button says for a name, if that depends on it.</param>
    private void Ask(string title, string? text, string answer, Action<string?> accept, Func<string, string>? answerFor = null)
    {
        CloseDialog();
        TextBox? field = text == null ? null : Field(300);
        TextBlock reason = Word("", 300);
        (reason.Foreground, reason.IsVisible, reason.TextWrapping) = (Palette.Brush(Palette.Error), false, TextWrapping.Wrap);
        void Accept()
        {
            try
            {
                accept(field?.Text);
                CloseDialog();
            }
            catch (ContentException ex) { (reason.Text, reason.IsVisible) = (ex.Message, true); }      // stays open to correct it
            catch (Exception ex)
            {
                CloseDialog();
                Say(ex);
            }
        }
        StackPanel box = Column(14, Word(title, 300));
        ((TextBlock)box.Children[0]).TextWrapping = TextWrapping.Wrap;
        if (field != null)
        {
            field.Text = text;
            field.MaxLength = 60;
            field.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter)
                    return;
                e.Handled = true;
                Accept();
            };
            field.AttachedToVisualTree += (_, _) =>
            {
                field.Focus();
                field.SelectAll();
            };
            box.Children.Add(field);
        }
        box.Children.Add(reason);
        var ok = new PushButton(null, answer, null, Accept, answer is "Delete" or "Replace" && field == null ? 0xFF8C2F2A : Palette.On);
        if (field != null && answerFor != null)
        {
            ok.Word = answerFor(field.Text ?? "");
            Changed(field, TextBox.TextProperty, () => ok.Word = answerFor(field.Text ?? ""));
        }
        StackPanel buttons = Row(new PushButton(null, "Cancel", null, CloseDialog), ok);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        box.Children.Add(buttons);
        _dialog = new Border
        {
            Background = Palette.Brush(0xB0000000),         // nothing behind it can be clicked
            Margin = new Thickness(-Edge),
            Child = new Border
            {
                Child = box, Padding = new Thickness(20), Background = Palette.Brush(Palette.Back), BorderBrush = Palette.Brush(Palette.Accent), BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };
        Children.Add(_dialog);
    }

    /// <summary>A colour wheel beside the result, which follows at once. Only OK (or Enter) keeps the colour.</summary>
    private void PickColor(uint color, Action<uint> set)
    {
        CloseDialog();
        TextBox hex = Field(128);
        hex.Text = TextSpec.FormatColor(color);
        Image wheel = new(), shade = new();
        Later(wheel, "color wheel", ColorWheel.Wheel);
        Later(shade, "color shade", ColorWheel.Shade);
        void Try(uint chosen)
        {
            _takeBack ??= () => set(color);
            set(chosen);
        }
        void Accept()
        {
            _takeBack = null;
            CloseDialog();
        }
        var choice = new ColorWheel(wheel, shade, color, chosen => Safely(() =>
        {
            Fill(() => hex.Text = TextSpec.FormatColor(chosen));
            Try(chosen);
        }));
        Changed(hex, TextBox.TextProperty, () =>
        {
            if (!TextSpec.TryParseColor(hex.Text, out uint typed))
                return;
            choice.Show(typed);
            Try(typed);
        });
        hex.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter)
                return;
            e.Handled = true;
            Accept();
        };
        var box = new Border
        {
            Child = Column(16, choice, Sides(hex, new PushButton(null, "OK", null, Accept, Palette.On))),
            Padding = new Thickness(20), Background = Palette.Brush(Palette.Back), BorderBrush = Palette.Brush(Palette.Accent), BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(Edge + 130, 0, 0, 0),
        };
        box.PointerPressed += (_, e) => e.Handled = true;
        _dialog = new Border { Child = box, Background = Brushes.Transparent, Margin = new Thickness(-Edge) };
        _dialog.PointerPressed += (_, _) => Safely(CloseDialog);        // anywhere else
        Children.Add(_dialog);
    }

    /// <summary>Closes what is open inside the window.</summary>
    /// <returns>False if there was nothing.</returns>
    public bool Escape()
    {
        if (_font is { IsDropDownOpen: true })
        {
            _font.IsDropDownOpen = false;
            return true;
        }
        if (_dialog == null && _recover == null)
            return false;
        Safely(_dialog != null ? CloseDialog : CloseRecover);
        return true;
    }

    private void CloseDialog()
    {
        if (_dialog != null)
            Children.Remove(_dialog);
        _dialog = null;
        TakeBack();
    }

    private void TakeBack()
    {
        Action? takeBack = _takeBack;
        _takeBack = null;
        takeBack?.Invoke();
    }

    // ---- Controls

    /// <summary>Shows a picture as soon as it was made.</summary>
    private void Later(Image image, object key, Func<Raster> make)
    {
        if (_state.Pictures.TryGet(key, out SheetPart? part))
        {
            image.Source = Shown(part);
            return;
        }
        _wants.Add((key, make));
        _pending.Add((key, image));
    }

    private IImage? Shown(SheetPart? part) => part != null && _host.ForWindow(part.Sheet) is { } sheet ? new SheetImage(sheet, part.Part) : null;

    private Image UiIcon(string id)
    {
        var image = new Image { Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center };
        Later(image, ("ui", id), () => IconRaster.Square(IconPack.Find(id)!.Path, 40, Palette.Text));
        return image;
    }

    private PushButton IconButton(string icon, string tip, Action click) => new(UiIcon(icon), null, tip, () => Safely(click));

    /// <summary>Runs when the player, not the code, changes a value.</summary>
    private void Changed(Control control, AvaloniaProperty property, Action action) =>
        control.PropertyChanged += (_, e) =>
        {
            if (e.Property == property && !_filling)
                Safely(action);
        };

    private void Fill(Action action)
    {
        _filling = true;
        try { action(); }
        finally { _filling = false; }
    }

    /// <summary>An error here must not reach the game. The player sees why something did not work.</summary>
    private void Safely(Action action)
    {
        try { action(); }
        catch (Exception ex) { Say(ex); }
    }

    private void Say(Exception error)
    {
        _host.Log($"Window: {(error is ContentException { InnerException: null } ? error.Message : $"error: {error}")}");
        _problem = error is ContentException ? error.Message : "Something went wrong, see the log.";
        Message(_problem, true);
    }

    /// <summary>Colour, outline, and the outline's colour while there is one.</summary>
    private StackPanel Paint(uint color, float outline, uint outlineColor, Action<uint> setColor, Action<float> setOutline, Action<uint> setOutlineColor)
    {
        StackPanel second = ColorRow(outlineColor, setOutlineColor);
        second.IsVisible = outline > 0f;
        // The game's sliders show their own number.
        var slider = new Slider
        {
            Minimum = 0, Maximum = TextSpec.MaxOutline * 100, Value = Math.Round(outline * 100), TickFrequency = 1, IsSnapToTickEnabled = true,
            Width = 430, VerticalAlignment = VerticalAlignment.Center,
        };
        Changed(slider, RangeBase.ValueProperty, () =>
        {
            second.IsVisible = slider.Value >= 0.5;
            setOutline((float)Math.Round(slider.Value) / 100f);
        });
        return Column(16, ColorRow(color, setColor), Row(Word("Outline", 64), slider), second);
    }

    private StackPanel ColorRow(uint value, Action<uint> set)
    {
        StackPanel row = Row();
        row.Spacing = 7;
        var swatches = new List<(uint Color, Border Swatch)>();
        PushButton more = null!;
        void Choose(uint chosen)
        {
            value = chosen;
            more.Word = TextSpec.FormatColor(chosen);
            foreach (var (color, swatch) in swatches)
                Mark(swatch, color == chosen);
        }
        more = new PushButton(UiIcon("palette"), "", "More colors", () => Safely(() => PickColor(value, chosen =>
        {
            Choose(chosen);
            set(chosen);
        })));
        foreach (uint color in Colors)
        {
            var swatch = new Border
            {
                Width = 30, Height = 30, VerticalAlignment = VerticalAlignment.Center, Background = Palette.Brush(color),
                BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(3),
            };
            swatch.PointerPressed += (_, _) => Safely(() =>
            {
                Choose(color);
                set(color);
            });
            swatches.Add((color, swatch));
            row.Children.Add(swatch);
        }
        row.Children.Add(more);
        Choose(value);
        return row;
    }

    private static void Mark(Border border, bool on) => border.BorderBrush = Palette.Brush(on ? Palette.Accent : 0x00000000);

    /// <summary>A picture with its name, five in a row.</summary>
    private static Border Tile(Control image, string name)
    {
        TextBlock label = Word(name, 90);
        (label.TextTrimming, label.FontSize, label.TextAlignment) = (TextTrimming.CharacterEllipsis, 11, TextAlignment.Center);
        var tile = new Border
        {
            Child = Column(4, image, label), Padding = new Thickness(3), Margin = new Thickness(1), BorderThickness = new Thickness(2),
            Background = Brushes.Transparent, CornerRadius = new CornerRadius(3),
        };
        ToolTip.SetTip(tile, name);
        return tile;
    }

    private Control Search(TextBox field)
    {
        var panel = new DockPanel();
        Image icon = UiIcon("magnify");
        icon.Margin = new Thickness(0, 0, 8, 0);
        DockPanel.SetDock(icon, Dock.Left);
        panel.Children.Add(icon);
        panel.Children.Add(field);
        return panel;
    }

    private static TextBlock Nothing()
    {
        TextBlock text = Word("Nothing here");
        (text.Margin, text.Foreground) = (new Thickness(8), Palette.Brush(Palette.Faint));
        return text;
    }

    /// <param name="clear">With the game's button that empties it. It takes too much room in a short field.</param>
    private static TextBox Field(double width, bool clear = false)
    {
        var field = new TextBox { Width = width, Height = 40, Padding = new Thickness(10, 0), FontSize = 16, VerticalAlignment = VerticalAlignment.Center };
        field.Classes.Add("TextInput");
        if (!clear)
            field.InnerRightContent = null!;     // set here it counts more than the game's style
        return field;
    }

    private static TextBlock Word(string text, double width = double.NaN) =>
        new() { Text = text, Width = width, VerticalAlignment = VerticalAlignment.Center, Foreground = Palette.Brush(Palette.Text) };

    private static ScrollViewer Scroll() => new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };

    private static Border Framed(Control content) => new() { Child = content, BorderThickness = new Thickness(1), BorderBrush = Palette.Brush(Palette.Line), Padding = new Thickness(2) };

    /// <param name="heights">The one with * takes what is left.</param>
    private static Grid Rows(string heights, double spacing, params Control[] children)
    {
        var grid = new Grid { RowDefinitions = new RowDefinitions(heights) };
        for (int i = 0; i < children.Length; i++)
        {
            Grid.SetRow(children[i], i);
            if (i > 0)
                children[i].Margin = new Thickness(0, spacing, 0, 0);
            grid.Children.Add(children[i]);
        }
        return grid;
    }

    /// <summary>The first takes what the others leave.</summary>
    private static DockPanel Sides(Control first, params Control[] others)
    {
        StackPanel right = Row(others);
        right.Margin = new Thickness(12, 0, 0, 0);
        DockPanel.SetDock(right, Dock.Right);
        return new DockPanel { Children = { right, first } };
    }

    private static StackPanel Column(double spacing = 8, params Control[] children) => Stack(Orientation.Vertical, spacing, children);
    private static StackPanel Row(params Control[] children) => Stack(Orientation.Horizontal, 8, children);

    private static StackPanel Stack(Orientation orientation, double spacing, Control[] children)
    {
        var panel = new StackPanel { Orientation = orientation, Spacing = spacing };
        panel.Children.AddRange(children);
        return panel;
    }
}
