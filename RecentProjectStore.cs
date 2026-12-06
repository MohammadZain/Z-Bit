using System.Buffers.Binary;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Json;

namespace Zainypix;

internal sealed record RecentProjectEntry(
    string Path, string Name, int Width, int Height, DateTime LastEdited, DateTime LastSaved, string Thumbnail);

internal sealed class RecentProjectStore(string path)
{
    public List<RecentProjectEntry> Load()
    {
        FileStream stream;
        try
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (FileNotFoundException)
        {
            return [];
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }

        using (stream)
        {
            var data = JsonSerializer.Deserialize<StoreData>(stream)
                ?? throw new InvalidDataException("The recent-project list is empty or invalid.");
            if (data.Version != 1 || data.Projects is null)
            {
                throw new InvalidDataException("The recent-project list has an unsupported format.");
            }
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (RecentProjectEntry entry in data.Projects)
            {
                if (entry is null || string.IsNullOrWhiteSpace(entry.Path) || !System.IO.Path.IsPathFullyQualified(entry.Path) ||
                    string.IsNullOrWhiteSpace(entry.Name) || entry.Name.Length > 100 ||
                    entry.Width is < 1 or > 4096 || entry.Height is < 1 or > 4096 ||
                    string.IsNullOrWhiteSpace(entry.Thumbnail) || entry.Thumbnail.Length > 131072 ||
                    !paths.Add(entry.Path))
                {
                    throw new InvalidDataException("The recent-project list contains an invalid entry.");
                }
                byte[] thumbnail = Convert.FromBase64String(entry.Thumbnail);
                byte[] signature = [137, 80, 78, 71, 13, 10, 26, 10];
                if (thumbnail.Length < 24 || !thumbnail.AsSpan(0, 8).SequenceEqual(signature) ||
                    !thumbnail.AsSpan(12, 4).SequenceEqual("IHDR"u8) ||
                    BinaryPrimitives.ReadUInt32BigEndian(thumbnail.AsSpan(16, 4)) is 0 or > 96 ||
                    BinaryPrimitives.ReadUInt32BigEndian(thumbnail.AsSpan(20, 4)) is 0 or > 72)
                {
                    throw new InvalidDataException("A recent-project thumbnail has an invalid PNG header.");
                }
                using var thumbnailStream = new MemoryStream(thumbnail);
                try
                {
                    using var image = Image.FromStream(thumbnailStream, true, true);
                    if (image.RawFormat.Guid != ImageFormat.Png.Guid || image.Width > 96 || image.Height > 72)
                    {
                        throw new InvalidDataException("A recent-project thumbnail is invalid.");
                    }
                }
                catch (OutOfMemoryException exception)
                {
                    throw new InvalidDataException("A recent-project thumbnail could not be decoded.", exception);
                }
            }
            return data.Projects;
        }
    }

    public void Save(IReadOnlyCollection<RecentProjectEntry> projects)
    {
        string fullPath = System.IO.Path.GetFullPath(path);
        string directory = System.IO.Path.GetDirectoryName(fullPath)
            ?? throw new IOException("The recent-project list has no directory.");
        Directory.CreateDirectory(directory);
        AtomicFile.Write(fullPath, File.Exists(fullPath), stream =>
            JsonSerializer.Serialize(stream, new StoreData(1, projects.ToList())));
    }

    public static RecentProjectEntry CreateEntry(PixelProject project)
    {
        if (project.FilePath is null)
        {
            throw new InvalidOperationException("An unsaved project cannot be added to persistent recents.");
        }
        float scale = Math.Min(88f / project.Width, 64f / project.Height);
        int width = Math.Max(1, (int)Math.Round(project.Width * scale));
        int height = Math.Max(1, (int)Math.Round(project.Height * scale));
        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var composite = project.CreateComposite();
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            graphics.DrawImage(composite, new Rectangle(0, 0, width, height),
                0, 0, project.Width, project.Height, GraphicsUnit.Pixel);
        }
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return new RecentProjectEntry(project.FilePath, project.Name, project.Width, project.Height,
            project.LastUpdated, File.GetLastWriteTime(project.FilePath), Convert.ToBase64String(stream.ToArray()));
    }

    private sealed record StoreData(int Version, List<RecentProjectEntry> Projects);
}
