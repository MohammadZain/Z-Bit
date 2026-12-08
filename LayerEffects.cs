using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Zainypix;

internal enum LayerEffectKind
{
    DropShadow,
    OuterGlow,
    Blur,
    OuterOutline,
    InnerOutline
}

internal sealed record LayerEffect(
    LayerEffectKind Kind,
    int Radius,
    int OpacityPercent,
    int ColorArgb,
    int OffsetX = 0,
    int OffsetY = 0)
{
    internal const int MaximumEffects = 5;
    internal const int MaximumRadius = 32;
    internal const int MaximumOffset = 64;

    internal static LayerEffect CreateDefault(LayerEffectKind kind) => kind switch
    {
        LayerEffectKind.DropShadow => new(kind, 4, 70, Color.FromArgb(200, 0, 0, 0).ToArgb(), 4, 4),
        LayerEffectKind.OuterGlow => new(kind, 6, 75, Color.FromArgb(255, 240, 150).ToArgb()),
        LayerEffectKind.Blur => new(kind, 3, 100, Color.White.ToArgb()),
        LayerEffectKind.OuterOutline => new(kind, 2, 100, Color.Black.ToArgb()),
        LayerEffectKind.InnerOutline => new(kind, 1, 100, Color.Black.ToArgb()),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    internal bool IsValid =>
        Enum.IsDefined(Kind) &&
        Radius is >= 0 and <= MaximumRadius &&
        OpacityPercent is >= 0 and <= 100 &&
        OffsetX is >= -MaximumOffset and <= MaximumOffset &&
        OffsetY is >= -MaximumOffset and <= MaximumOffset;
}

internal static class LayerEffectsRenderer
{
    internal static Bitmap Render(Bitmap source, IReadOnlyList<LayerEffect> effects)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(effects);
        if (effects.Count > LayerEffect.MaximumEffects ||
            effects.Any(effect => effect is null || !effect.IsValid) ||
            effects.Select(effect => effect.Kind).Distinct().Count() != effects.Count)
            throw new ArgumentException("The layer effects are invalid.", nameof(effects));

        Bitmap current = source.Clone(
            new Rectangle(0, 0, source.Width, source.Height), PixelFormat.Format32bppArgb);
        try
        {
            foreach (LayerEffect effect in effects)
            {
                if (effect.OpacityPercent == 0)
                    continue;
                Bitmap next = Apply(current, effect);
                current.Dispose();
                current = next;
            }
            return current;
        }
        catch
        {
            current.Dispose();
            throw;
        }
    }

    private static Bitmap Apply(Bitmap source, LayerEffect effect)
    {
        int width = source.Width;
        int height = source.Height;
        int[] pixels = ReadPixels(source);
        if (effect.Kind == LayerEffectKind.Blur)
        {
            int[]? original = effect.OpacityPercent == 100 ? null : (int[])pixels.Clone();
            int[] blurred = BlurPixels(pixels, width, height, effect.Radius);
            return original is null
                ? CreateBitmap(blurred, width, height)
                : BlendImages(original, blurred, width, height, effect.OpacityPercent);
        }

        byte[] sourceAlpha = ReadAlpha(pixels);
        byte[] effectAlpha = effect.Kind switch
        {
            LayerEffectKind.DropShadow => ShiftAlpha(
                BlurAlpha(sourceAlpha, width, height, effect.Radius), width, height,
                effect.OffsetX, effect.OffsetY),
            LayerEffectKind.OuterGlow => BlurAlpha(sourceAlpha, width, height, effect.Radius),
            LayerEffectKind.OuterOutline => Difference(
                Morph(sourceAlpha, width, height, effect.Radius, dilate: true), sourceAlpha),
            LayerEffectKind.InnerOutline => Difference(
                sourceAlpha, Morph(sourceAlpha, width, height, effect.Radius, dilate: false)),
            _ => throw new ArgumentOutOfRangeException(nameof(effect))
        };
        int[] colorLayer = Colorize(effectAlpha, effect.ColorArgb, effect.OpacityPercent);
        int[] result = effect.Kind == LayerEffectKind.InnerOutline
            ? CompositeOver(colorLayer, pixels)
            : CompositeOver(pixels, colorLayer);
        return CreateBitmap(result, width, height);
    }

    private static int[] BlurPixels(int[] pixels, int width, int height, int radius)
    {
        if (radius == 0)
            return pixels;
        for (int index = 0; index < pixels.Length; index++)
        {
            int alpha = Channel(pixels[index], 24);
            pixels[index] = SetChannel(pixels[index], 16, Channel(pixels[index], 16) * alpha / 255);
            pixels[index] = SetChannel(pixels[index], 8, Channel(pixels[index], 8) * alpha / 255);
            pixels[index] = SetChannel(pixels[index], 0, Channel(pixels[index], 0) * alpha / 255);
        }
        var scratch = (int[])pixels.Clone();
        foreach (int shift in new[] { 0, 8, 16, 24 })
            BoxBlurChannel(pixels, scratch, width, height, radius, shift);

        for (int index = 0; index < pixels.Length; index++)
        {
            int alpha = Channel(pixels[index], 24);
            if (alpha == 0)
            {
                pixels[index] = 0;
                continue;
            }
            int red = Math.Min(255, (Channel(pixels[index], 16) * 255 + alpha / 2) / alpha);
            int green = Math.Min(255, (Channel(pixels[index], 8) * 255 + alpha / 2) / alpha);
            int blue = Math.Min(255, (Channel(pixels[index], 0) * 255 + alpha / 2) / alpha);
            pixels[index] = Color.FromArgb(alpha, red, green, blue).ToArgb();
        }
        return pixels;
    }

    private static void BoxBlurChannel(int[] pixels, int[] scratch, int width, int height,
        int radius, int shift)
    {
        int windowSize = radius * 2 + 1;
        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            long sum = 0;
            for (int offset = -radius; offset <= radius; offset++)
                sum += Channel(pixels[row + Math.Clamp(offset, 0, width - 1)], shift);
            for (int x = 0; x < width; x++)
            {
                scratch[row + x] = SetChannel(scratch[row + x], shift, (int)(sum / windowSize));
                int removeX = Math.Clamp(x - radius, 0, width - 1);
                int addX = Math.Clamp(x + radius + 1, 0, width - 1);
                sum += Channel(pixels[row + addX], shift) - Channel(pixels[row + removeX], shift);
            }
        }

        for (int x = 0; x < width; x++)
        {
            long sum = 0;
            for (int offset = -radius; offset <= radius; offset++)
                sum += Channel(scratch[Math.Clamp(offset, 0, height - 1) * width + x], shift);
            for (int y = 0; y < height; y++)
            {
                int index = y * width + x;
                pixels[index] = SetChannel(pixels[index], shift, (int)(sum / windowSize));
                int removeY = Math.Clamp(y - radius, 0, height - 1);
                int addY = Math.Clamp(y + radius + 1, 0, height - 1);
                sum += Channel(scratch[addY * width + x], shift) -
                    Channel(scratch[removeY * width + x], shift);
            }
        }
    }

    private static byte[] BlurAlpha(byte[] source, int width, int height, int radius)
    {
        var alpha = (byte[])source.Clone();
        if (radius == 0)
            return alpha;
        var scratch = new byte[alpha.Length];
        int windowSize = radius * 2 + 1;
        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            long sum = 0;
            for (int offset = -radius; offset <= radius; offset++)
                sum += alpha[row + Math.Clamp(offset, 0, width - 1)];
            for (int x = 0; x < width; x++)
            {
                scratch[row + x] = (byte)(sum / windowSize);
                int removeX = Math.Clamp(x - radius, 0, width - 1);
                int addX = Math.Clamp(x + radius + 1, 0, width - 1);
                sum += alpha[row + addX] - alpha[row + removeX];
            }
        }

        for (int x = 0; x < width; x++)
        {
            long sum = 0;
            for (int offset = -radius; offset <= radius; offset++)
                sum += scratch[Math.Clamp(offset, 0, height - 1) * width + x];
            for (int y = 0; y < height; y++)
            {
                alpha[y * width + x] = (byte)(sum / windowSize);
                int removeY = Math.Clamp(y - radius, 0, height - 1);
                int addY = Math.Clamp(y + radius + 1, 0, height - 1);
                sum += scratch[addY * width + x] - scratch[removeY * width + x];
            }
        }
        return alpha;
    }

    private static byte[] Morph(byte[] source, int width, int height, int radius, bool dilate)
    {
        var horizontal = new byte[source.Length];
        var result = new byte[source.Length];
        var queue = new int[Math.Max(width, height)];

        for (int y = 0; y < height; y++)
        {
            int head = 0;
            int tail = 0;
            int next = 0;
            int row = y * width;
            for (int x = 0; x < width; x++)
            {
                int right = Math.Min(width - 1, x + radius);
                while (next <= right)
                {
                    byte value = source[row + next];
                    while (tail > head &&
                        (dilate ? source[row + queue[tail - 1]] <= value : source[row + queue[tail - 1]] >= value))
                        tail--;
                    queue[tail++] = next++;
                }
                int left = Math.Max(0, x - radius);
                while (head < tail && queue[head] < left)
                    head++;
                horizontal[row + x] = source[row + queue[head]];
            }
        }

        for (int x = 0; x < width; x++)
        {
            int head = 0;
            int tail = 0;
            int next = 0;
            for (int y = 0; y < height; y++)
            {
                int bottom = Math.Min(height - 1, y + radius);
                while (next <= bottom)
                {
                    byte value = horizontal[next * width + x];
                    while (tail > head &&
                        (dilate ? horizontal[queue[tail - 1] * width + x] <= value :
                            horizontal[queue[tail - 1] * width + x] >= value))
                        tail--;
                    queue[tail++] = next++;
                }
                int top = Math.Max(0, y - radius);
                while (head < tail && queue[head] < top)
                    head++;
                result[y * width + x] = horizontal[queue[head] * width + x];
            }
        }
        return result;
    }

    private static byte[] Difference(byte[] minuend, byte[] subtrahend)
    {
        var result = new byte[minuend.Length];
        for (int index = 0; index < result.Length; index++)
            result[index] = (byte)Math.Max(0, minuend[index] - subtrahend[index]);
        return result;
    }

    private static byte[] ReadAlpha(int[] pixels)
    {
        var alpha = new byte[pixels.Length];
        for (int index = 0; index < pixels.Length; index++)
            alpha[index] = (byte)((uint)pixels[index] >> 24);
        return alpha;
    }

    private static byte[] ShiftAlpha(byte[] source, int width, int height, int offsetX, int offsetY)
    {
        var result = new byte[source.Length];
        for (int y = 0; y < height; y++)
        {
            int sourceY = y - offsetY;
            if (sourceY < 0 || sourceY >= height)
                continue;
            for (int x = 0; x < width; x++)
            {
                int sourceX = x - offsetX;
                if (sourceX >= 0 && sourceX < width)
                    result[y * width + x] = source[sourceY * width + sourceX];
            }
        }
        return result;
    }

    private static int[] Colorize(byte[] alphaMask, int colorArgb, int opacityPercent)
    {
        Color color = Color.FromArgb(colorArgb);
        var result = new int[alphaMask.Length];
        for (int index = 0; index < result.Length; index++)
        {
            int alpha = (alphaMask[index] * color.A * opacityPercent + 12750) / 25500;
            result[index] = alpha == 0 ? 0 : Color.FromArgb(alpha, color.R, color.G, color.B).ToArgb();
        }
        return result;
    }

    private static int[] CompositeOver(int[] foreground, int[] background)
    {
        var result = new int[foreground.Length];
        for (int index = 0; index < result.Length; index++)
        {
            int foregroundPixel = foreground[index];
            int foregroundAlpha = (int)((uint)foregroundPixel >> 24);
            if (foregroundAlpha == 255)
            {
                result[index] = foregroundPixel;
                continue;
            }
            int backgroundPixel = background[index];
            int backgroundAlpha = (int)((uint)backgroundPixel >> 24);
            int remainingBackgroundAlpha = (backgroundAlpha * (255 - foregroundAlpha) + 127) / 255;
            int outputAlpha = foregroundAlpha + remainingBackgroundAlpha;
            if (outputAlpha == 0)
                continue;
            int red = BlendChannel(foregroundPixel, backgroundPixel, 16, foregroundAlpha,
                remainingBackgroundAlpha, outputAlpha);
            int green = BlendChannel(foregroundPixel, backgroundPixel, 8, foregroundAlpha,
                remainingBackgroundAlpha, outputAlpha);
            int blue = BlendChannel(foregroundPixel, backgroundPixel, 0, foregroundAlpha,
                remainingBackgroundAlpha, outputAlpha);
            result[index] = Color.FromArgb(outputAlpha, red, green, blue).ToArgb();
        }
        return result;
    }

    private static int BlendChannel(int foreground, int background, int shift,
        int foregroundAlpha, int backgroundAlpha, int outputAlpha)
    {
        int foregroundChannel = Channel(foreground, shift);
        int backgroundChannel = Channel(background, shift);
        return (foregroundChannel * foregroundAlpha + backgroundChannel * backgroundAlpha + outputAlpha / 2) /
            outputAlpha;
    }

    private static Bitmap BlendImages(int[] original, int[] adjusted, int width, int height, int opacityPercent)
    {
        var result = new int[original.Length];
        int opacity = opacityPercent * 255 / 100;
        for (int index = 0; index < result.Length; index++)
        {
            int originalPixel = original[index];
            int adjustedPixel = adjusted[index];
            int originalAlpha = (int)((uint)originalPixel >> 24);
            int adjustedAlpha = (int)((uint)adjustedPixel >> 24);
            int outputAlpha = (adjustedAlpha * opacity + originalAlpha * (255 - opacity) + 127) / 255;
            if (outputAlpha == 0)
                continue;
            int red = BlendImagesChannel(originalPixel, adjustedPixel, 16, originalAlpha, adjustedAlpha,
                opacity, outputAlpha);
            int green = BlendImagesChannel(originalPixel, adjustedPixel, 8, originalAlpha, adjustedAlpha,
                opacity, outputAlpha);
            int blue = BlendImagesChannel(originalPixel, adjustedPixel, 0, originalAlpha, adjustedAlpha,
                opacity, outputAlpha);
            result[index] = Color.FromArgb(outputAlpha, red, green, blue).ToArgb();
        }
        return CreateBitmap(result, width, height);
    }

    private static int BlendImagesChannel(int original, int adjusted, int shift,
        int originalAlpha, int adjustedAlpha, int opacity, int outputAlpha)
    {
        long originalWeight = (long)originalAlpha * (255 - opacity);
        long adjustedWeight = (long)adjustedAlpha * opacity;
        long totalWeight = originalWeight + adjustedWeight;
        if (totalWeight == 0)
            return 0;
        long channels = (long)Channel(original, shift) * originalWeight +
            (long)Channel(adjusted, shift) * adjustedWeight;
        return (int)((channels + totalWeight / 2) / totalWeight);
    }

    private static int[] ReadPixels(Bitmap bitmap)
    {
        var pixels = new int[checked(bitmap.Width * bitmap.Height)];
        BitmapData data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height),
            ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < bitmap.Height; y++)
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), pixels, y * bitmap.Width, bitmap.Width);
        }
        finally { bitmap.UnlockBits(data); }
        return pixels;
    }

    private static Bitmap CreateBitmap(int[] pixels, int width, int height)
    {
        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        try
        {
            BitmapData data = bitmap.LockBits(new Rectangle(0, 0, width, height),
                ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < height; y++)
                    Marshal.Copy(pixels, y * width, IntPtr.Add(data.Scan0, y * data.Stride), width);
            }
            finally { bitmap.UnlockBits(data); }
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    private static int Channel(int pixel, int shift) => (int)((uint)pixel >> shift) & 255;

    private static int SetChannel(int pixel, int shift, int channel)
    {
        uint mask = 255u << shift;
        return (int)(((uint)pixel & ~mask) | ((uint)channel << shift));
    }
}
