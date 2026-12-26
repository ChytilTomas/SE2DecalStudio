using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SE2DecalStudio.Content;

namespace SE2DecalStudio.Ui;

/// <summary>
/// "Recover": on the left what was found, blueprints for ships without decals and then the states of this world, on the right the decals of the chosen one. The player
/// clicks on what should come back; at first that is everything that fits. Nothing changes before a question is answered.
/// </summary>
internal sealed partial class StudioView
{
    private PushButton _recoverButton = null!;
    private Border? _recover;                   // in place of the studio while it is open
    // Made anew each time: a control that was in one panel cannot be put into another.
    private StackPanel _states = null!;
    private WrapPanel _stateTiles = null!;
    private TextBlock _recoverMessage = null!;
    private PushButton _dismiss = null!, _replace = null!, _recoverNow = null!;
    private RecoveryView? _shownRecovery;
    private RecoveryItem? _recoverFrom;              // the chosen one
    private readonly HashSet<int> _picked = [];
    private const int DoubleClickMilliseconds = 500;
    private long _dismissedAt = -DoubleClickMilliseconds;

    private void OpenRecover()
    {
        if (_recover != null)
            return;
        CloseDialog();
        _host.OpenRecovery();
        (_shownRecovery, _recoverFrom) = (null, null);
        _picked.Clear();
        TextBlock title = Word("RECOVER DECALS");
        title.Classes.Add("DialogHeader");
        PushButton close = IconButton("close", "Close", CloseRecover);
        close.HorizontalAlignment = HorizontalAlignment.Right;
        _dismiss = new PushButton(UiIcon("bell-off-outline"), "Dismiss", "Do not suggest this ship again", () => Safely(() =>
        {
            // The next ship takes its place in the list: a double click must not dismiss that one too.
            if (Environment.TickCount64 - _dismissedAt < DoubleClickMilliseconds)
                return;
            _dismissedAt = Environment.TickCount64;
            _host.Dismiss(_recoverFrom!.Entry);
        }));
        _replace = new PushButton(UiIcon("swap-horizontal"), "Replace all", "Only these stay, all other decals go", () => Safely(() => AskRecover(true)));
        _recoverNow = new PushButton(UiIcon("history"), "Recover", "Your current decals stay", () => Safely(() => AskRecover(false)), Palette.On) { MinWidth = 170 };
        (_states, _stateTiles, _recoverMessage) = (new StackPanel { Spacing = 4 }, new WrapPanel(), Word(""));
        _recoverMessage.TextTrimming = TextTrimming.CharacterEllipsis;
        ScrollViewer left = Scroll(), right = Scroll();
        (left.Content, right.Content) = (_states, _stateTiles);
        var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("440,*") };
        Border list = Framed(left), tiles = Framed(right);
        tiles.Margin = new Thickness(14, 0, 0, 0);
        Grid.SetColumn(tiles, 1);
        columns.Children.Add(list);
        columns.Children.Add(tiles);
        _recover = new Border
        {
            Child = Rows("Auto,*,Auto", 14, new Panel { Children = { title, close } }, columns, Sides(_recoverMessage, _dismiss, _replace, _recoverNow)),
        };
        // Hidden, not covered: the game draws everything a little transparent.
        Children[0].IsVisible = false;
        Children.Add(_recover);
        TickRecover();
    }

    private void CloseRecover()
    {
        if (_recover == null)
            return;
        CloseDialog();
        Children.Remove(_recover);
        _recover = null;
        Children[0].IsVisible = true;
        _host.LookForRecovery();
    }

    private void TickRecover()
    {
        _recoverButton.IsEnabled = _host.CanRecover;
        _recoverButton.On = _host.RecoverOffered;
        if (_recover == null || _host.Recovery is not { } view || ReferenceEquals(view, _shownRecovery))
            return;
        bool sameList = _shownRecovery != null && ReferenceEquals(view.Entries, _shownRecovery.Entries);
        _shownRecovery = view;
        if (!sameList)
            ShowStates(view);
        ShowPicked();
    }

    private void ShowStates(RecoveryView view)
    {
        _states.Children.Clear();
        _stateRows.Clear();
        foreach (RecoveryItem item in view.Entries)
            _states.Children.Add(StateRow(item));
        if (view is { Entries.Count: 0, Busy: false, Comparing: false })
            _states.Children.Add(Nothing());
        RecoveryItem? again = _recoverFrom is { } chosen ? view.Entries.FirstOrDefault(e => e.IsSame(chosen)) : null;
        if (again != null && again.IsLike(_recoverFrom!))
        {
            // Others have come or gone, or it was found anew. What the player has clicked on stays.
            _recoverFrom = again;
            foreach (var (other, row) in _stateRows)
                Mark(row, other == again);
            return;
        }
        PickState(again ?? view.Entries.FirstOrDefault(e => e.Fitting > 0) ?? view.Entries.FirstOrDefault());
    }

    private readonly List<(RecoveryItem Item, Border Row)> _stateRows = [];

    private Border StateRow(RecoveryItem item)
    {
        string when = item.Entry.Time.ToLocalTime().ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture);
        bool blueprint = item.Entry.Ship != null;
        TextBlock what = Word(blueprint ? item.Entry.WorldName : when), count = Word(Decals(item.All)), where = Word(item.Where), status = Word(item.Status);
        what.TextTrimming = TextTrimming.CharacterEllipsis;
        (where.Foreground, where.FontSize, where.TextTrimming) = (Palette.Brush(Palette.Faint), 12, TextTrimming.CharacterEllipsis);
        (status.Foreground, status.FontSize) = (Palette.Brush(!item.CanRecover ? Palette.Faint : item.Fitting + item.Here == item.All ? 0xFF7FD08A : 0xFFF5CC2A), 12);
        ToolTip.SetTip(where, !blueprint ? item.Where
            : $"{item.Where}\nIts decals are of {when}{(item.Entry.Elsewhere is > 0 and var more ? $"\n{Decals(more)} more on other parts of the blueprint" : "")}");
        var row = new Border
        {
            Child = Column(4, Sides(what, count), Sides(where, status)), Padding = new Thickness(10, 8), Background = Palette.Brush(Palette.Back),
            BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(3),
        };
        row.PointerPressed += (_, _) => Safely(() =>
        {
            PickState(item);
            ShowPicked();
        });
        _stateRows.Add((item, row));
        return row;
    }

    private void PickState(RecoveryItem? item)
    {
        _recoverFrom = item;
        foreach (var (other, row) in _stateRows)
            Mark(row, other == item);
        _picked.Clear();
        _stateTiles.Children.Clear();
        if (item == null)
            return;
        for (int i = 0; i < item.Fits.Length; i++)
        {
            if (item.Fits[i].Fit == DecalFit.Fits)
                _picked.Add(i);
            _stateTiles.Children.Add(DecalTile(item, i));
        }
    }

    private Border DecalTile(RecoveryItem item, int index)
    {
        SavedDecal decal = item.Entry.World.Decals[index];
        FitResult fit = item.Fits[index];
        byte[] png = item.Entry.World.Pictures[decal.Asset];
        var image = new Image { Width = 90, Height = 60 };
        Later(image, ("decal", decal.Asset), () => ImageImport.Decode(png, out _).Shrunk(180, 120));
        Border tile = Tile(new Border { Child = image, Background = Palette.Brush(0xFF46545F) }, decal.Name);
        TextBlock why = Word(fit.Fit == DecalFit.Fits ? "" : RecoveryItem.Reason(fit.Fit), 90);
        (why.FontSize, why.TextAlignment, why.Foreground, why.TextWrapping) = (10, TextAlignment.Center, Palette.Brush(fit.CanRecover ? 0xFFF5CC2A : Palette.Faint), TextWrapping.Wrap);
        ((StackPanel)tile.Child!).Children.Add(why);
        ToolTip.SetTip(tile, $"{decal.Name}{(item.Entry.World.Ships.GetValueOrDefault(decal.Grid)?.Name is { Length: > 0 } ship ? $" on {ship}" : "")}: {RecoveryItem.Reason(fit.Fit)}");
        tile.Opacity = fit.CanRecover ? 1 : 0.4;
        Mark(tile, _picked.Contains(index));
        if (fit.CanRecover)
            tile.PointerPressed += (_, _) => Safely(() =>
            {
                if (!_picked.Remove(index))
                    _picked.Add(index);
                Mark(tile, _picked.Contains(index));
                ShowPicked();
            });
        return tile;
    }

    private void ShowPicked()
    {
        RecoveryView? view = _shownRecovery;
        bool ready = view is { Busy: false } && _recoverFrom != null;
        _recoverNow.IsEnabled = ready && _picked.Count > 0;
        _recoverNow.Word = _picked.Count > 0 ? $"Recover {_picked.Count}" : "Recover";
        BareShip? ship = _recoverFrom?.Entry.Ship;
        (_dismiss.IsVisible, _dismiss.IsEnabled, _replace.IsVisible) = (ship is { Suggested: true }, ready, ship == null);
        // Also with nothing new to bring back: then the others go.
        _replace.IsEnabled = ready && view!.Here > 0 && (_picked.Count > 0 || (_recoverFrom!.Here > 0 && view.Here > _recoverFrom.Here));
        _recoverMessage.Text = view is { Busy: true } ? "Searching..." : view?.Result ?? (view is { Comparing: true } ? "Comparing blueprints..." : "");
        _recoverMessage.Foreground = Palette.Brush(view is { Failed: true } ? Palette.Error : Palette.Faint);
    }

    private void AskRecover(bool replace)
    {
        if (_recoverFrom is not { } item || _shownRecovery is not { Busy: false } view)
            return;
        // Those that are here already belong to the state that takes the place of the current one.
        List<int> chosen = Enumerable.Range(0, item.Fits.Length).Where(i => _picked.Contains(i) || (replace && item.Fits[i].Fit == DecalFit.Here)).ToList();
        if (chosen.Count == 0)
            return;
        string question = replace
            ? $"Replace all {Decals(view.Here)} of this world with {Decals(chosen.Count)} from {item.Entry.Time.ToLocalTime().ToString("d MMM, HH:mm", CultureInfo.InvariantCulture)}? A safety copy is made first."
            : item.Entry.Ship != null ? $"Put {Decals(chosen.Count)} of the blueprint \"{item.Entry.WorldName}\" on {item.Target}? You can undo this."
            : $"Recover {Decals(chosen.Count)}?{(view.Here > 0 ? $" The current {Decals(view.Here)} stay{(view.Here == 1 ? "s" : "")}." : "")}";
        if (item.Entry.Relation == WorldRelation.Copy)
            question += " They are from another save of this world.";
        Ask(question, null, replace ? "Replace" : "Recover", _ => _host.Recover(item.Entry, chosen, replace));
    }

    private static string Decals(int count) => count == 1 ? "1 decal" : $"{count} decals";
}
