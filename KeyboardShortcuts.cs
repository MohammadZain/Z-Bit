using System.Text.Json;

namespace Zainypix;

internal enum ShortcutContext
{
    Global,
    Canvas,
    Timeline
}

internal sealed record ShortcutCommandDefinition(
    string Id,
    string Category,
    string Name,
    ShortcutContext Context,
    KeyboardShortcutBinding? DefaultBinding);

internal readonly record struct KeyboardShortcutBinding(Keys Key, Keys Modifiers)
{
    internal Keys KeyData => Key | Modifiers;

    internal string DisplayText
    {
        get
        {
            var parts = new List<string>();
            if ((Modifiers & Keys.Control) != 0) parts.Add("Ctrl");
            if ((Modifiers & Keys.Shift) != 0) parts.Add("Shift");
            if ((Modifiers & Keys.Alt) != 0) parts.Add("Alt");
            parts.Add(Key switch
            {
                Keys.Oemplus => "+",
                Keys.OemMinus => "-",
                Keys.Oemcomma => ",",
                Keys.OemPeriod => ".",
                Keys.OemQuestion => "/",
                Keys.OemSemicolon => ";",
                Keys.OemQuotes => "'",
                Keys.OemOpenBrackets => "[",
                Keys.OemCloseBrackets => "]",
                Keys.OemPipe => "\\",
                Keys.Oemtilde => "`",
                Keys.Space => "Space",
                Keys.Return => "Enter",
                Keys.Prior => "Page Up",
                Keys.Next => "Page Down",
                _ => Key.ToString()
            });
            return string.Join(" + ", parts);
        }
    }

    internal string[] ToTokens()
    {
        var tokens = new List<string>();
        if ((Modifiers & Keys.Control) != 0) tokens.Add("Ctrl");
        if ((Modifiers & Keys.Shift) != 0) tokens.Add("Shift");
        if ((Modifiers & Keys.Alt) != 0) tokens.Add("Alt");
        tokens.Add(Key switch
        {
            Keys.Oemplus => "+",
            Keys.OemMinus => "-",
            Keys.Oemcomma => ",",
            Keys.OemPeriod => ".",
            Keys.OemQuestion => "/",
            Keys.OemSemicolon => ";",
            Keys.OemQuotes => "'",
            Keys.OemOpenBrackets => "[",
            Keys.OemCloseBrackets => "]",
            Keys.OemPipe => "\\",
            Keys.Oemtilde => "`",
            _ => Key.ToString()
        });
        return tokens.ToArray();
    }

    internal static bool TryCreate(Keys keyData, out KeyboardShortcutBinding binding, out string error)
    {
        Keys key = keyData & Keys.KeyCode;
        Keys modifiers = keyData & Keys.Modifiers;
        if ((keyData & ~(Keys.KeyCode | Keys.Modifiers)) != 0 ||
            (modifiers & ~(Keys.Control | Keys.Shift | Keys.Alt)) != 0)
        {
            binding = default;
            error = "This key combination contains unsupported modifier keys.";
            return false;
        }
        if (key == Keys.None || IsModifierKey(key))
        {
            binding = default;
            error = "Press a non-modifier key to complete the shortcut.";
            return false;
        }
        if (!Enum.IsDefined(key))
        {
            binding = default;
            error = "This key is not supported.";
            return false;
        }
        if (IsReserved(key, modifiers))
        {
            binding = default;
            error = "This key combination is reserved by the operating system.";
            return false;
        }

        binding = new KeyboardShortcutBinding(key, modifiers);
        error = "";
        return true;
    }

    internal static bool TryParseTokens(
        IReadOnlyList<string> tokens, out KeyboardShortcutBinding binding, out string error)
    {
        Keys modifiers = Keys.None;
        Keys key = Keys.None;
        foreach (string token in tokens)
        {
            switch (token)
            {
                case "Ctrl":
                    if ((modifiers & Keys.Control) != 0) return Invalid(out binding, out error);
                    modifiers |= Keys.Control;
                    continue;
                case "Shift":
                    if ((modifiers & Keys.Shift) != 0) return Invalid(out binding, out error);
                    modifiers |= Keys.Shift;
                    continue;
                case "Alt":
                    if ((modifiers & Keys.Alt) != 0) return Invalid(out binding, out error);
                    modifiers |= Keys.Alt;
                    continue;
                case "Command":
                case "Win":
                    binding = default;
                    error = "Command-key shortcuts are not supported on this platform.";
                    return false;
            }

            if (key != Keys.None || !TryParseKey(token, out key))
                return Invalid(out binding, out error);
        }

        if (key == Keys.None)
            return Invalid(out binding, out error);
        return TryCreate(key | modifiers, out binding, out error);

        static bool Invalid(out KeyboardShortcutBinding invalid, out string message)
        {
            invalid = default;
            message = "A shortcut must contain exactly one supported key and valid modifiers.";
            return false;
        }
    }

    private static bool TryParseKey(string token, out Keys key)
    {
        key = token switch
        {
            "+" => Keys.Oemplus,
            "-" => Keys.OemMinus,
            "," => Keys.Oemcomma,
            "." => Keys.OemPeriod,
            "/" => Keys.OemQuestion,
            ";" => Keys.OemSemicolon,
            "'" => Keys.OemQuotes,
            "[" => Keys.OemOpenBrackets,
            "]" => Keys.OemCloseBrackets,
            "\\" => Keys.OemPipe,
            "`" => Keys.Oemtilde,
            _ => Keys.None
        };
        return key != Keys.None || Enum.TryParse(token, ignoreCase: false, out key);
    }

    private static bool IsModifierKey(Keys key) => key is
        Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LControlKey or Keys.RControlKey or
        Keys.LShiftKey or Keys.RShiftKey or Keys.LMenu or Keys.RMenu or Keys.LWin or Keys.RWin;

    private static bool IsReserved(Keys key, Keys modifiers) =>
        modifiers == Keys.None && (key is Keys.Tab or Keys.Escape or Keys.Space) ||
        (modifiers & Keys.Alt) != 0 && (key is Keys.F4 or Keys.Tab or Keys.Space) ||
        (modifiers & (Keys.Control | Keys.Alt)) == (Keys.Control | Keys.Alt) && key == Keys.Delete ||
        (modifiers & Keys.Control) != 0 && key == Keys.Escape;
}

