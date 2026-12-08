using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Zainypix;

internal static class LayerColorAdjustment
{
    internal static void RenderPreview(
        Bitmap source,
        Bitmap destination,
        Rectangle area,
        Rectangle? selection,
        Bitmap? selectionMask,
        int hueOffset,
        int saturationPercent,
        int brightnessPercent)
    {
        if (source.Size != destination.Size)
            throw new ArgumentException("The preview bitmap must match the source bitmap.", nameof(destination));

        Rectangle bounds = new(0, 0, source.Width, source.Height);
        area = Rectangle.Intersect(area, bounds);
        if (selection is Rectangle selected)
            area = Rectangle.Intersect(area, selected);
        if (area.IsEmpty)
            return;
        if (selectionMask is not null &&
            (selection is not Rectangle maskSelection ||
                selectionMask.Size != maskSelection.Size ||
                !maskSelection.Contains(area)))
            throw new ArgumentException("The selection mask does not match the selected area.", nameof(selectionMask));

        BitmapData sourceData = source.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        BitmapData destinationData;
        try
        {
            destinationData = destination.LockBits(area, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        }
        catch
        {
            source.UnlockBits(sourceData);
            throw;
        }

        BitmapData? maskData = null;
        try
        {
            if (selectionMask is not null && selection is Rectangle selectedMask)
            {
                var maskArea = new Rectangle(area.X - selectedMask.X, area.Y - selectedMask.Y,
                    area.Width, area.Height);
                maskData = selectionMask.LockBits(maskArea, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            }

            var sourceRow = new int[area.Width];
            var destinationRow = new int[area.Width];
            var maskRow = selectionMask is null ? null : new int[area.Width];
            for (int y = 0; y < area.Height; y++)
            {
                Marshal.Copy(IntPtr.Add(sourceData.Scan0, y * sourceData.Stride), sourceRow, 0, area.Width);
                Array.Copy(sourceRow, destinationRow, area.Width);
                if (maskData is not null)
                    Marshal.Copy(IntPtr.Add(maskData.Scan0, y * maskData.Stride), maskRow!, 0, area.Width);

                for (int x = 0; x < area.Width; x++)
                {
                    int maskAlpha = maskRow is null ? 255 : (int)((uint)maskRow[x] >> 24);
                    if (maskAlpha == 0)
                        continue;
                    Color original = Color.FromArgb(sourceRow[x]);
                    if (original.A != 0)
                    {
                        Color adjusted = ColorPickerControl.AdjustHsv(original, hueOffset,
                            saturationPercent, brightnessPercent);
                        if (maskAlpha < 255)
                        {
                            adjusted = Color.FromArgb(original.A,
                                Blend(original.R, adjusted.R, maskAlpha),
                                Blend(original.G, adjusted.G, maskAlpha),
                                Blend(original.B, adjusted.B, maskAlpha));
                        }
                        destinationRow[x] = adjusted.ToArgb();
                    }
                }
                Marshal.Copy(destinationRow, 0,
                    IntPtr.Add(destinationData.Scan0, y * destinationData.Stride), area.Width);
            }
        }
        finally
        {
            if (maskData is not null)
                selectionMask!.UnlockBits(maskData);
            destination.UnlockBits(destinationData);
            source.UnlockBits(sourceData);
        }
    }

    private static int Blend(int original, int adjusted, int alpha) =>
        (original * (255 - alpha) + adjusted * alpha + 127) / 255;
}
