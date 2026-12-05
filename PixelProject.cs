using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Z_Bit;

internal sealed class PixelLayer(string name, Bitmap image)
{
    internal const int TileSize = 64;
    public string Name { get; internal set; } = name;
    public Bitmap Image { get; } = image;
    internal Dictionary<Point, int[]> OffCanvasTiles { get; set; } = [];
    public bool Visible { get; internal set; } = true;
    public bool Locked { get; internal set; }
    public byte Opacity { get; internal set; } = 255;
    public override string ToString() => Name;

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
        foreach (PixelLayer layer in Layers) layer.Image.Dispose();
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
    internal const int MaximumLayers = 64;
    internal const int MaximumFrames = 1000;
    internal const int MaximumFrameDurationMilliseconds = 60000;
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

    public string Name { get; }
    public Bitmap Image => activeLayer.Image;
    public int Width => Image.Width;
    public int Height => Image.Height;
    public IReadOnlyList<PixelLayer> Layers => layers;
    public PixelLayer ActiveLayer => activeLayer;
    public IReadOnlyList<PixelFrame> Frames => frames;
    public int ActiveFrameIndex => activeFrameIndex;
    public PixelFrame ActiveFrame => frames[activeFrameIndex];
    public ProjectGridSettings GridSettings => gridSettings;
    public DateTime LastUpdated { get; private set; }
    public bool HasEdits { get; private set; }
    internal bool HasOffCanvasPixels => frames.Any(frame => frame.Layers.Any(layer => layer.OffCanvasTiles.Count != 0));
    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;
    public bool IsDirty => revision != savedRevision || hasRecoveredChanges;
    public string? FilePath { get; private set; }
    internal bool HasActiveStroke => currentStroke is not null;

    public event EventHandler? Changed;

    public void BeginStroke(Color color)
    {
        EnsureEditable();
        if (currentStroke is not null)
        {
            throw new InvalidOperationException("A stroke is already in progress.");
        }

        currentStroke = new Dictionary<Point, int>();
        strokeColor = color.ToArgb();
    }

    public void DrawLine(Point start, Point end)
    {
        if (currentStroke is null)
        {
            throw new InvalidOperationException("Start a stroke before drawing.");
        }

        bool changed = false;
        foreach (Point point in LinePixels(start, end))
        {
            if (point.X >= 0 && point.X < Width && point.Y >= 0 && point.Y < Height)
            {
                int previous = Image.GetPixel(point.X, point.Y).ToArgb();
                if (previous != strokeColor)
                {
                    currentStroke.TryAdd(point, previous);
                    Image.SetPixel(point.X, point.Y, Color.FromArgb(strokeColor));
                    changed = true;
                }
            }
        }

        if (changed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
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
        EnsureEditable();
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

    public void MoveRegion(Rectangle region, Point destination)
    {
        EnsureEditable();
        EnsureNoStroke();
        ValidateRegion(region);
        var target = new Rectangle(destination, region.Size);
        ValidateRegion(target);
        if (region.Location == destination) return;
        using Bitmap source = CopyRegion(region);
        ApplyRegion(source, target, region);
    }

    public void DeleteRegion(Rectangle region)
    {
        EnsureEditable();
        EnsureNoStroke();
        ValidateRegion(region);
        int[] before = new int[checked(region.Width * region.Height)];
        int[] after = new int[before.Length];
        bool changed;

        BitmapData data = Image.LockBits(region, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < region.Height; y++)
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), before, y * region.Width, region.Width);
            changed = before.Any(pixel => pixel != 0);
            if (changed)
            {
                for (int y = 0; y < region.Height; y++)
                    Marshal.Copy(after, y * region.Width, IntPtr.Add(data.Scan0, y * data.Stride), region.Width);
            }
        }
        finally { Image.UnlockBits(data); }

