using System.Text.Json;

namespace Zainypix;

internal sealed record UserPalette(string Name, List<Color> Colors);

internal sealed record PaletteState(List<UserPalette> Palettes, string ActivePaletteName);

internal sealed class PaletteStore(string path)
{
    internal const int MaximumColors = 32;
    internal const int MaximumPalettes = 32;
    internal const int MaximumNameLength = 40;
    private const int CurrentVersion = 2;
    private const long MaximumFileLength = 32768;

    public PaletteState? Load()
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
                throw new InvalidDataException("The saved palettes exceed the supported size.");
            PaletteData data = JsonSerializer.Deserialize<PaletteData>(stream)
                ?? throw new InvalidDataException("The saved palettes are empty or invalid.");
            if (data.Version == 1)
            {
                int[] legacyColors = data.Colors
                    ?? throw new InvalidDataException("The saved palette is invalid.");
                ValidateColors(legacyColors);
                return new PaletteState([new UserPalette("Custom",
                    legacyColors.Select(Color.FromArgb).ToList())], "Custom");
            }
            if (data.Version != CurrentVersion || data.Palettes is null ||
                data.Palettes.Length is < 1 or > MaximumPalettes ||
                string.IsNullOrWhiteSpace(data.ActivePaletteName))
            {
                throw new InvalidDataException("The saved palettes have an unsupported or invalid format.");
            }

            var palettes = new List<UserPalette>(data.Palettes.Length);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (PaletteEntry entry in data.Palettes)
            {
                if (entry is null || string.IsNullOrWhiteSpace(entry.Name) ||
                    entry.Name.Length > MaximumNameLength || entry.Colors is null ||
                    !names.Add(entry.Name))
                {
                    throw new InvalidDataException("A saved palette has an invalid name or color list.");
                }
                ValidateColors(entry.Colors);
                palettes.Add(new UserPalette(entry.Name, entry.Colors.Select(Color.FromArgb).ToList()));
            }
            if (!names.Contains(data.ActivePaletteName))
                throw new InvalidDataException("The selected palette does not exist.");
            return new PaletteState(palettes, data.ActivePaletteName);
        }
    }

    public void Save(IReadOnlyCollection<UserPalette> palettes, string activePaletteName)
    {
        if (palettes.Count is < 1 or > MaximumPalettes ||
            string.IsNullOrWhiteSpace(activePaletteName))
        {
            throw new InvalidDataException("The palette collection has an invalid size or selection.");
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<PaletteEntry>(palettes.Count);
        foreach (UserPalette palette in palettes)
        {
            if (string.IsNullOrWhiteSpace(palette.Name) ||
                palette.Name.Length > MaximumNameLength || !names.Add(palette.Name))
            {
                throw new InvalidDataException("Palette names must be unique and within the supported length.");
            }
            int[] colors = palette.Colors.Select(color => color.ToArgb()).ToArray();
            ValidateColors(colors);
            entries.Add(new PaletteEntry(palette.Name, colors));
        }
        if (!names.Contains(activePaletteName))
            throw new InvalidDataException("The selected palette does not exist.");

        string fullPath = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(fullPath)
            ?? throw new IOException("The palette file has no directory.");
        Directory.CreateDirectory(directory);
        AtomicFile.Write(fullPath, File.Exists(fullPath), stream =>
            JsonSerializer.Serialize(stream, new PaletteData(CurrentVersion, null, entries.ToArray(),
                activePaletteName)));
    }

    private static void ValidateColors(int[] colors)
    {
        if (colors.Length > MaximumColors || colors.Distinct().Count() != colors.Length)
            throw new InvalidDataException("A palette contains too many colors or duplicate entries.");
    }

    private sealed record PaletteData(int Version, int[]? Colors, PaletteEntry[]? Palettes,
        string? ActivePaletteName);
    private sealed record PaletteEntry(string Name, int[]? Colors);
}
