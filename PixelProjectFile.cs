using System.Drawing.Imaging;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Zainypix;

internal static partial class PixelProjectFile
{
    private const int CurrentVersion = 7;
    private const long MaximumMetadataLength = 16 * 1024 * 1024;
    private const int MaximumDimension = PixelProject.MaximumCanvasDimension;
    internal const int MaximumExportDimension = 8192;
    private static readonly HashSet<string> ReservedWindowsFileNames = new(
        ["CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "COM¹", "COM²", "COM³",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
            "LPT¹", "LPT²", "LPT³", "CONIN$", "CONOUT$"],
        StringComparer.OrdinalIgnoreCase);

    public static void Save(PixelProject project, string path, bool overwriteExisting)
    {
        string fullPath = Path.GetFullPath(path);
        AtomicFile.Write(fullPath, overwriteExisting, stream => WriteProjectArchive(project, stream));
        project.MarkSaved(fullPath);
    }

    internal static void SaveRecoverySnapshot(PixelProject project, string path, bool overwriteExisting)
    {
        string fullPath = Path.GetFullPath(path);
        AtomicFile.Write(fullPath, overwriteExisting, stream => WriteProjectArchive(project, stream));
    }

    private static void WriteProjectArchive(PixelProject project, Stream stream)
    {
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
        var manifest = new Manifest(CurrentVersion, project.Name, project.Width, project.Height,
            null,
            null,
            new GridMetadata(project.GridSettings.Mode.ToString(), project.GridSettings.TileWidth,
                project.GridSettings.TileHeight, project.GridSettings.Origin.X, project.GridSettings.Origin.Y,
                project.GridSettings.Visible, project.GridSettings.HighlightOrigin, project.GridSettings.ColorArgb,
                project.GridSettings.SubdivisionColorArgb,
                project.GridSettings.HorizontalDivisions, project.GridSettings.VerticalDivisions,
                project.GridSettings.ShowSubdivisions, project.GridSettings.SnapMode.ToString()),
            project.Frames.Select(frame => new FrameMetadata(frame.Name, frame.DurationMilliseconds,
                frame.Layers.Select(layer => new LayerMetadata(layer.Name, layer.Visible, layer.Locked,
                    layer.Opacity, layer.Effects.ToList())).ToList(),
                frame.Layers.IndexOf(frame.ActiveLayer))).ToList(),
            project.ActiveFrameIndex);
        using (Stream metadata = archive.CreateEntry("manifest.json").Open())
        {
            JsonSerializer.Serialize(metadata, manifest);
        }
        for (int frameIndex = 0; frameIndex < project.Frames.Count; frameIndex++)
        {
            IReadOnlyList<PixelLayer> frameLayers = project.Frames[frameIndex].Layers;
            for (int layerIndex = 0; layerIndex < frameLayers.Count; layerIndex++)
            {
                using Stream artwork = archive.CreateEntry($"frames/{frameIndex}/layers/{layerIndex}.png").Open();
                frameLayers[layerIndex].Image.Save(artwork, ImageFormat.Png);
            }
        }
    }

    public static void ExportPng(PixelProject project, string path, bool overwriteExisting, int scale = 1, Color? background = null)
    {
        using Bitmap composite = project.CreateComposite();
        ExportCompositePng(composite, path, overwriteExisting, scale, background);
    }

    public static void ExportFramePng(PixelProject project, PixelFrame frame, string path, bool overwriteExisting,
        int scale = 1, Color? background = null)
    {
        using Bitmap composite = project.CreateComposite(frame);
        ExportCompositePng(composite, path, overwriteExisting, scale, background);
    }

    internal static string GetSafeFrameFileName(string? frameName, int frameNumber)
    {
        if (frameNumber < 1)
            throw new ArgumentOutOfRangeException(nameof(frameNumber));
        string fallback = $"Frame {frameNumber:000}";
        string name = string.IsNullOrWhiteSpace(frameName) ? fallback : frameName;
        var invalidCharacters = Path.GetInvalidFileNameChars().ToHashSet();
        string safeName = new string(name.Select(character => invalidCharacters.Contains(character) ? '_' : character).ToArray())
            .TrimEnd(' ', '.');
        if (safeName.Length == 0)
            safeName = fallback;
        string deviceName = safeName.Split('.')[0].TrimEnd(' ', '.');
        if (ReservedWindowsFileNames.Contains(deviceName))
        {
            int extensionStart = safeName.IndexOf('.');
            safeName = extensionStart < 0
                ? safeName + "_"
                : safeName.Insert(extensionStart, "_");
        }
        return safeName;
    }

