using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace SE2DecalStudio.Ui;

/// <summary>
/// Any colour, on the paint gun's R wheel, which has its own colours around: the colour wheel fills the circle in the
/// middle; the brightness, the chosen colour and OK are to the right of everything.
/// </summary>
internal sealed class WheelColors : Grid
{
    /// <summary>Sizes of the game's wheel: the circle in its middle, and all of it.</summary>
    public const int Inside = 404, Outside = 832;
    private const int BarLength = 312, Gap = 24, Edge = 14, Square = 110, SideWidth = 28 + 3 * Edge + Square;

    /// <param name="changed">Called with every movement.</param>
    public WheelColors(Image wheel, Image shade, uint color, Action<uint> changed, Action done)
    {
        (Width, Height, HorizontalAlignment, VerticalAlignment) = (Inside, Inside, HorizontalAlignment.Center, VerticalAlignment.Center);
        var square = new Border { Width = Square, Height = Square, BorderThickness = new Thickness(2), BorderBrush = Palette.Brush(0xFFFFFFFF), VerticalAlignment = VerticalAlignment.Top };
        void Show(uint chosen) => square.Background = Palette.Brush(chosen | 0xFF000000);
        Show(color);
        var colors = new ColorWheel(wheel, shade, color, chosen =>
        {
            Show(chosen);
            changed(chosen);
        }, Inside, BarLength);
        Control bar = colors.TakeBar();
        var ok = new PushButton(null, "OK", null, done, Palette.On) { VerticalAlignment = VerticalAlignment.Bottom };
        Children.Add(colors);
        Children.Add(new Border
        {
            Width = SideWidth, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(Edge), CornerRadius = new CornerRadius(3), Background = Palette.Brush(0xAF000000),      // like the game's circle
            RenderTransform = new TranslateTransform(Outside / 2 + Gap + SideWidth / 2, 0),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Edge, Children = { bar, new Panel { Width = Square, Children = { square, ok } } } },
        });
    }
}