internal static class ShortcutCommandRegistry
{
    private static KeyboardShortcutBinding Binding(Keys key, Keys modifiers = Keys.None) =>
        new(key, modifiers);

    internal static IReadOnlyList<ShortcutCommandDefinition> Commands { get; } =
    [
        new("file.new", "File", "New Project", ShortcutContext.Global, Binding(Keys.N, Keys.Control)),
        new("file.open", "File", "Open Project", ShortcutContext.Global, Binding(Keys.O, Keys.Control)),
        new("file.save", "File", "Save Project", ShortcutContext.Global, Binding(Keys.S, Keys.Control)),
        new("file.saveAs", "File", "Save Project As", ShortcutContext.Global, Binding(Keys.S, Keys.Control | Keys.Shift)),
        new("file.close", "File", "Close Project", ShortcutContext.Global, null),
        new("file.exportPng", "Export", "Export PNG", ShortcutContext.Global, null),
        new("file.exportCurrentFrame", "Export", "Export Current Frame", ShortcutContext.Global, null),
        new("file.exportAllFrames", "Export", "Export All Frames", ShortcutContext.Global, null),
        new("file.exportAnimation", "Export", "Export Animation", ShortcutContext.Global, null),
        new("shortcuts.import", "File", "Import Shortcuts", ShortcutContext.Global, null),
        new("shortcuts.export", "File", "Export Shortcut Backup", ShortcutContext.Global, null),
        new("edit.undo", "Edit", "Undo", ShortcutContext.Global, Binding(Keys.Z, Keys.Control)),
        new("edit.redo", "Edit", "Redo", ShortcutContext.Global, Binding(Keys.Y, Keys.Control)),
        new("edit.cut", "Edit", "Cut", ShortcutContext.Canvas, Binding(Keys.X, Keys.Control)),
        new("edit.copy", "Edit", "Copy", ShortcutContext.Global, Binding(Keys.C, Keys.Control)),
        new("edit.paste", "Edit", "Paste", ShortcutContext.Global, Binding(Keys.V, Keys.Control)),
        new("edit.selectAll", "Edit", "Select All", ShortcutContext.Global, Binding(Keys.A, Keys.Control)),
        new("edit.transform", "Edit", "Free Transform", ShortcutContext.Global, Binding(Keys.T, Keys.Control)),
        new("edit.deselect", "Edit", "Deselect", ShortcutContext.Global, Binding(Keys.D, Keys.Control)),
        new("edit.delete", "Edit", "Delete Selection or Layer", ShortcutContext.Canvas, Binding(Keys.Delete)),
        new("color.swap", "Colors", "Swap Foreground and Background Colors", ShortcutContext.Canvas, Binding(Keys.X)),
        new("edit.preferences", "Edit", "Preferences", ShortcutContext.Global, null),
        new("edit.keyboardShortcuts", "Edit", "Keyboard Shortcuts", ShortcutContext.Global, Binding(Keys.K, Keys.Control | Keys.Shift)),
        new("tool.pencil", "Tools", "Pencil", ShortcutContext.Canvas, Binding(Keys.B)),
        new("tool.eraser", "Tools", "Eraser", ShortcutContext.Canvas, Binding(Keys.E)),
        new("tool.eyedropper", "Tools", "Eyedropper", ShortcutContext.Canvas, Binding(Keys.I)),
        new("tool.fill", "Tools", "Fill Bucket", ShortcutContext.Canvas, Binding(Keys.G)),
        new("tool.line", "Tools", "Line", ShortcutContext.Canvas, null),
        new("tool.rectangle", "Tools", "Rectangle", ShortcutContext.Canvas, null),
        new("tool.ellipse", "Tools", "Ellipse", ShortcutContext.Canvas, null),
        new("tool.selection", "Tools", "Selection", ShortcutContext.Canvas, Binding(Keys.Q)),
        new("tool.move", "Tools", "Move", ShortcutContext.Canvas, Binding(Keys.V)),
        new("tool.hand", "Tools", "Hand / Pan", ShortcutContext.Canvas, Binding(Keys.H)),
        new("tool.zoom", "Tools", "Zoom", ShortcutContext.Canvas, Binding(Keys.Z)),
        new("tool.brushSizeDecrease", "Tools", "Decrease Brush Size", ShortcutContext.Canvas,
            Binding(Keys.OemOpenBrackets)),
        new("tool.brushSizeIncrease", "Tools", "Increase Brush Size", ShortcutContext.Canvas,
            Binding(Keys.OemCloseBrackets)),
        new("canvas.zoomIn", "Canvas", "Zoom In", ShortcutContext.Canvas, Binding(Keys.Add, Keys.Control)),
        new("canvas.zoomOut", "Canvas", "Zoom Out", ShortcutContext.Canvas, Binding(Keys.Subtract, Keys.Control)),
        new("canvas.snapPixel", "Canvas", "Snap to Pixel", ShortcutContext.Global, null),
        new("canvas.snapTile", "Canvas", "Snap to Tile", ShortcutContext.Global, null),
        new("canvas.snapSubdivision", "Canvas", "Snap to Subdivision", ShortcutContext.Global, null),
        new("canvas.fit", "Canvas", "Fit Canvas", ShortcutContext.Global, Binding(Keys.D0, Keys.Control)),
        new("canvas.resetView", "Canvas", "Reset Canvas View", ShortcutContext.Global, null),
        new("canvas.actualSize", "Canvas", "Zoom to 100%", ShortcutContext.Global, Binding(Keys.D1, Keys.Control)),
        new("canvas.nudgeLeft", "Canvas", "Move Left", ShortcutContext.Canvas, Binding(Keys.Left)),
        new("canvas.nudgeRight", "Canvas", "Move Right", ShortcutContext.Canvas, Binding(Keys.Right)),
        new("canvas.nudgeUp", "Canvas", "Move Up", ShortcutContext.Canvas, Binding(Keys.Up)),
        new("canvas.nudgeDown", "Canvas", "Move Down", ShortcutContext.Canvas, Binding(Keys.Down)),
        new("view.pixelGrid", "View", "Toggle Pixel Grid", ShortcutContext.Global, Binding(Keys.H, Keys.Control)),
        new("view.mainGrid", "View", "Toggle Main Grid", ShortcutContext.Global, null),
        new("view.isometricGrid", "Grid", "Toggle Isometric Grid", ShortcutContext.Global, null),
        new("grid.cycleSnap", "Grid", "Cycle Snap Mode", ShortcutContext.Global, null),
        new("layer.add", "Layers", "New Layer", ShortcutContext.Global, null),
        new("layer.duplicate", "Layers", "Duplicate Layer", ShortcutContext.Global, Binding(Keys.J, Keys.Control)),
        new("layer.delete", "Layers", "Delete Layer", ShortcutContext.Global, null),
        new("layer.moveUp", "Layers", "Move Layer Up", ShortcutContext.Global, null),
        new("layer.moveDown", "Layers", "Move Layer Down", ShortcutContext.Global, null),
        new("layer.toggleVisibility", "Layers", "Toggle Layer Visibility", ShortcutContext.Global, null),
        new("frame.add", "Frames", "Add Frame", ShortcutContext.Global, null),
        new("frame.duplicate", "Frames", "Duplicate Frame", ShortcutContext.Global, null),
        new("frame.delete", "Frames", "Delete Frame", ShortcutContext.Global, null),
        new("frame.previous", "Frames", "Previous Frame", ShortcutContext.Timeline, Binding(Keys.Left)),
        new("frame.next", "Frames", "Next Frame", ShortcutContext.Timeline, Binding(Keys.Right)),
        new("animation.playPause", "Animation", "Play / Pause", ShortcutContext.Timeline, Binding(Keys.Enter)),
        new("animation.toggleOnionSkin", "Animation", "Toggle Onion Skin", ShortcutContext.Timeline, null)
    ];

