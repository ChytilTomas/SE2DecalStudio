using System.Globalization;
using static SE2DecalStudio.Content.GdiPlus;

namespace SE2DecalStudio.Content;

/// <summary>Draws icons from their outlines, like <see cref="TextRaster"/> does with letters. Any thread.</summary>
internal static class IconRaster
{
    private const float Box = 24f;

    /// <summary>Decal size in metres and its picture. The icon's longer side is 1 m; an outline is added to that.</summary>
    public static (Raster Picture, float Width, float Height) Render(IconSpec spec, float scale = 1f)
    {
        spec = spec.Clean();
        Icon icon = IconPack.Find(spec.Id) ?? throw new ContentException("This icon does not exist.");
        return WithPath(icon.Path, path =>
        {
            RectF ink = TextRaster.Bounds(path);
            return TextRaster.Paint(path, 1f / MathF.Max(ink.Width, ink.Height), scale, spec.Color, spec.Outline * Box, spec.OutlineColor);
        });
    }

    /// <summary>The same as white pictures to be tinted.</summary>
    public static Masks Masks(IconSpec spec, float scale = 1f)
    {
        spec = spec.Clean();
        return WithPath(IconPack.Find(spec.Id)!.Path, path =>
        {
            RectF ink = TextRaster.Bounds(path);
            return TextRaster.PaintMasks(path, 1f / MathF.Max(ink.Width, ink.Height), scale, spec.Outline * Box);
        });
    }

    /// <summary>The whole 24 x 24 box as a small square picture, for buttons and lists.</summary>
    public static Raster Square(string svgPath, int side, uint color) => WithPath(svgPath, path =>
    {
        var bytes = new byte[side * side * 4];
        TextRaster.Draw(bytes, side, side, path, side / Box, 0f, 0f, color, 0f, 0);
        return new Raster(side, side, bytes);
    });

    private static T WithPath<T>(string svgPath, Func<nint, T> use)
    {
        Start();
        Check(GdipCreatePath(1, out nint path));        // 1 = nonzero, like SVG
        try
        {
            Add(path, svgPath);
            return use(path);
        }
        finally { GdipDeletePath(path); }
    }

