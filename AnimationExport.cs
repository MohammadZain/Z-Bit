using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Zainypix;

internal static partial class PixelProjectFile
{
    private const int GifTransparentIndex = 0;
    private const int GifMaximumOpaqueColors = 255;
    private const int GifHistogramSize = 1 << 15;

    public static void ExportSpriteSheetPng(PixelProject project, string path, bool overwriteImage,
        bool overwriteMetadata, int columns, int scale = 1)
    {
        ValidateScale(project, scale);
        if (columns < 1 || columns > project.Frames.Count)
            throw new ArgumentOutOfRangeException(nameof(columns));

        int frameWidth = project.Width * scale;
        int frameHeight = project.Height * scale;
        int rows = (project.Frames.Count + columns - 1) / columns;
        if (columns > MaximumExportDimension / frameWidth || rows > MaximumExportDimension / frameHeight)
            throw new ArgumentOutOfRangeException(nameof(columns),
                $"Sprite sheet dimensions must not exceed {MaximumExportDimension} pixels.");

        int sheetWidth = frameWidth * columns;
        int sheetHeight = frameHeight * rows;
        using var sheet = new Bitmap(sheetWidth, sheetHeight, PixelFormat.Format32bppArgb);
        using (Graphics graphics = Graphics.FromImage(sheet))
        {
            graphics.Clear(Color.Transparent);
            graphics.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
            for (int index = 0; index < project.Frames.Count; index++)
            {
                using Bitmap composite = project.CreateComposite(project.Frames[index]);
                using Bitmap frame = CreateScaledComposite(composite, scale, null);
                graphics.DrawImageUnscaled(frame, index % columns * frameWidth, index / columns * frameHeight);
            }
        }

        AtomicFile.Write(path, overwriteImage, stream => sheet.Save(stream, ImageFormat.Png));
        string metadataPath = Path.ChangeExtension(Path.GetFullPath(path), ".json");
        AtomicFile.Write(metadataPath, overwriteMetadata, stream =>
            JsonSerializer.Serialize(stream, new
            {
                format = "zbit-sprite-sheet",
                version = 1,
                sheetWidth,
                sheetHeight,
                frameWidth,
                frameHeight,
                scale,
                columns,
                rows,
                frames = project.Frames.Select((frame, index) => new
                {
                    index,
                    name = frame.Name,
                    durationMilliseconds = frame.DurationMilliseconds,
                    x = index % columns * frameWidth,
                    y = index / columns * frameHeight,
                    width = frameWidth,
                    height = frameHeight
                }).ToList()
            }, new JsonSerializerOptions { WriteIndented = true }));
    }

    public static void ExportGif(PixelProject project, string path, bool overwriteExisting, int scale = 1)
    {
        ValidateScale(project, scale);
        GifPalette palette = BuildGifPalette(project);
        AtomicFile.Write(path, overwriteExisting, stream => WriteGif(project, stream, palette, scale));
    }

    private static void ValidateScale(PixelProject project, int scale)
    {
        if (scale < 1 || scale > MaximumExportDimension / project.Width ||
            scale > MaximumExportDimension / project.Height)
            throw new ArgumentOutOfRangeException(nameof(scale),
                $"Export dimensions must not exceed {MaximumExportDimension} pixels.");
    }

    private static GifPalette BuildGifPalette(PixelProject project)
    {
        var counts = new long[GifHistogramSize];
        var redSums = new long[GifHistogramSize];
        var greenSums = new long[GifHistogramSize];
        var blueSums = new long[GifHistogramSize];
        var exactColors = new Dictionary<int, long>();
        bool useExactColors = true;

        foreach (PixelFrame frame in project.Frames)
        {
            using Bitmap composite = project.CreateComposite(frame);
            BitmapData data = composite.LockBits(new Rectangle(0, 0, composite.Width, composite.Height),
                ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                var row = new int[composite.Width];
                for (int y = 0; y < composite.Height; y++)
                {
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                    foreach (int pixel in row)
                    {
                        if (((uint)pixel >> 24) < 128)
                            continue;

                        int red = (pixel >> 16) & 255;
                        int green = (pixel >> 8) & 255;
                        int blue = pixel & 255;
                        int bin = (red >> 3) << 10 | (green >> 3) << 5 | (blue >> 3);
                        counts[bin]++;
                        redSums[bin] += red;
                        greenSums[bin] += green;
                        blueSums[bin] += blue;

                        if (!useExactColors)
                            continue;
                        int rgb = pixel & 0x00FFFFFF;
                        if (exactColors.TryGetValue(rgb, out long colorCount))
                            exactColors[rgb] = colorCount + 1;
                        else if (exactColors.Count < GifMaximumOpaqueColors)
                            exactColors.Add(rgb, 1);
                        else
                        {
                            exactColors.Clear();
                            useExactColors = false;
                        }
                    }
                }
            }
            finally { composite.UnlockBits(data); }
        }

        var colors = new Color[256];
        colors[GifTransparentIndex] = Color.Black;
        var lookup = new byte[GifHistogramSize];
        if (useExactColors && exactColors.Count > 0)
        {
            var exactLookup = new Dictionary<int, byte>(exactColors.Count);
            int paletteIndex = 1;
            foreach ((int rgb, _) in exactColors)
            {
                exactLookup.Add(rgb, (byte)paletteIndex);
                colors[paletteIndex++] = Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);
            }
            return new GifPalette(colors, lookup, exactLookup);
        }