    private static readonly Dictionary<string, ShortcutCommandDefinition> ById =
        Commands.ToDictionary(command => command.Id, StringComparer.Ordinal);

    internal static bool TryGet(string id, out ShortcutCommandDefinition command) =>
        ById.TryGetValue(id, out command!);

    internal static bool ContextsOverlap(ShortcutContext left, ShortcutContext right) =>
        left == ShortcutContext.Global || right == ShortcutContext.Global || left == right;
}

internal sealed class KeyboardShortcutConfiguration
{
    private readonly Dictionary<string, KeyboardShortcutBinding?> bindings;

    private KeyboardShortcutConfiguration(Dictionary<string, KeyboardShortcutBinding?> bindings) =>
        this.bindings = bindings;

    internal static KeyboardShortcutConfiguration CreateDefaults() =>
        new(ShortcutCommandRegistry.Commands.ToDictionary(
            command => command.Id, command => command.DefaultBinding, StringComparer.Ordinal));

    internal KeyboardShortcutConfiguration Clone() => new(new Dictionary<string, KeyboardShortcutBinding?>(
        bindings, StringComparer.Ordinal));

    internal KeyboardShortcutBinding? GetBinding(string commandId) => bindings[commandId];

    internal bool TrySetBinding(
        string commandId,
        KeyboardShortcutBinding? binding,
        out ShortcutCommandDefinition? conflict,
        out string error)
    {
        conflict = null;
        error = "";
        if (!ShortcutCommandRegistry.TryGet(commandId, out ShortcutCommandDefinition command))
        {
            error = "The command is not registered.";
            return false;
        }
        if (binding is KeyboardShortcutBinding proposed)
        {
            if (!KeyboardShortcutBinding.TryCreate(proposed.KeyData, out KeyboardShortcutBinding validated, out error))
                return false;
            foreach (ShortcutCommandDefinition other in ShortcutCommandRegistry.Commands)
            {
                if (other.Id == commandId || !ShortcutCommandRegistry.ContextsOverlap(command.Context, other.Context) ||
                    GetBinding(other.Id) is not KeyboardShortcutBinding existing || existing != validated)
                    continue;
                conflict = other;
                error = $"This shortcut is already assigned to {other.Name}.";
                return false;
            }
            binding = validated;
        }
        bindings[commandId] = binding;
        return true;
    }

