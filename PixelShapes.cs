namespace Zainypix;

internal enum PixelShape
{
    Rectangle,
    Ellipse
}

internal readonly record struct PixelSpan(int Y, int X, int Length);

internal static class PixelShapes
{
    public static IEnumerable<PixelSpan> GetSpans(PixelShape shape, Point start, Point end, bool filled)
    {
        int left = Math.Min(start.X, end.X);
        int right = Math.Max(start.X, end.X);
        int top = Math.Min(start.Y, end.Y);
        int bottom = Math.Max(start.Y, end.Y);

        (int Left, int Right) Range(int y)
        {
            if (shape == PixelShape.Rectangle) return (left, right);
            double centerX = (left + right) / 2.0;
            double centerY = (top + bottom) / 2.0;
            double radiusX = (right - left + 1) / 2.0;
            double radiusY = (bottom - top + 1) / 2.0;
            double vertical = (y - centerY) / radiusY;
            double extent = radiusX * Math.Sqrt(Math.Max(0, 1 - vertical * vertical));
            int rangeLeft = Math.Max(left, (int)Math.Ceiling(centerX - extent));
            int rangeRight = Math.Min(right, (int)Math.Floor(centerX + extent));
            if (rangeLeft > rangeRight)
            {
                rangeLeft = (int)Math.Floor(centerX);
                rangeRight = (int)Math.Ceiling(centerX);
            }
            return (rangeLeft, rangeRight);
        }

        for (int y = top; y <= bottom; y++)
        {
            var current = Range(y);
            if (filled || y == top || y == bottom)
            {
                yield return new PixelSpan(y, current.Left, current.Right - current.Left + 1);
                continue;
            }
            var above = Range(y - 1);
            var below = Range(y + 1);
            int innerLeft = Math.Max(current.Left + 1, Math.Max(above.Left, below.Left));
            int innerRight = Math.Min(current.Right - 1, Math.Min(above.Right, below.Right));
            if (innerLeft > innerRight)
            {
                yield return new PixelSpan(y, current.Left, current.Right - current.Left + 1);
            }
            else
            {
                yield return new PixelSpan(y, current.Left, innerLeft - current.Left);
                yield return new PixelSpan(y, innerRight + 1, current.Right - innerRight);
            }
        }
    }
}
