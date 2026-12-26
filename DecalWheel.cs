namespace SE2DecalStudio;

internal enum WheelAction { Return, Studio, Color, ColorDone, Paint, Align, Project, Reset, Remove, RemoveHere, RemoveAll, Apply, CancelEdit }

/// <summary>One slice of the paint gun's R wheel. Icon: an id from the icon pack.</summary>
internal sealed record WheelItem(WheelAction Action, string Label, string Icon, bool Enabled = true, IReadOnlyList<WheelItem>? Inside = null);

/// <summary>What Decal Studio puts on the paint gun's R wheel. No game types, so it can be tested offline.</summary>
internal static class DecalWheel
{
    /// <summary>The slice added to the game's own wheel.</summary>
    public const string EntryLabel = "Decals", EntryIcon = "sticker-emoji";

    /// <summary>The game cuts off what is wider than a slice: about "Wrap Around E", 15 letters if some are narrow.</summary>
    public const int LongestLabel = 15;

    /// <summary>The wheel while decals are being placed. Removing many is one level deeper, and it asks: see <see cref="RemoveQuestion"/>.</summary>
    /// <param name="colors">Whether what is being placed can be coloured: text and icons, not pictures.</param>
    /// <param name="here">Decals on the ship aimed at.</param>
    /// <param name="all">Decals in the world.</param>
    /// <param name="editing">A placed decal is being changed.</param>
    public static IReadOnlyList<WheelItem> Items(DecalOrientation orientation, DecalProjection projection, bool colors, int here, int all, bool editing = false) =>
    [
        new(WheelAction.Studio, "Decal Studio", "image-edit"),
        new(WheelAction.Color, "Color", "", colors),        // the game's own colour slice, with the paint gun's palette inside
        orientation == DecalOrientation.Engineer
            ? new(WheelAction.Align, "Align to Hull", "wall")
            : new(WheelAction.Align, "Align to Me", "human-male"),
        projection == DecalProjection.Flat
            ? new(WheelAction.Project, "Wrap Edges", "cube-unfolded")
            : new(WheelAction.Project, "Flat Projection", "projector"),
        new(WheelAction.Reset, "Reset", "backup-restore"),
        .. editing ? new WheelItem[]
        {
            new(WheelAction.Apply, "Apply", "check"),
            new(WheelAction.CancelEdit, "Cancel Edit", "close"),
        }
        :
        [
            new(WheelAction.Remove, "Remove All", "delete", all > 0,
            [
                new(WheelAction.Return, "", ""),
                new(WheelAction.RemoveHere, $"This Grid ({here})", "delete", here > 0),
                new(WheelAction.RemoveAll, $"World ({all})", "delete-sweep", all > 0),
            ]),
            new(WheelAction.Paint, "Back to Paint", "format-paint"),
        ],
    ];

    /// <summary>Before many decals go at once.</summary>
    /// <param name="grid">The name of the grid that they are on, empty if it has none. Null: all decals of the world.</param>
    public static string RemoveQuestion(int count, string? grid) =>
        $"Remove {(count == 1 ? "the only decal" : $"all {count} decals")} {(grid == null ? "in this world" : grid == "" ? "on this grid" : $"on \"{grid}\"")}? You can undo this.";

    /// <summary>Every icon the wheel can show; their pictures are made ahead in the background.</summary>
    public static IEnumerable<string> Icons =>
        Items(DecalOrientation.Engineer, DecalProjection.Flat, true, 1, 1).Concat(Items(DecalOrientation.Surface, DecalProjection.Wrap, true, 1, 1, true))
            .SelectMany(i => (i.Inside ?? []).Append(i)).Select(i => i.Icon).Append(EntryIcon).Where(i => i.Length > 0).Distinct();
}
