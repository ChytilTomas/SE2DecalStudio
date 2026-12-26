using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace SE2DecalStudio.Ui;

internal static class Palette
{
    public const uint Text = 0xFFE6EEF4, Faint = 0xFF93A5B2, Line = 0xFF50606C, Back = 0xFF1B2730, Button = 0xFF263641, Hover = 0xFF34495A,
        On = 0xFF2A6E96, Accent = 0xFF6FD0FF, Error = 0xFFFF7060;

    /// <summary>Must run on the UI's thread, so never keep one in a static field.</summary>
    public static SolidColorBrush Brush(uint argb) => new(Color.FromUInt32(argb));
}

/// <summary>A button with an icon, a word or both. Own look, so it does not depend on the game's style names.</summary>
internal sealed class PushButton : Border
{
    private readonly Action _click;
    private readonly uint _back;
    private bool _over, _on;

    private readonly TextBlock? _word;

    public Image? Icon { get; }
    public string Word { set => _word!.Text = value; }

    /// <param name="tip">What an icon without a word means.</param>
    public PushButton(Image? icon, string? word, string? tip, Action click, uint back = Palette.Button)
    {
        (Icon, _click, _back) = (icon, click, back);
        (Height, CornerRadius, BorderThickness) = (40, new CornerRadius(3), new Thickness(1));
        Padding = word == null ? new Thickness(9, 0) : new Thickness(12, 0);
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        if (icon != null)
            content.Children.Add(icon);
        if (word != null)
            content.Children.Add(_word = new TextBlock { Text = word, VerticalAlignment = VerticalAlignment.Center, Foreground = Palette.Brush(Palette.Text) });
        Child = content;
        if (tip != null)
            ToolTip.SetTip(this, tip);
        PointerEntered += (_, _) => { _over = true; Paint(); };
        PointerExited += (_, _) => { _over = false; Paint(); };
        PointerPressed += (_, e) => e.Handled = true;
        PointerReleased += (_, e) =>
        {
            e.Handled = true;
            if (IsEnabled && e.InitialPressMouseButton == MouseButton.Left && new Rect(Bounds.Size).Contains(e.GetPosition(this)))
                _click();
        };
        PropertyChanged += (_, e) =>
        {
            if (e.Property == IsEnabledProperty)
                Paint();
        };
        Paint();
    }

    /// <summary>For a choice that is on, such as bold.</summary>
    public bool On
    {
        get => _on;
        set { _on = value; Paint(); }
    }

    private void Paint()
    {
        Background = Palette.Brush(_on ? Palette.On : _over && IsEnabled ? Palette.Hover : _back);
        BorderBrush = Palette.Brush(_on ? Palette.Accent : Palette.Line);
        Opacity = IsEnabled ? 1 : 0.35;
    }
}
