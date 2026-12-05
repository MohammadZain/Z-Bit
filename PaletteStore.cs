using System.Text.Json;

namespace Z_Bit;

internal sealed class PaletteStore(string path)
{
    internal const int MaximumColors = 32;
    private const int CurrentVersion = 1;
    private const long MaximumFileLength = 4096;

    public List<Color>? Load()
    {
        FileStream stream;
        try
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }

        using (stream)
        {
            if (stream.Length > MaximumFileLength)
                throw new InvalidDataException("The saved palette exceeds the supported size.");
            PaletteData data = JsonSerializer.Deserialize<PaletteData>(stream)
                ?? throw new InvalidDataException("The saved palette is empty or invalid.");
            if (data.Version != CurrentVersion || data.Colors is null ||
                data.Colors.Length > MaximumColors || data.Colors.Distinct().Count() != data.Colors.Length)
            {
                throw new InvalidDataException("The saved palette has an unsupported or invalid format.");
            }
            return data.Colors.Select(value => Color.FromArgb(value)).ToList();
        }
    }

    public void Save(IReadOnlyCollection<Color> colors)
    {
        int[] values = colors.Select(color => color.ToArgb()).ToArray();
        if (values.Length > MaximumColors || values.Distinct().Count() != values.Length)
            throw new InvalidDataException("The palette contains too many colors or duplicate entries.");
        string fullPath = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(fullPath)
            ?? throw new IOException("The palette file has no directory.");
        Directory.CreateDirectory(directory);
        AtomicFile.Write(fullPath, File.Exists(fullPath), stream =>
            JsonSerializer.Serialize(stream, new PaletteData(CurrentVersion, values)));
    }

    private sealed record PaletteData(int Version, int[] Colors);
}