    internal ShortcutCommandDefinition? FindMatch(KeyboardShortcutBinding binding, ShortcutContext context)
    {
        return ShortcutCommandRegistry.Commands.FirstOrDefault(command =>
            (command.Context == ShortcutContext.Global || command.Context == context) &&
            GetBinding(command.Id) == binding);
    }

    internal IReadOnlyDictionary<string, KeyboardShortcutBinding?> GetBindings() => bindings;
}

internal sealed record ShortcutBindingEntry(string Command, string Context, string[] Keys);

internal sealed record KeyboardShortcutSettings(KeyboardShortcutConfiguration Configuration,
    string? LastBackupDirectory);

internal sealed record KeyboardShortcutImport(KeyboardShortcutConfiguration Configuration,
    string Profile, int ShortcutCount, int RecognizedCount, IReadOnlyList<string> UnknownCommands);

internal sealed class KeyboardShortcutStore(string path)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };
    internal const int CurrentVersion = 1;
    internal const string BackupExtension = ".zbitkeys";
    internal const string SuggestedBackupFileName = "Zainypix-Keyboard-Shortcuts.zbitkeys";
    private const long MaximumFileLength = 2 * 1024 * 1024;
    private const int MaximumBindings = 256;
    private const string BackupFormat = "zbit-shortcuts";
    private const string SettingsFormat = "zbit-shortcuts-settings";

    public KeyboardShortcutSettings? Load()
    {
        FileStream stream;
        try
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }

        using (stream)
        {
            if (stream.Length > MaximumFileLength)
                throw new InvalidDataException("The saved keyboard shortcuts exceed the supported size.");
            SettingsDocument document = JsonSerializer.Deserialize<SettingsDocument>(stream, JsonOptions)
                ?? throw new InvalidDataException("The keyboard shortcut settings are empty or invalid.");
            if (document.Format != SettingsFormat || document.Version != CurrentVersion ||
                document.Bindings is null || document.Bindings.Length > MaximumBindings)
                throw new InvalidDataException("The keyboard shortcut settings format is unsupported or invalid.");

            KeyboardShortcutConfiguration configuration = ParseBindings(document.Bindings, allowUnknown: false,
                out _);
            return new KeyboardShortcutSettings(configuration, document.LastBackupDirectory);
        }
    }

    public void Save(KeyboardShortcutConfiguration configuration, string? lastBackupDirectory)
    {
        string fullPath = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(fullPath)
            ?? throw new IOException("The keyboard shortcut settings file has no directory.");
        Directory.CreateDirectory(directory);
        var document = new SettingsDocument(SettingsFormat, CurrentVersion,
            IsDefault(configuration) ? "Default" : "Custom",
            DateTimeOffset.UtcNow, CreateEntries(configuration), lastBackupDirectory);
        AtomicFile.Write(fullPath, File.Exists(fullPath),
            stream => JsonSerializer.Serialize(stream, document, JsonOptions));
    }

    public void Export(string destinationPath, KeyboardShortcutConfiguration configuration, bool overwriteExisting)
    {
        string fullPath = Path.GetFullPath(destinationPath);
        var document = new BackupDocument(BackupFormat, CurrentVersion, "Zainypix",
            IsDefault(configuration) ? "Default" : "Custom", DateTimeOffset.UtcNow,
            CreateEntries(configuration));
        AtomicFile.Write(fullPath, overwriteExisting,
            stream => JsonSerializer.Serialize(stream, document, JsonOptions));
    }

    public KeyboardShortcutImport Import(string sourcePath)
    {
        using var stream = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > MaximumFileLength)
            throw new InvalidDataException("The selected shortcut file exceeds the supported size.");
        BackupDocument document = JsonSerializer.Deserialize<BackupDocument>(stream, JsonOptions)
            ?? throw new InvalidDataException("The selected shortcut file is empty or invalid.");
        if (document.Format != BackupFormat || document.FormatVersion != CurrentVersion ||
            document.Bindings is null || document.Bindings.Length > MaximumBindings ||
            string.IsNullOrWhiteSpace(document.Profile))
            throw new InvalidDataException("The selected shortcut file has an unsupported or invalid format.");

        KeyboardShortcutConfiguration configuration = ParseBindings(document.Bindings, allowUnknown: true,
            out List<string> unknown);
        return new KeyboardShortcutImport(configuration, document.Profile,
            document.Bindings.Count(entry => entry.Keys.Length != 0 && ShortcutCommandRegistry.TryGet(
                entry.Command, out _)), document.Bindings.Length - unknown.Count, unknown);
    }

    private static KeyboardShortcutConfiguration ParseBindings(
        ShortcutBindingEntry[] entries, bool allowUnknown, out List<string> unknown)
    {
        unknown = [];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var known = new List<(ShortcutCommandDefinition Command, KeyboardShortcutBinding? Binding)>();
        foreach (ShortcutBindingEntry entry in entries)
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.Command) || entry.Keys is null ||
                !seen.Add(entry.Command))
                throw new InvalidDataException("The shortcut file contains a malformed or duplicate command entry.");
            if (!ShortcutCommandRegistry.TryGet(entry.Command, out ShortcutCommandDefinition command))
            {
                if (!allowUnknown)
                    throw new InvalidDataException($"The settings contain an unknown command: {entry.Command}.");
                unknown.Add(entry.Command);
                continue;
            }
            if (!string.Equals(entry.Context, command.Context.ToString(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"The context for {command.Name} does not match the registered command.");

            KeyboardShortcutBinding? binding = null;
            if (entry.Keys.Length != 0)
            {
                if (!KeyboardShortcutBinding.TryParseTokens(entry.Keys, out KeyboardShortcutBinding parsed,
                    out string parseError))
                    throw new InvalidDataException($"{command.Name}: {parseError}");
                binding = parsed;
            }
            known.Add((command, binding));
        }

        KeyboardShortcutConfiguration configuration = KeyboardShortcutConfiguration.CreateDefaults();
        foreach (ShortcutCommandDefinition command in ShortcutCommandRegistry.Commands)
            configuration.TrySetBinding(command.Id, null, out _, out _);
        foreach (var (command, binding) in known)
        {
            if (configuration.TrySetBinding(command.Id, binding, out ShortcutCommandDefinition? conflict,
                out string error))
                continue;
            if (conflict is not null)
                throw new InvalidDataException($"{command.Name} conflicts with {conflict.Name}.");
            throw new InvalidDataException($"{command.Name}: {error}");
        }
        foreach (ShortcutCommandDefinition command in ShortcutCommandRegistry.Commands)
        {
            if (seen.Contains(command.Id)) continue;
            if (command.DefaultBinding is KeyboardShortcutBinding defaultBinding)
                configuration.TrySetBinding(command.Id, defaultBinding, out _, out _);
        }
        return configuration;
    }

    private static ShortcutBindingEntry[] CreateEntries(KeyboardShortcutConfiguration configuration) =>
        ShortcutCommandRegistry.Commands.Select(command =>
        {
            string[] keys = configuration.GetBinding(command.Id)?.ToTokens() ?? [];
            return new ShortcutBindingEntry(command.Id, command.Context.ToString().ToLowerInvariant(), keys);
        }).ToArray();

    private static bool IsDefault(KeyboardShortcutConfiguration configuration) =>
        ShortcutCommandRegistry.Commands.All(command =>
            configuration.GetBinding(command.Id) == command.DefaultBinding);

    private sealed record SettingsDocument(string Format, int Version, string Profile,
        DateTimeOffset CreatedAt, ShortcutBindingEntry[]? Bindings, string? LastBackupDirectory);

    private sealed record BackupDocument(string Format, int FormatVersion, string App, string Profile,
        DateTimeOffset CreatedAt, ShortcutBindingEntry[]? Bindings);
}
