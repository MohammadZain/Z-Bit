using System.ComponentModel;

namespace Zainypix;

internal sealed class ColorPickerControl : Control
{
    private const int HueStripWidth = 14;
    private const int HueStripGap = 5;
    private Bitmap? colorField;
    private double hue;
    private double saturation;
    private double value;
    private Color selectedColor = Color.Black;

    public ColorPickerControl()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        MinimumSize = new Size(48, 48);
    }

    public event EventHandler? SelectedColorChanged;

    internal double Hue => hue;
    internal double Saturation => saturation;
    internal double Brightness => value;

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color SelectedColor
    {
        get => selectedColor;
        set
        {
            if (selectedColor.ToArgb() == value.ToArgb())
                return;
            UpdateHsv(value);
            selectedColor = value;
            colorField?.Dispose();
            colorField = null;
            Invalidate();
            SelectedColorChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Rectangle fieldBounds = ColorFieldBounds();
        if (fieldBounds.Width < 1 || fieldBounds.Height < 1)
            return;

        EnsureColorField(fieldBounds.Size);
        e.Graphics.DrawImageUnscaled(colorField!, fieldBounds.Location);
        using (var border = new Pen(Color.FromArgb(190, 230, 230, 240)))
            e.Graphics.DrawRectangle(border, fieldBounds.X, fieldBounds.Y, fieldBounds.Width - 1, fieldBounds.Height - 1);

        Rectangle hueBounds = HueStripBounds();
        for (int y = 0; y < hueBounds.Height; y++)
        {
            double stripHue = 360d * y / Math.Max(1, hueBounds.Height - 1);
            using var brush = new SolidBrush(FromHsv(stripHue, 1, 1, 255));
            e.Graphics.FillRectangle(brush, hueBounds.X, hueBounds.Y + y, hueBounds.Width, 1);
        }
        using (var border = new Pen(Color.FromArgb(190, 230, 230, 240)))
            e.Graphics.DrawRectangle(border, hueBounds.X, hueBounds.Y, hueBounds.Width - 1, hueBounds.Height - 1);

        int markerX = fieldBounds.Left + (int)Math.Round(saturation * (fieldBounds.Width - 1));
        int markerY = fieldBounds.Top + (int)Math.Round((1 - value) * (fieldBounds.Height - 1));
        using (var outer = new Pen(Color.Black, 3))
            e.Graphics.DrawEllipse(outer, markerX - 5, markerY - 5, 10, 10);
        using (var inner = new Pen(Color.White, 1))
            e.Graphics.DrawEllipse(inner, markerX - 5, markerY - 5, 10, 10);

        int hueY = hueBounds.Top + (int)Math.Round(hue / 360d * (hueBounds.Height - 1));
        using (var outer = new Pen(Color.Black, 3))
            e.Graphics.DrawRectangle(outer, hueBounds.Left - 1, hueY - 2, hueBounds.Width + 2, 4);
        using (var inner = new Pen(Color.White, 1))
            e.Graphics.DrawRectangle(inner, hueBounds.Left - 1, hueY - 2, hueBounds.Width + 2, 4);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left)
            return;
        Capture = true;
        UpdateFromPoint(e.Location);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (Capture)
            UpdateFromPoint(e.Location);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left)
            Capture = false;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            colorField?.Dispose();
            colorField = null;
        }
        base.Dispose(disposing);
    }

    private Rectangle ColorFieldBounds() =>
        new(0, 0, Math.Max(0, ClientSize.Width - HueStripWidth - HueStripGap), ClientSize.Height);

    private Rectangle HueStripBounds()
    {
        Rectangle fieldBounds = ColorFieldBounds();
        return new Rectangle(fieldBounds.Right + HueStripGap, 0, HueStripWidth,
            Math.Max(0, ClientSize.Height));
    }

    private void EnsureColorField(Size size)
    {
        if (colorField is not null && colorField.Size == size)
            return;
        colorField?.Dispose();
        colorField = new Bitmap(size.Width, size.Height);
        for (int y = 0; y < size.Height; y++)
        {
            double fieldValue = 1d - (double)y / Math.Max(1, size.Height - 1);
            for (int x = 0; x < size.Width; x++)
            {
                double fieldSaturation = (double)x / Math.Max(1, size.Width - 1);
                colorField.SetPixel(x, y, FromHsv(hue, fieldSaturation, fieldValue, 255));
            }
        }
    }

    private void UpdateFromPoint(Point point)
    {
        Rectangle fieldBounds = ColorFieldBounds();
        Rectangle hueBounds = HueStripBounds();
        if (fieldBounds.Contains(point))
        {
            saturation = Math.Clamp((double)(point.X - fieldBounds.Left) / Math.Max(1, fieldBounds.Width - 1), 0, 1);
            value = 1d - Math.Clamp((double)(point.Y - fieldBounds.Top) / Math.Max(1, fieldBounds.Height - 1), 0, 1);
        }
        else if (hueBounds.Contains(point))
        {
            hue = 360d * Math.Clamp((double)(point.Y - hueBounds.Top) / Math.Max(1, hueBounds.Height - 1), 0, 1);
            if (hue >= 360)
                hue = 0;
            colorField?.Dispose();
            colorField = null;
        }
        else
        {
            return;
        }

        selectedColor = FromHsv(hue, saturation, value, selectedColor.A);
        Invalidate();
        SelectedColorChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateHsv(Color color)
    {
        (double nextHue, saturation, value) = ToHsv(color);
        if (saturation > 0)
            hue = nextHue;
    }

    internal static Color AdjustHsv(Color color, int hueOffset, int saturationPercent, int brightnessPercent)
    {
        (double hue, double saturation, double brightness) = ToHsv(color);
        hue = (hue + hueOffset + 360) % 360;
        saturation = Math.Clamp(saturation * saturationPercent / 100d, 0, 1);
        brightness = Math.Clamp(brightness * brightnessPercent / 100d, 0, 1);
        return FromHsv(hue, saturation, brightness, color.A);
    }

    internal static Color FromHsv(double hue, double saturation, double value, int alpha)
    {
        double chroma = value * saturation;
        double section = hue / 60d;
        double secondary = chroma * (1 - Math.Abs(section % 2 - 1));
        double red;
        double green;
        double blue;
        if (section < 1) (red, green, blue) = (chroma, secondary, 0);
        else if (section < 2) (red, green, blue) = (secondary, chroma, 0);
        else if (section < 3) (red, green, blue) = (0, chroma, secondary);
        else if (section < 4) (red, green, blue) = (0, secondary, chroma);
        else if (section < 5) (red, green, blue) = (secondary, 0, chroma);
        else (red, green, blue) = (chroma, 0, secondary);
        double offset = value - chroma;
        return Color.FromArgb(alpha,
            (int)Math.Round((red + offset) * 255),
            (int)Math.Round((green + offset) * 255),
            (int)Math.Round((blue + offset) * 255));
    }

    private static (double Hue, double Saturation, double Value) ToHsv(Color color)
    {
        double red = color.R / 255d;
        double green = color.G / 255d;
        double blue = color.B / 255d;
        double maximum = Math.Max(red, Math.Max(green, blue));
        double minimum = Math.Min(red, Math.Min(green, blue));
        double delta = maximum - minimum;
        double hue = 0;
        if (delta > 0)
        {
            if (maximum == red)
                hue = 60 * (((green - blue) / delta) % 6);
            else if (maximum == green)
                hue = 60 * ((blue - red) / delta + 2);
            else
                hue = 60 * ((red - green) / delta + 4);
            if (hue < 0)
                hue += 360;
        }
        return (hue, maximum == 0 ? 0 : delta / maximum, maximum);
    }
}

internal static class ColorHex
{
    public static bool TryParse(string? text, out Color color)
    {
        color = Color.Empty;
        string value = text?.Trim() ?? "";
        if (value.StartsWith('#'))
            value = value[1..];
        if (value.Length is not (6 or 8) ||
            !uint.TryParse(value, System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out uint argb))
        {
            return false;
        }

        color = value.Length == 6
            ? Color.FromArgb(255, (int)(argb >> 16), (int)((argb >> 8) & 0xFF), (int)(argb & 0xFF))
            : Color.FromArgb(unchecked((int)argb));
        return true;
    }

    public static string Format(Color color) => color.A == 255
        ? $"#{color.R:X2}{color.G:X2}{color.B:X2}"
        : $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";
}