        var boxes = new List<GifColorBox>();
        var occupiedBins = new List<int>();
        for (int bin = 0; bin < counts.Length; bin++)
        {
            if (counts[bin] > 0)
                occupiedBins.Add(bin);
        }
        if (occupiedBins.Count == 0)
            return new GifPalette(colors, lookup, null);
        boxes.Add(CreateGifColorBox(occupiedBins, counts));

        while (boxes.Count < GifMaximumOpaqueColors)
        {
            int selectedIndex = -1;
            int selectedChannel = 0;
            long selectedScore = 0;
            for (int index = 0; index < boxes.Count; index++)
            {
                GifColorBox box = boxes[index];
                if (box.Bins.Count < 2)
                    continue;
                (int channel, int range) = GetGifColorRange(box.Bins);
                long score = (long)range * box.Count;
                if (score > selectedScore)
                {
                    selectedIndex = index;
                    selectedChannel = channel;
                    selectedScore = score;
                }
            }
            if (selectedIndex < 0)
                break;

            GifColorBox selected = boxes[selectedIndex];
            selected.Bins.Sort((left, right) =>
                GetGifColorChannel(left, selectedChannel).CompareTo(GetGifColorChannel(right, selectedChannel)));
            long midpoint = (selected.Count + 1) / 2;
            long accumulated = 0;
            int split = 1;
            for (; split < selected.Bins.Count; split++)
            {
                accumulated += counts[selected.Bins[split - 1]];
                if (accumulated >= midpoint)
                {
                    split++;
                    break;
                }
            }
            split = Math.Clamp(split, 1, selected.Bins.Count - 1);
            var leftBins = selected.Bins.GetRange(0, split);
            var rightBins = selected.Bins.GetRange(split, selected.Bins.Count - split);
            boxes[selectedIndex] = CreateGifColorBox(leftBins, counts);
            boxes.Add(CreateGifColorBox(rightBins, counts));
        }

