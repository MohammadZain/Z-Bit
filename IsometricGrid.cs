namespace Zainypix;

internal readonly record struct GridLine(PointF Start, PointF End, bool IsMajor);

internal static class IsometricGrid
{
    public static IEnumerable<GridLine> GetLines(ProjectGridSettings settings, RectangleF clip, float scale = 1)
    {
        if (settings.Mode != ProjectGridMode.Isometric || settings.TileWidth <= 0 || settings.TileHeight <= 0 ||
            clip.Width <= 0 || clip.Height <= 0)
            yield break;

        double slope = (double)settings.TileHeight / settings.TileWidth;
        double[] plusCorners = [
            clip.Top - slope * clip.Left, clip.Top - slope * clip.Right,
            clip.Bottom - slope * clip.Left, clip.Bottom - slope * clip.Right];
        double[] minusCorners = [
            clip.Top + slope * clip.Left, clip.Top + slope * clip.Right,
            clip.Bottom + slope * clip.Left, clip.Bottom + slope * clip.Right];
        double minPlus = plusCorners.Min();
        double maxPlus = plusCorners.Max();
        double minMinus = minusCorners.Min();
        double maxMinus = minusCorners.Max();
        double plusOrigin = settings.Origin.Y - slope * settings.Origin.X - settings.TileHeight / 2.0;
        double minusOrigin = settings.Origin.Y + slope * settings.Origin.X - settings.TileHeight / 2.0;
        double spacing = (double)settings.TileHeight / settings.HorizontalDivisions;
        long firstPlus = (long)Math.Floor((minPlus - plusOrigin) / spacing) - 1;
        long lastPlus = (long)Math.Ceiling((maxPlus - plusOrigin) / spacing) + 1;
        long firstMinus = (long)Math.Floor((minMinus - minusOrigin) / ((double)settings.TileHeight / settings.VerticalDivisions)) - 1;
        long lastMinus = (long)Math.Ceiling((maxMinus - minusOrigin) / ((double)settings.TileHeight / settings.VerticalDivisions)) + 1;
        bool showHorizontalSubdivisions = settings.ShowSubdivisions &&
            spacing * scale >= 4 && settings.HorizontalDivisions > 1;
        bool showVerticalSubdivisions = settings.ShowSubdivisions &&
            settings.TileHeight / (double)settings.VerticalDivisions * scale >= 4 && settings.VerticalDivisions > 1;
        long horizontalStep = showHorizontalSubdivisions ? 1 :
            Math.Max(1L, (long)Math.Ceiling(4 / Math.Max(0.001, settings.TileHeight * scale))) * settings.HorizontalDivisions;
        long verticalStep = showVerticalSubdivisions ? 1 :
            Math.Max(1L, (long)Math.Ceiling(4 / Math.Max(0.001, settings.TileHeight * scale))) * settings.VerticalDivisions;
        firstPlus = (long)Math.Ceiling((double)firstPlus / horizontalStep) * horizontalStep;
        firstMinus = (long)Math.Ceiling((double)firstMinus / verticalStep) * verticalStep;

        for (long index = firstPlus; index <= lastPlus; index += horizontalStep)
        {
            double intercept = plusOrigin + index * spacing;
            if (TryClipLine(-slope, 1, -intercept, clip, index % settings.HorizontalDivisions == 0, out GridLine line))
                yield return line;
        }
        double verticalSpacing = (double)settings.TileHeight / settings.VerticalDivisions;
        for (long index = firstMinus; index <= lastMinus; index += verticalStep)
        {
            double intercept = minusOrigin + index * verticalSpacing;
            if (TryClipLine(slope, 1, -intercept, clip, index % settings.VerticalDivisions == 0, out GridLine line))
                yield return line;
        }
    }

    public static Point SnapPoint(Point point, ProjectGridSettings settings, int width, int height)
    {
        double x = point.X;
        double y = point.Y;
        if (settings.Mode == ProjectGridMode.Isometric && settings.SnapMode is GridSnapMode.Tile or GridSnapMode.Subdivision)
        {
            double dx = (point.X - settings.Origin.X) / (double)settings.TileWidth;
            double dy = (point.Y - settings.Origin.Y) / (double)settings.TileHeight;
            double horizontalCoordinate = dx + dy;
            double verticalCoordinate = dx - dy;
            double horizontalStep = settings.SnapMode == GridSnapMode.Subdivision ? settings.HorizontalDivisions : 1;
            double verticalStep = settings.SnapMode == GridSnapMode.Subdivision ? settings.VerticalDivisions : 1;
            horizontalCoordinate = Math.Round((horizontalCoordinate - 0.5) * horizontalStep,
                MidpointRounding.AwayFromZero) / horizontalStep + 0.5;
            verticalCoordinate = Math.Round((verticalCoordinate - 0.5) * verticalStep,
                MidpointRounding.AwayFromZero) / verticalStep + 0.5;
            x = settings.Origin.X + (horizontalCoordinate + verticalCoordinate) * settings.TileWidth / 2.0;
            y = settings.Origin.Y + (horizontalCoordinate - verticalCoordinate) * settings.TileHeight / 2.0;
        }
        return new Point(
            Math.Clamp((int)Math.Round(x, MidpointRounding.AwayFromZero), 0, width - 1),
            Math.Clamp((int)Math.Round(y, MidpointRounding.AwayFromZero), 0, height - 1));
    }

    public static PointF[] GetOriginDiamond(ProjectGridSettings settings)
    {
        float halfWidth = settings.TileWidth / 2f;
        float halfHeight = settings.TileHeight / 2f;
        return
        [
            new PointF(settings.Origin.X, settings.Origin.Y - halfHeight),
            new PointF(settings.Origin.X + halfWidth, settings.Origin.Y),
            new PointF(settings.Origin.X, settings.Origin.Y + halfHeight),
            new PointF(settings.Origin.X - halfWidth, settings.Origin.Y)
        ];
    }

    private static bool TryClipLine(double a, double b, double c, RectangleF bounds, bool major, out GridLine line)
    {
        var points = new List<PointF>(2);
        Add(bounds.Left, (-c - a * bounds.Left) / b, bounds, points);
        Add(bounds.Right, (-c - a * bounds.Right) / b, bounds, points);
        Add((-c - b * bounds.Top) / a, bounds.Top, bounds, points);
        Add((-c - b * bounds.Bottom) / a, bounds.Bottom, bounds, points);
        if (points.Count < 2)
        {
            line = default;
            return false;
        }
        line = new GridLine(points[0], points[^1], major);
        return true;
    }

    private static void Add(double x, double y, RectangleF bounds, List<PointF> points)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || x < bounds.Left - 0.001 || x > bounds.Right + 0.001 ||
            y < bounds.Top - 0.001 || y > bounds.Bottom + 0.001)
            return;
        var point = new PointF((float)Math.Clamp(x, bounds.Left, bounds.Right), (float)Math.Clamp(y, bounds.Top, bounds.Bottom));
        if (points.All(existing => Math.Abs(existing.X - point.X) > 0.001 || Math.Abs(existing.Y - point.Y) > 0.001))
            points.Add(point);
    }
}
