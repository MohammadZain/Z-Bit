using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Zainypix;

internal sealed class PixelLayer(string name, Bitmap image)
{
    internal const int TileSize = 64;
    private Bitmap? effectRenderCache;
    private readonly HashSet<Bitmap> ownedImages = [image];
    public string Name { get; internal set; } = name;
    public Bitmap Image { get; private set; } = image;
    internal List<LayerEffect> Effects { get; set; } = [];
    internal Dictionary<Point, int[]> OffCanvasTiles { get; set; } = [];
    public bool Visible { get; internal set; } = true;
    public bool Locked { get; internal set; }
    public byte Opacity { get; internal set; } = 255;
    internal Bitmap RenderedImage => Effects.Count == 0
        ? Image
        : effectRenderCache ??= LayerEffectsRenderer.Render(Image, Effects);
    public override string ToString() => Name;

    internal void InvalidateEffectRenderCache()
    {
        effectRenderCache?.Dispose();
        effectRenderCache = null;
    }

    internal void ReplaceImage(Bitmap image)
    {
        ArgumentNullException.ThrowIfNull(image);
        ownedImages.Add(image);
        Image = image;
        InvalidateEffectRenderCache();
    }

    internal void PruneOwnedImages(HashSet<Bitmap> retainedImages)
    {
        foreach (Bitmap image in ownedImages.ToArray())
        {
            if (retainedImages.Contains(image))
                continue;
            image.Dispose();
            ownedImages.Remove(image);
        }
    }

    internal void Dispose()
    {
        InvalidateEffectRenderCache();
        foreach (Bitmap image in ownedImages)
            image.Dispose();
        ownedImages.Clear();
    }

