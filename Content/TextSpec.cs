using System.Globalization;

namespace SE2DecalStudio.Content;

internal enum TextAlign { Left, Center, Right }

/// <summary>What the player typed and chose for a text decal. Kept with the decal, so that it can be edited later.</summary>
internal sealed record TextSpec
{
    public const int MaxLength = 500, MaxLines = 20;
    public const float MinSize = 0.02f, MaxSize = 5f, MaxOutline = 0.3f;

    public string Text { get; init; } = "";
    public string Font { get; init; } = "Arial";
    public bool Bold { get; init; }
    public bool Italic { get; init; }
    /// <summary>Font size in metres: the height of a line without spacing, like the point size of a font.</summary>
    public float Size { get; init; } = 0.5f;
    public uint Color { get; init; } = 0xFFFFFFFF;          // ARGB
    public TextAlign Align { get; init; } = TextAlign.Center;
    /// <summary>Outline thickness as a part of the font size; 0 = none.</summary>
    public float Outline { get; init; }
    public uint OutlineColor { get; init; } = 0xFF000000;

    /// <summary>The same with every value in its range. Files can be edited by hand.</summary>
    public TextSpec Clean()
    {
        string text = (Text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Replace("\t", "    ");
        text = string.Concat(text.Where(c => c == '\n' || !char.IsControl(c)));
        string[] lines = text.Split('\n');
        if (lines.Length > MaxLines)
            text = string.Join('\n', lines.Take(MaxLines));
        if (text.Length > MaxLength)
            text = text[..(char.IsHighSurrogate(text[MaxLength - 1]) ? MaxLength - 1 : MaxLength)];
        return this with
        {
            Text = text,
            Font = string.IsNullOrWhiteSpace(Font) ? "Arial" : Font,
            Size = float.IsFinite(Size) ? Math.Clamp(Size, MinSize, MaxSize) : 0.5f,
            Outline = float.IsFinite(Outline) ? Math.Clamp(Outline, 0f, MaxOutline) : 0f,
            Align = Enum.IsDefined(Align) ? Align : TextAlign.Center,
        };
    }

    /// <summary>"#RRGGBB" or "#AARRGGBB", the # may be missing.</summary>
    public static bool TryParseColor(string? text, out uint argb)
    {
        argb = 0;
        string hex = (text ?? "").Trim().TrimStart('#');
        if (hex.Length is not (6 or 8) || !uint.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint value))
            return false;
        argb = hex.Length == 6 ? value | 0xFF000000 : value;
        return true;
    }

    public static string FormatColor(uint argb) => argb >> 24 == 0xFF ? $"#{argb & 0xFFFFFF:X6}" : $"#{argb:X8}";
}