    private static void Add(nint path, string svg)
    {
        int at = 0;
        char command = 'M';
        float x = 0, y = 0, startX = 0, startY = 0, lastX = 0, lastY = 0;       // last: the previous curve's second handle
        char previous = ' ';
        bool open = false;
        while (true)
        {
            Skip();
            if (at >= svg.Length)
                break;
            if (char.IsLetter(svg[at]))
                command = svg[at++];
            char kind = char.ToUpperInvariant(command);
            bool relative = command != kind;
            float ox = relative ? x : 0, oy = relative ? y : 0;
            switch (kind)
            {
                case 'M':
                    (x, y) = (ox + Number(), oy + Number());
                    Check(GdipStartPathFigure(path));
                    (startX, startY, open) = (x, y, true);
                    command = relative ? 'l' : 'L';         // more numbers are lines
                    break;
                case 'Z':
                    Check(GdipClosePathFigure(path));
                    (x, y, open) = (startX, startY, false);
                    break;
                case 'L': Line(ox + Number(), oy + Number()); break;
                case 'H': Line(ox + Number(), y); break;
                case 'V': Line(x, oy + Number()); break;
                case 'C': Curve(ox + Number(), oy + Number(), ox + Number(), oy + Number(), ox + Number(), oy + Number()); break;
                case 'S':
                {
                    var (hx, hy) = previous is 'C' or 'S' ? (2 * x - lastX, 2 * y - lastY) : (x, y);
                    Curve(hx, hy, ox + Number(), oy + Number(), ox + Number(), oy + Number());
                    break;
                }
                case 'Q': Quadratic(ox + Number(), oy + Number(), ox + Number(), oy + Number()); break;
                case 'T':
                {
                    var (hx, hy) = previous is 'Q' or 'T' ? (2 * x - lastX, 2 * y - lastY) : (x, y);
                    Quadratic(hx, hy, ox + Number(), oy + Number());
                    break;
                }
                case 'A':
                {
                    float rx = Number(), ry = Number(), turn = Number();
                    bool large = Flag(), sweep = Flag();
                    Arc(rx, ry, turn, large, sweep, ox + Number(), oy + Number());
                    break;
                }
                default: throw new FormatException($"SVG command {command}");
            }
            previous = kind;
        }

        void Begin()
        {
            if (open)
                return;
            Check(GdipStartPathFigure(path));       // drawing goes on after a Z
            (startX, startY, open) = (x, y, true);
        }

        void Line(float toX, float toY)
        {
            Begin();
            Check(GdipAddPathLine(path, x, y, toX, toY));
            (x, y) = (toX, toY);
        }

        void Curve(float ax, float ay, float bx, float by, float toX, float toY)
        {
            Begin();
            Check(GdipAddPathBezier(path, x, y, ax, ay, bx, by, toX, toY));
            (x, y, lastX, lastY) = (toX, toY, bx, by);
        }

        void Quadratic(float hx, float hy, float toX, float toY)
        {
            Curve(x + (hx - x) * 2 / 3, y + (hy - y) * 2 / 3, toX + (hx - toX) * 2 / 3, toY + (hy - toY) * 2 / 3, toX, toY);
            (lastX, lastY) = (hx, hy);
        }

        // The standard conversion from end points to a centre, then one curve per quarter turn at most.
        void Arc(float radiusX, float radiusY, float turn, bool large, bool sweep, float toX, float toY)
        {
            double rx = Math.Abs(radiusX), ry = Math.Abs(radiusY);
            if (rx == 0 || ry == 0 || (toX == x && toY == y))
            {
                Line(toX, toY);
                return;
            }
            var (sin, cos) = Math.SinCos(turn * Math.PI / 180);
            double dx = (x - toX) / 2.0, dy = (y - toY) / 2.0, px = cos * dx + sin * dy, py = cos * dy - sin * dx;
            double grow = px * px / (rx * rx) + py * py / (ry * ry);
            if (grow > 1)
                (rx, ry) = (rx * Math.Sqrt(grow), ry * Math.Sqrt(grow));
            double below = rx * rx * py * py + ry * ry * px * px;
            double f = Math.Sqrt(Math.Max(0, (rx * rx * ry * ry - below) / below)) * (large == sweep ? -1 : 1);
            double qx = f * rx * py / ry, qy = -f * ry * px / rx;
            double centreX = cos * qx - sin * qy + (x + toX) / 2.0, centreY = sin * qx + cos * qy + (y + toY) / 2.0;
            double from = Math.Atan2((py - qy) / ry, (px - qx) / rx), angle = Math.Atan2((-py - qy) / ry, (-px - qx) / rx) - from;
            if (sweep && angle < 0) angle += 2 * Math.PI;
            if (!sweep && angle > 0) angle -= 2 * Math.PI;
            int parts = Math.Max(1, (int)Math.Ceiling(Math.Abs(angle) / (Math.PI / 2) - 1e-6));
            double step = angle / parts, handle = 4.0 / 3 * Math.Tan(step / 4);
            for (int i = 0; i < parts; i++)
            {
                double a = from + i * step, b = a + step;
                var (ax, ay) = Point(Math.Cos(a) - handle * Math.Sin(a), Math.Sin(a) + handle * Math.Cos(a));
                var (bx, by) = Point(Math.Cos(b) + handle * Math.Sin(b), Math.Sin(b) - handle * Math.Cos(b));
                var (ex, ey) = i == parts - 1 ? (toX, toY) : Point(Math.Cos(b), Math.Sin(b));
                Curve(ax, ay, bx, by, ex, ey);
            }

            (float, float) Point(double u, double v) =>
                ((float)(centreX + cos * rx * u - sin * ry * v), (float)(centreY + sin * rx * u + cos * ry * v));
        }

        void Skip()
        {
            while (at < svg.Length && (char.IsWhiteSpace(svg[at]) || svg[at] == ','))
                at++;
        }

        // Flags may be written without a space after them.
        bool Flag()
        {
            Skip();
            return svg[at++] == '1';
        }

        float Number()
        {
            Skip();
            int from = at;
            if (at < svg.Length && svg[at] is '-' or '+')
                at++;
            bool dot = false;
            while (at < svg.Length && (char.IsAsciiDigit(svg[at]) || (svg[at] == '.' && !dot)))
                dot |= svg[at++] == '.';
            if (at < svg.Length && svg[at] is 'e' or 'E')
            {
                at += 2;
                while (at < svg.Length && char.IsAsciiDigit(svg[at]))
                    at++;
            }
            return float.Parse(svg.AsSpan(from, at - from), NumberStyles.Float, CultureInfo.InvariantCulture);
        }
    }
}