    internal static Bitmap CreateTileBitmap(int[] pixels)
    {
        var bitmap = new Bitmap(TileSize, TileSize, PixelFormat.Format32bppArgb);
        try
        {
            BitmapData data = bitmap.LockBits(new Rectangle(0, 0, TileSize, TileSize),
                ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < TileSize; y++)
                    Marshal.Copy(pixels, y * TileSize, IntPtr.Add(data.Scan0, y * data.Stride), TileSize);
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
}

internal sealed class PixelFrame(string name, List<PixelLayer> layers, PixelLayer activeLayer, int durationMilliseconds)
{
    public string Name { get; internal set; } = name;
    public int DurationMilliseconds { get; internal set; } = durationMilliseconds;
    internal List<PixelLayer> Layers { get; set; } = layers;
    internal PixelLayer ActiveLayer { get; set; } = activeLayer;
    public override string ToString() => $"{Name} ({DurationMilliseconds} ms)";
}

internal sealed class PixelFrameClipboard : IDisposable
{
    private bool disposed;

    internal PixelFrameClipboard(List<PixelLayer> layers, int activeLayerIndex, int width, int height)
    {
        Layers = layers;
        ActiveLayerIndex = activeLayerIndex;
        Width = width;
        Height = height;
    }

    internal IReadOnlyList<PixelLayer> Layers { get; }
    internal int ActiveLayerIndex { get; }
    internal int Width { get; }
    internal int Height { get; }

    internal void EnsureAvailable()
    {
        if (disposed) throw new ObjectDisposedException(nameof(PixelFrameClipboard));
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        foreach (PixelLayer layer in Layers) layer.Dispose();
    }
}

internal enum ProjectGridMode
{
    Standard,
    Isometric
}

internal enum GridSnapMode
{
    Off,
    Pixel,
    Tile,
    Subdivision
}

internal readonly record struct ProjectGridSettings(
    ProjectGridMode Mode,
    int TileWidth,
    int TileHeight,
    Point Origin,
    bool Visible,
    bool HighlightOrigin,
    int ColorArgb,
    int SubdivisionColorArgb,
    int HorizontalDivisions,
    int VerticalDivisions,
    bool ShowSubdivisions,
    GridSnapMode SnapMode)
{
    public static ProjectGridSettings Standard(int width, int height) =>
        new(ProjectGridMode.Standard, 64, 32, new Point(width / 2, height / 2), true, true,
            Color.FromArgb(190, 90, 160, 230).ToArgb(), Color.FromArgb(95, 90, 160, 230).ToArgb(),
            1, 1, true, GridSnapMode.Off);
}

internal sealed class PixelProject : IDisposable
{
    internal const int MaximumCanvasDimension = 4096;
    internal const int MaximumLayers = 64;
    internal const int MaximumFrames = 1000;
    internal const int MaximumFrameDurationMilliseconds = 60000;
    internal const int MaximumBrushSize = 64;
    private readonly Stack<IEdit> undo = new();
    private readonly Stack<IEdit> redo = new();
    private readonly List<PixelFrame> frames = [];
    private readonly HashSet<PixelLayer> ownedLayers = [];
    private List<PixelLayer> layers = [];
    private int activeFrameIndex;
    private PixelLayer activeLayer;
    private ProjectGridSettings gridSettings;
    private Dictionary<Point, int>? currentStroke;
    private int strokeColor;
    private int smudgeColor;
    private bool smudgeStroke;
    private long revision;
    private long nextRevision;
    private long savedRevision;
    private bool hasRecoveredChanges;

    public PixelProject(string name, int width, int height)
        : this(name, new Bitmap(width, height, PixelFormat.Format32bppArgb))
    {
    }

    internal PixelProject(string name, int width, int height, ProjectGridSettings gridSettings)
        : this(name, new Bitmap(width, height, PixelFormat.Format32bppArgb))
    {
        ValidateGridSettings(gridSettings);
        this.gridSettings = gridSettings;
    }

    public PixelProject(string name, Bitmap image)
    {
        Name = name;
        activeLayer = new PixelLayer("Layer 1", image);
        layers.Add(activeLayer);
        ownedLayers.Add(activeLayer);
        frames.Add(new PixelFrame("Frame 001", layers, activeLayer, 100));
        gridSettings = ProjectGridSettings.Standard(image.Width, image.Height);
        LastUpdated = DateTime.Now;
    }

    internal static PixelProject CreateNew(string name, int width, int height, ProjectGridSettings gridSettings)
    {
        var project = new PixelProject(name, width, height, gridSettings);
        try
        {
            PixelLayer background = project.layers[0];
            using (Graphics graphics = Graphics.FromImage(background.Image))
                graphics.Clear(Color.FromArgb(96, 96, 96));
            background.Name = "Background";
            background.Locked = true;

            var drawingLayer = new PixelLayer("Layer1",
                new Bitmap(width, height, PixelFormat.Format32bppArgb));
            project.layers.Add(drawingLayer);
            project.ownedLayers.Add(drawingLayer);
            project.activeLayer = drawingLayer;
            project.SyncActiveFrame();
            return project;
        }
        catch
        {
            project.Dispose();
            throw;
        }
    }

    public string Name { get; }
    public Bitmap Image => activeLayer.Image;
    public int Width => Image.Width;
    public int Height => Image.Height;
    public IReadOnlyList<PixelLayer> Layers => layers;
    public PixelLayer ActiveLayer => activeLayer;
    public IReadOnlyList<PixelFrame> Frames => frames;
    public int ActiveFrameIndex => activeFrameIndex;
    public PixelFrame ActiveFrame => frames[activeFrameIndex];
    internal PixelLayer? FindTopmostVisibleLayer(Point point)
    {
        if (point.X < 0 || point.X >= Width || point.Y < 0 || point.Y >= Height)
            return null;
        for (int index = layers.Count - 1; index >= 0; index--)
        {
            PixelLayer layer = layers[index];
            if (layer.Visible && layer.Opacity != 0 && layer.Image.GetPixel(point.X, point.Y).A != 0)
                return layer;
        }
        return null;
    }

    public ProjectGridSettings GridSettings => gridSettings;
    public DateTime LastUpdated { get; private set; }
    public bool HasEdits { get; private set; }
    internal bool HasOffCanvasPixels => frames.Any(frame => frame.Layers.Any(layer => layer.OffCanvasTiles.Count != 0));
    internal long Revision => revision;
    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;
    public bool IsDirty => revision != savedRevision || hasRecoveredChanges;
    public string? FilePath { get; private set; }
    internal bool HasActiveStroke => currentStroke is not null;

    public event EventHandler? Changed;
    internal event EventHandler? EditCommitted;

    public void BeginStroke(Color color)
    {
        EnsureEditable();
        if (currentStroke is not null)
        {
            throw new InvalidOperationException("A stroke is already in progress.");
        }

        currentStroke = new Dictionary<Point, int>();
        strokeColor = color.ToArgb();
        smudgeStroke = false;
    }

    internal void BeginSmudgeStroke(Point point)
    {
        EnsureEditable();
        if (currentStroke is not null)
            throw new InvalidOperationException("A stroke is already in progress.");
        if (point.X < 0 || point.X >= Width || point.Y < 0 || point.Y >= Height)
            throw new ArgumentOutOfRangeException(nameof(point));

        currentStroke = new Dictionary<Point, int>();
        smudgeColor = Image.GetPixel(point.X, point.Y).ToArgb();
        smudgeStroke = true;
    }

    public void DrawLine(Point start, Point end)
        => DrawLine(start, end, 1);

    public void DrawLine(Point start, Point end, int brushSize, Rectangle? clipRegion = null, Bitmap? clipMask = null)
    {
        if (currentStroke is null)
        {
            throw new InvalidOperationException("Start a stroke before drawing.");
        }
        if (brushSize is < 1 or > MaximumBrushSize)
            throw new ArgumentOutOfRangeException(nameof(brushSize));
        if (clipMask is not null &&
            (clipRegion is not Rectangle region || clipMask.Width != region.Width || clipMask.Height != region.Height))
            throw new ArgumentException("The clipping mask must match the clipped region.", nameof(clipMask));

        bool changed = false;
        BitmapData? clipMaskData = null;
        try
        {
            if (clipMask is not null)
                clipMaskData = clipMask.LockBits(new Rectangle(0, 0, clipMask.Width, clipMask.Height),
                    ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);

            foreach (Point point in LinePixels(start, end))
            {
                int brushLeft = point.X - brushSize / 2;
                int brushTop = point.Y - brushSize / 2;
                for (int brushY = 0; brushY < brushSize; brushY++)
                {
                    int y = brushTop + brushY;
                    if (y < 0 || y >= Height) continue;
                    for (int brushX = 0; brushX < brushSize; brushX++)
                    {
                        int x = brushLeft + brushX;
                        if (x < 0 || x >= Width) continue;
                        if (clipRegion is Rectangle clippedRegion && !clippedRegion.Contains(x, y))
                            continue;
                        if (clipMaskData is not null)
                        {
                            Rectangle maskRegion = clipRegion!.Value;
                            int maskX = x - maskRegion.X;
                            int maskY = y - maskRegion.Y;
                            int maskArgb = Marshal.ReadInt32(IntPtr.Add(clipMaskData.Scan0,
                                maskY * clipMaskData.Stride + maskX * sizeof(int)));
                            if ((maskArgb >> 24) == 0) continue;
                        }

                        int previous = Image.GetPixel(x, y).ToArgb();
                        if (previous == strokeColor) continue;
                        var pixel = new Point(x, y);
                        currentStroke.TryAdd(pixel, previous);
                        Image.SetPixel(x, y, Color.FromArgb(strokeColor));
                        changed = true;
                    }
                }
            }
        }
        finally
        {
            if (clipMaskData is not null)
                clipMask!.UnlockBits(clipMaskData);
        }

        if (changed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    internal void SmudgeLine(
        Point start,
        Point end,
        int brushSize,
        Rectangle? clipRegion = null,
        Bitmap? clipMask = null)
    {
        if (currentStroke is null || !smudgeStroke)
            throw new InvalidOperationException("Start a smudge stroke before smudging.");
        if (brushSize is < 1 or > MaximumBrushSize)
            throw new ArgumentOutOfRangeException(nameof(brushSize));
        if (clipMask is not null &&
            (clipRegion is not Rectangle region || clipMask.Width != region.Width || clipMask.Height != region.Height))
            throw new ArgumentException("The clipping mask must match the clipped region.", nameof(clipMask));

        BitmapData? clipMaskData = null;
        bool changed = false;
        try
        {
            if (clipMask is not null)
                clipMaskData = clipMask.LockBits(new Rectangle(0, 0, clipMask.Width, clipMask.Height),
                    ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);

            bool firstPoint = true;
            foreach (Point point in LinePixels(start, end))
            {
                if (firstPoint && start != end)
                {
                    firstPoint = false;
                    continue;
                }
                firstPoint = false;

                int brushLeft = point.X - brushSize / 2;
                int brushTop = point.Y - brushSize / 2;
                long alpha = 0, premultipliedRed = 0, premultipliedGreen = 0,
                    premultipliedBlue = 0, samples = 0;
                for (int brushY = 0; brushY < brushSize; brushY++)
                {
                    int y = brushTop + brushY;
                    if (y < 0 || y >= Height) continue;
                    for (int brushX = 0; brushX < brushSize; brushX++)
                    {
                        int x = brushLeft + brushX;
                        if (x < 0 || x >= Width) continue;
                        if (clipRegion is Rectangle clippedRegion && !clippedRegion.Contains(x, y))
                            continue;
                        if (clipMaskData is not null)
                        {
                            Rectangle maskRegion = clipRegion!.Value;
                            int maskX = x - maskRegion.X;
                            int maskY = y - maskRegion.Y;
                            int maskArgb = Marshal.ReadInt32(IntPtr.Add(clipMaskData.Scan0,
                                maskY * clipMaskData.Stride + maskX * sizeof(int)));
                            if ((maskArgb >> 24) == 0) continue;
                        }

                        Color destination = Image.GetPixel(x, y);
                        int destinationArgb = destination.ToArgb();
                        int smudgedArgb = BlendArgb(destinationArgb, smudgeColor, 128);
                        if (smudgedArgb != destinationArgb)
                        {
                            var pixel = new Point(x, y);
                            currentStroke.TryAdd(pixel, destinationArgb);
                            Image.SetPixel(x, y, Color.FromArgb(smudgedArgb));
                            changed = true;
                        }

                        alpha += destination.A;
                        premultipliedRed += destination.R * destination.A;
                        premultipliedGreen += destination.G * destination.A;
                        premultipliedBlue += destination.B * destination.A;
                        samples++;
                    }
                }

                if (samples > 0)
                {
                    int pickedUpArgb = Color.FromArgb(
                        (int)(alpha / samples),
                        alpha == 0 ? 0 : (int)(premultipliedRed / alpha),
                        alpha == 0 ? 0 : (int)(premultipliedGreen / alpha),
                        alpha == 0 ? 0 : (int)(premultipliedBlue / alpha)).ToArgb();
                    smudgeColor = BlendArgb(smudgeColor, pickedUpArgb, 64);
                }
            }
        }
        finally
        {
            if (clipMaskData is not null)
                clipMask!.UnlockBits(clipMaskData);
        }

        if (changed)
            Changed?.Invoke(this, EventArgs.Empty);
    }

    private static int BlendArgb(int destination, int source, int strength)
    {
        static int BlendChannel(int destinationChannel, int sourceChannel, int strength) =>
            (destinationChannel * (255 - strength) + sourceChannel * strength + 127) / 255;

        Color destinationColor = Color.FromArgb(destination);
        Color sourceColor = Color.FromArgb(source);
        int alpha = BlendChannel(destinationColor.A, sourceColor.A, strength);
        int red = BlendChannel(destinationColor.R * destinationColor.A,
            sourceColor.R * sourceColor.A, strength);
        int green = BlendChannel(destinationColor.G * destinationColor.A,
            sourceColor.G * sourceColor.A, strength);
        int blue = BlendChannel(destinationColor.B * destinationColor.A,
            sourceColor.B * sourceColor.A, strength);
        return Color.FromArgb(
            alpha,
            alpha == 0 ? 0 : Math.Clamp((red + alpha / 2) / alpha, 0, 255),
            alpha == 0 ? 0 : Math.Clamp((green + alpha / 2) / alpha, 0, 255),
            alpha == 0 ? 0 : Math.Clamp((blue + alpha / 2) / alpha, 0, 255)).ToArgb();
    }

    internal static IEnumerable<Point> LinePixels(Point start, Point end)
    {
        int x = start.X;
        int y = start.Y;
        int dx = Math.Abs(end.X - x);
        int dy = Math.Abs(end.Y - y);
        int stepX = x < end.X ? 1 : -1;
        int stepY = y < end.Y ? 1 : -1;
        int error = dx - dy;
        while (true)
        {
            yield return new Point(x, y);
            if (x == end.X && y == end.Y) yield break;
            int twiceError = 2 * error;
            if (twiceError > -dy)
            {
                error -= dy;
                x += stepX;
            }
            if (twiceError < dx)
            {
                error += dx;
                y += stepY;
            }
        }
    }

    public void FloodFill(Point start, Color color)
    {
        EnsureVisible();
        if (currentStroke is not null)
        {
            throw new InvalidOperationException("Finish the current stroke before filling.");
        }
        if (start.X < 0 || start.X >= Width || start.Y < 0 || start.Y >= Height)
        {
            throw new ArgumentOutOfRangeException(nameof(start));
        }

        int original = Image.GetPixel(start.X, start.Y).ToArgb();
        int replacement = color.ToArgb();
        if (original == replacement) return;

        int[] pixels = new int[checked(Width * Height)];
        var spans = new List<FillSpan>();
        var pending = new Stack<Point>();
        BitmapData data = Image.LockBits(new Rectangle(0, 0, Width, Height),
            ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < Height; y++)
            {
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), pixels, y * Width, Width);
            }
            pending.Push(start);
            while (pending.TryPop(out Point point))
            {
                int row = point.Y * Width;
                if (pixels[row + point.X] != original) continue;

                int left = point.X;
                int right = point.X;
                while (left > 0 && pixels[row + left - 1] == original) left--;
                while (right + 1 < Width && pixels[row + right + 1] == original) right++;
                Array.Fill(pixels, replacement, row + left, right - left + 1);
                spans.Add(new FillSpan(point.Y, left, right - left + 1));

                void QueueNeighbor(int y)
                {
                    if (y < 0 || y >= Height) return;
                    bool inRun = false;
                    int neighborRow = y * Width;
                    for (int x = left; x <= right; x++)
                    {
                        if (pixels[neighborRow + x] == original)
                        {
                            if (!inRun) pending.Push(new Point(x, y));
                            inRun = true;
                        }
                        else
                        {
                            inRun = false;
                        }
                    }
                }
                QueueNeighbor(point.Y - 1);
                QueueNeighbor(point.Y + 1);
            }
            for (int y = 0; y < Height; y++)
            {
                Marshal.Copy(pixels, y * Width, IntPtr.Add(data.Scan0, y * data.Stride), Width);
            }
        }
        finally
        {
            Image.UnlockBits(data);
        }

        long newRevision = ++nextRevision;
        undo.Push(new FillEdit(Image, spans, original, replacement, revision, newRevision));
        revision = newRevision;
        DiscardRedo();
        MarkEdited();
    }

    public void DrawShape(PixelShape shape, Point start, Point end, bool filled, Color color)
    {
        EnsureEditable();
        if (currentStroke is not null)
        {
            throw new InvalidOperationException("Finish the current stroke before drawing a shape.");
        }
        if (start.X < 0 || start.X >= Width || start.Y < 0 || start.Y >= Height ||
            end.X < 0 || end.X >= Width || end.Y < 0 || end.Y >= Height)
        {
            throw new ArgumentOutOfRangeException(nameof(start), "Shape points must be inside the canvas.");
        }

        int replacement = color.ToArgb();
        int[] fill = new int[Width];
        Array.Fill(fill, replacement);
        var changes = new List<ShapeSpan>();
        BitmapData data = Image.LockBits(new Rectangle(0, 0, Width, Height),
            ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        bool complete = false;
        try
        {
            foreach (PixelSpan span in PixelShapes.GetSpans(shape, start, end, filled))
            {
                IntPtr destination = IntPtr.Add(data.Scan0, span.Y * data.Stride + span.X * sizeof(int));
                int[] previous = new int[span.Length];
                Marshal.Copy(destination, previous, 0, previous.Length);
                if (!previous.Any(value => value != replacement)) continue;
                changes.Add(new ShapeSpan(span, previous));
                Marshal.Copy(fill, 0, destination, span.Length);
            }
            complete = true;
        }
        finally
        {
            try
            {
                if (!complete)
                {
                    foreach (ShapeSpan change in changes)
                    {
                        IntPtr destination = IntPtr.Add(data.Scan0, change.Span.Y * data.Stride + change.Span.X * sizeof(int));
                        Marshal.Copy(change.Previous, 0, destination, change.Previous.Length);
                    }
                }
            }
            finally { Image.UnlockBits(data); }
        }
        if (changes.Count == 0) return;

        long newRevision = ++nextRevision;
        undo.Push(new ShapeEdit(Image, changes, replacement, revision, newRevision));
        revision = newRevision;
        DiscardRedo();
        MarkEdited();
    }

    public Bitmap CopyRegion(Rectangle region)
    {
        ValidateRegion(region);
        EnsureNoStroke();
        return Image.Clone(region, PixelFormat.Format32bppArgb);
    }

    internal Bitmap CopyRegionForMove(Rectangle region)
    {
        return CopyRegionForMove(activeLayer, region);
    }

    internal Bitmap CopyRegionForMove(PixelLayer layer, Rectangle region)
    {
        ValidateMovableRegion(region);
        EnsureNoStroke();
        if (!layers.Contains(layer))
            throw new ArgumentException("The layer to copy does not belong to this project.", nameof(layer));
        int[] pixels = new int[checked(region.Width * region.Height)];
        Rectangle canvasArea = IntersectCanvas(region);
        if (!canvasArea.IsEmpty)
        {
            BitmapData data = layer.Image.LockBits(canvasArea, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < canvasArea.Height; y++)
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), pixels,
                        (canvasArea.Top - region.Top + y) * region.Width + canvasArea.Left - region.Left,
                        canvasArea.Width);
            }
            finally { layer.Image.UnlockBits(data); }
        }

        for (int y = 0; y < region.Height; y++)
        {
            long pixelY = (long)region.Y + y;
            for (int x = 0; x < region.Width; x++)
            {
                long pixelX = (long)region.X + x;
                if (pixelX >= 0 && pixelX < Width && pixelY >= 0 && pixelY < Height)
                    continue;
                if (TryGetOffCanvasPixel(layer.OffCanvasTiles, (int)pixelX, (int)pixelY, out int color))
                    pixels[y * region.Width + x] = color;
            }
        }

