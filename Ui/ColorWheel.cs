using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Rendering;
using SE2DecalStudio.Content;

namespace SE2DecalStudio.Ui;

/// <summary>Colours as hue (0 to 360), saturation and brightness (0 to 1).</summary>
internal static class Hsv
{
    public static (double H, double S, double V) From(uint argb)
    {
        double r = (argb >> 16 & 0xFF) / 255.0, g = (argb >> 8 & 0xFF) / 255.0, b = (argb & 0xFF) / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), range = max - Math.Min(r, Math.Min(g, b));
        double hue = range == 0 ? 0 : max == r ? (g - b) / range : max == g ? (b - r) / range + 2 : (r - g) / range + 4;
        return ((hue * 60 + 360) % 360, max == 0 ? 0 : range / max, max);
    }

    /// <summary>Opaque.</summary>
    public static uint ToArgb(double h, double s, double v)
    {
        return 0xFF000000 | Part(5) << 16 | Part(3) << 8 | Part(1);
        uint Part(int n)
        {
            double k = (n + h / 60) % 6;
            return (uint)Math.Round((v - v * s * Math.Clamp(Math.Min(k, 4 - k), 0, 1)) * 255);
        }
    }
}

/// <summary>A round choice of hue and saturation, and a bar for the brightness beside it.</summary>
internal sealed class ColorWheel : StackPanel
{
    public const int Side = 220;
    private const int BarWidth = 28, Dot = 14, Mark = 6;

    private readonly Action<uint> _changed;
    private readonly int _side, _length;
    private readonly Border _dot, _mark, _bar;
    private double _h, _s, _v;
    private uint _alpha;

    /// <param name="wheel">Shows <see cref="Wheel"/>.</param>
    /// <param name="shade">Shows <see cref="Shade"/>.</param>
    /// <param name="changed">The player chose a colour.</param>
    /// <param name="length">Of the bar.</param>
    public ColorWheel(Image wheel, Image shade, uint color, Action<uint> changed, int side = Side, int length = Side)
    {
        (_changed, _side, _length) = (changed, side, length);
        (Orientation, Spacing) = (Orientation.Horizontal, 16);
        (wheel.Width, wheel.Height, wheel.Stretch) = (_side, _side, Stretch.Fill);
        (shade.Width, shade.Height, shade.Stretch) = (BarWidth, _length, Stretch.Fill);
        _dot = Frame(Dot, Dot, Dot / 2);
        _bar = new Border { Width = BarWidth, Height = _length };
        _mark = Frame(BarWidth, Mark, 0);
        Children.Add(Area(true, at =>
        {
            double x = at.X / _side * 2 - 1, y = 1 - at.Y / _side * 2;
            (_h, _s) = ((Math.Atan2(y, x) * 180 / Math.PI + 360) % 360, Math.Min(1, Math.Sqrt(x * x + y * y)));
            if (_v < 0.02)
                _v = 1;         // on black every colour would stay black
        }, wheel, _dot));
        Children.Add(Area(false, at => _v = Math.Clamp(1 - at.Y / _length, 0, 1), _bar, shade, _mark));
        Show(color);
    }

    /// <summary>For a window that has the brightness somewhere else.</summary>
    public Control TakeBar()
    {
        Control bar = Children[1];
        Children.Remove(bar);
        return bar;
    }

    /// <summary>For a colour that was chosen elsewhere.</summary>
    public void Show(uint color)
    {
        _alpha = color & 0xFF000000;
        (double h, double s, _v) = Hsv.From(color);
        if (_v > 0)
            _s = s;             // grey and black have no hue: keep the last one
        if (_v > 0 && s > 0)
            _h = h;
        Move();
    }

    private void Move()
    {
        double angle = _h * Math.PI / 180;
        Canvas.SetLeft(_dot, (1 + Math.Cos(angle) * _s) * _side / 2 - Dot / 2.0);
        Canvas.SetTop(_dot, (1 - Math.Sin(angle) * _s) * _side / 2 - Dot / 2.0);
        Canvas.SetTop(_mark, (1 - _v) * _length - Mark / 2.0);
        _bar.Background = Palette.Brush(Hsv.ToArgb(_h, _s, 1));
        _dot.Background = _mark.Background = Palette.Brush(Hsv.ToArgb(_h, _s, _v));
    }

    /// <summary>Takes the mouse for everything on it, and only in the circle (and just beside it) if it is one: there can be something else in the corners.</summary>
    private sealed class Surface(bool round) : Canvas, ICustomHitTest
    {
        public bool HitTest(Point at)
        {
            double x = at.X / Width * 2 - 1, y = at.Y / Height * 2 - 1;
            return round ? x * x + y * y <= 1.04 : Math.Abs(x) <= 1 && Math.Abs(y) <= 1;
        }
    }

    private Surface Area(bool round, Action<Point> choose, params Control[] parts)
    {
        var area = new Surface(round) { Width = parts[0].Width, Height = parts[0].Height };
        foreach (Control part in parts)
            part.IsHitTestVisible = false;
        area.Children.AddRange(parts);
        bool held = false;
        void Choose(Point at)
        {
            choose(at);
            Move();
            _changed(Hsv.ToArgb(_h, _s, _v) & 0x00FFFFFF | _alpha);
        }
        area.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            if (held = e.GetCurrentPoint(area).Properties.IsLeftButtonPressed)
                Choose(e.GetPosition(area));
        };
        area.PointerMoved += (_, e) =>
        {
            if (held &= e.GetCurrentPoint(area).Properties.IsLeftButtonPressed)
                Choose(e.GetPosition(area));
        };
        area.PointerReleased += (_, e) =>
        {
            held = false;
            e.Handled |= e.InitialPressMouseButton == MouseButton.Left;     // the right one goes back on the paint gun's wheel
        };
        return area;
    }

    private static Border Frame(double width, double height, double round) => new()
    {
        Width = width, Height = height, CornerRadius = new CornerRadius(round), BorderThickness = new Thickness(2), BorderBrush = Palette.Brush(0xFFFFFFFF),
    };

    public static Raster Wheel()
    {
        const int side = Side * 2;
        var pixels = new byte[side * side * 4];
        for (int i = 0; i < side * side; i++)
        {
            double x = (i % side + 0.5) / side * 2 - 1, y = 1 - (i / side + 0.5) / side * 2, distance = Math.Sqrt(x * x + y * y);
            uint color = Hsv.ToArgb((Math.Atan2(y, x) * 180 / Math.PI + 360) % 360, Math.Min(1, distance), 1);
            (pixels[i * 4], pixels[i * 4 + 1], pixels[i * 4 + 2]) = ((byte)(color >> 16), (byte)(color >> 8), (byte)color);
            pixels[i * 4 + 3] = (byte)Math.Clamp((1 - distance) * side / 2 * 255, 0, 255);       // a smooth edge
        }
        return new Raster(side, side, pixels);
    }

    /// <summary>From nothing at the top to black at the bottom.</summary>
    public static Raster Shade()
    {
        var pixels = new byte[4 * 256 * 4];
        for (int i = 0; i < 4 * 256; i++)
            pixels[i * 4 + 3] = (byte)(i / 4);
        return new Raster(4, 256, pixels);
    }
}