        if (!changed) return;
        long newRevision = ++nextRevision;
        undo.Push(new RegionEdit(Image, region, before, after, revision, newRevision));
        revision = newRevision;
        DiscardRedo();
        MarkEdited();
    }

    public void MoveLayerContents(Point offset)
    {
        EnsureEditable();
        EnsureNoStroke();
        if (offset == Point.Empty) return;

        PixelLayer layer = activeLayer;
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
        if (!hasPixels) return;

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
        long newRevision = ++nextRevision;
        var edit = new LayerMoveEdit(layer, area, beforeRegion, afterRegion, previousTiles, movedTiles, revision, newRevision);
        edit.Apply(true);
        undo.Push(edit);
        revision = newRevision;
        DiscardRedo();
        MarkEdited();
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
            undo.Push(new Stroke(Image, currentStroke, strokeColor, revision, newRevision));
            revision = newRevision;
            DiscardRedo();
            MarkEdited();
        }
        currentStroke = null;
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
        foreach (PixelLayer layer in ownedLayers) layer.Image.Dispose();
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
                    Opacity = layer.Opacity
                });
            }
        }
        catch
        {
            foreach (PixelLayer layer in newLayers) layer.Image.Dispose();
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
                    OffCanvasTiles = layer.OffCanvasTiles
                });
            }
        }
        catch
        {
            foreach (PixelLayer layer in clones) layer.Image.Dispose();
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
            layer.Image.Dispose();
        }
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

    private static void ValidateGridSettings(ProjectGridSettings settings)
    {
        if (!Enum.IsDefined(settings.Mode) || settings.TileWidth is < 1 or > 4096 ||
            settings.TileHeight is < 1 or > 4096 ||
            settings.Origin.X is < -8192 or > 8192 || settings.Origin.Y is < -8192 or > 8192 ||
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
            OffCanvasTiles = activeLayer.OffCanvasTiles
        };
        InsertLayer(layer);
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
        EnsureNoStroke();
        if (layers.Count == 1) throw new InvalidOperationException("The last layer cannot be deleted.");
        PixelLayer layer = activeLayer;
        if (layer.Locked) throw new InvalidOperationException("Unlock the selected layer before deleting it.");
        int index = layers.IndexOf(layer);
        PixelLayer next = layers[index == 0 ? 1 : index - 1];
        ChangeLayer(forward =>
        {
            if (forward) { layers.Remove(layer); activeLayer = next; }
            else { layers.Insert(index, layer); activeLayer = layer; }
        }, layer, next);
    }

    public void MoveLayer(int direction)
    {
        EnsureNoStroke();
        if (direction is not (-1 or 1)) throw new ArgumentOutOfRangeException(nameof(direction));
        PixelLayer layer = activeLayer;
        int oldIndex = layers.IndexOf(layer);
        int newIndex = oldIndex + direction;
        if (newIndex < 0 || newIndex >= layers.Count) return;
        ChangeLayer(forward =>
        {
            layers.Remove(layer);
            layers.Insert(forward ? newIndex : oldIndex, layer);
            activeLayer = layer;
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
        EnsureNoStroke();
        PixelLayer layer = activeLayer;
        bool previous = layer.Visible;
        if (previous != value) ChangeLayer(forward => layer.Visible = forward ? value : previous, layer);
    }

    public void SetLayerLocked(bool value)
    {
        EnsureNoStroke();
        PixelLayer layer = activeLayer;
        bool previous = layer.Locked;
        if (previous != value) ChangeLayer(forward => layer.Locked = forward ? value : previous, layer);
    }

    public void SetLayerOpacity(byte value)
    {
        EnsureNoStroke();
        PixelLayer layer = activeLayer;
        byte previous = layer.Opacity;
        if (previous != value) ChangeLayer(forward => layer.Opacity = forward ? value : previous, layer);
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
        Dictionary<Point, int[]> mergedTiles = MergeOffCanvasTiles(bottom, top);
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

    private static Dictionary<Point, int[]> MergeOffCanvasTiles(PixelLayer bottom, PixelLayer top)
    {
        var result = new Dictionary<Point, int[]>();
        foreach (Point key in bottom.OffCanvasTiles.Keys.Union(top.OffCanvasTiles.Keys))
        {
            using var output = new Bitmap(PixelLayer.TileSize, PixelLayer.TileSize, PixelFormat.Format32bppArgb);
            using (var graphics = Graphics.FromImage(output))
            {
                foreach (PixelLayer source in new[] { bottom, top })
                {
                    if (source.Opacity == 0 || !source.OffCanvasTiles.TryGetValue(key, out int[]? pixels))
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
            return visible[0].Image.Clone(new Rectangle(0, 0, width, height), PixelFormat.Format32bppArgb);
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
        using var attributes = new ImageAttributes();
        var matrix = new ColorMatrix { Matrix33 = layer.Opacity / 255f };
        attributes.SetColorMatrix(matrix);
        graphics.DrawImage(layer.Image,
            [new PointF(destination.Left, destination.Top), new PointF(destination.Right, destination.Top), new PointF(destination.Left, destination.Bottom)],
            new RectangleF(0, 0, width, height), GraphicsUnit.Pixel, attributes);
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
        if (redo.Count == 0) return;
        redo.Clear();
        PruneOwnedLayers();
    }

    private void EnsureNoStroke()
    {
        if (currentStroke is not null) throw new InvalidOperationException("Finish the current stroke first.");
    }

    private void EnsureEditable()
    {
        if (activeLayer.Locked) throw new InvalidOperationException("The selected layer is locked.");
        if (!activeLayer.Visible) throw new InvalidOperationException("The selected layer is hidden.");
    }

    private void MarkEdited()
    {
        SyncActiveFrame();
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