        var result = new Bitmap(region.Width, region.Height, PixelFormat.Format32bppArgb);
        try
        {
            BitmapData data = result.LockBits(new Rectangle(0, 0, result.Width, result.Height),
                ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < result.Height; y++)
                    Marshal.Copy(pixels, y * result.Width, IntPtr.Add(data.Scan0, y * data.Stride), result.Width);
            }
            finally { result.UnlockBits(data); }
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    internal Bitmap? CopyOpaqueRegion(Rectangle region, out Rectangle opaqueBounds)
    {
        using Bitmap source = CopyRegionForMove(region);
        int left = source.Width;
        int top = source.Height;
        int right = -1;
        int bottom = -1;
        BitmapData data = source.LockBits(new Rectangle(0, 0, source.Width, source.Height),
            ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            int[] row = new int[source.Width];
            for (int y = 0; y < source.Height; y++)
            {
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                for (int x = 0; x < row.Length; x++)
                {
                    if ((row[x] >> 24) == 0) continue;
                    left = Math.Min(left, x);
                    top = Math.Min(top, y);
                    right = Math.Max(right, x);
                    bottom = Math.Max(bottom, y);
                }
            }
        }
        finally { source.UnlockBits(data); }

        if (right < left)
        {
            opaqueBounds = Rectangle.Empty;
            return null;
        }

        opaqueBounds = new Rectangle(checked(region.X + left), checked(region.Y + top),
            right - left + 1, bottom - top + 1);
        return source.Clone(new Rectangle(left, top, opaqueBounds.Width, opaqueBounds.Height),
            PixelFormat.Format32bppArgb);
    }

    internal Bitmap CopyMaskedRegion(Rectangle region, Bitmap selectionMask)
    {
        int[] maskPixels = ReadSelectionMask(region, selectionMask)!;
        Bitmap result = CopyRegionForMove(region);
        try
        {
            BitmapData data = result.LockBits(new Rectangle(0, 0, result.Width, result.Height),
                ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try
            {
                int[] row = new int[result.Width];
                for (int y = 0; y < result.Height; y++)
                {
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                    for (int x = 0; x < row.Length; x++)
                    {
                        if ((maskPixels[y * result.Width + x] >> 24) == 0)
                            row[x] = 0;
                    }
                    Marshal.Copy(row, 0, IntPtr.Add(data.Scan0, y * data.Stride), row.Length);
                }
            }
            finally { result.UnlockBits(data); }
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    public void MoveRegion(Rectangle region, Point destination)
    {
        MoveRegion(region, destination, null);
    }

    internal void MoveRegion(Rectangle region, Point destination, Bitmap? selectionMask)
    {
        ApplyRegionOffset(region, destination, selectionMask, clearSource: true);
    }

    internal void CopyRegionToSameLayer(Rectangle region, Point destination, Bitmap? selectionMask)
    {
        ApplyRegionOffset(region, destination, selectionMask, clearSource: false);
    }

    internal void TransformRegion(
        PixelLayer layer,
        Rectangle source,
        Rectangle target,
        Bitmap transformedPixels,
        Bitmap? sourceMask,
        Bitmap? targetMask)
    {
        EnsureEditable();
        EnsureNoStroke();
        ValidateRegion(source);
        ValidateRegion(target);
        if (!ReferenceEquals(layer, activeLayer) || !layers.Contains(layer))
            throw new ArgumentException("Only the active layer can be transformed.", nameof(layer));
        if (transformedPixels.Width != target.Width || transformedPixels.Height != target.Height)
            throw new ArgumentException("The transformed pixels must match the target region.", nameof(transformedPixels));

        int[]? sourceMaskPixels = ReadSelectionMask(source, sourceMask);
        int[]? targetMaskPixels = ReadSelectionMask(target, targetMask);
        Rectangle area = Rectangle.Union(source, target);
        int[] before = ReadCanvasRegion(layer.Image, area);
        int[] after = (int[])before.Clone();
        int[] transformed = ReadBitmapPixels(transformedPixels);

        for (int y = 0; y < source.Height; y++)
        {
            for (int x = 0; x < source.Width; x++)
            {
                int index = y * source.Width + x;
                if (sourceMaskPixels is null || (sourceMaskPixels[index] >> 24) != 0)
                    after[(source.Y - area.Y + y) * area.Width + source.X - area.X + x] = 0;
            }
        }

        for (int y = 0; y < target.Height; y++)
        {
            for (int x = 0; x < target.Width; x++)
            {
                int index = y * target.Width + x;
                if ((transformed[index] >> 24) == 0 ||
                    (targetMaskPixels is not null && (targetMaskPixels[index] >> 24) == 0))
                    continue;
                after[(target.Y - area.Y + y) * area.Width + target.X - area.X + x] = transformed[index];
            }
        }

        if (before.AsSpan().SequenceEqual(after))
            return;
        Dictionary<Point, int[]> tiles = layer.OffCanvasTiles;
        RecordLayerRegionEdit(layer, area, before, after, tiles, tiles);
    }

    internal void CommitLayerColorAdjustment(
        PixelLayer layer, Rectangle area, Bitmap original, Bitmap adjusted)
    {
        EnsureNoStroke();
        if (!ReferenceEquals(layer, activeLayer) || !layers.Contains(layer))
            throw new ArgumentException("Only the active layer can be adjusted.", nameof(layer));
        if (layer.Locked)
            throw new InvalidOperationException("Unlock the selected layer before adjusting its colors.");
        if (!layer.Visible)
            throw new InvalidOperationException("Show the selected layer before adjusting its colors.");
        if (original.Size != layer.Image.Size || adjusted.Size != layer.Image.Size)
            throw new ArgumentException("Adjustment images must match the layer dimensions.");
        ValidateRegion(area);

        int[] before = ReadCanvasRegion(original, area);
        int[] after = ReadCanvasRegion(adjusted, area);
        if (before.AsSpan().SequenceEqual(after))
            return;
        RecordLayerRegionEdit(layer, area, before, after, layer.OffCanvasTiles, layer.OffCanvasTiles);
    }

    private void ApplyRegionOffset(Rectangle region, Point destination, Bitmap? selectionMask, bool clearSource)
    {
        EnsureEditable();
        EnsureNoStroke();
        ValidateMovableRegion(region);
        Rectangle target = new(destination, region.Size);
        ValidateMovableRegion(target);
        int[]? maskPixels = ReadSelectionMask(region, selectionMask);
        if (region.Location == destination) return;
        using Bitmap source = CopyRegionForMove(region);
        int[] sourcePixels = ReadBitmapPixels(source);
        int[] selectedPixels = maskPixels ?? sourcePixels;

        PixelLayer layer = activeLayer;
        Dictionary<Point, int[]> previousTiles = layer.OffCanvasTiles;
        var movedTiles = new Dictionary<Point, int[]>(previousTiles);
        var mutableTiles = new HashSet<Point>();

        int[] GetMutableTile(Point key)
        {
            if (mutableTiles.Add(key))
            {
                movedTiles[key] = movedTiles.TryGetValue(key, out int[]? pixels)
                    ? (int[])pixels.Clone()
                    : new int[PixelLayer.TileSize * PixelLayer.TileSize];
            }
            return movedTiles[key];
        }

        void SetOffCanvasPixel(int x, int y, int color)
        {
            Point key = new(x >> 6, y >> 6);
            int index = (y & 63) * PixelLayer.TileSize + (x & 63);
            if (!movedTiles.TryGetValue(key, out int[]? existing))
            {
                if (color == 0) return;
                GetMutableTile(key)[index] = color;
                return;
            }
            if (existing[index] != color)
                GetMutableTile(key)[index] = color;
        }

        Rectangle canvasArea = clearSource
            ? UnionNonEmpty(IntersectCanvas(region), IntersectCanvas(target))
            : IntersectCanvas(target);
        int[] before = canvasArea.IsEmpty ? [] : ReadCanvasRegion(layer.Image, canvasArea);
        int[] after = (int[])before.Clone();

        if (clearSource)
        {
            for (int y = 0; y < region.Height; y++)
            {
                long sourceY = (long)region.Y + y;
                for (int x = 0; x < region.Width; x++)
                {
                    int index = y * region.Width + x;
                    if ((selectedPixels[index] >> 24) == 0) continue;
                    long sourceX = (long)region.X + x;
                    if (sourceX < 0 || sourceX >= Width || sourceY < 0 || sourceY >= Height)
                        SetOffCanvasPixel((int)sourceX, (int)sourceY, 0);
                    else
                        after[((int)sourceY - canvasArea.Y) * canvasArea.Width + (int)sourceX - canvasArea.X] = 0;
                }
            }
        }
        for (int y = 0; y < target.Height; y++)
        {
            long targetY = (long)target.Y + y;
            for (int x = 0; x < target.Width; x++)
            {
                long targetX = (long)target.X + x;
                int index = y * target.Width + x;
                if ((selectedPixels[index] >> 24) == 0 || (sourcePixels[index] >> 24) == 0)
                    continue;
                int color = sourcePixels[index];
                if (targetX < 0 || targetX >= Width || targetY < 0 || targetY >= Height)
                    SetOffCanvasPixel((int)targetX, (int)targetY, color);
                else
                    after[((int)targetY - canvasArea.Y) * canvasArea.Width + (int)targetX - canvasArea.X] = color;
            }
        }

        foreach (Point key in mutableTiles)
        {
            if (movedTiles[key].All(pixel => pixel == 0))
                movedTiles.Remove(key);
        }
        bool canvasChanged = !before.AsSpan().SequenceEqual(after);
        bool tilesChanged = mutableTiles.Any(key =>
        {
            bool hadTile = previousTiles.TryGetValue(key, out int[]? oldPixels);
            bool hasTile = movedTiles.TryGetValue(key, out int[]? newPixels);
            return hadTile != hasTile || (hadTile && !oldPixels!.AsSpan().SequenceEqual(newPixels));
        });
        if (!canvasChanged && !tilesChanged) return;

        RecordLayerRegionEdit(layer, canvasChanged ? canvasArea : Rectangle.Empty,
            canvasChanged ? before : [], canvasChanged ? after : [], previousTiles, movedTiles);
    }

    public void DeleteRegion(Rectangle region)
    {
        DeleteRegion(region, null);
    }

    internal void DeleteRegion(Rectangle region, Bitmap? selectionMask)
    {
        EnsureEditable();
        EnsureNoStroke();
        ValidateMovableRegion(region);
        int[]? maskPixels = ReadSelectionMask(region, selectionMask);
        Rectangle canvasArea = IntersectCanvas(region);
        int[] before = canvasArea.IsEmpty ? [] : ReadCanvasRegion(Image, canvasArea);
        int[] after = (int[])before.Clone();
        if (maskPixels is null)
            Array.Clear(after, 0, after.Length);
        else
        {
            for (int y = 0; y < canvasArea.Height; y++)
            {
                for (int x = 0; x < canvasArea.Width; x++)
                {
                    int selectionIndex = (canvasArea.Top + y - region.Top) * region.Width +
                        canvasArea.Left + x - region.Left;
                    if ((maskPixels[selectionIndex] >> 24) != 0)
                        after[y * canvasArea.Width + x] = 0;
                }
            }
        }
        Dictionary<Point, int[]> previousTiles = activeLayer.OffCanvasTiles;
        Dictionary<Point, int[]> clearedTiles = ClearOffCanvasRegion(activeLayer, region, maskPixels,
            out bool tilesChanged);
        bool canvasChanged = !before.AsSpan().SequenceEqual(after);
        if (!canvasChanged && !tilesChanged) return;

        RecordLayerRegionEdit(activeLayer, canvasChanged ? canvasArea : Rectangle.Empty,
            canvasChanged ? before : [], canvasChanged ? after : [], previousTiles, clearedTiles);
    }

    public void MoveLayerContents(Point offset)
    {
        MoveLayersContents([activeLayer], offset);
    }

    internal Rectangle? GetLayerContentBounds(PixelLayer layer)
    {
        EnsureNoStroke();
        if (!layers.Contains(layer))
            throw new ArgumentException("The layer does not belong to this project.", nameof(layer));

        int left = Width;
        int top = Height;
        long right = -1;
        long bottom = -1;
        void IncludePixel(long x, long y, int color)
        {
            if ((color >> 24) == 0) return;
            if (x < int.MinValue || x > int.MaxValue || y < int.MinValue || y > int.MaxValue)
                throw new InvalidOperationException("Layer content exceeds the supported alignment range.");
            left = Math.Min(left, (int)x);
            top = Math.Min(top, (int)y);
            right = Math.Max(right, x);
            bottom = Math.Max(bottom, y);
        }

        int[] pixels = ReadBitmapPixels(layer.Image);
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
                IncludePixel(x, y, pixels[y * Width + x]);
        foreach (var (tile, tilePixels) in layer.OffCanvasTiles)
        {
            long tileLeft = (long)tile.X * PixelLayer.TileSize;
            long tileTop = (long)tile.Y * PixelLayer.TileSize;
            for (int y = 0; y < PixelLayer.TileSize; y++)
                for (int x = 0; x < PixelLayer.TileSize; x++)
                    IncludePixel(tileLeft + x, tileTop + y,
                        tilePixels[y * PixelLayer.TileSize + x]);
        }

        if (right < left) return null;
        long width = right - left + 1;
        long height = bottom - top + 1;
        if (width > int.MaxValue || height > int.MaxValue)
            throw new InvalidOperationException("Layer content exceeds the supported alignment range.");
        return new Rectangle(left, top, (int)width, (int)height);
    }

    internal void AlignLayers(IEnumerable<PixelLayer> selectedLayers, bool horizontal, bool vertical)
    {
        EnsureNoStroke();
        ArgumentNullException.ThrowIfNull(selectedLayers);
        if (!horizontal && !vertical)
            throw new ArgumentException("Choose at least one alignment direction.", nameof(horizontal));

        PixelLayer[] selected = selectedLayers.Distinct().ToArray();
        if (selected.Any(layer => !layers.Contains(layer)))
            throw new ArgumentException("A selected layer does not belong to this project.", nameof(selectedLayers));
        if (selected.Length < 2) return;

        var contentBounds = selected.ToDictionary(layer => layer, GetLayerContentBounds);
        PixelLayer? lockedReference = selected.FirstOrDefault(layer =>
            layer.Locked && ReferenceEquals(layer, activeLayer)) ??
            selected.FirstOrDefault(layer => layer.Locked);
        PixelLayer[] movable = selected.Where(layer =>
            !layer.Locked && layer.Visible && contentBounds[layer] is not null).ToArray();
        if (movable.Length == 0) return;

        double targetX;
        double targetY;
        if (lockedReference is PixelLayer reference)
        {
            if (contentBounds[reference] is not Rectangle referenceBounds)
                throw new InvalidOperationException("The locked reference layer has no pixels to align to.");
            targetX = referenceBounds.X + referenceBounds.Width / 2.0;
            targetY = referenceBounds.Y + referenceBounds.Height / 2.0;
        }
        else
        {
            PixelLayer[] group = selected.Where(layer =>
                !layer.Locked && layer.Visible && contentBounds[layer] is not null).ToArray();
            if (group.Length < 2) return;
            targetX = group.Average(layer =>
            {
                Rectangle bounds = contentBounds[layer]!.Value;
                return bounds.X + bounds.Width / 2.0;
            });
            targetY = group.Average(layer =>
            {
                Rectangle bounds = contentBounds[layer]!.Value;
                return bounds.Y + bounds.Height / 2.0;
            });
        }

        var offsets = new Dictionary<PixelLayer, Point>();
        foreach (PixelLayer layer in movable)
        {
            Rectangle bounds = contentBounds[layer]!.Value;
            double centerX = bounds.X + bounds.Width / 2.0;
            double centerY = bounds.Y + bounds.Height / 2.0;
            int offsetX = horizontal ? GetAlignmentOffset(targetX - centerX) : 0;
            int offsetY = vertical ? GetAlignmentOffset(targetY - centerY) : 0;
            if (offsetX != 0 || offsetY != 0)
                offsets.Add(layer, new Point(offsetX, offsetY));
        }
        MoveLayersContents(offsets);
    }

    private static int GetAlignmentOffset(double difference)
    {
        double rounded = Math.Round(difference, MidpointRounding.AwayFromZero);
        if (rounded < int.MinValue || rounded > int.MaxValue)
            throw new InvalidOperationException("The layers cannot be aligned within the supported coordinate range.");
        return (int)rounded;
    }

    internal void MoveLayersContents(IEnumerable<PixelLayer> targetLayers, Point offset)
    {
        ArgumentNullException.ThrowIfNull(targetLayers);
        var offsets = targetLayers.Distinct().ToDictionary(layer => layer, _ => offset);
        MoveLayersContents(offsets);
    }

    internal void MoveLayersContents(IReadOnlyDictionary<PixelLayer, Point> targetOffsets)
    {
        EnsureNoStroke();
        ArgumentNullException.ThrowIfNull(targetOffsets);
        KeyValuePair<PixelLayer, Point>[] moves = targetOffsets.ToArray();
        foreach (var (layer, _) in moves)
        {
            if (!layers.Contains(layer))
                throw new ArgumentException("A layer to move does not belong to this project.", nameof(targetOffsets));
            if (layer.Locked)
                throw new InvalidOperationException("Unlock selected layers before moving them.");
            if (!layer.Visible)
                throw new InvalidOperationException("Show selected layers before moving them.");
        }
        if (moves.Length == 0 || moves.All(move => move.Value == Point.Empty)) return;

        var edits = new List<LayerMoveEdit>();
        long beforeRevision = revision;
        long afterRevision = nextRevision;
        foreach (var (layer, offset) in moves)
        {
            if (offset == Point.Empty) continue;
            LayerMoveEdit? edit = CreateLayerMoveEdit(layer, offset, beforeRevision, afterRevision + 1);
            if (edit is null) continue;
            edits.Add(edit);
            beforeRevision = afterRevision = edit.AfterRevision;
        }
        if (edits.Count == 0) return;

        foreach (LayerMoveEdit edit in edits)
            edit.Apply(true);
        IEdit operation = edits.Count == 1
            ? edits[0]
            : new CompositeEdit(edits.ToArray(), edits[0].BeforeRevision, edits[^1].AfterRevision);
        undo.Push(operation);
        revision = operation.AfterRevision;
        nextRevision = afterRevision;
        DiscardRedo();
        MarkEdited();
    }

    private LayerMoveEdit? CreateLayerMoveEdit(
        PixelLayer layer, Point offset, long beforeRevision, long afterRevision)
    {
        int width = Width;
        int height = Height;
        int[] before = new int[checked(width * height)];
        int[] after = new int[before.Length];
        Dictionary<Point, int[]> previousTiles = layer.OffCanvasTiles;
        var movedTiles = new Dictionary<Point, int[]>();
        bool hasPixels = false;

        void MovePixel(int x, int y, int color)
        {
            if (color == 0) return;
            hasPixels = true;
            long movedX = (long)x + offset.X;
            long movedY = (long)y + offset.Y;
            if (movedX < int.MinValue || movedX > int.MaxValue ||
                movedY < int.MinValue || movedY > int.MaxValue)
                throw new InvalidOperationException("The layer cannot be moved any farther outside the canvas.");
            int targetX = (int)movedX;
            int targetY = (int)movedY;
            if (targetX >= 0 && targetX < width && targetY >= 0 && targetY < height)
                after[targetY * width + targetX] = color;
            else
            {
                var tile = new Point(targetX >> 6, targetY >> 6);
                if (!movedTiles.TryGetValue(tile, out int[]? pixels))
                    movedTiles.Add(tile, pixels = new int[PixelLayer.TileSize * PixelLayer.TileSize]);
                pixels[(targetY & 63) * PixelLayer.TileSize + (targetX & 63)] = color;
            }
        }

        BitmapData imageData = layer.Image.LockBits(new Rectangle(0, 0, width, height),
            ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < height; y++)
            {
                Marshal.Copy(IntPtr.Add(imageData.Scan0, y * imageData.Stride), before, y * width, width);
            }
        }
        finally { layer.Image.UnlockBits(imageData); }
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                MovePixel(x, y, before[y * width + x]);
        foreach (var (tile, pixels) in previousTiles)
        {
            for (int y = 0; y < PixelLayer.TileSize; y++)
                for (int x = 0; x < PixelLayer.TileSize; x++)
                    MovePixel((tile.X << 6) + x, (tile.Y << 6) + y, pixels[y * PixelLayer.TileSize + x]);
        }
        if (!hasPixels) return null;

        int left = width, top = height, right = -1, bottom = -1;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                if (before[y * width + x] == after[y * width + x]) continue;
                left = Math.Min(left, x);
                top = Math.Min(top, y);
                right = Math.Max(right, x);
                bottom = Math.Max(bottom, y);
            }
        }
        Rectangle area = right < left ? Rectangle.Empty : Rectangle.FromLTRB(left, top, right + 1, bottom + 1);
        int[] beforeRegion = new int[checked(area.Width * area.Height)];
        int[] afterRegion = new int[beforeRegion.Length];
        for (int y = 0; y < area.Height; y++)
        {
            Array.Copy(before, (area.Top + y) * width + area.Left, beforeRegion, y * area.Width, area.Width);
            Array.Copy(after, (area.Top + y) * width + area.Left, afterRegion, y * area.Width, area.Width);
        }
        return new LayerMoveEdit(layer, area, beforeRegion, afterRegion,
            previousTiles, movedTiles, beforeRevision, afterRevision);
    }

