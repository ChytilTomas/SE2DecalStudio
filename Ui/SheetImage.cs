using Avalonia;
using Avalonia.Media;
using SE2DecalStudio.Content;

namespace SE2DecalStudio.Ui;

/// <summary>One of several pictures that share a file, see <see cref="PictureCache"/>.</summary>
internal sealed class SheetImage(IImage sheet, Texels part) : IImage
{
    public IImage Sheet => sheet;
    public Texels Part => part;
    public Size Size => new(part.Width, part.Height);
    public void Draw(DrawingContext context, Rect source, Rect target) => sheet.Draw(context, source.Translate(new Vector(part.X, part.Y)), target);
}
