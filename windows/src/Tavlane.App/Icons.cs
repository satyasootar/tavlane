using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Tavlane.Core;

namespace Tavlane.App;

/// <summary>
/// Draws the app's line icons (<see cref="LineIcon"/>, outlined in Core). One weight at every size:
/// a smaller icon is a smaller outline with the same 1.4 px stroke.
/// </summary>
internal static class Icons
{
    public static Microsoft.UI.Xaml.Shapes.Path Of(LineIcon icon, Brush brush, double size = LineIcons.Grid) =>
        Drawn(icon.Steps(), size, stroke: brush);

    /// <summary>
    /// An outline of the 16 px grid drawn `size` wide: stroked, filled, or both. The status rings
    /// and priority bars are made of these too, so every mark of the app is drawn one way.
    /// </summary>
    public static Microsoft.UI.Xaml.Shapes.Path Drawn(IEnumerable<IconStep> steps, double size, Brush? stroke = null, Brush? fill = null,
        double thickness = LineIcons.Stroke)
    {
        return new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = Geometry(steps, size / LineIcons.Grid, fill is not null),
            Stroke = stroke,
            Fill = fill,
            StrokeThickness = stroke is null ? 0 : thickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Width = size,
            Height = size,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    /// <summary>
    /// An outline as a menu's icon. A menu takes a shape to fill and no line, and scales it to what
    /// is drawn: a point in two corners of the 16 px box keeps every icon at its size.
    /// </summary>
    public static Microsoft.UI.Xaml.Controls.PathIcon ForMenu(LineIcon icon) => ForMenu(LineIcons.Filled(icon.Steps()));

    /// A shape to fill as a menu's icon, in one color: the text's own without a `brush`.
    public static Microsoft.UI.Xaml.Controls.PathIcon ForMenu(IEnumerable<IconStep> shape, Brush? brush = null)
    {
        IconStep[] box = [new('M'), new('L', 0.01), new('Z'), new('M', LineIcons.Grid, LineIcons.Grid), new('L', LineIcons.Grid - 0.01, LineIcons.Grid), new('Z')];
        var drawn = new Microsoft.UI.Xaml.Controls.PathIcon { Data = Geometry([.. box, .. shape], 1, filled: true) };
        if (brush is not null) drawn.Foreground = brush;
        return drawn;
    }

    private static PathGeometry Geometry(IEnumerable<IconStep> steps, double scale, bool filled)
    {
        var geometry = new PathGeometry { FillRule = FillRule.Nonzero };
        PathFigure? figure = null;
        foreach (var step in steps)
        {
            var point = new Windows.Foundation.Point(step.X * scale, step.Y * scale);
            switch (step.Kind)
            {
                case 'M':
                    figure = new PathFigure { StartPoint = point, IsClosed = false, IsFilled = filled };
                    geometry.Figures.Add(figure);
                    break;
                case 'L':
                    figure?.Segments.Add(new LineSegment { Point = point });
                    break;
                case 'A':
                    figure?.Segments.Add(new ArcSegment
                    {
                        Point = point,
                        Size = new Windows.Foundation.Size(step.Radius * scale, step.Radius * scale),
                        IsLargeArc = step.Large,
                        SweepDirection = step.Clockwise ? SweepDirection.Clockwise : SweepDirection.Counterclockwise,
                    });
                    break;
                case 'Z':
                    if (figure is not null) figure.IsClosed = true;
                    break;
            }
        }
        return geometry;
    }
}