    private static void ExportCompositePng(Bitmap composite, string path, bool overwriteExisting,
        int scale, Color? background)
    {
        using Bitmap output = CreateScaledComposite(composite, scale, background);
        AtomicFile.Write(path, overwriteExisting, stream => output.Save(stream, ImageFormat.Png));
    }

    private static Bitmap CreateScaledComposite(Bitmap composite, int scale, Color? background)
    {
        if (scale < 1 || scale > MaximumExportDimension / composite.Width ||
            scale > MaximumExportDimension / composite.Height)
            throw new ArgumentOutOfRangeException(nameof(scale), $"Export dimensions must not exceed {MaximumExportDimension} pixels.");
        if (background is Color color && color.A != 255)
            throw new ArgumentException("The export background must be opaque.", nameof(background));
        if (scale == 1 && background is null)
            return new Bitmap(composite);

        int width = composite.Width * scale;
        int height = composite.Height * scale;
        var output = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        try
        {
            BitmapData source = composite.LockBits(new Rectangle(0, 0, composite.Width, composite.Height),
                ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                BitmapData target = output.LockBits(new Rectangle(0, 0, width, height),
                    ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                try
                {
                    var sourceRow = new int[composite.Width];
                    var targetRow = new int[width];
                    for (int y = 0; y < composite.Height; y++)
                    {
                        Marshal.Copy(IntPtr.Add(source.Scan0, y * source.Stride), sourceRow, 0, composite.Width);
                        for (int x = 0; x < composite.Width; x++)
                        {
                            int pixel = sourceRow[x];
                            if (background is Color bg)
                            {
                                int alpha = (int)((uint)pixel >> 24);
                                int Blend(int channel, int backdrop) => (channel * alpha + backdrop * (255 - alpha) + 127) / 255;
                                pixel = Color.FromArgb(255, Blend((pixel >> 16) & 255, bg.R),
                                    Blend((pixel >> 8) & 255, bg.G), Blend(pixel & 255, bg.B)).ToArgb();
                            }
                            Array.Fill(targetRow, pixel, x * scale, scale);
                        }
                        for (int row = 0; row < scale; row++)
                            Marshal.Copy(targetRow, 0, IntPtr.Add(target.Scan0, (y * scale + row) * target.Stride), width);
                    }
                }
                finally { output.UnlockBits(target); }
            }
            finally { composite.UnlockBits(source); }
            return output;
        }
        catch
        {
            output.Dispose();
            throw;
        }
    }

    public static PixelProject Load(string path)
    {
        string fullPath = Path.GetFullPath(path);
        using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        ZipArchiveEntry metadata = GetRequiredEntry(archive, "manifest.json");
        if (metadata.Length > MaximumMetadataLength)
        {
            throw new InvalidDataException("The project metadata is too large.");
        }
        Manifest? manifest;
        using (Stream metadataStream = metadata.Open())
        {
            manifest = JsonSerializer.Deserialize<Manifest>(metadataStream);
        }
        if (manifest is null || manifest.Version is < 1 or > CurrentVersion)
        {
            throw new InvalidDataException("The project format version is not supported.");
        }
        if (string.IsNullOrWhiteSpace(manifest.Name) || manifest.Name.Length > 100 ||
            manifest.Width < 1 || manifest.Height < 1 ||
            manifest.Width > MaximumDimension || manifest.Height > MaximumDimension)
        {
            throw new InvalidDataException("The project metadata is invalid.");
        }

        Bitmap LoadLayer(string entry)
        {
            using Stream artworkStream = GetRequiredEntry(archive, entry).Open();
            using var image = Image.FromStream(artworkStream, true, true);
            if (image is not Bitmap bitmap || image.RawFormat.Guid != ImageFormat.Png.Guid ||
                image.Width != manifest.Width || image.Height != manifest.Height)
                throw new InvalidDataException("The project artwork does not match its metadata.");
            return bitmap.Clone(new Rectangle(0, 0, manifest.Width, manifest.Height), PixelFormat.Format32bppArgb);
        }

        PixelProject project;
        if (manifest.Version == 1)
        {
            project = new PixelProject(manifest.Name, LoadLayer("artwork.png"));
        }
        else if (manifest.Version >= 6)
        {
            if (manifest.Frames is null || manifest.Frames.Count is < 1 or > PixelProject.MaximumFrames ||
                manifest.ActiveFrame is null || manifest.ActiveFrame < 0 || manifest.ActiveFrame >= manifest.Frames.Count)
                throw new InvalidDataException("The project's frame list is invalid.");
            var frames = new List<PixelFrame>();
            try
            {
                for (int frameIndex = 0; frameIndex < manifest.Frames.Count; frameIndex++)
                {
                    FrameMetadata metadataFrame = manifest.Frames[frameIndex];
                    if (metadataFrame is null || string.IsNullOrWhiteSpace(metadataFrame.Name) ||
                        metadataFrame.Name.Length > 100 || metadataFrame.DurationMilliseconds is < 1 or > PixelProject.MaximumFrameDurationMilliseconds ||
                        metadataFrame.Layers is null || metadataFrame.Layers.Count is < 1 or > PixelProject.MaximumLayers ||
                        metadataFrame.ActiveLayer is < 0 || metadataFrame.ActiveLayer >= metadataFrame.Layers.Count)
                        throw new InvalidDataException("A frame's metadata is invalid.");
                    var layers = new List<PixelLayer>();
                    try
                    {
                        for (int layerIndex = 0; layerIndex < metadataFrame.Layers.Count; layerIndex++)
                        {
                            LayerMetadata metadataLayer = metadataFrame.Layers[layerIndex];
                            if (metadataLayer is null || string.IsNullOrWhiteSpace(metadataLayer.Name) ||
                                metadataLayer.Name.Length > 100 || metadataLayer.Visible is null ||
                                metadataLayer.Locked is null || metadataLayer.Opacity is null or < 0 or > 255)
                                throw new InvalidDataException("A layer's metadata is invalid.");
                            List<LayerEffect> effects = ReadLayerEffects(metadataLayer, manifest.Version);
                            var layer = new PixelLayer(metadataLayer.Name,
                                LoadLayer($"frames/{frameIndex}/layers/{layerIndex}.png"))
                            {
                                Visible = metadataLayer.Visible.Value,
                                Locked = metadataLayer.Locked.Value,
                                Opacity = (byte)metadataLayer.Opacity.Value,
                                Effects = effects
                            };
                            layers.Add(layer);
                        }
                    }
                    catch
                    {
                        foreach (PixelLayer layer in layers) layer.Dispose();
                        throw;
                    }
                    frames.Add(new PixelFrame(metadataFrame.Name, layers,
                        layers[metadataFrame.ActiveLayer], metadataFrame.DurationMilliseconds));
                }
                project = PixelProject.FromFrames(manifest.Name, frames, manifest.ActiveFrame.Value);
            }
            catch
            {
                foreach (PixelFrame frame in frames)
                    foreach (PixelLayer layer in frame.Layers)
                        layer.Dispose();
                throw;
            }
        }
        else
        {
            if (manifest.Layers is null || manifest.Layers.Count is < 1 or > PixelProject.MaximumLayers ||
                manifest.ActiveLayer is null || manifest.ActiveLayer < 0 || manifest.ActiveLayer >= manifest.Layers.Count)
                throw new InvalidDataException("The project's layer list is invalid.");
            var layers = new List<PixelLayer>();
            try
            {
                for (int i = 0; i < manifest.Layers.Count; i++)
                {
                    LayerMetadata metadataLayer = manifest.Layers[i];
                    if (metadataLayer is null || string.IsNullOrWhiteSpace(metadataLayer.Name) || metadataLayer.Name.Length > 100 ||
                        metadataLayer.Visible is null || metadataLayer.Locked is null || metadataLayer.Opacity is null or < 0 or > 255)
                        throw new InvalidDataException("A layer's metadata is invalid.");
                    List<LayerEffect> effects = ReadLayerEffects(metadataLayer, manifest.Version);
                    var layer = new PixelLayer(metadataLayer.Name, LoadLayer($"layers/{i}.png"))
                    {
                        Visible = metadataLayer.Visible.Value,
                        Locked = metadataLayer.Locked.Value,
                        Opacity = (byte)metadataLayer.Opacity.Value,
                        Effects = effects
                    };
                    layers.Add(layer);
                }
                project = PixelProject.FromLayers(manifest.Name, layers, manifest.ActiveLayer.Value);
            }
            catch
            {
                foreach (PixelLayer layer in layers) layer.Dispose();
                throw;
            }
        }
        try
        {
            if (manifest.Version >= 3)
            {
                GridMetadata grid = manifest.Grid ?? throw new InvalidDataException("The project grid settings are missing.");
                if (!Enum.TryParse(grid.Mode, out ProjectGridMode mode) || !Enum.IsDefined(mode))
                    throw new InvalidDataException("The project grid mode is invalid.");
                int horizontalDivisions = manifest.Version >= 4 ? grid.HorizontalDivisions : 1;
                int verticalDivisions = manifest.Version >= 4 ? grid.VerticalDivisions : 1;
                bool showSubdivisions = manifest.Version >= 4 && grid.ShowSubdivisions;
                GridSnapMode snapMode = GridSnapMode.Off;
                if (manifest.Version >= 4 &&
                    (!Enum.TryParse(grid.SnapMode, out snapMode) || !Enum.IsDefined(snapMode)))
                    throw new InvalidDataException("The project snap mode is invalid.");
                int subdivisionColorArgb;
                if (manifest.Version >= 5)
                    subdivisionColorArgb = grid.SubdivisionColorArgb ??
                        throw new InvalidDataException("The subdivision grid color is missing.");
                else
                {
                    Color legacyGridColor = Color.FromArgb(grid.ColorArgb);
                    subdivisionColorArgb = Color.FromArgb(legacyGridColor.A / 2,
                        legacyGridColor.R, legacyGridColor.G, legacyGridColor.B).ToArgb();
                }
                project.RestoreGridSettings(new ProjectGridSettings(mode, grid.TileWidth, grid.TileHeight,
                    new Point(grid.OriginX, grid.OriginY), grid.Visible, grid.HighlightOrigin, grid.ColorArgb,
                    subdivisionColorArgb, horizontalDivisions, verticalDivisions, showSubdivisions, snapMode));
            }
            project.MarkSaved(fullPath);
            return project;
        }
        catch (ArgumentOutOfRangeException exception)
        {
            project.Dispose();
            throw new InvalidDataException("The project grid settings are invalid.", exception);
        }
        catch
        {
            project.Dispose();
            throw;
        }
    }

    private static ZipArchiveEntry GetRequiredEntry(ZipArchive archive, string name)
    {
        var entries = archive.Entries.Where(entry => entry.FullName == name).ToArray();
        if (entries.Length != 1)
        {
            throw new InvalidDataException($"The project must contain exactly one {name} entry.");
        }
        return entries[0];
    }

    private static List<LayerEffect> ReadLayerEffects(LayerMetadata metadataLayer, int version)
    {
        List<LayerEffect> effects = version >= 7 ? metadataLayer.Effects ?? [] : [];
        if (effects.Count > LayerEffect.MaximumEffects ||
            effects.Any(effect => effect is null || !effect.IsValid) ||
            effects.Select(effect => effect.Kind).Distinct().Count() != effects.Count)
            throw new InvalidDataException("A layer's effects are invalid.");
        return effects;
    }

    private sealed record Manifest(int Version, string Name, int Width, int Height,
        List<LayerMetadata>? Layers = null, int? ActiveLayer = null, GridMetadata? Grid = null,
        List<FrameMetadata>? Frames = null, int? ActiveFrame = null);
    private sealed record LayerMetadata(string Name, bool? Visible, bool? Locked, int? Opacity,
        List<LayerEffect>? Effects = null);
    private sealed record GridMetadata(string Mode, int TileWidth, int TileHeight, int OriginX, int OriginY,
        bool Visible, bool HighlightOrigin, int ColorArgb, int? SubdivisionColorArgb, int HorizontalDivisions,
        int VerticalDivisions, bool ShowSubdivisions, string SnapMode);
    private sealed record FrameMetadata(string Name, int DurationMilliseconds, List<LayerMetadata>? Layers, int ActiveLayer);
}