        int indexInPalette = 1;
        foreach (GifColorBox box in boxes)
        {
            long total = box.Count;
            long red = 0, green = 0, blue = 0;
            foreach (int bin in box.Bins)
            {
                red += redSums[bin];
                green += greenSums[bin];
                blue += blueSums[bin];
                lookup[bin] = (byte)indexInPalette;
            }
            colors[indexInPalette++] = Color.FromArgb(255,
                (int)((red + total / 2) / total),
                (int)((green + total / 2) / total),
                (int)((blue + total / 2) / total));
        }
        return new GifPalette(colors, lookup, null);
    }

    private static GifColorBox CreateGifColorBox(List<int> bins, long[] counts)
    {
        long count = 0;
        foreach (int bin in bins)
            count += counts[bin];
        return new GifColorBox(bins, count);
    }

    private static (int Channel, int Range) GetGifColorRange(List<int> bins)
    {
        int minRed = 31, maxRed = 0, minGreen = 31, maxGreen = 0, minBlue = 31, maxBlue = 0;
        foreach (int bin in bins)
        {
            int red = (bin >> 10) & 31;
            int green = (bin >> 5) & 31;
            int blue = bin & 31;
            minRed = Math.Min(minRed, red);
            maxRed = Math.Max(maxRed, red);
            minGreen = Math.Min(minGreen, green);
            maxGreen = Math.Max(maxGreen, green);
            minBlue = Math.Min(minBlue, blue);
            maxBlue = Math.Max(maxBlue, blue);
        }
        int redRange = maxRed - minRed;
        int greenRange = maxGreen - minGreen;
        int blueRange = maxBlue - minBlue;
        if (redRange >= greenRange && redRange >= blueRange) return (0, redRange);
        return greenRange >= blueRange ? (1, greenRange) : (2, blueRange);
    }

    private static int GetGifColorChannel(int bin, int channel) => channel switch
    {
        0 => (bin >> 10) & 31,
        1 => (bin >> 5) & 31,
        _ => bin & 31
    };

    private static void WriteGif(PixelProject project, Stream stream, GifPalette palette, int scale)
    {
        stream.Write(Encoding.ASCII.GetBytes("GIF89a"));
        WriteGifUInt16(stream, project.Width * scale);
        WriteGifUInt16(stream, project.Height * scale);
        stream.WriteByte(0xF7);
        stream.WriteByte(GifTransparentIndex);
        stream.WriteByte(0);
        foreach (Color color in palette.Colors)
        {
            stream.WriteByte(color.R);
            stream.WriteByte(color.G);
            stream.WriteByte(color.B);
        }
        stream.Write([0x21, 0xFF, 0x0B]);
        stream.Write(Encoding.ASCII.GetBytes("NETSCAPE2.0"));
        stream.Write([0x03, 0x01, 0x00, 0x00, 0x00]);

        foreach (PixelFrame frame in project.Frames)
        {
            WriteGifUInt16(stream, 0xF921);
            stream.WriteByte(0x04);
            stream.WriteByte(0x09);
            int delay = Math.Clamp((int)Math.Round(frame.DurationMilliseconds / 10d,
                MidpointRounding.AwayFromZero), 1, ushort.MaxValue);
            WriteGifUInt16(stream, delay);
            stream.WriteByte(GifTransparentIndex);
            stream.WriteByte(0);

            stream.WriteByte(0x2C);
            WriteGifUInt16(stream, 0);
            WriteGifUInt16(stream, 0);
            WriteGifUInt16(stream, project.Width * scale);
            WriteGifUInt16(stream, project.Height * scale);
            stream.WriteByte(0);
            stream.WriteByte(8);
            WriteGifImageData(stream, GetGifPixels(project, frame, palette, scale));
        }
        stream.WriteByte(0x3B);
    }

    private static IEnumerable<byte> GetGifPixels(PixelProject project, PixelFrame frame, GifPalette palette, int scale)
    {
        using Bitmap composite = project.CreateComposite(frame);
        BitmapData data = composite.LockBits(new Rectangle(0, 0, composite.Width, composite.Height),
            ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var row = new int[composite.Width];
            for (int y = 0; y < composite.Height; y++)
            {
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                for (int verticalRepeat = 0; verticalRepeat < scale; verticalRepeat++)
                {
                    foreach (int pixel in row)
                    {
                        byte colorIndex = 0;
                        if (((uint)pixel >> 24) >= 128)
                        {
                            if (palette.ExactColors is not null)
                                colorIndex = palette.ExactColors[pixel & 0x00FFFFFF];
                            else
                            {
                                int bin = (((pixel >> 16) & 255) >> 3) << 10 |
                                    (((pixel >> 8) & 255) >> 3) << 5 |
                                    (pixel & 255) >> 3;
                                colorIndex = palette.HistogramLookup[bin];
                            }
                        }
                        for (int horizontalRepeat = 0; horizontalRepeat < scale; horizontalRepeat++)
                            yield return colorIndex;
                    }
                }
            }
        }
        finally { composite.UnlockBits(data); }
    }

    private static void WriteGifImageData(Stream stream, IEnumerable<byte> pixels)
    {
        const int minimumCodeSize = 8;
        int clearCode = 1 << minimumCodeSize;
        int endCode = clearCode + 1;
        int codeSize = minimumCodeSize + 1;
        int nextCode = endCode + 1;
        var dictionary = new Dictionary<int, int>(4096);
        var writer = new GifSubBlockWriter(stream);
        writer.WriteCode(clearCode, codeSize);

        using IEnumerator<byte> iterator = pixels.GetEnumerator();
        if (!iterator.MoveNext())
            throw new InvalidDataException("A GIF frame cannot be empty.");
        int prefix = iterator.Current;
        while (iterator.MoveNext())
        {
            int symbol = iterator.Current;
            int key = (prefix << 8) | symbol;
            if (dictionary.TryGetValue(key, out int sequence))
            {
                prefix = sequence;
                continue;
            }

            writer.WriteCode(prefix, codeSize);
            if (nextCode < 4096)
            {
                dictionary.Add(key, nextCode++);
                if (nextCode > 1 << codeSize && codeSize < 12)
                    codeSize++;
            }
            else
            {
                writer.WriteCode(clearCode, codeSize);
                dictionary.Clear();
                codeSize = minimumCodeSize + 1;
                nextCode = endCode + 1;
            }
            prefix = symbol;
        }
        writer.WriteCode(prefix, codeSize);
        writer.WriteCode(endCode, codeSize);
        writer.Finish();
    }

    private static void WriteGifUInt16(Stream stream, int value)
    {
        stream.WriteByte((byte)value);
        stream.WriteByte((byte)(value >> 8));
    }

    private sealed class GifColorBox(List<int> bins, long count)
    {
        public List<int> Bins { get; } = bins;
        public long Count { get; } = count;
    }

    private sealed record GifPalette(Color[] Colors, byte[] HistogramLookup, Dictionary<int, byte>? ExactColors);

    private sealed class GifSubBlockWriter(Stream output)
    {
        private readonly byte[] block = new byte[255];
        private int blockLength;
        private ulong bitBuffer;
        private int bitCount;

        public void WriteCode(int code, int codeSize)
        {
            bitBuffer |= (ulong)code << bitCount;
            bitCount += codeSize;
            while (bitCount >= 8)
            {
                WriteDataByte((byte)bitBuffer);
                bitBuffer >>= 8;
                bitCount -= 8;
            }
        }

        public void Finish()
        {
            if (bitCount > 0)
                WriteDataByte((byte)bitBuffer);
            FlushBlock();
            output.WriteByte(0);
        }

        private void WriteDataByte(byte value)
        {
            block[blockLength++] = value;
            if (blockLength == block.Length)
                FlushBlock();
        }

        private void FlushBlock()
        {
            if (blockLength == 0)
                return;
            output.WriteByte((byte)blockLength);
            output.Write(block, 0, blockLength);
            blockLength = 0;
        }
    }
}