    public Rectangle PasteRegion(Bitmap source, Point destination)
    {
        EnsureEditable();
        EnsureNoStroke();
        if (destination.X < 0 || destination.X >= Width || destination.Y < 0 || destination.Y >= Height)
            throw new ArgumentOutOfRangeException(nameof(destination));
        var target = new Rectangle(destination.X, destination.Y,
            Math.Min(source.Width, Width - destination.X), Math.Min(source.Height, Height - destination.Y));
        ApplyRegion(source, target, null);
        return target;
    }

    private void ValidateRegion(Rectangle region)
    {
        if (region.Width <= 0 || region.Height <= 0 || region.X < 0 || region.Y < 0 ||
            (long)region.X + region.Width > Width || (long)region.Y + region.Height > Height)
            throw new ArgumentOutOfRangeException(nameof(region), "The selection must be inside the canvas.");
    }

    private void ValidateMovableRegion(Rectangle region)
    {
        if (region.Width <= 0 || region.Height <= 0 ||
            (long)region.X + region.Width - 1 > int.MaxValue ||
            (long)region.Y + region.Height - 1 > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(region), "The selection is outside the supported coordinate range.");
    }

    private Rectangle IntersectCanvas(Rectangle region)
    {
        int left = (int)Math.Max(0L, region.X);
        int top = (int)Math.Max(0L, region.Y);
        int right = (int)Math.Min(Width, (long)region.X + region.Width);
        int bottom = (int)Math.Min(Height, (long)region.Y + region.Height);
        return right <= left || bottom <= top ? Rectangle.Empty : Rectangle.FromLTRB(left, top, right, bottom);
    }

    private static Rectangle UnionNonEmpty(Rectangle first, Rectangle second)
    {
        if (first.IsEmpty) return second;
        if (second.IsEmpty) return first;
        return Rectangle.Union(first, second);
    }

    private static bool TryGetOffCanvasPixel(Dictionary<Point, int[]> tiles, int x, int y, out int color)
    {
        if (tiles.TryGetValue(new Point(x >> 6, y >> 6), out int[]? pixels))
        {
            color = pixels[(y & 63) * PixelLayer.TileSize + (x & 63)];
            return color != 0;
        }
        color = 0;
        return false;
    }

    private static int[] ReadCanvasRegion(Bitmap image, Rectangle region)
    {
        int[] pixels = new int[checked(region.Width * region.Height)];
        BitmapData data = image.LockBits(region, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < region.Height; y++)
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), pixels, y * region.Width, region.Width);
        }
        finally { image.UnlockBits(data); }
        return pixels;
    }

    private static int[] ReadBitmapPixels(Bitmap image)
    {
        int[] pixels = new int[checked(image.Width * image.Height)];
        BitmapData data = image.LockBits(new Rectangle(0, 0, image.Width, image.Height),
            ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < image.Height; y++)
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), pixels, y * image.Width, image.Width);
        }
        finally { image.UnlockBits(data); }
        return pixels;
    }

    private static int[]? ReadSelectionMask(Rectangle region, Bitmap? mask)
    {
        if (mask is null) return null;
        if (mask.Width != region.Width || mask.Height != region.Height)
            throw new ArgumentException("The selection mask must match the selected region.", nameof(mask));
        return ReadBitmapPixels(mask);
    }

    private static Dictionary<Point, int[]> ClearOffCanvasRegion(
        PixelLayer layer, Rectangle region, int[]? maskPixels, out bool changed)
    {
        Dictionary<Point, int[]> previousTiles = layer.OffCanvasTiles;
        var clearedTiles = new Dictionary<Point, int[]>(previousTiles);
        long right = (long)region.X + region.Width;
        long bottom = (long)region.Y + region.Height;
        changed = false;
        foreach (var (key, pixels) in previousTiles)
        {
            int[]? cleared = null;
            long tileLeft = (long)key.X * PixelLayer.TileSize;
            long tileTop = (long)key.Y * PixelLayer.TileSize;
            for (int y = 0; y < PixelLayer.TileSize; y++)
            {
                long pixelY = tileTop + y;
                if (pixelY < region.Y || pixelY >= bottom)
                    continue;
                for (int x = 0; x < PixelLayer.TileSize; x++)
                {
                    long pixelX = tileLeft + x;
                    int index = y * PixelLayer.TileSize + x;
                    if (pixelX < region.X || pixelX >= right ||
                        (pixelX >= 0 && pixelX < layer.Image.Width && pixelY >= 0 && pixelY < layer.Image.Height) ||
                        pixels[index] == 0)
                        continue;
                    if (maskPixels is not null &&
                        (maskPixels[(int)(pixelY - region.Y) * region.Width + (int)(pixelX - region.X)] >> 24) == 0)
                        continue;
                    cleared ??= (int[])pixels.Clone();
                    cleared[index] = 0;
                    changed = true;
                }
            }
            if (cleared is not null)
            {
                if (cleared.All(pixel => pixel == 0))
                    clearedTiles.Remove(key);
                else
                    clearedTiles[key] = cleared;
            }
        }
        return clearedTiles;
    }

    private void RecordLayerRegionEdit(PixelLayer layer, Rectangle area, int[] before, int[] after,
        Dictionary<Point, int[]> previousTiles, Dictionary<Point, int[]> movedTiles)
    {
        long newRevision = ++nextRevision;
        var edit = new LayerMoveEdit(layer, area, before, after, previousTiles, movedTiles, revision, newRevision);
        edit.Apply(true);
        undo.Push(edit);
        revision = newRevision;
        DiscardRedo();
        MarkEdited();
    }

    private void ApplyRegion(Bitmap source, Rectangle target, Rectangle? clear)
    {
        Rectangle area = clear is Rectangle origin ? Rectangle.Union(origin, target) : target;
        int[] before = new int[checked(area.Width * area.Height)];
        int[] after = new int[before.Length];
        int[] pixels = new int[checked(target.Width * target.Height)];
        BitmapData sourceData = source.LockBits(new Rectangle(0, 0, target.Width, target.Height),
            ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < target.Height; y++)
                Marshal.Copy(IntPtr.Add(sourceData.Scan0, y * sourceData.Stride), pixels, y * target.Width, target.Width);
        }
        finally { source.UnlockBits(sourceData); }

        BitmapData data = Image.LockBits(area, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < area.Height; y++)
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), before, y * area.Width, area.Width);
            Array.Copy(before, after, before.Length);
            if (clear is Rectangle selection)
                for (int y = 0; y < selection.Height; y++)
                    Array.Clear(after, (selection.Y - area.Y + y) * area.Width + selection.X - area.X, selection.Width);
            for (int y = 0; y < target.Height; y++)
                Array.Copy(pixels, y * target.Width, after,
                    (target.Y - area.Y + y) * area.Width + target.X - area.X, target.Width);
            if (before.AsSpan().SequenceEqual(after)) return;
            for (int y = 0; y < area.Height; y++)
                Marshal.Copy(after, y * area.Width, IntPtr.Add(data.Scan0, y * data.Stride), area.Width);
        }
        finally { Image.UnlockBits(data); }

        long newRevision = ++nextRevision;
        undo.Push(new RegionEdit(Image, area, before, after, revision, newRevision));
        revision = newRevision;
        DiscardRedo();
        MarkEdited();
    }

    public void EndStroke()
    {
        if (currentStroke is null)
        {
            return;
        }

        if (currentStroke.Count > 0)
        {
            long newRevision = ++nextRevision;
            if (smudgeStroke)
            {
                var after = currentStroke.Keys.ToDictionary(
                    point => point,
                    point => Image.GetPixel(point.X, point.Y).ToArgb());
                undo.Push(new SmudgeEdit(Image, currentStroke, after, revision, newRevision));
            }
            else
            {
                undo.Push(new Stroke(Image, currentStroke, strokeColor, revision, newRevision));
            }
            revision = newRevision;
            DiscardRedo();
            MarkEdited();
        }
        currentStroke = null;
        smudgeStroke = false;
        smudgeColor = 0;
    }

    public void Undo()
    {
        if (!undo.TryPop(out IEdit? edit))
        {
            return;
        }

        edit.Apply(false);
        redo.Push(edit);
        revision = edit.BeforeRevision;
        MarkEdited();
    }

    public void Redo()
    {
        if (!redo.TryPop(out IEdit? edit))
        {
            return;
        }

        edit.Apply(true);
        undo.Push(edit);
        revision = edit.AfterRevision;
        MarkEdited();
    }

    internal void CombineLastLayerDuplicateMove(PixelLayer duplicateLayer)
    {
        if (undo.Count < 2) return;
        IEdit moveEdit = undo.Pop();
        if (moveEdit is not LayerMoveEdit layerMove || !ReferenceEquals(layerMove.Layer, duplicateLayer))
        {
            undo.Push(moveEdit);
            return;
        }

        IEdit duplicateEdit = undo.Pop();
        if (duplicateEdit is not LayerEdit layerEdit ||
            !layerEdit.Layers.Contains(duplicateLayer) ||
            layerEdit.AfterRevision != layerMove.BeforeRevision)
        {
            undo.Push(duplicateEdit);
            undo.Push(moveEdit);
            return;
        }

        undo.Push(new CompositeEdit(
            [duplicateEdit, moveEdit], duplicateEdit.BeforeRevision, layerMove.AfterRevision));
    }

    public void MarkSaved(string path)
    {
        SyncActiveFrame();
        FilePath = path;
        savedRevision = revision;
        hasRecoveredChanges = false;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    internal void MarkRecovered(string? originalPath)
    {
        SyncActiveFrame();
        FilePath = originalPath;
        LastUpdated = DateTime.Now;
        HasEdits = true;
        hasRecoveredChanges = true;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void RestoreLastUpdated(DateTime timestamp) => LastUpdated = timestamp;

    public void Dispose()
    {
        foreach (PixelLayer layer in ownedLayers) layer.Dispose();
    }

    internal static PixelProject FromLayers(string name, List<PixelLayer> loadedLayers, int activeIndex)
    {
        if (loadedLayers.Count == 0 || activeIndex < 0 || activeIndex >= loadedLayers.Count)
            throw new ArgumentException("A project must have an active layer.", nameof(loadedLayers));
        var project = new PixelProject(name, loadedLayers[0].Image);
        project.layers.Clear();
        project.ownedLayers.Clear();
        project.layers.AddRange(loadedLayers);
        project.ownedLayers.UnionWith(loadedLayers);
        project.activeLayer = loadedLayers[activeIndex];
        project.frames[0].ActiveLayer = project.activeLayer;
        return project;
    }

    internal static PixelProject FromFrames(string name, List<PixelFrame> loadedFrames, int activeIndex)
    {
        if (loadedFrames.Count is < 1 or > MaximumFrames || activeIndex < 0 || activeIndex >= loadedFrames.Count)
            throw new ArgumentException("A project must contain an active frame.", nameof(loadedFrames));
        PixelFrame active = loadedFrames[activeIndex];
        if (active.Layers.Count is < 1 or > MaximumLayers || !active.Layers.Contains(active.ActiveLayer))
            throw new ArgumentException("A frame must contain an active layer.", nameof(loadedFrames));
        var project = new PixelProject(name, active.Layers[0].Image);
        project.frames.Clear();
        project.frames.AddRange(loadedFrames);
        project.activeFrameIndex = activeIndex;
        project.layers = active.Layers;
        project.activeLayer = active.ActiveLayer;
        project.ownedLayers.Clear();
        project.ownedLayers.UnionWith(loadedFrames.SelectMany(frame => frame.Layers));
        return project;
    }

    public void SelectFrame(int index)
    {
        EnsureNoStroke();
        if (index < 0 || index >= frames.Count) throw new ArgumentOutOfRangeException(nameof(index));
        if (index == activeFrameIndex) return;
        SyncActiveFrame();
        undo.Clear();
        redo.Clear();
        activeFrameIndex = index;
        layers = ActiveFrame.Layers;
        activeLayer = ActiveFrame.ActiveLayer;
        PruneOwnedLayers();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void AddFrame()
    {
        EnsureNoStroke();
        EnsureFrameCapacity();
        SyncActiveFrame();
        int activeLayerIndex = layers.IndexOf(activeLayer);
        var newLayers = new List<PixelLayer>(layers.Count);
        try
        {
            foreach (PixelLayer layer in layers)
            {
                newLayers.Add(new PixelLayer(layer.Name, new Bitmap(Width, Height, PixelFormat.Format32bppArgb))
                {
                    Visible = layer.Visible,
                    Locked = layer.Locked,
                    Opacity = layer.Opacity,
                    Effects = layer.Effects.ToList()
                });
            }
        }
        catch
        {
            foreach (PixelLayer layer in newLayers) layer.Dispose();
            throw;
        }
        var frame = new PixelFrame(NextFrameName(), newLayers, newLayers[activeLayerIndex], ActiveFrame.DurationMilliseconds);
        InsertFrame(frame);
    }

    public void DuplicateFrame()
    {
        EnsureNoStroke();
        EnsureFrameCapacity();
        SyncActiveFrame();
        PixelFrame source = ActiveFrame;
        List<PixelLayer> duplicateLayers = CloneLayers(source.Layers);
        int activeLayerIndex = source.Layers.IndexOf(activeLayer);
        string duplicateName = source.Name.Length > 94 ? source.Name[..94] + " copy" : source.Name + " copy";
        InsertFrame(new PixelFrame(duplicateName, duplicateLayers, duplicateLayers[activeLayerIndex],
            source.DurationMilliseconds));
    }

    public PixelFrameClipboard CopyFrameContents()
    {
        EnsureNoStroke();
        SyncActiveFrame();
        int activeLayerIndex = layers.IndexOf(activeLayer);
        if (activeLayerIndex < 0) throw new InvalidOperationException("The active layer is not in this frame.");
        return new PixelFrameClipboard(CloneLayers(layers), activeLayerIndex, Width, Height);
    }

    public void PasteFrameContents(PixelFrameClipboard clipboard)
    {
        ArgumentNullException.ThrowIfNull(clipboard);
        EnsureNoStroke();
        clipboard.EnsureAvailable();
        if (clipboard.Width != Width || clipboard.Height != Height)
            throw new ArgumentException("Copied frame contents must match the project dimensions.", nameof(clipboard));
        if (clipboard.Layers.Count is < 1 or > MaximumLayers ||
            clipboard.ActiveLayerIndex < 0 || clipboard.ActiveLayerIndex >= clipboard.Layers.Count)
            throw new InvalidDataException("Copied frame contents are invalid.");

        SyncActiveFrame();
        List<PixelLayer> previousLayers = layers;
        PixelLayer previousActiveLayer = activeLayer;
        PixelFrame destination = ActiveFrame;
        List<PixelLayer> pastedLayers = CloneLayers(clipboard.Layers);
        PixelLayer pastedActiveLayer = pastedLayers[clipboard.ActiveLayerIndex];
        foreach (PixelLayer layer in pastedLayers) ownedLayers.Add(layer);
        ChangeLayer(forward =>
        {
            destination.Layers = forward ? pastedLayers : previousLayers;
            destination.ActiveLayer = forward ? pastedActiveLayer : previousActiveLayer;
            layers = destination.Layers;
            activeLayer = destination.ActiveLayer;
        }, previousLayers.Concat(pastedLayers).ToArray());
    }

    private List<PixelLayer> CloneLayers(IEnumerable<PixelLayer> source)
    {
        var clones = new List<PixelLayer>();
        try
        {
            foreach (PixelLayer layer in source)
            {
                clones.Add(new PixelLayer(layer.Name,
                    layer.Image.Clone(new Rectangle(0, 0, Width, Height), PixelFormat.Format32bppArgb))
                {
                    Visible = layer.Visible,
                    Locked = layer.Locked,
                    Opacity = layer.Opacity,
                    Effects = layer.Effects.ToList(),
                    OffCanvasTiles = layer.OffCanvasTiles
                });
            }
        }
        catch
        {
            foreach (PixelLayer layer in clones) layer.Dispose();
            throw;
        }
        return clones;
    }

    public void DeleteFrame()
    {
        EnsureNoStroke();
        if (frames.Count == 1) throw new InvalidOperationException("The last frame cannot be deleted.");
        SyncActiveFrame();
        frames.RemoveAt(activeFrameIndex);
        activeFrameIndex = Math.Min(activeFrameIndex, frames.Count - 1);
        layers = ActiveFrame.Layers;
        activeLayer = ActiveFrame.ActiveLayer;
        MarkFrameMetadataChanged();
    }

    public void MoveFrame(int direction)
    {
        EnsureNoStroke();
        if (direction is not (-1 or 1)) throw new ArgumentOutOfRangeException(nameof(direction));
        int targetIndex = activeFrameIndex + direction;
        if (targetIndex < 0 || targetIndex >= frames.Count) return;
        PixelFrame frame = frames[activeFrameIndex];
        frames.RemoveAt(activeFrameIndex);
        frames.Insert(targetIndex, frame);
        activeFrameIndex = targetIndex;
        MarkFrameMetadataChanged();
    }

    public void RenameFrame(string name)
    {
        EnsureNoStroke();
        name = name.Trim();
        if (name.Length is < 1 or > 100)
            throw new ArgumentException("Frame names must be 1 to 100 characters.", nameof(name));
        if (ActiveFrame.Name == name) return;
        ActiveFrame.Name = name;
        MarkFrameMetadataChanged();
    }

    public void SetFrameDuration(int durationMilliseconds)
    {
        EnsureNoStroke();
        if (durationMilliseconds is < 1 or > MaximumFrameDurationMilliseconds)
            throw new ArgumentOutOfRangeException(nameof(durationMilliseconds),
                $"Frame duration must be between 1 and {MaximumFrameDurationMilliseconds} milliseconds.");
        if (ActiveFrame.DurationMilliseconds == durationMilliseconds) return;
        ActiveFrame.DurationMilliseconds = durationMilliseconds;
        MarkFrameMetadataChanged();
    }

    private void InsertFrame(PixelFrame frame)
    {
        frames.Insert(activeFrameIndex + 1, frame);
        foreach (PixelLayer layer in frame.Layers) ownedLayers.Add(layer);
        activeFrameIndex++;
        layers = frame.Layers;
        activeLayer = frame.ActiveLayer;
        MarkFrameMetadataChanged();
    }

    private string NextFrameName() => $"Frame {frames.Count + 1:000}";

    private void EnsureFrameCapacity()
    {
        if (frames.Count >= MaximumFrames)
            throw new InvalidOperationException($"A project can have at most {MaximumFrames} frames.");
    }

    private void MarkFrameMetadataChanged()
    {
        undo.Clear();
        redo.Clear();
        PruneOwnedLayers();
        revision = ++nextRevision;
        MarkEdited();
    }

    private void SyncActiveFrame()
    {
        if (frames.Count == 0) return;
        ActiveFrame.Layers = layers;
        ActiveFrame.ActiveLayer = activeLayer;
    }

    private void PruneOwnedLayers()
    {
        var retained = new HashSet<Bitmap>(frames.SelectMany(frame => frame.Layers).Select(layer => layer.Image));
        foreach (IEdit edit in undo) retained.UnionWith(edit.Images);
        foreach (PixelLayer layer in ownedLayers.ToArray())
        {
            if (retained.Contains(layer.Image)) continue;
            ownedLayers.Remove(layer);
            layer.Dispose();
            continue;
        }
        foreach (PixelLayer layer in ownedLayers)
            layer.PruneOwnedImages(retained);
    }

    public void SelectLayer(PixelLayer layer)
    {
        EnsureNoStroke();
        if (!layers.Contains(layer)) throw new ArgumentException("Layer is not in this project.", nameof(layer));
        if (activeLayer == layer) return;
        activeLayer = layer;
        SyncActiveFrame();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void SetGridSettings(ProjectGridSettings settings)
    {
        EnsureNoStroke();
        ValidateGridSettings(settings);
        if (gridSettings == settings) return;
        ProjectGridSettings previous = gridSettings;
        ChangeSettings(forward => gridSettings = forward ? settings : previous);
    }

    internal void RestoreGridSettings(ProjectGridSettings settings)
    {
        ValidateGridSettings(settings);
        gridSettings = settings;
    }

    internal void ResizeCanvas(Rectangle canvasBounds)
    {
        EnsureNoStroke();
        if (canvasBounds.Width is < 1 or > MaximumCanvasDimension ||
            canvasBounds.Height is < 1 or > MaximumCanvasDimension ||
            (long)canvasBounds.X + canvasBounds.Width is < int.MinValue or > int.MaxValue ||
            (long)canvasBounds.Y + canvasBounds.Height is < int.MinValue or > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(canvasBounds),
                $"Canvas dimensions must be between 1 and {MaximumCanvasDimension} pixels.");

        int currentWidth = Width;
        int currentHeight = Height;
        if (canvasBounds == new Rectangle(0, 0, currentWidth, currentHeight))
            return;

        long shiftedOriginX = (long)gridSettings.Origin.X - canvasBounds.X;
        long shiftedOriginY = (long)gridSettings.Origin.Y - canvasBounds.Y;
        if (shiftedOriginX < int.MinValue || shiftedOriginX > int.MaxValue ||
            shiftedOriginY < int.MinValue || shiftedOriginY > int.MaxValue)
            throw new InvalidOperationException("The canvas cannot be resized beyond the supported grid origin.");
        ProjectGridSettings resizedGrid = gridSettings with
        {
            Origin = new Point((int)shiftedOriginX, (int)shiftedOriginY)
        };
        ValidateGridSettings(resizedGrid);

        var resizedLayers = new List<CanvasResizeLayerState>();
        try
        {
            foreach (PixelLayer layer in frames.SelectMany(frame => frame.Layers).Distinct())
            {
                if (layer.Image.Width != currentWidth || layer.Image.Height != currentHeight)
                    throw new InvalidOperationException("All project layers must have the same canvas dimensions.");
                resizedLayers.Add(CreateResizedLayer(layer, canvasBounds));
            }
        }
        catch
        {
            foreach (CanvasResizeLayerState state in resizedLayers)
                state.ResizedImage.Dispose();
            throw;
        }

        long newRevision = ++nextRevision;
        var edit = new CanvasResizeEdit(this, resizedLayers.ToArray(), gridSettings, resizedGrid,
            revision, newRevision);
        edit.Apply(true);
        undo.Push(edit);
        revision = newRevision;
        DiscardRedo();
        MarkEdited();
    }

    private static CanvasResizeLayerState CreateResizedLayer(PixelLayer layer, Rectangle canvasBounds)
    {
        int width = canvasBounds.Width;
        int height = canvasBounds.Height;
        int[] resizedPixels = new int[checked(width * height)];
        var resizedOffCanvas = new Dictionary<Point, int[]>();

        void SetPixel(long originalX, long originalY, int color)
        {
            if (color == 0)
                return;
            long x = originalX - canvasBounds.X;
            long y = originalY - canvasBounds.Y;
            if (x < int.MinValue || x > int.MaxValue || y < int.MinValue || y > int.MaxValue)
                throw new InvalidOperationException("Layer pixels exceed the supported canvas coordinate range.");
            if (x >= 0 && x < width && y >= 0 && y < height)
            {
                resizedPixels[(int)y * width + (int)x] = color;
                return;
            }

            var tile = new Point((int)x >> 6, (int)y >> 6);
            if (!resizedOffCanvas.TryGetValue(tile, out int[]? tilePixels))
                resizedOffCanvas.Add(tile, tilePixels = new int[PixelLayer.TileSize * PixelLayer.TileSize]);
            tilePixels[((int)y & 63) * PixelLayer.TileSize + ((int)x & 63)] = color;
        }

        int[] originalPixels = ReadBitmapPixels(layer.Image);
        for (int y = 0; y < layer.Image.Height; y++)
            for (int x = 0; x < layer.Image.Width; x++)
                SetPixel(x, y, originalPixels[y * layer.Image.Width + x]);

        foreach (var (tile, pixels) in layer.OffCanvasTiles)
        {
            long tileLeft = (long)tile.X * PixelLayer.TileSize;
            long tileTop = (long)tile.Y * PixelLayer.TileSize;
            for (int y = 0; y < PixelLayer.TileSize; y++)
            {
                for (int x = 0; x < PixelLayer.TileSize; x++)
                {
                    int color = pixels[y * PixelLayer.TileSize + x];
                    if (color != 0)
                        SetPixel(tileLeft + x, tileTop + y, color);
                }
            }
        }

        var resizedImage = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        try
        {
            BitmapData data = resizedImage.LockBits(new Rectangle(0, 0, width, height),
                ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < height; y++)
                    Marshal.Copy(resizedPixels, y * width, IntPtr.Add(data.Scan0, y * data.Stride), width);
            }
            finally { resizedImage.UnlockBits(data); }
            return new CanvasResizeLayerState(layer, layer.Image, resizedImage,
                layer.OffCanvasTiles, resizedOffCanvas);
        }
        catch
        {
            resizedImage.Dispose();
            throw;
        }
    }

    private static void ValidateGridSettings(ProjectGridSettings settings)
    {
        if (!Enum.IsDefined(settings.Mode) || settings.TileWidth is < 1 or > 4096 ||
            settings.TileHeight is < 1 or > 4096 ||
            settings.Origin.X is < -16384 or > 16384 || settings.Origin.Y is < -16384 or > 16384 ||
            settings.HorizontalDivisions is < 1 or > 64 || settings.VerticalDivisions is < 1 or > 64 ||
            !Enum.IsDefined(settings.SnapMode) ||
            settings.Mode == ProjectGridMode.Standard && settings.SnapMode is GridSnapMode.Tile or GridSnapMode.Subdivision)
            throw new ArgumentOutOfRangeException(nameof(settings), "Grid settings are outside supported limits.");
    }

    public void AddLayer()
    {
        EnsureNoStroke();
        if (layers.Count >= MaximumLayers) throw new InvalidOperationException($"A project can have at most {MaximumLayers} layers.");
        var layer = new PixelLayer($"Layer {layers.Count + 1}", new Bitmap(Width, Height, PixelFormat.Format32bppArgb));
        InsertLayer(layer);
    }

    public void DuplicateLayer()
    {
        EnsureNoStroke();
        if (layers.Count >= MaximumLayers) throw new InvalidOperationException($"A project can have at most {MaximumLayers} layers.");
        var layer = new PixelLayer((activeLayer.Name.Length > 95 ? activeLayer.Name[..95] : activeLayer.Name) + " copy",
            activeLayer.Image.Clone(new Rectangle(0, 0, Width, Height), PixelFormat.Format32bppArgb))
        {
            Visible = activeLayer.Visible,
            Locked = activeLayer.Locked,
            Opacity = activeLayer.Opacity,
            Effects = activeLayer.Effects.ToList(),
            OffCanvasTiles = activeLayer.OffCanvasTiles
        };
        InsertLayer(layer);
    }

    internal void PasteLayer(Bitmap source, string name, bool visible, bool locked, byte opacity,
        IReadOnlyList<LayerEffect>? effects = null)
    {
        EnsureNoStroke();
        if (layers.Count >= MaximumLayers)
            throw new InvalidOperationException($"A project can have at most {MaximumLayers} layers.");
        ArgumentNullException.ThrowIfNull(source);
        IReadOnlyList<LayerEffect> copiedEffects = effects ?? [];
        ValidateLayerEffects(copiedEffects);
        var image = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
        try
        {
            using Graphics graphics = Graphics.FromImage(image);
            graphics.DrawImageUnscaled(source, 0, 0);
            var layer = new PixelLayer(name, image)
            {
                Visible = visible,
                Locked = locked,
                Opacity = opacity,
                Effects = copiedEffects.ToList()
            };
            InsertLayer(layer);
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    private void InsertLayer(PixelLayer layer)
    {
        int index = layers.IndexOf(activeLayer) + 1;
        PixelLayer previous = activeLayer;
        ownedLayers.Add(layer);
        ChangeLayer(forward =>
        {
            if (forward) { layers.Insert(index, layer); activeLayer = layer; }
            else { layers.Remove(layer); activeLayer = previous; }
        }, layer, previous);
    }

    public void DeleteLayer()
    {
        DeleteLayers([activeLayer]);
    }

    internal void DeleteLayers(IEnumerable<PixelLayer> selectedLayers)
    {
        EnsureNoStroke();
        ArgumentNullException.ThrowIfNull(selectedLayers);
        PixelLayer[] targets = selectedLayers.Distinct().ToArray();
        if (targets.Length == 0) return;
        foreach (PixelLayer layer in targets)
        {
            if (!layers.Contains(layer))
                throw new ArgumentException("A selected layer does not belong to this project.", nameof(selectedLayers));
            if (layer.Locked)
                throw new InvalidOperationException("Unlock selected layers before deleting them.");
        }

        PixelLayer[] previousLayers = layers.ToArray();
        PixelLayer previousActive = activeLayer;
        var targetSet = targets.ToHashSet();
        PixelLayer[] nextLayers = previousLayers.Where(layer => !targetSet.Contains(layer)).ToArray();
        PixelLayer nextActive = previousActive;
        if (nextLayers.Length == 0)
        {
            var replacement = new PixelLayer("Layer 1",
                new Bitmap(Width, Height, PixelFormat.Format32bppArgb));
            ownedLayers.Add(replacement);
            nextLayers = [replacement];
            nextActive = replacement;
        }
        else if (targetSet.Contains(previousActive))
        {
            int activeIndex = Array.IndexOf(previousLayers, previousActive);
            nextActive = previousLayers.Take(activeIndex).Reverse()
                .FirstOrDefault(layer => !targetSet.Contains(layer))
                ?? previousLayers.Skip(activeIndex + 1)
                    .FirstOrDefault(layer => !targetSet.Contains(layer))
                ?? nextLayers[0];
        }

        ChangeLayer(forward =>
        {
            layers.Clear();
            layers.AddRange(forward ? nextLayers : previousLayers);
            activeLayer = forward ? nextActive : previousActive;
        }, previousLayers.Concat(nextLayers).Distinct().ToArray());
    }

    public void MoveLayer(int direction)
    {
        EnsureNoStroke();
        if (direction is not (-1 or 1)) throw new ArgumentOutOfRangeException(nameof(direction));
        int newIndex = layers.IndexOf(activeLayer) + direction;
        if (newIndex < 0 || newIndex >= layers.Count) return;
        MoveLayer(activeLayer, newIndex);
    }

    public void MoveLayer(PixelLayer layer, int newIndex)
    {
        EnsureNoStroke();
        int oldIndex = layers.IndexOf(layer);
        if (oldIndex < 0) throw new ArgumentException("Layer is not in this project.", nameof(layer));
        if (newIndex < 0 || newIndex >= layers.Count)
            throw new ArgumentOutOfRangeException(nameof(newIndex));
        if (oldIndex == newIndex) return;
        ChangeLayer(forward =>
        {
            layers.Remove(layer);
            layers.Insert(forward ? newIndex : oldIndex, layer);
        }, layer);
    }

    public void RenameLayer(string name)
    {
        EnsureNoStroke();
        name = name.Trim();
        if (name.Length is < 1 or > 100) throw new ArgumentException("Layer names must be 1 to 100 characters.", nameof(name));
        PixelLayer layer = activeLayer;
        string previous = layer.Name;
        if (name == previous) return;
        ChangeLayer(forward => layer.Name = forward ? name : previous, layer);
    }

    public void SetLayerVisible(bool value)
    {
        SetLayerVisible(activeLayer, value);
    }

    public void SetLayerVisible(PixelLayer layer, bool value)
    {
        EnsureEditableLayerSettingTarget(layer);
        bool previous = layer.Visible;
        if (previous != value) ChangeLayer(forward => layer.Visible = forward ? value : previous, layer);
    }

    public void SetLayerLocked(bool value)
    {
        SetLayerLocked(activeLayer, value);
    }

    public void SetLayerLocked(PixelLayer layer, bool value)
    {
        EnsureEditableLayerSettingTarget(layer);
        bool previous = layer.Locked;
        if (previous != value) ChangeLayer(forward => layer.Locked = forward ? value : previous, layer);
    }

    private void EnsureEditableLayerSettingTarget(PixelLayer layer)
    {
        EnsureNoStroke();
        if (!layers.Contains(layer))
            throw new ArgumentException("Layer is not in this project.", nameof(layer));
    }

    public void SetLayerOpacity(byte value)
    {
        EnsureNoStroke();
        PixelLayer layer = activeLayer;
        byte previous = layer.Opacity;
        if (previous != value) ChangeLayer(forward => layer.Opacity = forward ? value : previous, layer);
    }

    internal void SetLayerEffects(PixelLayer layer, IReadOnlyList<LayerEffect> effects)
    {
        EnsureNoStroke();
        if (!layers.Contains(layer))
            throw new ArgumentException("Layer is not in this project.", nameof(layer));
        if (!ReferenceEquals(layer, activeLayer))
            throw new ArgumentException("Only the active layer can have its effects changed.", nameof(layer));
        EnsureEditable();
        ArgumentNullException.ThrowIfNull(effects);
        ValidateLayerEffects(effects);
        LayerEffect[] updated = effects.ToArray();
        LayerEffect[] previous = layer.Effects.ToArray();
        if (previous.SequenceEqual(updated))
            return;
        ChangeLayer(forward => layer.Effects = (forward ? updated : previous).ToList(), layer);
    }

    private static void ValidateLayerEffects(IReadOnlyList<LayerEffect> effects)
    {
        if (effects.Count > LayerEffect.MaximumEffects ||
            effects.Any(effect => effect is null || !effect.IsValid) ||
            effects.Select(effect => effect.Kind).Distinct().Count() != effects.Count)
            throw new ArgumentException("The layer effects are invalid.", nameof(effects));
    }

    public void MergeDown()
    {
        EnsureNoStroke();
        int index = layers.IndexOf(activeLayer);
        if (index == 0) throw new InvalidOperationException("There is no layer below the selected layer.");
        PixelLayer top = activeLayer;
        PixelLayer bottom = layers[index - 1];
        if (!top.Visible || !bottom.Visible || top.Locked || bottom.Locked)
            throw new InvalidOperationException("Both layers must be visible and unlocked to merge.");
        Dictionary<Point, int[]> mergedTiles = MergeOffCanvasTiles([bottom, top]);
        var merged = new PixelLayer(bottom.Name, Composite([bottom, top], Width, Height))
        {
            OffCanvasTiles = mergedTiles
        };
        ownedLayers.Add(merged);
        ChangeLayer(forward =>
        {
            if (forward)
            {
                layers.Remove(top);
                layers[index - 1] = merged;
                activeLayer = merged;
            }
            else
            {
                layers[index - 1] = bottom;
                layers.Insert(index, top);
                activeLayer = top;
            }
        }, top, bottom, merged);
    }

    public void MergeLayers(IEnumerable<PixelLayer> selectedLayers)
    {
        ArgumentNullException.ThrowIfNull(selectedLayers);
        EnsureNoStroke();

        PixelLayer[] requested = selectedLayers.Distinct().ToArray();
        if (requested.Length < 2)
            throw new InvalidOperationException("Select at least two layers to merge.");
        if (requested.Any(layer => !layers.Contains(layer)))
            throw new ArgumentException("All selected layers must belong to this frame.", nameof(selectedLayers));
        if (requested.Any(layer => !layer.Visible || layer.Locked))
            throw new InvalidOperationException("All selected layers must be visible and unlocked to merge.");

        PixelLayer[] ordered = requested.OrderBy(layer => layers.IndexOf(layer)).ToArray();
        int[] indexes = ordered.Select(layer => layers.IndexOf(layer)).ToArray();
        int insertionIndex = indexes[0];
        PixelLayer previousActiveLayer = activeLayer;
        var merged = new PixelLayer(ordered[0].Name, Composite(ordered, Width, Height))
        {
            OffCanvasTiles = MergeOffCanvasTiles(ordered)
        };
        ownedLayers.Add(merged);

        ChangeLayer(forward =>
        {
            if (forward)
            {
                foreach (PixelLayer layer in ordered.Reverse())
                    layers.Remove(layer);
                layers.Insert(insertionIndex, merged);
                activeLayer = merged;
            }
            else
            {
                layers.Remove(merged);
                for (int index = 0; index < ordered.Length; index++)
                    layers.Insert(indexes[index], ordered[index]);
                activeLayer = previousActiveLayer;
            }
        }, ordered.Append(merged).ToArray());
    }

    private static Dictionary<Point, int[]> MergeOffCanvasTiles(IEnumerable<PixelLayer> sourceLayers)
    {
        PixelLayer[] sources = sourceLayers.ToArray();
        var result = new Dictionary<Point, int[]>();
        foreach (Point key in sources.SelectMany(layer => layer.OffCanvasTiles.Keys).Distinct())
        {
            using var output = new Bitmap(PixelLayer.TileSize, PixelLayer.TileSize, PixelFormat.Format32bppArgb);
            using (var graphics = Graphics.FromImage(output))
            {
                foreach (PixelLayer source in sources)
                {
                    if (!source.Visible || source.Opacity == 0 ||
                        !source.OffCanvasTiles.TryGetValue(key, out int[]? pixels))
                        continue;
                    using Bitmap image = PixelLayer.CreateTileBitmap(pixels);
                    var tile = new PixelLayer(source.Name, image) { Opacity = source.Opacity };
                    DrawLayer(graphics, tile, new Rectangle(0, 0, PixelLayer.TileSize, PixelLayer.TileSize),
                        PixelLayer.TileSize, PixelLayer.TileSize);
                }
            }
            var merged = new int[PixelLayer.TileSize * PixelLayer.TileSize];
            BitmapData data = output.LockBits(new Rectangle(0, 0, PixelLayer.TileSize, PixelLayer.TileSize),
                ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < PixelLayer.TileSize; y++)
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), merged, y * PixelLayer.TileSize,
                        PixelLayer.TileSize);
            }
            finally { output.UnlockBits(data); }
            if (merged.Any(pixel => pixel != 0))
                result.Add(key, merged);
        }
        return result;
    }

    public Bitmap CreateComposite() => Composite(layers, Width, Height);

    internal Bitmap CreateComposite(PixelFrame frame)
    {
        if (!frames.Contains(frame)) throw new ArgumentException("Frame does not belong to this project.", nameof(frame));
        return Composite(frame.Layers, Width, Height);
    }

    private static Bitmap Composite(IEnumerable<PixelLayer> source, int width, int height)
    {
        PixelLayer[] visible = source.Where(layer => layer.Visible && layer.Opacity != 0).ToArray();
        if (visible.Length == 1 && visible[0].Opacity == 255)
            return visible[0].RenderedImage.Clone(new Rectangle(0, 0, width, height), PixelFormat.Format32bppArgb);
        var result = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        try
        {
            using var graphics = Graphics.FromImage(result);
            foreach (PixelLayer layer in visible)
                DrawLayer(graphics, layer, new Rectangle(0, 0, width, height), width, height);
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    internal static void DrawLayer(Graphics graphics, PixelLayer layer, RectangleF destination, int width, int height)
    {
        if (!layer.Visible || layer.Opacity == 0) return;
        GraphicsState state = graphics.Save();
        try
        {
            graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            graphics.SmoothingMode = SmoothingMode.None;
            using var attributes = new ImageAttributes();
            var matrix = new ColorMatrix { Matrix33 = layer.Opacity / 255f };
            attributes.SetColorMatrix(matrix);
            graphics.DrawImage(layer.RenderedImage,
                [new PointF(destination.Left, destination.Top), new PointF(destination.Right, destination.Top),
                    new PointF(destination.Left, destination.Bottom)],
                new RectangleF(0, 0, width, height), GraphicsUnit.Pixel, attributes);
        }
        finally
        {
            graphics.Restore(state);
        }
    }

    private void ChangeLayer(Action<bool> apply, params PixelLayer[] referencedLayers)
    {
        long newRevision = ++nextRevision;
        var edit = new LayerEdit(apply, referencedLayers, revision, newRevision);
        apply(true);
        undo.Push(edit);
        revision = newRevision;
        DiscardRedo();
        MarkEdited();
    }

    private void ChangeSettings(Action<bool> apply)
    {
        long newRevision = ++nextRevision;
        var edit = new SettingsEdit(apply, revision, newRevision);
        apply(true);
        undo.Push(edit);
        revision = newRevision;
        DiscardRedo();
        MarkEdited();
    }

    private void DiscardRedo()
    {
        if (redo.Count != 0)
        {
            redo.Clear();
            PruneOwnedLayers();
        }
        EditCommitted?.Invoke(this, EventArgs.Empty);
    }

    internal void DiscardRedoForExternalEdit() => DiscardRedo();

    private void EnsureNoStroke()
    {
        if (currentStroke is not null) throw new InvalidOperationException("Finish the current stroke first.");
    }

    private void EnsureEditable()
    {
        if (activeLayer.Locked) throw new InvalidOperationException("The selected layer is locked.");
        EnsureVisible();
    }

    private void EnsureVisible()
    {
        if (!activeLayer.Visible) throw new InvalidOperationException("The selected layer is hidden.");
    }

    private void MarkEdited()
    {
        SyncActiveFrame();
        foreach (PixelLayer layer in ownedLayers)
            layer.InvalidateEffectRenderCache();
        LastUpdated = DateTime.Now;
        HasEdits = true;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private interface IEdit
    {
        long BeforeRevision { get; }
        long AfterRevision { get; }
        IEnumerable<Bitmap> Images { get; }
        void Apply(bool forward);
    }

    private sealed record LayerEdit(Action<bool> Change, PixelLayer[] Layers, long BeforeRevision, long AfterRevision) : IEdit
    {
        public IEnumerable<Bitmap> Images => Layers.Select(layer => layer.Image);
        public void Apply(bool forward) => Change(forward);
    }

    private sealed record SettingsEdit(Action<bool> Change, long BeforeRevision, long AfterRevision) : IEdit
    {
        public IEnumerable<Bitmap> Images => [];
        public void Apply(bool forward) => Change(forward);
    }

    private sealed record CanvasResizeLayerState(PixelLayer Layer, Bitmap OriginalImage, Bitmap ResizedImage,
        Dictionary<Point, int[]> OriginalOffCanvas, Dictionary<Point, int[]> ResizedOffCanvas);

    private sealed record CanvasResizeEdit(
        PixelProject Project,
        CanvasResizeLayerState[] Layers,
        ProjectGridSettings OriginalGrid,
        ProjectGridSettings ResizedGrid,
        long BeforeRevision,
        long AfterRevision) : IEdit
    {
        public IEnumerable<Bitmap> Images =>
            Layers.SelectMany(state => new[] { state.OriginalImage, state.ResizedImage });

        public void Apply(bool forward)
        {
            foreach (CanvasResizeLayerState state in Layers)
            {
                state.Layer.ReplaceImage(forward ? state.ResizedImage : state.OriginalImage);
                state.Layer.OffCanvasTiles = forward ? state.ResizedOffCanvas : state.OriginalOffCanvas;
            }
            Project.gridSettings = forward ? ResizedGrid : OriginalGrid;
        }
    }

    private sealed record RegionEdit(Bitmap Image, Rectangle Area, int[] Before, int[] After,
        long BeforeRevision, long AfterRevision) : IEdit
    {
        public IEnumerable<Bitmap> Images => [Image];
        public void Apply(bool forward)
        {
            BitmapData data = Image.LockBits(Area, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                int[] pixels = forward ? After : Before;
                for (int y = 0; y < Area.Height; y++)
                    Marshal.Copy(pixels, y * Area.Width, IntPtr.Add(data.Scan0, y * data.Stride), Area.Width);
            }
            finally { Image.UnlockBits(data); }
        }
    }

    private sealed record LayerMoveEdit(PixelLayer Layer, Rectangle Area, int[] Before, int[] After,
        Dictionary<Point, int[]> PreviousTiles, Dictionary<Point, int[]> MovedTiles,
        long BeforeRevision, long AfterRevision) : IEdit
    {
        public IEnumerable<Bitmap> Images => [Layer.Image];
        public void Apply(bool forward)
        {
            Bitmap image = Layer.Image;
            if (!Area.IsEmpty)
            {
                BitmapData data = image.LockBits(Area, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                try
                {
                    int[] pixels = forward ? After : Before;
                    for (int y = 0; y < Area.Height; y++)
                        Marshal.Copy(pixels, y * Area.Width, IntPtr.Add(data.Scan0, y * data.Stride), Area.Width);
                }
                finally { image.UnlockBits(data); }
            }
            Layer.OffCanvasTiles = forward ? MovedTiles : PreviousTiles;
        }
    }

    private sealed record CompositeEdit(IEdit[] Edits, long BeforeRevision, long AfterRevision) : IEdit
    {
        public IEnumerable<Bitmap> Images => Edits.SelectMany(edit => edit.Images).Distinct();
        public void Apply(bool forward)
        {
            if (forward)
            {
                foreach (IEdit edit in Edits)
                    edit.Apply(true);
                return;
            }
            for (int index = Edits.Length - 1; index >= 0; index--)
                Edits[index].Apply(false);
        }
    }

    private sealed record Stroke(Bitmap Image, Dictionary<Point, int> PreviousColors, int Color, long BeforeRevision, long AfterRevision) : IEdit
    {
        public IEnumerable<Bitmap> Images => [Image];
        public void Apply(bool forward)
        {
            foreach (var (point, previous) in PreviousColors)
            {
                Image.SetPixel(point.X, point.Y, System.Drawing.Color.FromArgb(forward ? Color : previous));
            }
        }
    }

    private sealed record SmudgeEdit(
        Bitmap Image,
        Dictionary<Point, int> Before,
        Dictionary<Point, int> After,
        long BeforeRevision,
        long AfterRevision) : IEdit
    {
        public IEnumerable<Bitmap> Images => [Image];
        public void Apply(bool forward)
        {
            foreach (var (point, color) in forward ? After : Before)
                Image.SetPixel(point.X, point.Y, Color.FromArgb(color));
        }
    }

    private readonly record struct FillSpan(int Y, int X, int Length);
    private sealed record ShapeSpan(PixelSpan Span, int[] Previous);

    private sealed record ShapeEdit(Bitmap Image, List<ShapeSpan> Spans, int Replacement, long BeforeRevision, long AfterRevision) : IEdit
    {
        public IEnumerable<Bitmap> Images => [Image];
        public void Apply(bool forward)
        {
            Bitmap image = Image;
            int[] fill = new int[image.Width];
            Array.Fill(fill, Replacement);
            BitmapData data = image.LockBits(new Rectangle(0, 0, image.Width, image.Height),
                ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try
            {
                foreach (ShapeSpan change in Spans)
                {
                    IntPtr destination = IntPtr.Add(data.Scan0, change.Span.Y * data.Stride + change.Span.X * sizeof(int));
                    Marshal.Copy(forward ? fill : change.Previous, 0, destination, change.Span.Length);
                }
            }
            finally
            {
                image.UnlockBits(data);
            }
        }
    }

    private sealed record FillEdit(Bitmap Image, List<FillSpan> Spans, int Original, int Replacement, long BeforeRevision, long AfterRevision) : IEdit
    {
        public IEnumerable<Bitmap> Images => [Image];
        public void Apply(bool forward)
        {
            Bitmap image = Image;
            int[] row = new int[image.Width];
            Array.Fill(row, forward ? Replacement : Original);
            BitmapData data = image.LockBits(new Rectangle(0, 0, image.Width, image.Height),
                ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try
            {
                foreach (FillSpan span in Spans)
                {
                    IntPtr destination = IntPtr.Add(data.Scan0, span.Y * data.Stride + span.X * sizeof(int));
                    Marshal.Copy(row, 0, destination, span.Length);
                }
            }
            finally
            {
                image.UnlockBits(data);
            }
        }
    }
}
