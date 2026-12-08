using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using Velopack;
using Velopack.Exceptions;
using Velopack.Locators;
using Velopack.Sources;

namespace Zainypix;

public partial class Form1 : Form
{
    private sealed class LayerClipboard(PixelLayer layer) : IDisposable
    {
        internal Bitmap Image { get; } = layer.Image.Clone(
            new Rectangle(0, 0, layer.Image.Width, layer.Image.Height), PixelFormat.Format32bppArgb);
        internal string Name { get; } = layer.Name;
        internal bool Visible { get; } = layer.Visible;
        internal bool Locked { get; } = layer.Locked;
        internal byte Opacity { get; } = layer.Opacity;
        internal List<LayerEffect> Effects { get; } = layer.Effects.ToList();

        public void Dispose() => Image.Dispose();
    }

    private sealed class LayerAdjustmentPreview : IDisposable
    {
        internal LayerAdjustmentPreview(PixelLayer layer, Rectangle area, Rectangle? selection, Bitmap? selectionMask)
        {
            Layer = layer;
            Area = area;
            Selection = selection;
            Original = layer.Image.Clone(
                new Rectangle(0, 0, layer.Image.Width, layer.Image.Height), PixelFormat.Format32bppArgb);
            Bitmap? preview = null;
            Bitmap? mask = null;
            try
            {
                preview = (Bitmap)Original.Clone();
                mask = selectionMask is null ? null : (Bitmap)selectionMask.Clone();
                Preview = preview;
                SelectionMask = mask;
            }
            catch
            {
                preview?.Dispose();
                mask?.Dispose();
                Original.Dispose();
                throw;
            }
        }

        internal PixelLayer Layer { get; }
        internal Rectangle Area { get; }
        internal Rectangle? Selection { get; }
        internal Bitmap Original { get; }
        internal Bitmap Preview { get; }
        internal Bitmap? SelectionMask { get; }

        public void Dispose()
        {
            Preview.Dispose();
            Original.Dispose();
            SelectionMask?.Dispose();
        }
    }

    private static readonly Color PanelColor = Color.FromArgb(45, 45, 61);
    private static readonly Color ButtonColor = Color.FromArgb(39, 39, 53);
    private static readonly string[] BuiltInPaletteNames =
        ["Default", "PICO-8", "DawnBringer 16", "Sweetie 16", "Game Boy"];
    private static readonly Font ToolbarIconFont = new("Segoe UI Symbol", 12, FontStyle.Regular);
    private ToolTip toolTip = null!;
    private readonly Dictionary<Button, DisabledButtonIconState> disabledButtonIcons = [];
    private readonly List<PixelProject> projects = [];
    private readonly List<PixelProject> recentProjects = [];
    private LayerClipboard? layerClipboard;
    private bool layerClipboardActive;
    private readonly List<RecentProjectEntry> savedRecentProjects = [];
    private readonly RecentProjectStore recentStore;
    private readonly RecoveryStore recoveryStore;
    private readonly PaletteStore paletteStore;
    private readonly WorkspacePreferencesStore workspacePreferencesStore;
    private readonly KeyboardShortcutStore keyboardShortcutStore;
    private KeyboardShortcutConfiguration keyboardShortcutConfiguration =
        KeyboardShortcutConfiguration.CreateDefaults();
    private string? lastShortcutBackupDirectory;
    private readonly List<UserPalette> palettes = [];
    private UserPalette activePalette = null!;
    private List<Color> paletteColors => activePalette.Colors;
    private readonly System.Windows.Forms.Timer autosaveTimer = new() { Interval = 120_000 };
    private readonly Dictionary<PixelProject, Guid> recoveryIds = [];
    private readonly HashSet<PixelProject> autosaveFailures = [];
    private WorkspacePreferences? workspacePreferences;
    private Color foregroundColor = Color.Black;
    private Color backgroundColor = Color.White;
    private bool recentStoreAvailable = true;
    private bool recoveryStoreAvailable = true;
    private bool paletteStoreAvailable = true;
    private bool workspacePreferencesAvailable = true;
    private bool suppressBareAltMenuActivation;
    private bool startupUpdateCheckStarted;
    private Func<bool, Task>? updateCheckAction;
    private EditorCanvas? activeCanvas;
    private PixelProject? activeProject;
    private WorkspaceDockManager? activeDockManager;
    private Rectangle lastNormalBounds;
    private bool lastWindowMaximized;

    public Form1() : this(new RecentProjectStore(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Zbit", "recent-projects.json")),
        new RecoveryStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Zbit", "recovery")),
        new PaletteStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Zbit", "palette.json")))
    {
    }

    protected override void WndProc(ref Message m)
    {
        const int WmSysCommand = 0x0112;
        const long ScKeyMenu = 0xF100;
        if (m.Msg == WmSysCommand &&
            (m.WParam.ToInt64() & 0xFFF0L) == ScKeyMenu &&
            m.LParam == IntPtr.Zero &&
            suppressBareAltMenuActivation)
        {
            suppressBareAltMenuActivation = false;
            return;
        }
        base.WndProc(ref m);
    }

    internal Form1(RecentProjectStore recentStore) : this(recentStore,
        new RecoveryStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Zbit", "recovery")),
        new PaletteStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Zbit", "palette.json")))
    {
    }

    internal Form1(RecentProjectStore recentStore, RecoveryStore recoveryStore) : this(recentStore,
        recoveryStore, new PaletteStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Zbit", "palette.json")))
    {
    }

    internal Form1(RecentProjectStore recentStore, RecoveryStore recoveryStore, PaletteStore paletteStore,
        WorkspacePreferencesStore? preferencesStore = null, KeyboardShortcutStore? shortcutsStore = null)
    {
        this.recentStore = recentStore;
        this.recoveryStore = recoveryStore;
        this.paletteStore = paletteStore;
        palettes.AddRange(CreateBuiltInPalettes());
        activePalette = palettes[0];
        workspacePreferencesStore = preferencesStore ?? new WorkspacePreferencesStore(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Zbit", "workspace.json"));
        keyboardShortcutStore = shortcutsStore ?? new KeyboardShortcutStore(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Zbit",
            "keyboard-shortcuts.json"));
        InitializeComponent();
        DoubleBuffered = true;
        toolTip = new ToolTip
        {
            InitialDelay = 1000,
            ReshowDelay = 200,
            AutoPopDelay = 10000,
            ShowAlways = true
        };
        Disposed += (_, _) => toolTip.Dispose();
        BackColor = Color.FromArgb(32, 32, 46);
        ForeColor = Color.FromArgb(230, 230, 240);
        using var iconStream = typeof(Form1).Assembly.GetManifestResourceStream("Zainypix.Assets.Zainypix.ico")
            ?? throw new InvalidOperationException("The Zainypix application icon resource could not be loaded.");
        using var sourceIcon = new System.Drawing.Icon(iconStream);
        var appIcon = (Icon)sourceIcon.Clone();
        Icon = appIcon;
        Disposed += (_, _) => appIcon.Dispose();
        Disposed += (_, _) =>
        {
            foreach (PixelProject project in projects)
            {
                project.Dispose();
            }
            layerClipboard?.Dispose();
        };
        FormClosing += ConfirmClose;
        Shown += async (_, _) =>
        {
            try
            {
                recoveryStore.StartSession();
                OfferRecovery(crashedOnly: true);
            }
            catch (Exception exception) when (IsProjectFileError(exception))
            {
                recoveryStoreAvailable = false;
                MessageBox.Show(this, $"Could not start project recovery. Autosave and recovery are disabled:\n{exception.Message}",
                    "Project Recovery", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            autosaveTimer.Start();
            if (!startupUpdateCheckStarted && updateCheckAction is not null)
            {
                startupUpdateCheckStarted = true;
                await updateCheckAction(true);
            }
        };
        autosaveTimer.Tick += (_, _) => AutosaveProjects();
        Disposed += (_, _) => autosaveTimer.Dispose();
        Disposed += (_, _) => recoveryStore.Dispose();
        FormClosed += (_, _) =>
        {
            try { recoveryStore.EndSession(); }
            catch (Exception exception) when (IsProjectFileError(exception))
            {
                MessageBox.Show($"Could not mark the recovery session as closed:\n{exception.Message}",
                    "Project Recovery", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        MinimumSize = new Size(700, 450);
        try
        {
            savedRecentProjects.AddRange(recentStore.Load());
        }
        catch (Exception exception) when (IsProjectFileError(exception))
        {
            recentStoreAvailable = false;
            MessageBox.Show(this, $"Could not load the recent-project list. It will not be overwritten:\n{exception.Message}",
                "Recent Projects", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        try
        {
            workspacePreferences = workspacePreferencesStore.Load();
            if (workspacePreferences?.Colors is WorkspaceColorPreferences colors)
            {
                foregroundColor = Color.FromArgb(colors.ForegroundArgb);
                backgroundColor = Color.FromArgb(colors.BackgroundArgb);
            }
        }
        catch (Exception exception) when (IsProjectFileError(exception))
        {
            workspacePreferencesAvailable = false;
            MessageBox.Show(this, $"Could not load workspace preferences. The default layout will be used:\n{exception.Message}",
                "Workspace Preferences", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        try
        {
            KeyboardShortcutSettings? shortcuts = keyboardShortcutStore.Load();
            if (shortcuts is not null)
            {
                keyboardShortcutConfiguration = shortcuts.Configuration;
                lastShortcutBackupDirectory = shortcuts.LastBackupDirectory;
            }
        }

        catch (Exception exception) when (IsProjectFileError(exception))
        {
            MessageBox.Show(this, $"Could not load keyboard shortcuts. The default shortcuts will be used:\n{exception.Message}",
                "Keyboard Shortcuts", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        RestoreWindowPreferences();
        Move += (_, _) => TrackWindowBounds();
        Resize += (_, _) => TrackWindowBounds();
        FormClosed += (_, _) => SaveWindowPreferences();
        try
        {
            PaletteState? storedPalettes = paletteStore.Load();
            if (storedPalettes is not null)
            {
                List<UserPalette> loadedPalettes = CreateBuiltInPalettes();
                foreach (UserPalette storedPalette in storedPalettes.Palettes)
                {
                    int builtInIndex = loadedPalettes.FindIndex(palette =>
                        string.Equals(palette.Name, storedPalette.Name, StringComparison.OrdinalIgnoreCase));
                    if (builtInIndex >= 0)
                        loadedPalettes[builtInIndex] = storedPalette;
                    else
                        loadedPalettes.Add(storedPalette);
                }
                palettes.Clear();
                palettes.AddRange(loadedPalettes);
                activePalette = palettes.Single(palette =>
                    string.Equals(palette.Name, storedPalettes.ActivePaletteName, StringComparison.OrdinalIgnoreCase));
            }
        }
        catch (Exception exception) when (IsProjectFileError(exception))
        {
            paletteStoreAvailable = false;
            MessageBox.Show(this, $"Could not load the saved palettes. They will not be overwritten:\n{exception.Message}",
                "Color Palettes", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        ShowMainMenu();
    }

    private void RestoreWindowPreferences()
    {
        if (workspacePreferences?.Window is WindowPreference window)
        {
            Rectangle bounds = window.Bounds;
            Rectangle workingArea = Screen.AllScreens.FirstOrDefault(screen => screen.WorkingArea.IntersectsWith(bounds))
                ?.WorkingArea ?? Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 800);
            int width = Math.Clamp(bounds.Width, Math.Min(MinimumSize.Width, workingArea.Width), workingArea.Width);
            int height = Math.Clamp(bounds.Height, Math.Min(MinimumSize.Height, workingArea.Height), workingArea.Height);
            bounds = new Rectangle(Math.Clamp(bounds.X, workingArea.Left, workingArea.Right - width),
                Math.Clamp(bounds.Y, workingArea.Top, workingArea.Bottom - height), width, height);
            StartPosition = FormStartPosition.Manual;
            Bounds = bounds;
            lastNormalBounds = bounds;
            lastWindowMaximized = window.Maximized;
            WindowState = window.Maximized ? FormWindowState.Maximized : FormWindowState.Normal;
        }
        else
        {
            lastNormalBounds = Bounds;
        }
    }

    private void TrackWindowBounds()
    {
        if (WindowState == FormWindowState.Minimized) return;
        lastWindowMaximized = WindowState == FormWindowState.Maximized;
        if (!lastWindowMaximized && Bounds.Width > 0 && Bounds.Height > 0)
            lastNormalBounds = Bounds;
    }

    private void SaveWindowPreferences()
    {
        var preferences = workspacePreferences ?? new WorkspacePreferences(3, []);
        SaveWorkspacePreferences(preferences with { Window = new WindowPreference(lastNormalBounds, lastWindowMaximized) },
            userInitiated: false);
    }

    private void ShowMainMenu()
    {
        activeProject = null;
        ClearScreen();

        var sidebarPadding = new Padding(16, 20, 16, 16);
        var mainContentPadding = new Padding(28, 22, 20, 18);
        var recentGridPadding = new Padding(0, 10, 0, 0);
        const int SidebarActionWidth = 170;
        const int SidebarLogoHeight = 72;
        const int SidebarVersionHeight = 17;
        const int SidebarHeaderHeight = 94;
        const int RecentHeaderHeight = 40;
        const int RecentToolbarHeight = 42;
        int navigationTopPadding = mainContentPadding.Top + RecentHeaderHeight +
            RecentToolbarHeight + recentGridPadding.Top - sidebarPadding.Top - SidebarHeaderHeight;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 220));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var sidebar = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = PanelColor,
            Padding = sidebarPadding,
            AccessibleName = "Main menu sidebar"
        };
        var sidebarLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3
        };
        sidebarLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, SidebarHeaderHeight));
        sidebarLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        sidebarLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var sidebarHeader = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Padding = new Padding(0, 4, 0, 0),
            Margin = Padding.Empty,
            AccessibleName = "Sidebar branding"
        };
        sidebarHeader.RowStyles.Add(new RowStyle(SizeType.Absolute, SidebarLogoHeight));
        sidebarHeader.RowStyles.Add(new RowStyle(SizeType.Absolute, SidebarVersionHeight));
        using var logoStream = typeof(Form1).Assembly.GetManifestResourceStream("Zainypix.Assets.ZainypixLogo.png")
            ?? throw new InvalidOperationException("The Zainypix logo resource could not be loaded.");
        using var sourceLogo = Image.FromStream(logoStream);
        var logoImage = new Bitmap(sourceLogo);
        var logo = new PictureBox
        {
            Image = logoImage,
            Size = new Size(SidebarActionWidth, SidebarLogoHeight),
            SizeMode = PictureBoxSizeMode.Zoom,
            Anchor = AnchorStyles.Left,
            Margin = Padding.Empty,
            AccessibleName = "Zainypix logo"
        };
        logo.Disposed += (_, _) => logoImage.Dispose();
        sidebarHeader.Controls.Add(logo, 0, 0);
        Version appVersion = typeof(Form1).Assembly.GetName().Version
            ?? throw new InvalidOperationException("The application version could not be determined.");
        sidebarHeader.Controls.Add(new Label
        {
            Text = $"Version {appVersion.ToString(3)}",
            Size = new Size(SidebarActionWidth, SidebarVersionHeight),
            Anchor = AnchorStyles.Left,
            TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = Color.FromArgb(170, 170, 185),
            Margin = Padding.Empty,
            AccessibleName = "Application version"
        }, 0, 1);
        sidebarLayout.Controls.Add(sidebarHeader, 0, 0);
        var navigation = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = false,
            Padding = new Padding(0, navigationTopPadding, 0, 0)
        };

        Button SidebarButton(string text, Action? action, bool outlined = false)
        {
            var button = CreateButton(text);
            button.Size = new Size(SidebarActionWidth, 36);
            button.Margin = new Padding(0, 0, 0, 12);
            button.Padding = new Padding(12, 0, 6, 0);
            button.TextAlign = ContentAlignment.MiddleLeft;
            button.AccessibleName = text;
            button.FlatAppearance.BorderColor = Color.FromArgb(90, 90, 110);
            button.FlatAppearance.BorderSize = outlined ? 1 : 0;
            if (action is not null)
                button.Click += (_, _) => action();
            return button;
        }

        var homeButton = SidebarButton("Home", ShowMainMenu);
        homeButton.BackColor = Color.FromArgb(61, 61, 82);
        navigation.Controls.Add(homeButton);
        navigation.Controls.Add(SidebarButton("Create New", CreateProject, outlined: true));
        navigation.Controls.Add(SidebarButton("Open", OpenProject, outlined: true));
        navigation.Controls.Add(SidebarButton("Recover Autosaves...", () => OfferRecovery(crashedOnly: false)));
        sidebarLayout.Controls.Add(navigation, 0, 1);
        var updateButton = SidebarButton("Check for Updates", null);
        updateButton.Margin = Padding.Empty;
        updateButton.Click += async (_, _) => await CheckForUpdatesAsync(automatic: false);
        sidebarLayout.Controls.Add(updateButton, 0, 2);

        updateCheckAction = CheckForUpdatesAsync;

        async Task CheckForUpdatesAsync(bool automatic)
        {
            updateButton.Enabled = false;
            string originalText = updateButton.Text;
            updateButton.Text = "Checking for updates...";
            try
            {
                const string installRequiredMessage =
                    "Update checks are available after installing Zainypix with its Velopack installer.";
                if (!VelopackLocator.IsCurrentSet)
                {
                    if (!automatic)
                        MessageBox.Show(this, installRequiredMessage, "Check for Updates",
                            MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                var manager = new UpdateManager(new SimpleWebSource(
                    "https://github.com/MohammadZain/Zainypix/releases/latest/download"));
                if (!manager.IsInstalled)
                {
                    if (!automatic)
                        MessageBox.Show(this, installRequiredMessage, "Check for Updates",
                            MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                UpdateInfo? update = await manager.CheckForUpdatesAsync();
                if (IsDisposed || Disposing)
                    return;
                if (update is null)
                {
                    if (!automatic)
                        MessageBox.Show(this, "You are using the latest version.", "Check for Updates",
                            MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                string version = update.TargetFullRelease.Version.ToString();
                if (MessageBox.Show(this, $"Version {version} is available. Download and restart now?",
                    "Update Available", MessageBoxButtons.YesNo, MessageBoxIcon.Information) != DialogResult.Yes)
                {
                    return;
                }

                ShowUpdateProgress(manager, update);
            }
            catch (Exception exception) when (exception is HttpRequestException or IOException or
                UnauthorizedAccessException or System.ComponentModel.Win32Exception or JsonException or
                NotInstalledException or AcquireLockFailedException or ChecksumFailedException)
            {
                if (!IsDisposed && !Disposing)
                    MessageBox.Show(this, $"Could not check for updates:\n{exception.Message}",
                        "Update Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                if (!updateButton.IsDisposed)
                {
                    updateButton.Text = originalText;
                    updateButton.Enabled = true;
                }
            }
        }

        void ShowUpdateProgress(UpdateManager manager, UpdateInfo update)
        {
            Exception? updateError = null;
            using var progressDialog = new StartupSplashForm(
                $"Downloading version {update.TargetFullRelease.Version}...");
            progressDialog.Shown += async (_, _) =>
            {
                try
                {
                    IProgress<int> progress = new Progress<int>(progressDialog.SetDownloadProgress);
                    await manager.DownloadUpdatesAsync(update, progress.Report);
                    progressDialog.SetInstallingStatus("Installing update and restarting...");
                    progressDialog.Refresh();
                    manager.ApplyUpdatesAndRestart(update.TargetFullRelease);
                    progressDialog.Close();
                }
                catch (Exception exception) when (exception is HttpRequestException or IOException or
                    UnauthorizedAccessException or System.ComponentModel.Win32Exception or JsonException or
                    NotInstalledException or AcquireLockFailedException or ChecksumFailedException)
                {
                    updateError = exception;
                    progressDialog.Close();
                }
            };
            progressDialog.ShowDialog(this);
            if (updateError is not null && !IsDisposed && !Disposing)
                MessageBox.Show(this, $"Could not install the update:\n{updateError.Message}",
                    "Update Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        sidebar.Controls.Add(sidebarLayout);
        layout.Controls.Add(sidebar, 0, 0);

        var mainContent = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = this.BackColor,
            Padding = mainContentPadding,
            ColumnCount = 1,
            RowCount = 3,
            AccessibleName = "Main menu content"
        };
        mainContent.RowStyles.Add(new RowStyle(SizeType.Absolute, RecentHeaderHeight));
        mainContent.RowStyles.Add(new RowStyle(SizeType.Absolute, RecentToolbarHeight));
        mainContent.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        mainContent.Controls.Add(new Label
        {
            Text = "Recent",
            AutoSize = true,
            Font = new Font(Font, FontStyle.Bold),
            ForeColor = ForeColor,
            Anchor = AnchorStyles.Left,
            Margin = Padding.Empty
        }, 0, 0);

        var toolbar = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty
        };
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        var sortControls = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = Padding.Empty
        };
        sortControls.Controls.Add(new Label
        {
            Text = "Sort",
            AutoSize = true,
            ForeColor = Color.FromArgb(170, 170, 185),
            Margin = new Padding(0, 8, 8, 0)
        });
        var sortBy = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 120,
            BackColor = ButtonColor,
            ForeColor = ForeColor,
            AccessibleName = "Sort recent projects",
            Margin = Padding.Empty
        };
        sortBy.Items.AddRange(["Recent", "Name"]);
        sortBy.SelectedIndex = 0;
        sortControls.Controls.Add(sortBy);
        toolbar.Controls.Add(sortControls, 0, 0);

        var filterControls = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Margin = Padding.Empty
        };
        var filterText = new TextBox
        {
            Width = 150,
            BackColor = ButtonColor,
            ForeColor = ForeColor,
            BorderStyle = BorderStyle.FixedSingle,
            AccessibleName = "Filter recent projects",
            Margin = Padding.Empty
        };
        filterControls.Controls.Add(filterText);
        filterControls.Controls.Add(new Label
        {
            Text = "Filter",
            AutoSize = true,
            ForeColor = Color.FromArgb(170, 170, 185),
            Margin = new Padding(0, 5, 8, 0)
        });
        toolbar.Controls.Add(filterControls, 1, 0);
        mainContent.Controls.Add(toolbar, 0, 1);

        var recentGrid = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoScroll = true,
            Padding = recentGridPadding,
            AccessibleName = "Recent projects"
        };

        void RefreshRecentGrid()
        {
            recentGrid.SuspendLayout();
            foreach (Control oldCard in recentGrid.Controls.Cast<Control>().ToArray())
            {
                recentGrid.Controls.Remove(oldCard);
                oldCard.Dispose();
            }

            string query = filterText.Text.Trim();
            IEnumerable<RecentProjectEntry> entries = savedRecentProjects;
            entries = sortBy.SelectedIndex == 1
                ? entries.OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)
                : entries.OrderByDescending(entry => entry.LastEdited);
            RecentProjectEntry[] matches = entries
                .Where(entry => entry.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase))
                .ToArray();
            if (matches.Length == 0)
            {
                recentGrid.Controls.Add(new Label
                {
                    Text = query.Length == 0
                        ? "No recent projects yet. Create a new project or open one to get started."
                        : "No recent projects match your filter.",
                    AutoSize = true,
                    ForeColor = Color.FromArgb(170, 170, 185),
                    Margin = new Padding(0, 8, 0, 0)
                });
            }
            else
            {
                foreach (RecentProjectEntry entry in matches)
                    recentGrid.Controls.Add(CreateSavedProjectCard(entry));
            }
            recentGrid.ResumeLayout();
        }

        filterText.TextChanged += (_, _) => RefreshRecentGrid();
        sortBy.SelectedIndexChanged += (_, _) => RefreshRecentGrid();
        RefreshRecentGrid();
        mainContent.Controls.Add(recentGrid, 0, 2);
        layout.Controls.Add(mainContent, 1, 0);
        Controls.Add(layout);
    }

    private Control CreateSavedProjectCard(RecentProjectEntry entry)
    {
        using var stream = new MemoryStream(Convert.FromBase64String(entry.Thumbnail));
        using var source = (Bitmap)Image.FromStream(stream, true, true);
        var previewImage = source.Clone(new Rectangle(0, 0, source.Width, source.Height),
            System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var previewProject = new PixelProject(entry.Name, previewImage);
        var thumbnail = new CanvasPreview(previewProject);
        thumbnail.Disposed += (_, _) => previewProject.Dispose();
        return CreateRecentCard(entry.Name, FormatRelativeEditedTime(entry.LastEdited),
            thumbnail,
            () => OpenProjectPath(entry.Path),
            () =>
            {
                if (!RemoveStoredRecent(entry.Path)) return;
                ShowMainMenu();
            },
            () =>
            {
                if (!ConfirmDeleteProject(entry.Name, entry.Path)) return;
                RemoveStoredRecent(entry.Path);
                ShowMainMenu();
            });
    }

    private Control CreateRecentCard(string name, string detailText, CanvasPreview thumbnail,
        Action open, Action remove, Action delete)
    {
        var card = new TableLayoutPanel
        {
            Width = 176,
            Height = 210,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Padding(0),
            Margin = new Padding(6, 0, 10, 18),
            BackColor = ButtonColor,
            AccessibleName = $"Recent project {name}",
            AccessibleDescription = "Right-click for recent-project actions."
        };
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 144));
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));

        thumbnail.Dock = DockStyle.Fill;
        thumbnail.Padding = new Padding(8);
        thumbnail.Margin = Padding.Empty;
        thumbnail.BackColor = PanelColor;
        thumbnail.Cursor = Cursors.Hand;
        thumbnail.AccessibleName = $"Canvas preview for {name}";
        thumbnail.Click += (_, _) => open();
        card.Controls.Add(thumbnail, 0, 0);

        var title = new Label
        {
            Text = name,
            Dock = DockStyle.Fill,
            AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = ForeColor,
            Margin = new Padding(0, 5, 0, 0),
            Cursor = Cursors.Hand,
            AccessibleName = $"Open project {name}"
        };
        title.Click += (_, _) => open();
        card.Controls.Add(title, 0, 1);

        var edited = new Label
        {
            Text = detailText,
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(165, 165, 180),
            Font = SystemFonts.StatusFont,
            TextAlign = ContentAlignment.MiddleCenter,
            Margin = Padding.Empty,
            Cursor = Cursors.Hand
        };
        edited.Click += (_, _) => open();
        card.Controls.Add(edited, 0, 2);

        var contextMenu = new ContextMenuStrip();
        var removeItem = new ToolStripMenuItem("Remove from Recent");
        removeItem.Click += (_, _) => remove();
        var deleteItem = new ToolStripMenuItem("Delete Project...");
        deleteItem.Click += (_, _) => delete();
        contextMenu.Items.AddRange([removeItem, deleteItem]);
        card.ContextMenuStrip = contextMenu;
        thumbnail.ContextMenuStrip = contextMenu;
        title.ContextMenuStrip = contextMenu;
        edited.ContextMenuStrip = contextMenu;
        card.Disposed += (_, _) => contextMenu.Dispose();
        return card;
    }

    private static string FormatRelativeEditedTime(DateTime edited)
    {
        TimeSpan elapsed = DateTime.Now - edited;
        if (elapsed < TimeSpan.FromMinutes(1)) return "just now";
        if (elapsed < TimeSpan.FromHours(1)) return $"{(int)elapsed.TotalMinutes} minutes ago";
        if (edited.Date == DateTime.Today) return $"{Math.Max(1, (int)elapsed.TotalHours)} hours ago";
        if (edited.Date == DateTime.Today.AddDays(-1)) return "yesterday";
        if (elapsed < TimeSpan.FromDays(7)) return $"{Math.Max(1, elapsed.Days)} days ago";
        return edited.ToString("MMM d, yyyy", CultureInfo.CurrentCulture);
    }

    private bool ConfirmDeleteProject(string name, string? path)
    {
        string message = path is null
            ? $"Delete {name}? Its unsaved edits and autosave will be discarded."
            : $"Delete {name}, its file, and any autosave?\n\n{path}\n\nThis cannot be undone.";
        if (MessageBox.Show(this, message, "Delete Project", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return false;
        }
        if (path is null) return true;
        try
        {
            File.GetAttributes(path);
            File.Delete(path);
        }
        catch (FileNotFoundException)
        {
            MessageBox.Show(this, "The project file no longer exists; it will be removed from the list.",
                "Delete Project", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (DirectoryNotFoundException)
        {
            MessageBox.Show(this, "The project file no longer exists; it will be removed from the list.",
                "Delete Project", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception exception) when (IsProjectFileError(exception))
        {
            MessageBox.Show(this, $"Could not delete the project file:\n{exception.Message}",
                "Delete Project", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
        return true;
    }

    private void CreateProject()
    {
        using var dialog = new Form
        {
            Text = "Create New Project",
            BackColor = BackColor,
            ForeColor = ForeColor,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(420, 455),
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false
        };
        dialog.Icon = Icon;
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(24),
            ColumnCount = 2,
            RowCount = 11
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        for (int i = 0; i < 10; i++)
        {
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        }
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var nameLabel = new Label { Text = "Project name", AutoSize = true, Margin = new Padding(3, 0, 3, 6) };
        layout.Controls.Add(nameLabel, 0, 0);
        layout.SetColumnSpan(nameLabel, 2);
        var name = new TextBox
        {
            Text = "Untitled",
            MaxLength = 100,
            Dock = DockStyle.Fill,
            BackColor = ButtonColor,
            ForeColor = ForeColor,
            Margin = new Padding(3, 0, 3, 18)
        };
        layout.Controls.Add(name, 0, 1);
        layout.SetColumnSpan(name, 2);

        var presetLabel = new Label { Text = "Canvas size", AutoSize = true, Margin = new Padding(3, 0, 3, 6) };
        layout.Controls.Add(presetLabel, 0, 2);
        layout.SetColumnSpan(presetLabel, 2);
        var presets = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Dock = DockStyle.Fill,
            BackColor = ButtonColor,
            ForeColor = ForeColor,
            Margin = new Padding(3, 0, 3, 18)
        };
        presets.Items.AddRange(["16 x 16", "32 x 32", "64 x 64", "128 x 128", "256 x 256", "Custom"]);
        presets.SelectedIndex = 1;
        layout.Controls.Add(presets, 0, 3);
        layout.SetColumnSpan(presets, 2);

        layout.Controls.Add(new Label { Text = "Width (pixels)", AutoSize = true, Margin = new Padding(3, 0, 3, 6) }, 0, 4);
        layout.Controls.Add(new Label { Text = "Height (pixels)", AutoSize = true, Margin = new Padding(3, 0, 3, 6) }, 1, 4);
        var width = new NumericUpDown
        {
            Minimum = 1,
            Maximum = 4096,
            Value = 32,
            Dock = DockStyle.Fill,
            BackColor = ButtonColor,
            ForeColor = ForeColor
        };
        var height = new NumericUpDown
        {
            Minimum = 1,
            Maximum = 4096,
            Value = 32,
            Dock = DockStyle.Fill,
            BackColor = ButtonColor,
            ForeColor = ForeColor
        };
        layout.Controls.Add(width, 0, 5);
        layout.Controls.Add(height, 1, 5);

        int[] presetSizes = [16, 32, 64, 128, 256];
        presets.SelectedIndexChanged += (_, _) =>
        {
            if (presets.SelectedIndex < presetSizes.Length)
            {
                int size = presetSizes[presets.SelectedIndex];
                width.Value = size;
                height.Value = size;
            }
        };
        void UpdatePreset()
        {
            int index = width.Value == height.Value ? Array.IndexOf(presetSizes, (int)width.Value) : -1;
            presets.SelectedIndex = index >= 0 ? index : presetSizes.Length;
        }
        width.ValueChanged += (_, _) => UpdatePreset();
        height.ValueChanged += (_, _) => UpdatePreset();

        var createButton = CreateButton("Create");
        createButton.AutoSize = true;
        createButton.Padding = new Padding(12, 4, 12, 4);
        createButton.Anchor = AnchorStyles.Right | AnchorStyles.Bottom;
        createButton.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(name.Text))
            {
                MessageBox.Show(dialog, "Enter a project name.", "Create New Project",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                name.Focus();
                return;
            }
            dialog.DialogResult = DialogResult.OK;
        };
        layout.Controls.Add(new Label { Text = "Project mode", AutoSize = true, Margin = new Padding(3, 10, 3, 5) }, 0, 6);
        layout.SetColumnSpan(layout.GetControlFromPosition(0, 6)!, 2);
        var mode = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Dock = DockStyle.Fill,
            BackColor = ButtonColor,
            ForeColor = ForeColor,
            Margin = new Padding(3, 0, 3, 10)
        };
        mode.Items.AddRange(["Standard", "Isometric"]);
        mode.SelectedIndex = 0;
        layout.Controls.Add(mode, 0, 7);
        layout.SetColumnSpan(mode, 2);
        layout.Controls.Add(new Label { Text = "Tile width", AutoSize = true, Margin = new Padding(3, 0, 3, 5) }, 0, 8);
        layout.Controls.Add(new Label { Text = "Tile height", AutoSize = true, Margin = new Padding(3, 0, 3, 5) }, 1, 8);
        var tileWidth = new NumericUpDown { Minimum = 1, Maximum = 4096, Value = 64, Dock = DockStyle.Fill, BackColor = ButtonColor, ForeColor = ForeColor };
        var tileHeight = new NumericUpDown { Minimum = 1, Maximum = 4096, Value = 32, Dock = DockStyle.Fill, BackColor = ButtonColor, ForeColor = ForeColor };
        layout.Controls.Add(tileWidth, 0, 9);
        layout.Controls.Add(tileHeight, 1, 9);
        void UpdateGridInputs()
        {
            tileWidth.Enabled = tileHeight.Enabled = mode.SelectedIndex == 1;
        }
        mode.SelectedIndexChanged += (_, _) => UpdateGridInputs();
        UpdateGridInputs();
        var cancelButton = CreateButton("Cancel");
        cancelButton.AutoSize = true;
        cancelButton.Padding = new Padding(12, 4, 12, 4);
        cancelButton.DialogResult = DialogResult.Cancel;
        var buttons = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Anchor = AnchorStyles.Right | AnchorStyles.Bottom,
            Margin = Padding.Empty
        };
        buttons.Controls.Add(cancelButton);
        buttons.Controls.Add(createButton);
        layout.Controls.Add(buttons, 0, 10);
        layout.SetColumnSpan(buttons, 2);
        dialog.Controls.Add(layout);
        dialog.AcceptButton = createButton;
        dialog.CancelButton = cancelButton;

        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            ProjectGridSettings defaults = ProjectGridSettings.Standard((int)width.Value, (int)height.Value);
            ProjectGridSettings settings = defaults with
            {
                Mode = mode.SelectedIndex == 1 ? ProjectGridMode.Isometric : ProjectGridMode.Standard,
                TileWidth = (int)tileWidth.Value,
                TileHeight = (int)tileHeight.Value
            };
            var project = PixelProject.CreateNew(name.Text.Trim(), (int)width.Value, (int)height.Value, settings);
            projects.Add(project);
            recentProjects.Add(project);
            ShowProject(project);
        }
    }

    private void ShowGridSettings(PixelProject project, EditorCanvas canvas)
    {
        ProjectGridSettings current = project.GridSettings;
        using var dialog = new Form
        {
            Text = "Project Grid Settings",
            BackColor = BackColor,
            ForeColor = ForeColor,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(460, 600),
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            Icon = Icon
        };
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(18),
            ColumnCount = 2,
            RowCount = 22
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        for (int i = 0; i < 21; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(new Label { Text = "Project mode", AutoSize = true, Margin = new Padding(3, 0, 3, 5) }, 0, 0);
        layout.SetColumnSpan(layout.GetControlFromPosition(0, 0)!, 2);
        var mode = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Dock = DockStyle.Fill,
            BackColor = ButtonColor,
            ForeColor = ForeColor,
            Margin = new Padding(3, 0, 3, 10)
        };
        mode.Items.AddRange(["Standard", "Isometric"]);
        mode.SelectedIndex = current.Mode == ProjectGridMode.Isometric ? 1 : 0;
        layout.Controls.Add(mode, 0, 1);
        layout.SetColumnSpan(mode, 2);
        NumericUpDown Number(int min, int max, int value) => new()
        {
            Minimum = min,
            Maximum = max,
            Value = value,
            Dock = DockStyle.Fill,
            BackColor = ButtonColor,
            ForeColor = ForeColor
        };
        var tileWidth = Number(1, 4096, current.TileWidth);
        var tileHeight = Number(1, 4096, current.TileHeight);
        layout.Controls.Add(new Label { Text = "Tile preset", AutoSize = true, Margin = new Padding(3, 0, 3, 5) }, 0, 2);
        layout.SetColumnSpan(layout.GetControlFromPosition(0, 2)!, 2);
        var tilePreset = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Dock = DockStyle.Fill,
            BackColor = ButtonColor,
            ForeColor = ForeColor,
            Margin = new Padding(3, 0, 3, 10)
        };
        tilePreset.Items.AddRange(["Custom", "64 x 32", "128 x 64", "96 x 48"]);
        tilePreset.SelectedIndex = 0;
        bool updatingPreset = false;
        tilePreset.SelectedIndexChanged += (_, _) =>
        {
            if (tilePreset.SelectedIndex <= 0) return;
            (int width, int height) = tilePreset.SelectedIndex switch
            {
                1 => (64, 32),
                2 => (128, 64),
                3 => (96, 48),
                _ => throw new InvalidOperationException("Unknown grid preset.")
            };
            updatingPreset = true;
            tileWidth.Value = width;
            tileHeight.Value = height;
            updatingPreset = false;
        };
        void UpdatePresetSelection()
        {
            if (updatingPreset) return;
            tilePreset.SelectedIndex = tileWidth.Value == 64 && tileHeight.Value == 32 ? 1 :
                tileWidth.Value == 128 && tileHeight.Value == 64 ? 2 :
                tileWidth.Value == 96 && tileHeight.Value == 48 ? 3 : 0;
        }
        tileWidth.ValueChanged += (_, _) => UpdatePresetSelection();
        tileHeight.ValueChanged += (_, _) => UpdatePresetSelection();
        UpdatePresetSelection();
        layout.Controls.Add(tilePreset, 0, 3);
        layout.SetColumnSpan(tilePreset, 2);
        layout.Controls.Add(new Label { Text = "Tile width", AutoSize = true, Margin = new Padding(3, 0, 3, 5) }, 0, 4);
        layout.Controls.Add(new Label { Text = "Tile height", AutoSize = true, Margin = new Padding(3, 0, 3, 5) }, 1, 4);
        layout.Controls.Add(tileWidth, 0, 5);
        layout.Controls.Add(tileHeight, 1, 5);
        layout.Controls.Add(new Label { Text = "Grid origin X", AutoSize = true, Margin = new Padding(3, 8, 3, 5) }, 0, 6);
        layout.Controls.Add(new Label { Text = "Grid origin Y", AutoSize = true, Margin = new Padding(3, 8, 3, 5) }, 1, 6);
        var originX = Number(-16384, 16384, current.Origin.X);
        var originY = Number(-16384, 16384, current.Origin.Y);
        layout.Controls.Add(originX, 0, 7);
        layout.Controls.Add(originY, 1, 7);
        layout.Controls.Add(new Label { Text = "Horizontal divisions", AutoSize = true, Margin = new Padding(3, 8, 3, 5) }, 0, 8);
        layout.Controls.Add(new Label { Text = "Vertical divisions", AutoSize = true, Margin = new Padding(3, 8, 3, 5) }, 1, 8);
        var horizontalDivisions = Number(1, 64, current.HorizontalDivisions);
        var verticalDivisions = Number(1, 64, current.VerticalDivisions);
        layout.Controls.Add(horizontalDivisions, 0, 9);
        layout.Controls.Add(verticalDivisions, 1, 9);
        var equalDivisions = new CheckBox
        {
            Text = "Equal divisions",
            AutoSize = true,
            Checked = current.HorizontalDivisions == current.VerticalDivisions,
            Margin = new Padding(3, 7, 3, 3)
        };
        equalDivisions.CheckedChanged += (_, _) =>
        {
            if (equalDivisions.Checked) verticalDivisions.Value = horizontalDivisions.Value;
            verticalDivisions.Enabled = !equalDivisions.Checked;
        };
        horizontalDivisions.ValueChanged += (_, _) =>
        {
            if (equalDivisions.Checked) verticalDivisions.Value = horizontalDivisions.Value;
        };
        layout.Controls.Add(equalDivisions, 0, 10);
        layout.SetColumnSpan(equalDivisions, 2);
        var visible = new CheckBox { Text = "Show isometric grid", AutoSize = true, Checked = current.Visible, Margin = new Padding(3, 10, 3, 3) };
        layout.Controls.Add(visible, 0, 11);
        layout.SetColumnSpan(visible, 2);
        var showSubdivisions = new CheckBox
        {
            Text = "Show subdivisions",
            AutoSize = true,
            Checked = current.ShowSubdivisions,
            Margin = new Padding(3, 5, 3, 3)
        };
        layout.Controls.Add(showSubdivisions, 0, 12);
        layout.SetColumnSpan(showSubdivisions, 2);
        var highlight = new CheckBox { Text = "Highlight origin tile", AutoSize = true, Checked = current.HighlightOrigin, Margin = new Padding(3, 5, 3, 3) };
        layout.Controls.Add(highlight, 0, 13);
        layout.SetColumnSpan(highlight, 2);
        layout.Controls.Add(new Label { Text = "Snap mode", AutoSize = true, Margin = new Padding(3, 8, 3, 5) }, 0, 14);
        layout.SetColumnSpan(layout.GetControlFromPosition(0, 14)!, 2);
        var snapMode = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Dock = DockStyle.Fill,
            BackColor = ButtonColor,
            ForeColor = ForeColor
        };
        snapMode.Items.AddRange(["Off", "Pixel", "Tile", "Subdivision"]);
        snapMode.SelectedIndex = (int)current.SnapMode;
        snapMode.SelectedIndexChanged += (_, _) =>
        {
            if (mode.SelectedIndex == 0 && snapMode.SelectedIndex > (int)GridSnapMode.Pixel)
                snapMode.SelectedIndex = (int)GridSnapMode.Off;
        };
        layout.Controls.Add(snapMode, 0, 15);
        layout.SetColumnSpan(snapMode, 2);
        Color gridColor = Color.FromArgb(current.ColorArgb);
        Color subdivisionColor = Color.FromArgb(current.SubdivisionColorArgb);
        layout.Controls.Add(new Label { Text = "Grid line color", AutoSize = true, Margin = new Padding(3, 9, 3, 3) }, 0, 16);
        var colorButton = CreateButton("Choose color...");
        colorButton.Dock = DockStyle.Fill;
        colorButton.Click += (_, _) =>
        {
            using var picker = new ColorDialog { Color = gridColor, FullOpen = true };
            if (picker.ShowDialog(dialog) == DialogResult.OK) gridColor = picker.Color;
        };
        layout.Controls.Add(colorButton, 1, 16);
        layout.Controls.Add(new Label { Text = "Grid opacity", AutoSize = true, Margin = new Padding(3, 8, 3, 3) }, 0, 17);
        var opacity = Number(0, 255, gridColor.A);
        layout.Controls.Add(opacity, 1, 17);
        layout.Controls.Add(new Label { Text = "Subdivision line color", AutoSize = true, Margin = new Padding(3, 9, 3, 3) }, 0, 18);
        var subdivisionColorButton = CreateButton("Choose color...");
        subdivisionColorButton.Dock = DockStyle.Fill;
        subdivisionColorButton.Click += (_, _) =>
        {
            using var picker = new ColorDialog { Color = subdivisionColor, FullOpen = true };
            if (picker.ShowDialog(dialog) == DialogResult.OK) subdivisionColor = picker.Color;
        };
        layout.Controls.Add(subdivisionColorButton, 1, 18);
        layout.Controls.Add(new Label { Text = "Subdivision opacity", AutoSize = true, Margin = new Padding(3, 8, 3, 3) }, 0, 19);
        var subdivisionOpacity = Number(0, 255, subdivisionColor.A);
        layout.Controls.Add(subdivisionOpacity, 1, 19);
        void UpdateEnabled()
        {
            bool enabled = mode.SelectedIndex == 1;
            tilePreset.Enabled = tileWidth.Enabled = tileHeight.Enabled = horizontalDivisions.Enabled =
                verticalDivisions.Enabled = equalDivisions.Enabled = visible.Enabled = showSubdivisions.Enabled =
                highlight.Enabled = colorButton.Enabled = opacity.Enabled = subdivisionColorButton.Enabled =
                subdivisionOpacity.Enabled = enabled;
            verticalDivisions.Enabled = enabled && !equalDivisions.Checked;
            if (!enabled && snapMode.SelectedIndex > (int)GridSnapMode.Pixel)
                snapMode.SelectedIndex = (int)GridSnapMode.Off;
        }
        mode.SelectedIndexChanged += (_, _) => UpdateEnabled();
        UpdateEnabled();
        var pickOrigin = CreateButton("Pick origin");
        pickOrigin.Anchor = AnchorStyles.None;
        pickOrigin.Click += (_, _) => dialog.DialogResult = DialogResult.Ignore;
        var cancel = CreateButton("Cancel");
        cancel.DialogResult = DialogResult.Cancel;
        cancel.Anchor = AnchorStyles.Left | AnchorStyles.Bottom;
        var apply = CreateButton("Apply");
        apply.Anchor = AnchorStyles.Right | AnchorStyles.Bottom;
        apply.Click += (_, _) => dialog.DialogResult = DialogResult.OK;
        layout.Controls.Add(pickOrigin, 0, 20);
        layout.SetColumnSpan(pickOrigin, 2);
        layout.Controls.Add(cancel, 0, 21);
        layout.Controls.Add(apply, 1, 21);
        dialog.Controls.Add(layout);
        dialog.AcceptButton = apply;
        dialog.CancelButton = cancel;
        DialogResult result = dialog.ShowDialog(this);
        if (result == DialogResult.Ignore)
        {
            canvas.IsPickingOrigin = true;
            canvas.Cursor = Cursors.Cross;
            MessageBox.Show(this, "Click the canvas to set the isometric grid origin.", "Pick Grid Origin",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        else if (result == DialogResult.OK)
        {
            var settings = new ProjectGridSettings(
                mode.SelectedIndex == 1 ? ProjectGridMode.Isometric : ProjectGridMode.Standard,
                (int)tileWidth.Value, (int)tileHeight.Value, new Point((int)originX.Value, (int)originY.Value),
                visible.Checked, highlight.Checked, Color.FromArgb((int)opacity.Value, gridColor.R, gridColor.G, gridColor.B).ToArgb(),
                Color.FromArgb((int)subdivisionOpacity.Value, subdivisionColor.R, subdivisionColor.G, subdivisionColor.B).ToArgb(),
                (int)horizontalDivisions.Value, (int)verticalDivisions.Value, showSubdivisions.Checked,
                (GridSnapMode)snapMode.SelectedIndex);
            try { project.SetGridSettings(settings); }
            catch (ArgumentOutOfRangeException exception)
            {
                MessageBox.Show(this, exception.Message, "Project Grid Settings", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }

    private void ShowProject(PixelProject project)
    {
        activeProject = project;
        ClearScreen();
        LayerAdjustmentPreview? layerAdjustmentPreview = null;
        ToolStripMenuItem? hueSaturationMenuItem = null;
        var effectMenuItems = new Dictionary<LayerEffectKind, ToolStripMenuItem>();
        ToolStripMenuItem? clearLayerEffectsMenuItem = null;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 68));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var menuStrip = new MenuStrip
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(48, 48, 64),
            ForeColor = ForeColor,
            Renderer = new ToolStripProfessionalRenderer(new EditorMenuColorTable())
        };
        var projectTabs = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            WrapContents = false,
            AutoScroll = true,
            FlowDirection = FlowDirection.LeftToRight,
            BackColor = PanelColor,
            Padding = new Padding(5, 2, 5, 2),
            AccessibleName = "Open project tabs"
        };
        var tabButtons = new Dictionary<PixelProject, Button>();
        PixelProject[] openProjects = projects.Append(project).Distinct().ToArray();
        void UpdateProjectTabs()
        {
            foreach (var (openProject, tabButton) in tabButtons)
                tabButton.Text = openProject.Name + (openProject.IsDirty ? " *" : "");
        }
        foreach (PixelProject openProject in openProjects)
        {
            bool isActive = ReferenceEquals(openProject, project);
            var tab = new Panel
            {
                Size = new Size(180, 28),
                Margin = new Padding(2, 0, 2, 0),
                BackColor = isActive ? Color.FromArgb(61, 61, 82) : ButtonColor
            };
            var tabButton = CreateButton("");
            tabButton.Location = Point.Empty;
            tabButton.Size = new Size(152, 28);
            tabButton.Margin = Padding.Empty;
            tabButton.AccessibleName = $"Project tab: {openProject.Name}";
            tabButton.AccessibleDescription = isActive
                ? "Active project tab"
                : $"Switch to {openProject.Name}";
            tabButton.BackColor = isActive ? Color.FromArgb(61, 61, 82) : ButtonColor;
            tabButton.FlatAppearance.BorderColor = isActive
                ? Color.FromArgb(54, 117, 204)
                : Color.FromArgb(75, 75, 92);
            tabButton.FlatAppearance.BorderSize = 1;
            tabButton.Click += (_, _) =>
            {
                if (layerAdjustmentPreview is not null)
                {
                    MessageBox.Show(this, "Apply or cancel the layer adjustment before switching projects.",
                        "Layer Adjustment", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                if (!ReferenceEquals(openProject, project))
                    ShowProject(openProject);
            };
            var closeTabButton = CreateButton("×");
            closeTabButton.Size = new Size(24, 24);
            closeTabButton.Location = new Point(152, 0);
            closeTabButton.Margin = Padding.Empty;
            closeTabButton.Text = "";
            closeTabButton.Image = LoadToolbarImage("close");
            closeTabButton.ImageAlign = ContentAlignment.MiddleCenter;
            closeTabButton.BackColor = tab.BackColor;
            closeTabButton.FlatAppearance.BorderSize = 0;
            closeTabButton.FlatAppearance.MouseOverBackColor = Color.FromArgb(78, 78, 101);
            closeTabButton.FlatAppearance.MouseDownBackColor = Color.FromArgb(48, 48, 64);
            closeTabButton.AccessibleName = $"Close project tab: {openProject.Name}";
            closeTabButton.AccessibleDescription = $"Close {openProject.Name}";
            closeTabButton.Disposed += (_, _) => closeTabButton.Image?.Dispose();
            closeTabButton.Click += (_, _) =>
            {
                if (layerAdjustmentPreview is not null)
                {
                    MessageBox.Show(this, "Apply or cancel the layer adjustment before closing a project.",
                        "Layer Adjustment", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                CloseProject(openProject);
            };
            tab.Controls.Add(tabButton);
            tab.Controls.Add(closeTabButton);
            tabButtons.Add(openProject, tabButton);
            projectTabs.Controls.Add(tab);
            EventHandler projectChanged = (_, _) => UpdateProjectTabs();
            openProject.Changed += projectChanged;
            layout.Disposed += (_, _) => openProject.Changed -= projectChanged;
        }
        UpdateProjectTabs();
        layout.Controls.Add(projectTabs, 0, 0);
        layout.Controls.Add(menuStrip, 0, 1);

        var header = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            WrapContents = false,
            AutoScroll = true,
            BackColor = ButtonColor,
            Padding = new Padding(7, 5, 7, 4)
        };
        var backButton = CreateButton("Back to Menu");
        backButton.AutoSize = true;
        backButton.Click += (_, _) => ShowMainMenu();
        var newButton = CreateButton("");
        newButton.AccessibleName = "New project";
        newButton.Size = new Size(34, 32);
        SetToolbarIcon(newButton, "new");
        newButton.Click += (_, _) => CreateProject();
        var openButton = CreateButton("");
        openButton.AccessibleName = "Open project";
        openButton.Size = new Size(34, 32);
        SetToolbarIcon(openButton, "open");
        openButton.Click += (_, _) => OpenProject();
        var projectLabel = new Label
        {
            Text = $"{project.Name}  -  {project.Width} x {project.Height} px",
            AutoSize = true,
            ForeColor = ForeColor,
            Margin = new Padding(3, 8, 8, 0)
        };
        var saveButton = CreateButton("Save");
        saveButton.Size = new Size(34, 32);
        var saveAsButton = CreateButton("Save As...");
        var exportButton = CreateButton("Export PNG...");
        var exportFramesButton = CreateButton("Export All Frames...");
        var exportAnimationButton = CreateButton("Export Animation...");
        saveButton.Text = "";
        saveButton.AccessibleName = "Save project";
        SetToolbarIcon(saveButton, "save");
        var zoomBox = new ComboBox
        {
            Width = 85,
            DropDownStyle = ComboBoxStyle.DropDown,
            BackColor = ButtonColor,
            ForeColor = ForeColor,
            Margin = new Padding(5, 5, 5, 0)
        };
        zoomBox.Items.AddRange(["25%", "50%", "100%", "200%", "400%", "800%"]);
        zoomBox.AccessibleName = "Canvas zoom percentage";
        var actualSize = CreateButton("1x");
        var fitCanvas = CreateButton("Fit");
        var pixelGrid = new CheckBox
        {
            Text = "Pixel grid",
            AutoSize = true,
            Checked = true,
            AccessibleName = "Pixel grid overlay",
            Margin = new Padding(6, 9, 3, 0)
        };
        var isometricGrid = new CheckBox { Text = "Iso grid", AutoSize = true, Margin = new Padding(6, 9, 3, 0) };
        var autoSelect = new CheckBox
        {
            Text = "Auto Select",
            AutoSize = true,
            Margin = new Padding(6, 9, 3, 0),
            AccessibleName = "Auto select sprite layers",
            AccessibleDescription = "Automatically select the visible sprite layer under the pointer. Hold Ctrl to temporarily enable; Ctrl+Shift adds layers."
        };
        var brushSizeLabel = new Label
        {
            Text = "Brush: 1 px",
            AutoSize = true,
            Margin = new Padding(6, 9, 3, 0),
            AccessibleName = "Current brush size",
            AccessibleDescription = "Use ] to increase or [ to decrease the Pencil or Eraser brush size."
        };
        var snapMode = new ComboBox
        {
            Width = 115,
            DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = ButtonColor,
            ForeColor = ForeColor,
            Margin = new Padding(5, 5, 5, 0),
            AccessibleName = "Grid snap mode"
        };
        snapMode.Items.AddRange(["Snap: Off", "Pixel", "Tile", "Subdivision"]);
        var gridSettingsButton = CreateButton("Grid...");
        gridSettingsButton.AutoSize = true;
        var alignHorizontalButton = CreateButton("Align H");
        SetToolbarIcon(alignHorizontalButton, "align-vertical");
        alignHorizontalButton.AutoSize = false;
        alignHorizontalButton.Size = new Size(27, 27);
        alignHorizontalButton.Enabled = false;
        alignHorizontalButton.AccessibleName = "Align selected layers horizontally";
        alignHorizontalButton.AccessibleDescription = "Align the horizontal centers of selected layers.";
        toolTip.SetToolTip(alignHorizontalButton, alignHorizontalButton.AccessibleDescription);
        var alignVerticalButton = CreateButton("Align V");
        SetToolbarIcon(alignVerticalButton, "align-horizontal");
        alignVerticalButton.AutoSize = false;
        alignVerticalButton.Size = new Size(27, 27);
        alignVerticalButton.Enabled = false;
        alignVerticalButton.AccessibleName = "Align selected layers vertically";
        alignVerticalButton.AccessibleDescription = "Align the vertical centers of selected layers.";
        toolTip.SetToolTip(alignVerticalButton, alignVerticalButton.AccessibleDescription);
        foreach (Button button in new[] { actualSize, fitCanvas })
        {
            button.AutoSize = true;
        }
        layout.Controls.Add(header, 0, 2);

        var workspace = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 2 };
        workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 230));
        workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 270));
        workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 200));
        workspace.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        workspace.RowStyles.Add(new RowStyle(SizeType.Absolute, 225));
        layout.Controls.Add(workspace, 0, 3);

        Control SectionHeader(string title, int width)
        {
            var section = new Panel
            {
                Size = new Size(width, 25),
                BackColor = Color.FromArgb(43, 43, 59),
                Margin = new Padding(0, 0, 0, 4)
            };
            section.Controls.Add(new Label
            {
                Text = title,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = ForeColor,
                Padding = new Padding(6, 0, 0, 0)
            });
            return section;
        }

        var tools = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = PanelColor,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            Padding = new Padding(8)
        };
        var pencil = CreateButton("Pencil");
        var eraser = CreateButton("Eraser");
        var eyedropper = CreateButton("Eyedropper");
        var fill = CreateButton("Fill");
        var zoomTool = CreateButton("Zoom");
        zoomTool.AccessibleDescription = "Zoom in; Alt-click out.";
        var line = CreateButton("Line");
        var rectangle = CreateButton("Rectangle");
        var ellipse = CreateButton("Ellipse");
        var select = CreateButton("Select");
        var move = CreateButton("Move");
        var hand = CreateButton("Hand");
        var cropExtend = CreateButton("Crop/Extend Tool");
        cropExtend.AccessibleDescription = "Drag a canvas edge or corner to crop or extend the canvas.";
        toolTip.SetToolTip(cropExtend, cropExtend.AccessibleDescription);
        var smudge = CreateButton("Smudge tool");
        smudge.AccessibleDescription = "Drag over pixels to blend and smear their colors.";
        toolTip.SetToolTip(smudge, smudge.AccessibleDescription);
        var copy = CreateButton("Copy");
        var paste = CreateButton("Paste");
        var deselect = CreateButton("Deselect");
        var colorButton = CreateButton("Color...");
        var undoButton = CreateButton("Undo");
        var redoButton = CreateButton("Redo");
        var toolGrid = new TableLayoutPanel
        {
            Size = new Size(190, 158),
            ColumnCount = 4,
            RowCount = 4,
            BackColor = PanelColor,
            Margin = new Padding(0, 0, 0, 4)
        };
        for (int column = 0; column < 4; column++)
            toolGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        for (int row = 0; row < 4; row++)
            toolGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 25));
        var primaryTools = new (Button Button, string Name, string Icon)[]
        {
            (move, "Move", "move"),
            (select, "Selection", "select"),
            (pencil, "Pencil", "pencil"),
            (eraser, "Eraser", "eraser"),
            (fill, "Fill bucket", "fill"),
            (eyedropper, "Eyedropper", "eyedropper"),
            (zoomTool, "Zoom", "zoom"),
            (rectangle, "Rectangle", "rectangle"),
            (ellipse, "Ellipse", "ellipse"),
            (line, "Line", "line"),
            (hand, "Hand / pan", "hand"),
            (cropExtend, "Crop/Extend Tool", "crop-extend"),
            (smudge, "Smudge tool", "smudge")
        };
        for (int index = 0; index < primaryTools.Length; index++)
        {
            (Button button, string name, string icon) = primaryTools[index];
            button.Text = "";
            button.Size = new Size(40, 34);
            button.Margin = new Padding(2);
            button.AccessibleName = name;
            SetToolbarIcon(button, icon);
            toolGrid.Controls.Add(button, index % 4, index / 4);
        }
        void AddExpandableToolIndicator(Button button)
        {
            button.Paint += (_, e) =>
            {
                int right = button.ClientSize.Width - 2;
                int bottom = button.ClientSize.Height - 2;
                Point[] triangle =
                [
                    new Point(right, bottom),
                    new Point(right, bottom - 6),
                    new Point(right - 6, bottom)
                ];
                using var brush = new SolidBrush(button.ForeColor);
                e.Graphics.FillPolygon(brush, triangle);
            };
        }
        AddExpandableToolIndicator(rectangle);
        AddExpandableToolIndicator(ellipse);
        Image zoomInIcon = zoomTool.Image
            ?? throw new InvalidOperationException("The Zoom In toolbar icon was not initialized.");
        Image zoomOutIcon = LoadToolbarImage("zoom-out");
        zoomTool.Disposed += (_, _) => zoomOutIcon.Dispose();
        Image rectangleOutlineIcon = rectangle.Image
            ?? throw new InvalidOperationException("The Rectangle toolbar icon was not initialized.");
        Image rectangleFilledIcon = LoadToolbarImage("rectangle-filled");
        rectangle.Disposed += (_, _) => rectangleFilledIcon.Dispose();
        Image ellipseOutlineIcon = ellipse.Image
            ?? throw new InvalidOperationException("The Ellipse toolbar icon was not initialized.");
        Image ellipseFilledIcon = LoadToolbarImage("ellipse-filled");
        ellipse.Disposed += (_, _) => ellipseFilledIcon.Dispose();
        EditorCanvas canvas = null!;
        bool rectangleFilled = false;
        bool ellipseFilled = false;
        void SetZoomModifierIcon(bool altDown)
        {
            zoomTool.Image = altDown ? zoomOutIcon : zoomInIcon;
        }
        tools.Controls.Add(toolGrid);
        var toolActions = new TableLayoutPanel
        {
            Size = new Size(190, 58),
            ColumnCount = 2,
            RowCount = 2,
            Margin = new Padding(0, 0, 0, 5)
        };
        for (int column = 0; column < 2; column++)
            toolActions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        for (int row = 0; row < 2; row++)
            toolActions.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        foreach (Button button in new[] { copy, paste, deselect, colorButton })
        {
            button.Dock = DockStyle.Fill;
            button.Margin = new Padding(2);
        }
        toolActions.Controls.Add(copy, 0, 0);
        toolActions.Controls.Add(paste, 1, 0);
        toolActions.Controls.Add(deselect, 0, 1);
        toolActions.Controls.Add(colorButton, 1, 1);
        tools.Controls.Add(toolActions);
        undoButton.Size = new Size(34, 32);
        redoButton.Size = new Size(34, 32);
        undoButton.Text = "";
        redoButton.Text = "";
        undoButton.AccessibleName = "Undo";
        redoButton.AccessibleName = "Redo";
        SetToolbarIcon(undoButton, "undo");
        SetToolbarIcon(redoButton, "redo");
        tools.Controls.Add(new Panel
        {
            Width = 190,
            Height = 1,
            BackColor = Color.FromArgb(65, 65, 75),
            Margin = new Padding(3, 10, 3, 8)
        });
        tools.Controls.Add(SectionHeader("Palette", 190));
        var paletteSelectorRow = new FlowLayoutPanel
        {
            Size = new Size(190, 30),
            WrapContents = false,
            Margin = Padding.Empty
        };
        var paletteSelector = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 130,
            BackColor = ButtonColor,
            ForeColor = ForeColor,
            AccessibleName = "Select color palette",
            Margin = new Padding(0, 2, 2, 2)
        };
        var createPaletteButton = CreateButton("");
        createPaletteButton.Size = new Size(25, 25);
        createPaletteButton.AccessibleName = "Create palette";
        createPaletteButton.Margin = new Padding(1, 1, 2, 1);
        SetToolbarIcon(createPaletteButton, "plus");
        var deletePaletteButton = CreateButton("");
        deletePaletteButton.Size = new Size(25, 25);
        deletePaletteButton.AccessibleName = "Delete palette";
        deletePaletteButton.Margin = new Padding(1);
        SetToolbarIcon(deletePaletteButton, "trash");
        paletteSelectorRow.Controls.Add(paletteSelector);
        paletteSelectorRow.Controls.Add(createPaletteButton);
        paletteSelectorRow.Controls.Add(deletePaletteButton);
        tools.Controls.Add(paletteSelectorRow);
        var paletteSwatches = new FlowLayoutPanel
        {
            Size = new Size(190, 80),
            AutoScroll = true,
            BackColor = PanelColor,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = new Padding(0, 0, 0, 3)
        };
        tools.Controls.Add(paletteSwatches);
        var addSwatchButton = CreateButton("Add Current Color");
        addSwatchButton.Size = new Size(190, 28);
        addSwatchButton.AccessibleName = "Add current color to palette";
        tools.Controls.Add(addSwatchButton);
        var colorSectionHeader = SectionHeader("Color", 190);
        colorSectionHeader.Margin = new Padding(0, 8, 0, 4);
        tools.Controls.Add(colorSectionHeader);
        var colorPicker = new ColorPickerControl
        {
            Size = new Size(190, 108),
            BackColor = PanelColor,
            AccessibleName = "Color picker",
            Margin = new Padding(0, 0, 0, 5)
        };
        tools.Controls.Add(colorPicker);

        TrackBar CreateColorSlider(string accessibleName, int minimum, int maximum, int value) => new()
        {
            Minimum = minimum,
            Maximum = maximum,
            Value = value,
            TickStyle = TickStyle.None,
            AutoSize = false,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            AccessibleName = accessibleName
        };
        var colorTargets = new FlowLayoutPanel
        {
            Size = new Size(106, 32),
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = new Padding(0, 0, 0, 4)
        };
        var foregroundButton = CreateButton("FG");
        foregroundButton.Size = new Size(34, 28);
        foregroundButton.Margin = new Padding(1);
        foregroundButton.AccessibleName = "Foreground color";
        var backgroundButton = CreateButton("BG");
        backgroundButton.Size = new Size(34, 28);
        backgroundButton.Margin = new Padding(1);
        backgroundButton.AccessibleName = "Background color";
        var swapColorsButton = CreateButton("");
        swapColorsButton.Size = new Size(28, 28);
        swapColorsButton.Margin = new Padding(1);
        swapColorsButton.AccessibleName = "Swap foreground and background colors";
        SetToolbarIcon(swapColorsButton, "swap-colors");
        colorTargets.Controls.Add(foregroundButton);
        colorTargets.Controls.Add(backgroundButton);
        colorTargets.Controls.Add(swapColorsButton);
        var hexColorBox = new TextBox
        {
            Width = 80,
            BackColor = ButtonColor,
            ForeColor = ForeColor,
            Text = "#000000",
            AccessibleName = "Hex color value",
            Margin = new Padding(2, 1, 0, 4)
        };
        var colorEntry = new FlowLayoutPanel
        {
            Size = new Size(190, 34),
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = new Padding(0, 0, 0, 3)
        };
        colorEntry.Controls.Add(colorTargets);
        colorEntry.Controls.Add(hexColorBox);
        tools.Controls.Add(colorEntry);
        void AddToolbarSeparator() => header.Controls.Add(new Panel
        {
            Width = 1,
            Height = 26,
            BackColor = Color.FromArgb(65, 65, 81),
            Margin = new Padding(3, 3, 3, 0)
        });
        header.Controls.Add(newButton);
        header.Controls.Add(openButton);
        header.Controls.Add(saveButton);
        header.Controls.Add(undoButton);
        header.Controls.Add(redoButton);
        AddToolbarSeparator();
        header.Controls.Add(zoomBox);
        header.Controls.Add(actualSize);
        header.Controls.Add(fitCanvas);
        AddToolbarSeparator();
        header.Controls.Add(pixelGrid);
        header.Controls.Add(isometricGrid);
        header.Controls.Add(snapMode);
        header.Controls.Add(gridSettingsButton);
        AddToolbarSeparator();
        header.Controls.Add(alignHorizontalButton);
        header.Controls.Add(alignVerticalButton);
        AddToolbarSeparator();
        header.Controls.Add(autoSelect);
        header.Controls.Add(brushSizeLabel);
        AddToolbarSeparator();
        header.Controls.Add(projectLabel);
        var viewport = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = Padding.Empty };
        viewport.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        viewport.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, SystemInformation.VerticalScrollBarWidth));
        viewport.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        viewport.RowStyles.Add(new RowStyle(SizeType.Absolute, SystemInformation.HorizontalScrollBarHeight));
        workspace.Controls.Add(viewport, 1, 0);
        canvas = new EditorCanvas(project)
        {
            Dock = DockStyle.Fill,
            BackColor = BackColor,
            Margin = Padding.Empty,
            DrawingColor = foregroundColor
        };
        void UpdateBrushSizeLabel() => brushSizeLabel.Text = $"Brush: {canvas.BrushSize} px";
        bool autoSelectPreference = autoSelect.Checked;
        bool syncingAutoSelect = false;
        void UpdateAutoSelectMode(bool controlDown)
        {
            bool enabled = autoSelectPreference || controlDown;
            canvas.AutoSelectEnabled = enabled;
            if (autoSelect.Checked == enabled) return;
            syncingAutoSelect = true;
            try { autoSelect.Checked = enabled; }
            finally { syncingAutoSelect = false; }
        }
        autoSelect.CheckedChanged += (_, _) =>
        {
            if (syncingAutoSelect) return;
            autoSelectPreference = autoSelect.Checked;
            UpdateAutoSelectMode((Control.ModifierKeys & Keys.Control) != 0);
        };
        UpdateAutoSelectMode(false);
        var horizontalScroll = new HScrollBar { Dock = DockStyle.Fill, Visible = false, Margin = Padding.Empty };
        var verticalScroll = new VScrollBar { Dock = DockStyle.Fill, Visible = false, Margin = Padding.Empty };
        viewport.Controls.Add(canvas, 0, 0);
        viewport.Controls.Add(horizontalScroll, 0, 1);
        viewport.Controls.Add(verticalScroll, 1, 0);
        activeCanvas = canvas;
        canvas.Disposed += (_, _) => activeCanvas = null;
        bool updatingScrollbars = false;
        void UpdateScrollbars()
        {
            if (updatingScrollbars || canvas.IsDisposed) return;
            updatingScrollbars = true;
            try
            {
                RectangleF bounds = canvas.ViewBounds;
                void UpdateScrollBar(ScrollBar scrollbar, float extent, int available, float position)
                {
                    int range = (int)Math.Ceiling(Math.Max(0, extent - available));
                    scrollbar.Visible = range > 0;
                    int page = Math.Max(1, available);
                    scrollbar.Minimum = 0;
                    scrollbar.LargeChange = page;
                    scrollbar.Maximum = range + page - 1;
                    scrollbar.SmallChange = Math.Max(1, page / 10);
                    scrollbar.Value = Math.Clamp((int)Math.Round(-position), 0, range);
                }
                UpdateScrollBar(horizontalScroll, bounds.Width, canvas.ClientSize.Width, bounds.Left);
                UpdateScrollBar(verticalScroll, bounds.Height, canvas.ClientSize.Height, bounds.Top);
            }
            finally { updatingScrollbars = false; }
        }
        horizontalScroll.ValueChanged += (_, _) =>
        {
            if (!updatingScrollbars) canvas.ScrollTo(horizontalScroll.Value, true);
        };
        verticalScroll.ValueChanged += (_, _) =>
        {
            if (!updatingScrollbars) canvas.ScrollTo(verticalScroll.Value, false);
        };
        canvas.ViewChanged += (_, _) => UpdateScrollbars();
        UpdateScrollbars();
        saveButton.Click += (_, _) => { canvas.FinishStroke(); SaveProject(project, false); };
        saveAsButton.Click += (_, _) => { canvas.FinishStroke(); SaveProject(project, true); };
        exportButton.Click += (_, _) => { canvas.FinishStroke(); ExportPng(project); };
        actualSize.Click += (_, _) => canvas.SetActualSize();
        fitCanvas.Click += (_, _) => canvas.FitCanvas();
        pixelGrid.CheckedChanged += (_, _) => { canvas.ShowPixelGrid = pixelGrid.Checked; canvas.Invalidate(); };
        canvas.ShowPixelGrid = pixelGrid.Checked;
        bool updatingGridControls = false;
        gridSettingsButton.Click += (_, _) => ShowGridSettings(project, canvas);
        isometricGrid.CheckedChanged += (_, _) =>
        {
            if (updatingGridControls || project.GridSettings.Mode != ProjectGridMode.Isometric) return;
            ProjectGridSettings current = project.GridSettings;
            project.SetGridSettings(current with { Visible = isometricGrid.Checked });
        };
        snapMode.SelectedIndexChanged += (_, _) =>
        {
            if (updatingGridControls) return;
            if (project.GridSettings.Mode == ProjectGridMode.Standard &&
                snapMode.SelectedIndex > (int)GridSnapMode.Pixel)
            {
                updatingGridControls = true;
                snapMode.SelectedIndex = (int)GridSnapMode.Off;
                updatingGridControls = false;
                return;
            }
            ProjectGridSettings current = project.GridSettings;
            project.SetGridSettings(current with { SnapMode = (GridSnapMode)snapMode.SelectedIndex });
        };
        string displayedZoom = "";
        void UpdateZoomText()
        {
            displayedZoom = $"{canvas.Zoom * 100:0.#}%";
            zoomBox.Text = displayedZoom;
        }
        void ApplyZoomText()
        {
            if (zoomBox.Text == displayedZoom) return;
            string value = zoomBox.Text.Trim().TrimEnd('%').Trim();
            if (!float.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out float percent) ||
                !float.IsFinite(percent) || percent < 1 || percent > 6400)
            {
                MessageBox.Show(this, "Enter a zoom percentage between 1% and 6400%.",
                    "Zoom", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                UpdateZoomText();
                return;
            }
            canvas.SetZoomAtCenter(percent / 100);
        }
        canvas.ViewChanged += (_, _) => UpdateZoomText();
        zoomBox.SelectedIndexChanged += (_, _) => ApplyZoomText();
        zoomBox.Leave += (_, _) => ApplyZoomText();
        zoomBox.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                ApplyZoomText();
                e.SuppressKeyPress = true;
            }
        };
        UpdateZoomText();

        var previewPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = PanelColor,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            Padding = new Padding(10),
            AccessibleName = "Preview panel"
        };
        var previewZoomControls = new FlowLayoutPanel
        {
            Size = new Size(155, 28),
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = Padding.Empty
        };
        var previewZoomOut = CreateButton("-");
        previewZoomOut.Size = new Size(29, 26);
        previewZoomOut.Margin = new Padding(1);
        previewZoomOut.AccessibleName = "Zoom out preview";
        SetToolbarIcon(previewZoomOut, "zoom-out", 20);
        var previewZoomIn = CreateButton("+");
        previewZoomIn.Size = new Size(29, 26);
        previewZoomIn.Margin = new Padding(1);
        previewZoomIn.AccessibleName = "Zoom in preview";
        SetToolbarIcon(previewZoomIn, "zoom-in", 20);
        var previewZoomLabel = new Label
        {
            Size = new Size(46, 26),
            Text = "100%",
            TextAlign = ContentAlignment.MiddleCenter,
            Margin = new Padding(1),
            AccessibleName = "Preview zoom percentage"
        };
        var previewFit = CreateButton("Fit");
        previewFit.Size = new Size(40, 26);
        previewFit.Margin = new Padding(1);
        previewFit.AccessibleName = "Fit preview";
        previewZoomControls.Controls.Add(previewZoomOut);
        previewZoomControls.Controls.Add(previewZoomIn);
        previewZoomControls.Controls.Add(previewZoomLabel);
        previewZoomControls.Controls.Add(previewFit);
        toolTip.SetToolTip(previewZoomOut, "Zoom out of the preview");
        toolTip.SetToolTip(previewZoomIn, "Zoom into the preview");
        toolTip.SetToolTip(previewFit, "Fit the artwork to the preview");
        previewPanel.Controls.Add(previewZoomControls);
        var artworkPreview = new ZoomableCanvasPreview(project)
        {
            Size = new Size(155, 110),
            Padding = new Padding(6),
            BackColor = BackColor,
            AccessibleName = "Artwork preview"
        };
        previewPanel.Controls.Add(artworkPreview);
        void UpdatePreviewZoomLabel() => previewZoomLabel.Text = $"{artworkPreview.ZoomFactor * 100:0}%";
        previewZoomOut.Click += (_, _) => artworkPreview.ZoomBy(1 / 1.25f);
        previewZoomIn.Click += (_, _) => artworkPreview.ZoomBy(1.25f);
        previewFit.Click += (_, _) => artworkPreview.FitToPreview();
        artworkPreview.ZoomChanged += (_, _) => UpdatePreviewZoomLabel();
        var layersPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = PanelColor,
            ColumnCount = 1,
            RowCount = 2,
            Padding = Padding.Empty,
            AccessibleName = "Layers panel"
        };
        layersPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layersPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layersPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 35));
        var layersContent = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = PanelColor,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            Padding = new Padding(10),
            AccessibleName = "Layers panel contents"
        };
        layersPanel.Controls.Add(layersContent, 0, 0);
        var layerOpacityLabel = new Label
        {
            Text = "Opacity: 100%",
            AutoSize = true,
            Margin = new Padding(3, 12, 3, 3)
        };
        layersContent.Controls.Add(layerOpacityLabel);
        var layerOpacity = new TrackBar
        {
            Minimum = 0,
            Maximum = 100,
            Value = 100,
            TickFrequency = 10,
            LargeChange = 10,
            SmallChange = 1,
            TickStyle = TickStyle.BottomRight,
            Width = 190,
            BackColor = PanelColor,
            Margin = new Padding(0, 4, 0, 0),
            AccessibleName = "Layer opacity from 0 to 100 percent"
        };
        layersContent.Controls.Add(layerOpacity);
        var layersSectionHeader = SectionHeader("Layers", 270);
        layersSectionHeader.Margin = new Padding(0, 10, 0, 4);
        layersContent.Controls.Add(layersSectionHeader);
        var layerRows = new FlowLayoutPanel
        {
            Size = new Size(270, 38),
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            BackColor = ButtonColor,
            AccessibleName = "Layers, top to bottom"
        };
        var layerRowsViewport = new Panel
        {
            Size = new Size(270, 38),
            AutoScroll = true,
            AccessibleName = "Layer rows viewport"
        };
        layerRows.Dock = DockStyle.Top;
        layerRowsViewport.Controls.Add(layerRows);
        layersContent.Controls.Add(layerRowsViewport);
        var layerButtons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Padding = new Padding(10, 2, 10, 2),
            Margin = Padding.Empty,
            AccessibleName = "Layer actions"
        };
        Button LayerButton(string text)
        {
            Button button = CreateButton(text);
            button.Size = new Size(80, 27);
            button.Margin = new Padding(2);
            layerButtons.Controls.Add(button);
            return button;
        }
        var addLayer = LayerButton("Add");
        addLayer.AccessibleName = "Add layer";
        addLayer.AccessibleDescription = "Add a new layer.";
        SetToolbarIcon(addLayer, "add-frame");
        addLayer.AutoSize = false;
        addLayer.Size = new Size(27, 27);
        var duplicateLayer = LayerButton("Duplicate");
        duplicateLayer.AccessibleName = "Duplicate layer";
        duplicateLayer.AccessibleDescription = "Duplicate the selected layer.";
        SetToolbarIcon(duplicateLayer, "duplicate-frame");
        duplicateLayer.AutoSize = false;
        duplicateLayer.Size = new Size(27, 27);
        var renameLayer = LayerButton("Rename");
        renameLayer.AccessibleName = "Rename layer";
        renameLayer.AccessibleDescription = "Rename the selected layer.";
        SetToolbarIcon(renameLayer, "paste-frame");
        renameLayer.AutoSize = false;
        renameLayer.Size = new Size(27, 27);
        var deleteLayer = LayerButton("Delete");
        deleteLayer.AccessibleName = "Delete layer";
        deleteLayer.AccessibleDescription = "Delete selected layer(s).";
        SetToolbarIcon(deleteLayer, "rename-frame");
        deleteLayer.AutoSize = false;
        deleteLayer.Size = new Size(27, 27);
        var layerUp = LayerButton("Up");
        layerUp.AccessibleName = "Layer up";
        layerUp.AccessibleDescription = "Move the selected layer up.";
        SetToolbarIcon(layerUp, "layer-up");
        layerUp.AutoSize = false;
        layerUp.Size = new Size(27, 27);
        var layerDown = LayerButton("Down");
        layerDown.AccessibleName = "Layer down";
        layerDown.AccessibleDescription = "Move the selected layer down.";
        SetToolbarIcon(layerDown, "layer-down");
        layerDown.AutoSize = false;
        layerDown.Size = new Size(27, 27);
        var mergeLayer = LayerButton("Merge down");
        mergeLayer.AccessibleName = "Merge layer";
        mergeLayer.AccessibleDescription = "Merge the selected layer down.";
        SetToolbarIcon(mergeLayer, "merge-layer");
        mergeLayer.AutoSize = false;
        mergeLayer.Size = new Size(27, 27);
        layersPanel.Controls.Add(layerButtons, 0, 1);

        var timeline = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = PanelColor,
            Padding = new Padding(8),
            ColumnCount = 1,
            RowCount = 2
        };
        timeline.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
        timeline.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var timelineControls = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            WrapContents = false,
            AccessibleName = "Animation controls",
            Margin = Padding.Empty
        };
        timelineControls.Controls.Add(new Label
        {
            Text = "FRAMES",
            AutoSize = true,
            Margin = new Padding(3, 8, 8, 3)
        });
        Button FrameButton(string text)
        {
            Button button = CreateButton(text);
            button.AutoSize = true;
            button.Height = 28;
            button.Margin = new Padding(2);
            button.AccessibleName = text switch
            {
                "Add" => "Add frame",
                "Duplicate" => "Duplicate frame",
                "Copy" => "Copy frame contents",
                "Paste" => "Paste frame contents",
                "Delete" => "Delete frame",
                "Rename" => "Rename frame",
                "Earlier" => "Move frame earlier",
                "Later" => "Move frame later",
                "Previous" => "Previous frame",
                "Next" => "Next frame",
                _ => text
            };
            timelineControls.Controls.Add(button);
            return button;
        }
        Image SetTransportIcon(Button button, string imageName, string accessibleName, string description)
        {
            button.Text = "";
            button.AutoSize = false;
            button.Size = new Size(28, 28);
            button.Padding = Padding.Empty;
            button.ImageAlign = ContentAlignment.MiddleCenter;
            button.AccessibleName = accessibleName;
            button.AccessibleDescription = description;
            Image icon = LoadToolbarImage(imageName);
            button.Image = icon;
            button.Disposed += (_, _) => icon.Dispose();
            return icon;
        }
        var addFrame = FrameButton("Add");
        SetTransportIcon(addFrame, "add-frame", "Add frame", "Add frame.");
        var duplicateFrame = FrameButton("Duplicate");
        SetTransportIcon(duplicateFrame, "duplicate-frame", "Duplicate frame", "Duplicate frame.");
        var copyFrame = FrameButton("Copy");
        SetTransportIcon(copyFrame, "copy-frame", "Copy frame contents", "Copy frame.");
        var pasteFrame = FrameButton("Paste");
        SetTransportIcon(pasteFrame, "delete-frame", "Paste frame contents", "Paste frame.");
        pasteFrame.Enabled = false;
        var deleteFrame = FrameButton("Delete");
        SetTransportIcon(deleteFrame, "rename-frame", "Delete frame", "Delete frame.");
        var renameFrame = FrameButton("Rename");
        SetTransportIcon(renameFrame, "paste-frame", "Rename frame", "Rename frame.");
        var frameEarlier = FrameButton("Earlier");
        SetTransportIcon(frameEarlier, "earlier-frame", "Move frame earlier", "Move frame earlier.");
        var frameLater = FrameButton("Later");
        SetTransportIcon(frameLater, "later-frame", "Move frame later", "Move frame later.");
        var previousFrame = FrameButton("Previous");
        SetTransportIcon(previousFrame, "previous-frame", "Previous frame", "Previous frame.");
        var playPause = FrameButton("Play");
        Image playIcon = SetTransportIcon(playPause, "play", "Play animation", "Play animation.");
        Image pauseIcon = LoadToolbarImage("pause");
        playPause.Disposed += (_, _) =>
        {
            pauseIcon.Dispose();
        };
        var nextFrame = FrameButton("Next");
        SetTransportIcon(nextFrame, "next-frame", "Next frame", "Next frame.");
        timelineControls.Controls.Add(new Label
        {
            Text = "Frame duration (ms)",
            AutoSize = true,
            Margin = new Padding(8, 8, 3, 3)
        });
        var frameDuration = new NumericUpDown
        {
            Minimum = 1,
            Maximum = PixelProject.MaximumFrameDurationMilliseconds,
            Value = project.ActiveFrame.DurationMilliseconds,
            Width = 90,
            BackColor = ButtonColor,
            ForeColor = ForeColor,
            Margin = new Padding(2, 3, 3, 3),
            AccessibleName = "Frame duration in milliseconds"
        };
        timelineControls.Controls.Add(frameDuration);
        var loopPlayback = new CheckBox
        {
            Text = "Loop",
            AutoSize = true,
            Checked = true,
            AccessibleName = "Loop animation playback",
            Margin = new Padding(8, 7, 3, 3)
        };
        timelineControls.Controls.Add(loopPlayback);
        timelineControls.Controls.Add(new Label
        {
            Text = "Speed",
            AutoSize = true,
            Margin = new Padding(8, 8, 3, 3)
        });
        var playbackSpeed = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 70,
            BackColor = ButtonColor,
            ForeColor = ForeColor,
            AccessibleName = "Animation playback speed",
            Margin = new Padding(2, 3, 3, 3)
        };
        playbackSpeed.Items.AddRange(["0.25x", "0.5x", "1x", "2x", "4x"]);
        playbackSpeed.SelectedIndex = 2;
        timelineControls.Controls.Add(playbackSpeed);
        var playbackFrameRate = new Label
        {
            AutoSize = true,
            Margin = new Padding(8, 8, 3, 3),
            AccessibleName = "Current animation preview frame rate"
        };
        timelineControls.Controls.Add(playbackFrameRate);
        var onionSkinEnabled = new CheckBox
        {
            Text = "Onion skin",
            AutoSize = true,
            AccessibleName = "Enable onion skin",
            Margin = new Padding(8, 7, 3, 3)
        };
        var previousOnionEnabled = new CheckBox
        {
            Text = "Previous",
            AutoSize = true,
            Checked = true,
            Enabled = false,
            AccessibleName = "Show previous onion frames",
            Margin = new Padding(2, 7, 3, 3)
        };
        var nextOnionEnabled = new CheckBox
        {
            Text = "Next",
            AutoSize = true,
            Checked = true,
            Enabled = false,
            AccessibleName = "Show next onion frames",
            Margin = new Padding(2, 7, 3, 3)
        };
        var onionFrameCount = new NumericUpDown
        {
            Minimum = 1,
            Maximum = 5,
            Value = 1,
            Width = 48,
            Enabled = false,
            BackColor = ButtonColor,
            ForeColor = ForeColor,
            AccessibleName = "Onion skin neighboring frame count",
            Margin = new Padding(2, 3, 3, 3)
        };
        timelineControls.Controls.Add(onionSkinEnabled);
        timelineControls.Controls.Add(previousOnionEnabled);
        timelineControls.Controls.Add(nextOnionEnabled);
        timelineControls.Controls.Add(new Label
        {
            Text = "Neighbors",
            AutoSize = true,
            Margin = new Padding(5, 8, 2, 3)
        });
        timelineControls.Controls.Add(onionFrameCount);
        var onionOpacityPopup = new Form
        {
            Text = "Opacity",
            StartPosition = FormStartPosition.Manual,
            FormBorderStyle = FormBorderStyle.FixedToolWindow,
            ControlBox = false,
            ShowInTaskbar = false,
            ClientSize = new Size(76, 226),
            BackColor = PanelColor,
            ForeColor = ForeColor,
            KeyPreview = true,
            AccessibleName = "Onion skin opacity slider popup"
        };
        var onionOpacityPopupLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Padding = new Padding(3)
        };
        onionOpacityPopupLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        onionOpacityPopupLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var onionOpacityPopupLabel = new Label
        {
            Text = "38%",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            AccessibleName = "Onion skin opacity readout"
        };
        var onionOpacity = new TrackBar
        {
            Minimum = 0,
            Maximum = 100,
            Value = 38,
            Orientation = Orientation.Vertical,
            TickFrequency = 10,
            TickStyle = TickStyle.Both,
            AutoSize = false,
            Dock = DockStyle.Fill,
            BackColor = PanelColor,
            AccessibleName = "Onion skin opacity percentage",
            AccessibleDescription = "Set onion skin opacity from 0 to 100 percent."
        };
        onionOpacityPopupLayout.Controls.Add(onionOpacityPopupLabel, 0, 0);
        onionOpacityPopupLayout.Controls.Add(onionOpacity, 0, 1);
        onionOpacityPopup.Controls.Add(onionOpacityPopupLayout);
        var onionOpacityControl = CreateButton("Opacity: 38%");
        onionOpacityControl.AutoSize = true;
        onionOpacityControl.Enabled = false;
        onionOpacityControl.Cursor = Cursors.SizeWE;
        onionOpacityControl.AccessibleName = "Onion skin opacity control";
        onionOpacityControl.AccessibleDescription =
            "Click to open the vertical slider, or drag left or right to adjust opacity.";
        onionOpacityControl.Margin = new Padding(5, 3, 3, 3);
        toolTip.SetToolTip(onionOpacityControl, onionOpacityControl.AccessibleDescription);
        timelineControls.Controls.Add(onionOpacityControl);
        onionOpacityPopup.Deactivate += (_, _) => onionOpacityPopup.Hide();
        onionOpacityPopup.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
            {
                onionOpacityPopup.Hide();
                e.SuppressKeyPress = true;
            }
        };
        onionOpacityPopup.FormClosing += (_, e) =>
        {
            if (!timelineControls.IsDisposed)
            {
                e.Cancel = true;
                onionOpacityPopup.Hide();
            }
        };
        timelineControls.Disposed += (_, _) => onionOpacityPopup.Dispose();
        Color previousOnionTint = Color.FromArgb(235, 80, 80);
        Color nextOnionTint = Color.FromArgb(75, 170, 245);
        Button CreateTintButton(string text, string accessibleName, Color tint)
        {
            var button = CreateButton(text);
            button.AutoSize = true;
            button.Enabled = false;
            button.AccessibleName = accessibleName;
            button.Margin = new Padding(2);
            button.BackColor = tint;
            button.ForeColor = tint.GetBrightness() < 0.55f ? Color.White : Color.Black;
            timelineControls.Controls.Add(button);
            return button;
        }
        var previousTintButton = CreateTintButton("Prev tint", "Previous frame onion tint", previousOnionTint);
        var nextTintButton = CreateTintButton("Next tint", "Next frame onion tint", nextOnionTint);
        timeline.Controls.Add(timelineControls, 0, 0);
        var frameStrip = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = ButtonColor,
            AccessibleName = "Animation frames"
        };
        PixelFrameClipboard? frameClipboard = null;
        var frameThumbnails = new Dictionary<PixelFrame, Bitmap>();
        var frameCards = new Dictionary<PixelFrame, Button>();
        bool updatingFrameCardLayout = false;
        void UpdateFrameCardLayout()
        {
            if (updatingFrameCardLayout) return;
            updatingFrameCardLayout = true;
            try
            {
                bool compact = frameStrip.ClientSize.Height < 106;
                for (int index = 0; index < project.Frames.Count; index++)
                {
                    PixelFrame frame = project.Frames[index];
                    if (!frameCards.TryGetValue(frame, out Button? card)) continue;
                    card.Size = compact ? new Size(136, 54) : new Size(88, 100);
                    card.Margin = compact ? Padding.Empty : new Padding(3);
                    card.Padding = new Padding(2);
                    card.TextImageRelation = compact ? TextImageRelation.ImageBeforeText : TextImageRelation.ImageAboveText;
                    card.TextAlign = compact ? ContentAlignment.MiddleCenter : ContentAlignment.BottomCenter;
                    card.ImageAlign = compact ? ContentAlignment.MiddleLeft : ContentAlignment.TopCenter;
                    card.Text = compact
                        ? $"{frame.Name}\n{frame.DurationMilliseconds} ms"
                        : $"{index + 1}\n{frame.Name}\n{frame.DurationMilliseconds} ms";
                }
            }
            finally { updatingFrameCardLayout = false; }
        }
        frameStrip.ClientSizeChanged += (_, _) => UpdateFrameCardLayout();
        Bitmap CreateFrameThumbnail(PixelFrame frame)
        {
            const int size = 44;
            var thumbnail = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using var graphics = Graphics.FromImage(thumbnail);
            graphics.Clear(Color.FromArgb(190, 190, 190));
            using var checkerBrush = new SolidBrush(Color.FromArgb(145, 145, 145));
            const int checkerCellSize = 6;
            for (int y = 0; y < size; y += checkerCellSize)
                for (int x = 0; x < size; x += checkerCellSize)
                    if (((x / checkerCellSize) + (y / checkerCellSize)) % 2 == 0)
                        graphics.FillRectangle(checkerBrush, x, y, checkerCellSize, checkerCellSize);
            float scale = Math.Min(size / (float)project.Width, size / (float)project.Height);
            float width = project.Width * scale;
            float height = project.Height * scale;
            var bounds = new RectangleF((size - width) / 2, (size - height) / 2, width, height);
            graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            graphics.SmoothingMode = SmoothingMode.None;
            foreach (PixelLayer layer in frame.Layers)
                PixelProject.DrawLayer(graphics, layer, bounds, project.Width, project.Height);
            return thumbnail;
        }
        Bitmap GetFrameThumbnail(PixelFrame frame)
        {
            if (!frameThumbnails.TryGetValue(frame, out Bitmap? thumbnail))
            {
                thumbnail = CreateFrameThumbnail(frame);
                frameThumbnails.Add(frame, thumbnail);
            }
            return thumbnail;
        }
        timeline.Controls.Add(frameStrip, 0, 1);
        var dockManager = new WorkspaceDockManager(this, workspace,
        [
            new WorkspacePanelDefinition("tools", "Tools", tools, WorkspaceDockLocation.Left),
            new WorkspacePanelDefinition("preview", "Preview", previewPanel, WorkspaceDockLocation.Right),
            new WorkspacePanelDefinition("layers", "Layers", layersPanel, WorkspaceDockLocation.LeftOfPreview),
            new WorkspacePanelDefinition("timeline", "Animation", timeline, WorkspaceDockLocation.Bottom)
        ], workspacePreferences, SaveWorkspacePreferences);
        activeDockManager = dockManager;
        layout.Disposed += (_, _) =>
        {
            canvas.SetLayerEffectPreview(null, null);
            canvas.SetLayerColorAdjustmentPreview(null, null);
            layerAdjustmentPreview?.Dispose();
            layerAdjustmentPreview = null;
            dockManager.Dispose();
            if (ReferenceEquals(activeDockManager, dockManager))
                activeDockManager = null;
        };

        var playbackTimer = new System.Windows.Forms.Timer();
        bool isPlaying = false;
        var animationButtonStates = new Dictionary<Button, bool>();
        IEnumerable<Button> AnimationPanelButtons(Control parent)
        {
            foreach (Control control in parent.Controls)
            {
                if (control is Button button)
                    yield return button;
                foreach (Button nestedButton in AnimationPanelButtons(control))
                    yield return nestedButton;
            }
        }
        void SetAnimationPanelButtonsEnabled(bool enabled)
        {
            if (enabled)
            {
                foreach ((Button button, bool wasEnabled) in animationButtonStates)
                    if (!button.IsDisposed)
                        button.Enabled = wasEnabled;
                animationButtonStates.Clear();
                return;
            }

            foreach (Button button in AnimationPanelButtons(timeline))
            {
                if (ReferenceEquals(button, playPause))
                    continue;
                animationButtonStates.TryAdd(button, button.Enabled);
                button.Enabled = false;
            }
        }
        double PlaybackSpeedMultiplier() => playbackSpeed.SelectedIndex switch
        {
            0 => 0.25,
            1 => 0.5,
            3 => 2,
            4 => 4,
            _ => 1
        };
        int PlaybackInterval() => Math.Max(1,
            (int)Math.Round(project.ActiveFrame.DurationMilliseconds / PlaybackSpeedMultiplier()));
        void UpdatePlaybackFrameRate()
        {
            int interval = PlaybackInterval();
            playbackFrameRate.Text = $"Preview: {1000d / interval:0.##} FPS";
        }
        void ScheduleActiveFrame()
        {
            if (!isPlaying) return;
            playbackTimer.Stop();
            playbackTimer.Interval = PlaybackInterval();
            playbackTimer.Start();
        }
        void StopPlayback()
        {
            if (!isPlaying) return;
            isPlaying = false;
            playbackTimer.Stop();
            canvas.IsPlaybackPreview = false;
            canvas.Enabled = true;
            canvas.Invalidate();
            playPause.Image = playIcon;
            playPause.AccessibleName = "Play animation";
            playPause.AccessibleDescription = "Play animation.";
            toolTip.SetToolTip(playPause, playPause.AccessibleDescription);
            SetAnimationPanelButtonsEnabled(true);
            if (!timeline.IsDisposed)
                UpdateTimeline();
        }
        exportFramesButton.Click += async (_, _) =>
        {
            StopPlayback();
            canvas.FinishStroke();
            await ExportAllFramesAsync(project);
        };
        exportAnimationButton.Click += async (_, _) =>
        {
            StopPlayback();
            canvas.FinishStroke();
            await ExportAnimationAsync(project);
        };
        void StartPlayback()
        {
            if (isPlaying) return;
            canvas.FinishStroke();
            isPlaying = true;
            canvas.IsPlaybackPreview = true;
            canvas.Enabled = false;
            playPause.Image = pauseIcon;
            playPause.AccessibleName = "Pause animation";
            playPause.AccessibleDescription = "Pause animation.";
            toolTip.SetToolTip(playPause, playPause.AccessibleDescription);
            SetAnimationPanelButtonsEnabled(false);
            canvas.Invalidate();
            ScheduleActiveFrame();
        }
        void UpdateOnionSkinControls()
        {
            bool enabled = onionSkinEnabled.Checked;
            previousOnionEnabled.Enabled = nextOnionEnabled.Enabled = onionFrameCount.Enabled =
                onionOpacityControl.Enabled = onionOpacity.Enabled =
                    previousTintButton.Enabled = nextTintButton.Enabled = enabled;
            if (!enabled)
                onionOpacityPopup.Hide();
        }
        void UpdateOnionSkinSettings()
        {
            canvas.OnionSkinEnabled = onionSkinEnabled.Checked;
            canvas.ShowPreviousOnionFrames = previousOnionEnabled.Checked;
            canvas.ShowNextOnionFrames = nextOnionEnabled.Checked;
            canvas.OnionSkinFrameCount = (int)onionFrameCount.Value;
            canvas.OnionSkinOpacity = (byte)Math.Round(onionOpacity.Value * 255.0 / 100);
            onionOpacityControl.Text = $"Opacity: {onionOpacity.Value}%";
            onionOpacityPopupLabel.Text = $"{onionOpacity.Value}%";
            canvas.PreviousOnionTint = previousOnionTint;
            canvas.NextOnionTint = nextOnionTint;
            canvas.Invalidate();
        }
        void ShowOnionOpacityPopup()
        {
            if (!onionSkinEnabled.Checked)
                return;
            if (onionOpacityPopup.Visible)
            {
                onionOpacityPopup.Activate();
                return;
            }

            Rectangle workingArea = Screen.FromControl(onionOpacityControl).WorkingArea;
            Point anchor = onionOpacityControl.PointToScreen(Point.Empty);
            int left = anchor.X + (onionOpacityControl.Width - onionOpacityPopup.Width) / 2;
            int top = anchor.Y - onionOpacityPopup.Height - 4;
            if (top < workingArea.Top)
                top = anchor.Y + onionOpacityControl.Height + 4;
            left = Math.Clamp(left, workingArea.Left, workingArea.Right - onionOpacityPopup.Width);
            top = Math.Clamp(top, workingArea.Top, workingArea.Bottom - onionOpacityPopup.Height);
            onionOpacityPopup.Location = new Point(left, top);
            onionOpacityPopup.Show(this);
            onionOpacityPopup.Activate();
        }
        void SetTintButtonColor(Button button, Color tint)
        {
            button.BackColor = tint;
            button.ForeColor = tint.GetBrightness() < 0.55f ? Color.White : Color.Black;
        }
        void ChooseOnionTint(bool previous)
        {
            using var dialog = new Form
            {
                Text = previous ? "Choose Previous Onion Tint" : "Choose Next Onion Tint",
                StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MinimizeBox = false,
                MaximizeBox = false,
                ShowInTaskbar = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = BackColor,
                ForeColor = ForeColor
            };
            var content = new FlowLayoutPanel
            {
                AutoSize = true,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                Padding = new Padding(12)
            };
            content.Controls.Add(new Label
            {
                Text = $"Palette: {activePalette.Name}",
                AutoSize = true,
                Margin = new Padding(3, 3, 3, 8)
            });
            var swatches = new FlowLayoutPanel
            {
                AutoSize = true,
                Width = 264,
                MaximumSize = new Size(264, 0),
                WrapContents = true,
                BackColor = PanelColor,
                Padding = new Padding(3),
                Margin = new Padding(3)
            };
            if (paletteColors.Count == 0)
            {
                swatches.Controls.Add(new Label
                {
                    Text = "This palette has no colors.",
                    AutoSize = true,
                    Margin = new Padding(3)
                });
            }
            else
            {
                foreach (Color color in paletteColors.ToArray())
                {
                    string colorName = ColorHex.Format(color);
                    var swatch = new Button
                    {
                        Size = new Size(42, 32),
                        BackColor = color,
                        ForeColor = color.GetBrightness() < 0.55f ? Color.White : Color.Black,
                        FlatStyle = FlatStyle.Flat,
                        Margin = new Padding(2),
                        AccessibleName = $"Palette color {colorName}"
                    };
                    swatch.FlatAppearance.BorderColor = Color.FromArgb(90, 90, 100);
                    swatch.FlatAppearance.BorderSize = 1;
                    toolTip.SetToolTip(swatch, colorName);
                    swatch.Click += (_, _) =>
                    {
                        dialog.Tag = color;
                        dialog.DialogResult = DialogResult.OK;
                    };
                    swatches.Controls.Add(swatch);
                }
            }
            content.Controls.Add(swatches);
            var buttons = new FlowLayoutPanel
            {
                AutoSize = true,
                FlowDirection = FlowDirection.RightToLeft,
                Width = 264,
                WrapContents = false,
                Margin = new Padding(3, 8, 3, 3)
            };
            var cancelButton = new Button
            {
                Text = "Cancel",
                AutoSize = true,
                DialogResult = DialogResult.Cancel,
                Margin = new Padding(3)
            };
            buttons.Controls.Add(cancelButton);
            content.Controls.Add(buttons);
            dialog.Controls.Add(content);
            dialog.CancelButton = cancelButton;
            if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Tag is not Color selectedTint)
                return;
            if (previous)
            {
                previousOnionTint = selectedTint;
                SetTintButtonColor(previousTintButton, selectedTint);
            }
            else
            {
                nextOnionTint = selectedTint;
                SetTintButtonColor(nextTintButton, selectedTint);
            }
            UpdateOnionSkinSettings();
        }
        onionSkinEnabled.CheckedChanged += (_, _) =>
        {
            UpdateOnionSkinControls();
            UpdateOnionSkinSettings();
        };
        previousOnionEnabled.CheckedChanged += (_, _) => UpdateOnionSkinSettings();
        nextOnionEnabled.CheckedChanged += (_, _) => UpdateOnionSkinSettings();
        onionFrameCount.ValueChanged += (_, _) => UpdateOnionSkinSettings();
        onionOpacity.ValueChanged += (_, _) => UpdateOnionSkinSettings();
        int opacityDragStartX = 0;
        int opacityDragStartValue = 0;
        bool opacityDragMoved = false;
        onionOpacityControl.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left || !onionOpacityControl.Enabled)
                return;
            opacityDragStartX = e.X;
            opacityDragStartValue = onionOpacity.Value;
            opacityDragMoved = false;
            onionOpacityControl.Capture = true;
        };
        onionOpacityControl.MouseMove += (_, e) =>
        {
            if (!onionOpacityControl.Capture || e.Button != MouseButtons.Left)
                return;
            int delta = e.X - opacityDragStartX;
            if (delta == 0)
                return;
            opacityDragMoved = true;
            onionOpacity.Value = Math.Clamp(opacityDragStartValue + delta, 0, 100);
        };
        onionOpacityControl.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                onionOpacityControl.Capture = false;
        };
        onionOpacityControl.Click += (_, _) =>
        {
            if (opacityDragMoved)
            {
                opacityDragMoved = false;
                return;
            }
            ShowOnionOpacityPopup();
        };
        previousTintButton.Click += (_, _) => ChooseOnionTint(true);
        nextTintButton.Click += (_, _) => ChooseOnionTint(false);
        UpdateOnionSkinSettings();

        bool updatingTimeline = false;
        void UpdateTimeline()
        {
            updatingTimeline = true;
            try
            {
                bool framesChanged = frameStrip.Controls.Count != project.Frames.Count;
                for (int index = 0; !framesChanged && index < project.Frames.Count; index++)
                    framesChanged = frameStrip.Controls[index].Tag is not PixelFrame frame ||
                        !ReferenceEquals(frame, project.Frames[index]);
                if (framesChanged)
                {
                    foreach (Control control in frameStrip.Controls.Cast<Control>().ToArray())
                        control.Dispose();
                    frameCards.Clear();
                }
                foreach (var entry in frameThumbnails.ToArray())
                {
                    if (project.Frames.Contains(entry.Key) && !ReferenceEquals(entry.Key, project.ActiveFrame))
                        continue;
                    entry.Value.Dispose();
                    frameThumbnails.Remove(entry.Key);
                }
                for (int index = 0; index < project.Frames.Count; index++)
                {
                    PixelFrame frame = project.Frames[index];
                    if (!frameCards.TryGetValue(frame, out Button? card))
                    {
                        card = new Button
                        {
                            Size = new Size(88, 100),
                            FlatStyle = FlatStyle.Flat,
                            TextAlign = ContentAlignment.BottomCenter,
                            ImageAlign = ContentAlignment.TopCenter,
                            TextImageRelation = TextImageRelation.ImageAboveText,
                            UseVisualStyleBackColor = false,
                            Margin = new Padding(3),
                            Padding = new Padding(2),
                            Tag = frame
                        };
                        card.FlatAppearance.BorderSize = 1;
                        card.Click += (_, _) =>
                        {
                            int frameIndex = -1;
                            for (int candidate = 0; candidate < project.Frames.Count; candidate++)
                            {
                                if (ReferenceEquals(project.Frames[candidate], frame))
                                {
                                    frameIndex = candidate;
                                    break;
                                }
                            }
                            if (!updatingTimeline && frameIndex >= 0 &&
                                frameIndex != project.ActiveFrameIndex)
                            {
                                canvas.ClearSelection();
                                RunFrameAction(() => project.SelectFrame(frameIndex));
                            }
                        };
                        frameCards.Add(frame, card);
                        frameStrip.Controls.Add(card);
                    }
                    bool selected = index == project.ActiveFrameIndex;
                    card.AccessibleName = $"Frame {index + 1}: {frame.Name}, {frame.DurationMilliseconds} ms";
                    card.Image = GetFrameThumbnail(frame);
                    ConfigureDisabledButtonIcon(card);
                    card.BackColor = selected ? Color.FromArgb(45, 93, 160) : ButtonColor;
                    card.ForeColor = ForeColor;
                    card.FlatAppearance.BorderColor = selected
                        ? Color.FromArgb(80, 150, 255)
                        : Color.FromArgb(65, 65, 75);
                    card.FlatAppearance.BorderSize = selected ? 2 : 1;
                }
                UpdateFrameCardLayout();
                if (project.ActiveFrameIndex >= 0 &&
                    frameCards.TryGetValue(project.ActiveFrame, out Button? activeCard))
                    frameStrip.ScrollControlIntoView(activeCard);
                frameDuration.Value = project.ActiveFrame.DurationMilliseconds;
                int count = project.Frames.Count;
                duplicateFrame.Enabled = count < PixelProject.MaximumFrames;
                deleteFrame.Enabled = count > 1;
                frameEarlier.Enabled = previousFrame.Enabled = project.ActiveFrameIndex > 0;
                frameLater.Enabled = nextFrame.Enabled = project.ActiveFrameIndex < count - 1;
                pasteFrame.Enabled = frameClipboard is not null;
                UpdatePlaybackFrameRate();
                if (isPlaying)
                    SetAnimationPanelButtonsEnabled(false);
            }
            finally { updatingTimeline = false; }
        }
        void RunFrameAction(Action action)
        {
            StopPlayback();
            canvas.FinishStroke();
            canvas.ResetPencilAnchor();
            try { action(); }
            catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
            {
                MessageBox.Show(this, exception.Message, "Animation Frames", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        addFrame.Click += (_, _) => RunFrameAction(project.AddFrame);
        duplicateFrame.Click += (_, _) => RunFrameAction(project.DuplicateFrame);
        copyFrame.Click += (_, _) => RunFrameAction(() =>
        {
            PixelFrameClipboard copied = project.CopyFrameContents();
            frameClipboard?.Dispose();
            frameClipboard = copied;
            pasteFrame.Enabled = true;
        });
        pasteFrame.Click += (_, _) => RunFrameAction(() =>
            project.PasteFrameContents(frameClipboard
                ?? throw new InvalidOperationException("Copy a frame before pasting its contents.")));
        deleteFrame.Click += (_, _) =>
        {
            if (project.Frames.Count > 1 &&
                MessageBox.Show(this, $"Delete frame \"{project.ActiveFrame.Name}\"?", "Delete Frame",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                RunFrameAction(project.DeleteFrame);
        };
        renameFrame.Click += (_, _) =>
        {
            using var dialog = new Form
            {
                Text = "Rename Frame",
                BackColor = BackColor,
                ForeColor = ForeColor,
                Icon = Icon,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(340, 110),
                MaximizeBox = false,
                MinimizeBox = false,
                ShowInTaskbar = false
            };
            var name = new TextBox
            {
                Text = project.ActiveFrame.Name,
                MaxLength = 100,
                Location = new Point(15, 15),
                Width = 310,
                BackColor = ButtonColor,
                ForeColor = ForeColor
            };
            var confirm = CreateButton("Rename");
            confirm.Location = new Point(235, 65);
            confirm.Click += (_, _) =>
            {
                if (string.IsNullOrWhiteSpace(name.Text))
                {
                    MessageBox.Show(dialog, "Enter a frame name.", "Rename Frame",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                dialog.DialogResult = DialogResult.OK;
            };
            dialog.Controls.Add(name);
            dialog.Controls.Add(confirm);
            dialog.AcceptButton = confirm;
            if (dialog.ShowDialog(this) == DialogResult.OK)
                RunFrameAction(() => project.RenameFrame(name.Text));
        };
        frameEarlier.Click += (_, _) => RunFrameAction(() => project.MoveFrame(-1));
        frameLater.Click += (_, _) => RunFrameAction(() => project.MoveFrame(1));
        previousFrame.Click += (_, _) => RunFrameAction(() => project.SelectFrame(project.ActiveFrameIndex - 1));
        nextFrame.Click += (_, _) => RunFrameAction(() => project.SelectFrame(project.ActiveFrameIndex + 1));
        playPause.Click += (_, _) =>
        {
            if (isPlaying) StopPlayback();
            else StartPlayback();
        };
        playbackSpeed.SelectedIndexChanged += (_, _) =>
        {
            UpdatePlaybackFrameRate();
            ScheduleActiveFrame();
        };
        playbackTimer.Tick += (_, _) =>
        {
            int nextFrameIndex = project.ActiveFrameIndex + 1;
            if (nextFrameIndex == project.Frames.Count)
            {
                if (!loopPlayback.Checked)
                {
                    StopPlayback();
                    return;
                }
                nextFrameIndex = 0;
            }
            project.SelectFrame(nextFrameIndex);
            ScheduleActiveFrame();
        };
        timeline.Disposed += (_, _) =>
        {
            StopPlayback();
            playbackTimer.Dispose();
            foreach (Bitmap thumbnail in frameThumbnails.Values) thumbnail.Dispose();
            frameThumbnails.Clear();
            frameClipboard?.Dispose();
        };
        frameDuration.ValueChanged += (_, _) =>
        {
            if (!updatingTimeline)
                RunFrameAction(() => project.SetFrameDuration((int)frameDuration.Value));
        };

        bool updatingLayers = false;
        var listedLayers = new List<(PixelLayer Layer, string Name)>();
        var selectedLayers = new HashSet<PixelLayer> { project.ActiveLayer };
        PixelLayer? layerSelectionAnchor = project.ActiveLayer;
        int selectedLayerFrameIndex = project.ActiveFrameIndex;
        var layerDropTargets = new Dictionary<Control, PixelLayer>();
        var layerRowControls = new Dictionary<PixelLayer,
            (Button Visibility, Button Lock, Button Select, Image VisibleIcon, Image HiddenIcon,
                Image LockedIcon, Image UnlockedIcon)>();
        void SetLayerDropEffect(DragEventArgs e)
        {
            e.Effect = e.Data?.GetDataPresent(typeof(PixelLayer)) == true
                ? DragDropEffects.Move
                : DragDropEffects.None;
        }
        void DropLayer(object? sender, DragEventArgs e)
        {
            if (e.Data?.GetData(typeof(PixelLayer)) is not PixelLayer draggedLayer)
                return;
            Control[] rows = layerRows.Controls.Cast<Control>().OrderBy(row => row.Top).ToArray();
            if (rows.Length == 0) return;

            Point location = sender is Control control && control != layerRows
                ? layerRows.PointToClient(control.PointToScreen(new Point(e.X, e.Y)))
                : new Point(e.X, e.Y);
            Control? targetRow = sender as Control;
            while (targetRow is not null && !layerDropTargets.ContainsKey(targetRow))
                targetRow = targetRow.Parent;

            int targetDisplayIndex;
            if (targetRow is not null)
            {
                targetDisplayIndex = Array.IndexOf(rows, targetRow);
                if (targetDisplayIndex < 0) return;
            }
            else
            {
                int insertionIndex = rows.Length;
                for (int index = 0; index < rows.Length; index++)
                {
                    Control row = rows[index];
                    if (location.Y < row.Top + row.Height / 2)
                    {
                        insertionIndex = index;
                        break;
                    }
                    if (location.Y < row.Bottom)
                    {
                        insertionIndex = index + 1;
                        break;
                    }
                }

                int sourceIndex = project.Layers.ToList().IndexOf(draggedLayer);
                if (sourceIndex < 0) return;
                int sourceDisplayIndex = project.Layers.Count - 1 - sourceIndex;
                targetDisplayIndex = Math.Clamp(
                    insertionIndex > sourceDisplayIndex ? insertionIndex - 1 : insertionIndex,
                    0, project.Layers.Count - 1);
            }

            int targetIndex = project.Layers.Count - 1 - targetDisplayIndex;
            RunLayerAction(() => project.MoveLayer(draggedLayer, targetIndex));
        }
        void EnableLayerDropTarget(Control control)
        {
            control.AllowDrop = true;
            control.DragEnter += (_, e) => SetLayerDropEffect(e);
            control.DragOver += (_, e) => SetLayerDropEffect(e);
            control.DragDrop += DropLayer;
        }
        void EnableLayerDragSource(Control control, PixelLayer layer)
        {
            Point dragStart = Point.Empty;
            bool pending = false;
            control.MouseDown += (_, e) =>
            {
                pending = e.Button == MouseButtons.Left;
                dragStart = e.Location;
            };
            control.MouseUp += (_, _) => pending = false;
            control.MouseMove += (sender, e) =>
            {
                if (!pending || e.Button != MouseButtons.Left) return;
                Size dragSize = SystemInformation.DragSize;
                var dragBounds = new Rectangle(dragStart.X - dragSize.Width / 2,
                    dragStart.Y - dragSize.Height / 2, dragSize.Width, dragSize.Height);
                if (dragBounds.Contains(e.Location)) return;
                pending = false;
                if (sender is Control source)
                    source.DoDragDrop(layer, DragDropEffects.Move);
            };
        }
        EnableLayerDropTarget(layerRows);
        bool resizingLayerPanel = false;
        void ResizeLayerPanel()
        {
            if (resizingLayerPanel) return;
            resizingLayerPanel = true;
            try
            {
                int availableWidth = Math.Max(1,
                    layersContent.ClientSize.Width - layersContent.Padding.Horizontal - 12);
                layersSectionHeader.Width = availableWidth;
                layerRowsViewport.Width = availableWidth;
                layerOpacity.Width = availableWidth;

                int buttonAvailableWidth = Math.Max(1,
                    layerButtons.ClientSize.Width - layerButtons.Padding.Horizontal);
                int buttonRows = 1;
                int usedLayerButtonWidth = 0;
                foreach (Button button in layerButtons.Controls.OfType<Button>())
                {
                    button.Width = button.Height;
                    int itemWidth = button.Width + button.Margin.Horizontal;
                    if (usedLayerButtonWidth > 0 &&
                        usedLayerButtonWidth + itemWidth > buttonAvailableWidth)
                    {
                        buttonRows++;
                        usedLayerButtonWidth = 0;
                    }
                    usedLayerButtonWidth += itemWidth;
                }
                layersPanel.RowStyles[1].Height = buttonRows * 31 + layerButtons.Padding.Vertical;

                int rowListWidth = Math.Max(1, layerRowsViewport.ClientSize.Width -
                    SystemInformation.VerticalScrollBarWidth - 8);
                int rowsHeight = Math.Max(38, layerRowControls.Count * 38 + 2);
                layerRowsViewport.Height = Math.Min(320, Math.Max(80, rowsHeight));
                layerRows.Size = new Size(rowListWidth, rowsHeight);
                int rowWidth = Math.Max(1, layerRows.ClientSize.Width - 8);
                foreach (Control row in layerRows.Controls)
                    row.Width = rowWidth;
            }
            finally { resizingLayerPanel = false; }
        }
        layersPanel.SizeChanged += (_, _) => ResizeLayerPanel();
        layersContent.SizeChanged += (_, _) => ResizeLayerPanel();
        layerButtons.SizeChanged += (_, _) => ResizeLayerPanel();
        previewPanel.SizeChanged += (_, _) => ResizeLayerPanel();
        layerRowsViewport.SizeChanged += (_, _) => ResizeLayerPanel();
        ResizeLayerPanel();
        void UpdateLayers()
        {
            updatingLayers = true;
            try
            {
                if (selectedLayerFrameIndex != project.ActiveFrameIndex)
                {
                    selectedLayers.Clear();
                    selectedLayers.Add(project.ActiveLayer);
                    layerSelectionAnchor = project.ActiveLayer;
                    selectedLayerFrameIndex = project.ActiveFrameIndex;
                }
                else
                {
                    selectedLayers.RemoveWhere(layer => !project.Layers.Contains(layer));
                    if (!selectedLayers.Contains(project.ActiveLayer))
                    {
                        selectedLayers.Clear();
                        selectedLayers.Add(project.ActiveLayer);
                        layerSelectionAnchor = project.ActiveLayer;
                    }
                }
                canvas.SetSelectedLayers(selectedLayers);
                var displayed = project.Layers.Reverse().Select(layer => (Layer: layer, layer.Name)).ToList();
                if (!listedLayers.SequenceEqual(displayed))
                {
                    while (layerRows.Controls.Count > 0)
                    {
                        Control oldRow = layerRows.Controls[0];
                        layerRows.Controls.RemoveAt(0);
                        oldRow.Dispose();
                    }
                    layerDropTargets.Clear();
                    layerRowControls.Clear();
                    foreach (var item in displayed)
                    {
                        PixelLayer layer = item.Layer;
                        var row = new TableLayoutPanel
                        {
                            Size = new Size(Math.Max(1, layerRows.ClientSize.Width - 8), 36),
                            ColumnCount = 3,
                            RowCount = 1,
                            Margin = new Padding(2, 1, 2, 1),
                            BackColor = ButtonColor
                        };
                        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 38));
                        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 38));
                        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                        var visibility = new Button
                        {
                            Text = "",
                            Dock = DockStyle.Fill,
                            Margin = new Padding(1),
                            BackColor = ButtonColor,
                            ForeColor = ForeColor,
                            FlatStyle = FlatStyle.Flat,
                            ImageAlign = ContentAlignment.MiddleCenter,
                            AccessibleName = $"Toggle visibility: {layer.Name}"
                        };
                        visibility.FlatAppearance.BorderColor = Color.FromArgb(75, 75, 92);
                        Image visibleIcon = LoadLayerVisibilityIcon("eye");
                        Image hiddenIcon = LoadLayerVisibilityIcon("hidden");
                        visibility.Image = layer.Visible ? visibleIcon : hiddenIcon;
                        visibility.Disposed += (_, _) =>
                        {
                            visibleIcon.Dispose();
                            hiddenIcon.Dispose();
                        };
                        Image lockedIcon = LoadToolbarImage("locked");
                        Image unlockedIcon = LoadToolbarImage("unlocked");
                        var locked = new Button
                        {
                            Text = "",
                            Image = layer.Locked ? lockedIcon : unlockedIcon,
                            ImageAlign = ContentAlignment.MiddleCenter,
                            Dock = DockStyle.Fill,
                            Margin = new Padding(1),
                            FlatStyle = FlatStyle.Flat,
                            BackColor = ButtonColor,
                            ForeColor = ForeColor,
                            AccessibleName = $"Toggle lock: {layer.Name}"
                        };
                        locked.FlatAppearance.BorderColor = Color.FromArgb(75, 75, 92);
                        locked.Disposed += (_, _) =>
                        {
                            lockedIcon.Dispose();
                            unlockedIcon.Dispose();
                        };
                        var select = CreateButton(layer.Name);
                        select.Dock = DockStyle.Fill;
                        select.TextAlign = ContentAlignment.MiddleLeft;
                        select.Margin = new Padding(1);
                        select.AccessibleName = $"Select layer: {layer.Name}";
                        row.Controls.Add(visibility, 0, 0);
                        row.Controls.Add(locked, 1, 0);
                        row.Controls.Add(select, 2, 0);
                        SetIconButtonToolTips(row);
                        layerRows.Controls.Add(row);
                        layerDropTargets.Add(row, layer);
                        layerRowControls.Add(layer,
                            (visibility, locked, select, visibleIcon, hiddenIcon, lockedIcon, unlockedIcon));
                        EnableLayerDropTarget(row);
                        EnableLayerDragSource(row, layer);
                        foreach (Control control in row.Controls)
                        {
                            EnableLayerDropTarget(control);
                            EnableLayerDragSource(control, layer);
                        }
                        visibility.Click += (_, _) =>
                        {
                            if (!updatingLayers)
                            {
                                RunLayerAction(() => project.SetLayerVisible(layer, !layer.Visible));
                                visibility.Image = layer.Visible ? visibleIcon : hiddenIcon;
                            }
                        };
                        locked.Click += (_, _) =>
                        {
                            if (!updatingLayers)
                                RunLayerAction(() => project.SetLayerLocked(layer, !layer.Locked));
                        };
                        select.Click += (_, _) =>
                        {
                            if (updatingLayers) return;
                            Keys modifiers = Control.ModifierKeys;
                            canvas.FinishStroke();
                            PixelLayer[] layerOrder = project.Layers.Reverse().ToArray();
                            int clickedIndex = Array.IndexOf(layerOrder, layer);
                            if ((modifiers & Keys.Shift) != 0 && layerSelectionAnchor is not null)
                            {
                                int anchorIndex = Array.IndexOf(layerOrder, layerSelectionAnchor);
                                if (anchorIndex >= 0 && clickedIndex >= 0)
                                {
                                    selectedLayers.Clear();
                                    for (int index = Math.Min(anchorIndex, clickedIndex);
                                        index <= Math.Max(anchorIndex, clickedIndex); index++)
                                        selectedLayers.Add(layerOrder[index]);
                                }
                                else
                                {
                                    selectedLayers.Clear();
                                    selectedLayers.Add(layer);
                                }
                            }
                            else if ((modifiers & Keys.Control) == 0)
                            {
                                selectedLayers.Clear();
                                selectedLayers.Add(layer);
                            }
                            else
                            {
                                selectedLayers.Add(layer);
                            }
                            layerSelectionAnchor = layer;
                            RunLayerAction(() => project.SelectLayer(layer));
                            UpdateLayers();
                        };
                    }
                    listedLayers = displayed;
                    ResizeLayerPanel();
                }
                foreach (var (layer, controls) in layerRowControls)
                {
                    controls.Visibility.Image = layer.Visible ? controls.VisibleIcon : controls.HiddenIcon;
                    controls.Lock.Image = layer.Locked ? controls.LockedIcon : controls.UnlockedIcon;
                    controls.Lock.BackColor = layer.Locked
                        ? Color.FromArgb(62, 62, 78)
                        : ButtonColor;
                    controls.Select.BackColor = layer == project.ActiveLayer
                        ? Color.FromArgb(45, 93, 160)
                        : selectedLayers.Contains(layer) ? Color.FromArgb(65, 75, 105) : ButtonColor;
                }
                layerOpacity.Value = (int)Math.Round(project.ActiveLayer.Opacity * 100.0 / 255);
                layerOpacityLabel.Text = $"Opacity: {layerOpacity.Value}%";
                int index = project.Layers.ToList().IndexOf(project.ActiveLayer);
                addLayer.Enabled = duplicateLayer.Enabled = project.Layers.Count < PixelProject.MaximumLayers;
                PixelLayer[] selectedForDeletion = selectedLayers
                    .Where(project.Layers.Contains).ToArray();
                deleteLayer.Enabled = selectedForDeletion.Length > 0 &&
                    selectedForDeletion.All(layer => !layer.Locked);
                layerUp.Enabled = index < project.Layers.Count - 1;
                layerDown.Enabled = index > 0;
                PixelLayer[] layersToMerge = selectedLayers.Where(project.Layers.Contains).ToArray();
                if (layersToMerge.Length > 1)
                {
                    mergeLayer.AccessibleDescription = "Merge the selected layers.";
                    mergeLayer.Enabled = layersToMerge.All(layer => layer.Visible && !layer.Locked);
                }
                else
                {
                    mergeLayer.AccessibleDescription = "Merge the selected layer down.";
                    mergeLayer.Enabled = index > 0 && project.ActiveLayer.Visible && !project.ActiveLayer.Locked &&
                        project.Layers[index - 1].Visible && !project.Layers[index - 1].Locked;
                }
                toolTip.SetToolTip(mergeLayer, mergeLayer.AccessibleDescription);
                PixelLayer[] selectedForAlignment = selectedLayers
                    .Where(project.Layers.Contains).ToArray();
                int movableAlignmentCount = selectedForAlignment.Count(layer => !layer.Locked && layer.Visible);
                bool hasLockedReference = selectedForAlignment.Any(layer => layer.Locked);
                bool alignmentAvailable = movableAlignmentCount > 0 &&
                    (hasLockedReference || movableAlignmentCount > 1);
                alignHorizontalButton.Enabled = alignVerticalButton.Enabled = alignmentAvailable;
                UpdateLayerAdjustmentAvailability();
            }
            finally { updatingLayers = false; }
        }
        void RunLayerAction(Action action)
        {
            canvas.FinishStroke();
            try { action(); }
            catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
            {
                MessageBox.Show(this, exception.Message, "Layers", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        alignHorizontalButton.Click += (_, _) =>
            RunLayerAction(() => project.AlignLayers(canvas.SelectedLayers, horizontal: true, vertical: false));
        alignVerticalButton.Click += (_, _) =>
            RunLayerAction(() => project.AlignLayers(canvas.SelectedLayers, horizontal: false, vertical: true));
        canvas.AutoSelectLayerRequested += (layer, modifiers) =>
        {
            bool additive = (modifiers & (Keys.Control | Keys.Shift)) == (Keys.Control | Keys.Shift);
            if (additive)
            {
                selectedLayers.Add(layer);
            }
            else
            {
                selectedLayers.Clear();
                selectedLayers.Add(layer);
            }
            layerSelectionAnchor = layer;
            RunLayerAction(() => project.SelectLayer(layer));
            UpdateLayers();
        };
        addLayer.Click += (_, _) => RunLayerAction(project.AddLayer);
        duplicateLayer.Click += (_, _) => RunLayerAction(project.DuplicateLayer);
        deleteLayer.Click += (_, _) =>
        {
            PixelLayer[] layersToDelete = canvas.SelectedLayers
                .Where(project.Layers.Contains).ToArray();
            if (layersToDelete.Length == 0) return;
            string message = layersToDelete.Length > 1
                ? $"Delete {layersToDelete.Length} selected layers?"
                : project.Layers.Count == 1
                    ? "Delete the only layer and create a new empty Layer 1?"
                    : $"Delete layer \"{layersToDelete[0].Name}\"?";
            if (MessageBox.Show(this, message, "Delete Layer",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                RunLayerAction(() =>
                {
                    if (layersToDelete.Length > 1)
                        project.DeleteLayers(layersToDelete);
                    else
                        project.DeleteLayer();
                    canvas.ClearSelection();
                });
        };
        layerUp.Click += (_, _) => RunLayerAction(() => project.MoveLayer(1));
        layerDown.Click += (_, _) => RunLayerAction(() => project.MoveLayer(-1));
        mergeLayer.Click += (_, _) => RunLayerAction(() =>
        {
            PixelLayer[] layersToMerge = canvas.SelectedLayers;
            if (layersToMerge.Length > 1)
                project.MergeLayers(layersToMerge);
            else
                project.MergeDown();
        });
        renameLayer.Click += (_, _) =>
        {
            using var dialog = new Form
            {
                Text = "Rename Layer",
                BackColor = BackColor,
                ForeColor = ForeColor,
                Icon = Icon,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(320, 100),
                MaximizeBox = false,
                MinimizeBox = false,
                ShowInTaskbar = false
            };
            var name = new TextBox
            {
                Text = project.ActiveLayer.Name,
                MaxLength = 100,
                Location = new Point(15, 15),
                Width = 290,
                BackColor = ButtonColor,
                ForeColor = ForeColor
            };
            var confirm = CreateButton("Rename");
            confirm.Location = new Point(225, 55);
            confirm.Click += (_, _) =>
            {
                if (string.IsNullOrWhiteSpace(name.Text))
                {
                    MessageBox.Show(dialog, "Enter a layer name.", "Rename Layer", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                dialog.DialogResult = DialogResult.OK;
            };
            dialog.Controls.Add(name);
            dialog.Controls.Add(confirm);
            dialog.AcceptButton = confirm;
            if (dialog.ShowDialog(this) == DialogResult.OK) RunLayerAction(() => project.RenameLayer(name.Text));
        };
        layerOpacity.ValueChanged += (_, _) =>
        {
            layerOpacityLabel.Text = $"Opacity: {layerOpacity.Value}%";
            if (!updatingLayers)
                RunLayerAction(() => project.SetLayerOpacity((byte)Math.Round(layerOpacity.Value * 255.0 / 100)));
        };

        bool foregroundIsActive = true;
        bool updatingPaletteSelector = false;
        bool updatingColorControls = false;
        Color? contextSwatch = null;
        var paletteContextMenu = new ContextMenuStrip();
        var removeSwatchItem = new ToolStripMenuItem("Remove from palette");
        removeSwatchItem.Click += (_, _) =>
        {
            if (contextSwatch is Color color)
                RemovePaletteColor(color);
        };
        paletteContextMenu.Items.Add(removeSwatchItem);
        paletteSwatches.Disposed += (_, _) => paletteContextMenu.Dispose();

        Color ActiveColor() => foregroundIsActive ? foregroundColor : backgroundColor;

        void UpdateEffectsMenuAvailability()
        {
            PixelLayer layer = project.ActiveLayer;
            bool editableLayer = layer.Visible && !layer.Locked && !canvas.IsPlaybackPreview;
            foreach ((LayerEffectKind kind, ToolStripMenuItem item) in effectMenuItems)
            {
                item.Enabled = editableLayer;
                item.Checked = layer.Effects.Any(effect => effect.Kind == kind);
            }
            if (clearLayerEffectsMenuItem is not null)
                clearLayerEffectsMenuItem.Enabled = editableLayer && layer.Effects.Count != 0;
        }

        void UpdateLayerAdjustmentAvailability()
        {
            bool editableLayer = project.ActiveLayer.Visible && !project.ActiveLayer.Locked &&
                !canvas.IsPlaybackPreview;
            if (hueSaturationMenuItem is not null)
                hueSaturationMenuItem.Enabled = editableLayer && layerAdjustmentPreview is null;
            UpdateEffectsMenuAvailability();
        }

        bool BeginLayerAdjustmentPreview()
        {
            if (layerAdjustmentPreview is not null)
                return true;
            if (!project.ActiveLayer.Visible || project.ActiveLayer.Locked || canvas.IsPlaybackPreview)
            {
                MessageBox.Show(this, "Select a visible, unlocked layer before adjusting its colors.",
                    "Layer Adjustment", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
            canvas.FinishStroke();
            if (canvas.IsTransforming)
            {
                MessageBox.Show(this, "Finish or cancel the current transform before adjusting layer colors.",
                    "Layer Adjustment", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }

            PixelLayer layer = project.ActiveLayer;
            Rectangle canvasBounds = new(0, 0, project.Width, project.Height);
            Rectangle? selection = canvas.Selection;
            Rectangle area = selection is Rectangle selected
                ? Rectangle.Intersect(canvasBounds, selected)
                : canvasBounds;
            if (area.IsEmpty)
            {
                MessageBox.Show(this, "The current selection does not overlap the canvas.",
                    "Layer Adjustment", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }

            try
            {
                layerAdjustmentPreview = new LayerAdjustmentPreview(layer, area, selection,
                    selection is null ? null : canvas.SelectionMask);
            }
            catch (Exception exception) when (exception is ArgumentException or ExternalException)
            {
                MessageBox.Show(this, $"Could not create the layer adjustment preview:\n{exception.Message}",
                    "Layer Adjustment", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
            canvas.SetLayerColorAdjustmentPreview(layer, layerAdjustmentPreview.Preview);
            return true;
        }

        bool FinishLayerAdjustment(bool apply)
        {
            LayerAdjustmentPreview? preview = layerAdjustmentPreview;
            if (preview is null)
                return true;
            if (apply)
            {
                try
                {
                    project.CommitLayerColorAdjustment(preview.Layer, preview.Area,
                        preview.Original, preview.Preview);
                }
                catch (Exception exception) when (exception is ArgumentException or
                    InvalidOperationException or ExternalException)
                {
                    MessageBox.Show(this, $"Could not apply the layer color adjustment:\n{exception.Message}",
                        "Layer Adjustment", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return false;
                }
            }

            canvas.SetLayerColorAdjustmentPreview(null, null);
            layerAdjustmentPreview = null;
            preview.Dispose();
            UpdateControls();
            return true;
        }

        void UpdateLayerAdjustmentPreview(Form dialog, Label hueValue, Label saturationValue,
            Label brightnessValue, int hueOffset, int saturationPercent, int brightnessPercent)
        {
            if (layerAdjustmentPreview is not LayerAdjustmentPreview activePreview)
                return;
            hueValue.Text = $"{hueOffset}°";
            saturationValue.Text = $"{saturationPercent}%";
            brightnessValue.Text = $"{brightnessPercent}%";
            try
            {
                LayerColorAdjustment.RenderPreview(activePreview.Original, activePreview.Preview,
                    activePreview.Area, activePreview.Selection, activePreview.SelectionMask,
                    hueOffset, saturationPercent, brightnessPercent);
                canvas.Invalidate();
            }
            catch (Exception exception) when (exception is ArgumentException or ExternalException or InvalidOperationException)
            {
                MessageBox.Show(this, $"Could not update the layer color preview:\n{exception.Message}",
                    "Layer Adjustment", MessageBoxButtons.OK, MessageBoxIcon.Error);
                FinishLayerAdjustment(apply: false);
                dialog.DialogResult = DialogResult.Cancel;
            }
        }

        void ShowLayerAdjustmentDialog()
        {
            if (!BeginLayerAdjustmentPreview())
                return;

            using var dialog = new Form
            {
                Text = "Hue / Saturation / Brightness",
                AccessibleName = "Layer color adjustment dialog",
                BackColor = BackColor,
                ForeColor = ForeColor,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(360, 190),
                MaximizeBox = false,
                MinimizeBox = false,
                ShowInTaskbar = false
            };
            dialog.Icon = Icon;
            var adjustments = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 126,
                ColumnCount = 3,
                RowCount = 3,
                Padding = new Padding(12, 8, 12, 4)
            };
            adjustments.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
            adjustments.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            adjustments.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 52));
            for (int row = 0; row < 3; row++)
                adjustments.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / 3));

            var hueSlider = CreateColorSlider("Hue adjustment", -180, 180, 0);
            var saturationSlider = CreateColorSlider("Saturation adjustment", 0, 200, 100);
            var brightnessSlider = CreateColorSlider("Brightness adjustment", 0, 200, 100);
            var hueValue = new Label
            {
                Text = "0°",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleRight,
                AccessibleName = "Hue value"
            };
            var saturationValue = new Label
            {
                Text = "100%",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleRight,
                AccessibleName = "Saturation value"
            };
            var brightnessValue = new Label
            {
                Text = "100%",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleRight,
                AccessibleName = "Brightness value"
            };
            foreach (var (label, slider, valueLabel, row) in new[]
            {
                ("Hue", hueSlider, hueValue, 0),
                ("Saturation", saturationSlider, saturationValue, 1),
                ("Brightness", brightnessSlider, brightnessValue, 2)
            })
            {
                adjustments.Controls.Add(new Label
                {
                    Text = label,
                    Dock = DockStyle.Fill,
                    TextAlign = ContentAlignment.MiddleLeft
                }, 0, row);
                adjustments.Controls.Add(slider, 1, row);
                adjustments.Controls.Add(valueLabel, 2, row);
            }

            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 44,
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(8, 3, 8, 5),
                WrapContents = false
            };
            var apply = CreateButton("Apply");
            apply.Size = new Size(82, 28);
            apply.AccessibleName = "Apply layer color adjustment";
            var cancel = CreateButton("Cancel");
            cancel.Size = new Size(82, 28);
            cancel.AccessibleName = "Cancel layer color adjustment";
            buttons.Controls.Add(apply);
            buttons.Controls.Add(cancel);
            dialog.Controls.Add(adjustments);
            dialog.Controls.Add(buttons);
            dialog.AcceptButton = apply;
            dialog.CancelButton = cancel;

            void PreviewAdjustment()
            {
                UpdateLayerAdjustmentPreview(dialog, hueValue, saturationValue, brightnessValue,
                    hueSlider.Value, saturationSlider.Value, brightnessSlider.Value);
            }
            hueSlider.ValueChanged += (_, _) => PreviewAdjustment();
            saturationSlider.ValueChanged += (_, _) => PreviewAdjustment();
            brightnessSlider.ValueChanged += (_, _) => PreviewAdjustment();
            apply.Click += (_, _) =>
            {
                if (FinishLayerAdjustment(apply: true))
                    dialog.DialogResult = DialogResult.OK;
            };
            cancel.Click += (_, _) => dialog.DialogResult = DialogResult.Cancel;

            if (dialog.ShowDialog(this) != DialogResult.OK)
                FinishLayerAdjustment(apply: false);
        }

        void ShowLayerEffectDialog(LayerEffectKind kind)
        {
            PixelLayer layer = project.ActiveLayer;
            if (!layer.Visible || layer.Locked || canvas.IsPlaybackPreview)
            {
                MessageBox.Show(this, "Select a visible, unlocked layer before adding an effect.",
                    "Effects", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            string effectName = kind switch
            {
                LayerEffectKind.DropShadow => "Drop Shadow",
                LayerEffectKind.OuterGlow => "Outer Glow",
                LayerEffectKind.Blur => "Blur",
                LayerEffectKind.OuterOutline => "Outer Outline",
                LayerEffectKind.InnerOutline => "Inner Outline",
                _ => throw new ArgumentOutOfRangeException(nameof(kind))
            };
            LayerEffect initial = layer.Effects.FirstOrDefault(effect => effect.Kind == kind) ??
                LayerEffect.CreateDefault(kind);
            using var dialog = new Form
            {
                Text = effectName,
                AccessibleName = $"Layer effect dialog: {effectName}",
                BackColor = BackColor,
                ForeColor = ForeColor,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(390, kind == LayerEffectKind.DropShadow ? 272 : 220),
                MaximizeBox = false,
                MinimizeBox = false,
                ShowInTaskbar = false
            };
            dialog.Icon = Icon;

            int rowCount = kind == LayerEffectKind.DropShadow ? 5 :
                kind == LayerEffectKind.Blur ? 2 : 3;
            var settings = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = rowCount * 38 + 12,
                ColumnCount = 3,
                RowCount = rowCount,
                Padding = new Padding(12, 6, 12, 0)
            };
            settings.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
            settings.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            settings.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 54));
            for (int row = 0; row < rowCount; row++)
                settings.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));

            var radius = CreateColorSlider("Effect radius", 0, LayerEffect.MaximumRadius, initial.Radius);
            var opacity = CreateColorSlider("Effect opacity", 0, 100, initial.OpacityPercent);
            var radiusValue = new Label
            {
                Text = initial.Radius.ToString(),
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleRight,
                AccessibleName = "Effect radius value"
            };
            var opacityValue = new Label
            {
                Text = $"{initial.OpacityPercent}%",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleRight,
                AccessibleName = "Effect opacity value"
            };
            void AddSliderRow(string label, TrackBar slider, Label value, int row)
            {
                settings.Controls.Add(new Label
                {
                    Text = label,
                    Dock = DockStyle.Fill,
                    TextAlign = ContentAlignment.MiddleLeft
                }, 0, row);
                settings.Controls.Add(slider, 1, row);
                settings.Controls.Add(value, 2, row);
            }
            AddSliderRow(kind == LayerEffectKind.Blur ? "Radius" : "Spread", radius, radiusValue, 0);
            AddSliderRow("Opacity", opacity, opacityValue, 1);

            int nextRow = 2;
            var colorButton = CreateButton("Choose color...");
            colorButton.Dock = DockStyle.Fill;
            colorButton.AccessibleName = "Choose effect color";
            Color effectColor = Color.FromArgb(initial.ColorArgb);
            int offsetX = initial.OffsetX;
            int offsetY = initial.OffsetY;
            void UpdateColorButton()
            {
                colorButton.BackColor = effectColor;
                colorButton.ForeColor = effectColor.GetBrightness() < 0.55f ? Color.White : Color.Black;
            }
            UpdateColorButton();
            if (kind != LayerEffectKind.Blur)
            {
                settings.Controls.Add(new Label
                {
                    Text = "Color",
                    Dock = DockStyle.Fill,
                    TextAlign = ContentAlignment.MiddleLeft
                }, 0, nextRow);
                settings.Controls.Add(colorButton, 1, nextRow);
                settings.SetColumnSpan(colorButton, 2);
                nextRow++;
                colorButton.Click += (_, _) =>
                {
                    using var colorDialog = new ColorDialog { Color = effectColor, FullOpen = true };
                    if (colorDialog.ShowDialog(dialog) != DialogResult.OK)
                        return;
                    effectColor = colorDialog.Color;
                    UpdateColorButton();
                    UpdateEffectPreview();
                };
            }

            NumericUpDown? offsetXControl = null;
            NumericUpDown? offsetYControl = null;
            if (kind == LayerEffectKind.DropShadow)
            {
                offsetXControl = new NumericUpDown
                {
                    Minimum = -LayerEffect.MaximumOffset,
                    Maximum = LayerEffect.MaximumOffset,
                    Value = Math.Clamp(initial.OffsetX, -LayerEffect.MaximumOffset, LayerEffect.MaximumOffset),
                    Width = 70,
                    AccessibleName = "Shadow horizontal offset"
                };
                offsetYControl = new NumericUpDown
                {
                    Minimum = -LayerEffect.MaximumOffset,
                    Maximum = LayerEffect.MaximumOffset,
                    Value = Math.Clamp(initial.OffsetY, -LayerEffect.MaximumOffset, LayerEffect.MaximumOffset),
                    Width = 70,
                    AccessibleName = "Shadow vertical offset"
                };
                settings.Controls.Add(new Label
                {
                    Text = "Offset X",
                    Dock = DockStyle.Fill,
                    TextAlign = ContentAlignment.MiddleLeft
                }, 0, nextRow);
                settings.Controls.Add(offsetXControl, 1, nextRow);
                nextRow++;
                settings.Controls.Add(new Label
                {
                    Text = "Offset Y",
                    Dock = DockStyle.Fill,
                    TextAlign = ContentAlignment.MiddleLeft
                }, 0, nextRow);
                settings.Controls.Add(offsetYControl, 1, nextRow);
            }

            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 44,
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(8, 3, 8, 5),
                WrapContents = false
            };
            var apply = CreateButton("Apply");
            apply.Size = new Size(76, 28);
            apply.AccessibleName = "Apply layer effect";
            var remove = CreateButton("Remove");
            remove.Size = new Size(76, 28);
            remove.AccessibleName = "Remove layer effect";
            remove.Enabled = layer.Effects.Any(effect => effect.Kind == kind);
            var cancel = CreateButton("Cancel");
            cancel.Size = new Size(76, 28);
            cancel.AccessibleName = "Cancel layer effect";
            buttons.Controls.Add(apply);
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(remove);
            dialog.Controls.Add(settings);
            dialog.Controls.Add(buttons);
            dialog.AcceptButton = apply;
            dialog.CancelButton = cancel;

            LayerEffect BuildEffect() => new(kind, radius.Value, opacity.Value, effectColor.ToArgb(),
                offsetX, offsetY);
            List<LayerEffect> BuildEffectList(bool removeEffect)
            {
                List<LayerEffect> effects = layer.Effects.ToList();
                int existingIndex = effects.FindIndex(effect => effect.Kind == kind);
                if (removeEffect)
                {
                    if (existingIndex >= 0)
                        effects.RemoveAt(existingIndex);
                }
                else if (existingIndex >= 0)
                {
                    effects[existingIndex] = BuildEffect();
                }
                else
                {
                    effects.Add(BuildEffect());
                }
                return effects;
            }
            bool PreviewEffect()
            {
                try
                {
                    Bitmap preview = LayerEffectsRenderer.Render(layer.Image, BuildEffectList(removeEffect: false));
                    canvas.SetLayerEffectPreview(layer, preview);
                    return true;
                }
                catch (Exception exception) when (exception is ArgumentException or
                    InvalidOperationException or ExternalException)
                {
                    MessageBox.Show(this, $"Could not preview the layer effect:\n{exception.Message}",
                        "Effects", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return false;
                }
            }
            bool CommitEffect(bool removeEffect)
            {
                try
                {
                    project.SetLayerEffects(layer, BuildEffectList(removeEffect));
                    canvas.SetLayerEffectPreview(null, null);
                    UpdateEffectsMenuAvailability();
                    dialog.DialogResult = DialogResult.OK;
                    return true;
                }
                catch (Exception exception) when (exception is ArgumentException or
                    InvalidOperationException)
                {
                    MessageBox.Show(this, exception.Message, "Effects",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }
            }
            void UpdateEffectPreview()
            {
                radiusValue.Text = radius.Value.ToString();
                opacityValue.Text = $"{opacity.Value}%";
                if (!PreviewEffect())
                    dialog.DialogResult = DialogResult.Cancel;
            }
            radius.ValueChanged += (_, _) => UpdateEffectPreview();
            opacity.ValueChanged += (_, _) => UpdateEffectPreview();
            if (offsetXControl is not null)
                offsetXControl.ValueChanged += (_, _) =>
                {
                    offsetX = (int)offsetXControl.Value;
                    UpdateEffectPreview();
                };
            if (offsetYControl is not null)
                offsetYControl.ValueChanged += (_, _) =>
                {
                    offsetY = (int)offsetYControl.Value;
                    UpdateEffectPreview();
                };
            apply.Click += (_, _) => CommitEffect(removeEffect: false);
            remove.Click += (_, _) => CommitEffect(removeEffect: true);
            cancel.Click += (_, _) => dialog.DialogResult = DialogResult.Cancel;

            if (!PreviewEffect())
                return;
            if (dialog.ShowDialog(this) != DialogResult.OK)
                canvas.SetLayerEffectPreview(null, null);
        }

        void UpdateColorControls()
        {
            Color activeColor = ActiveColor();
            updatingColorControls = true;
            try
            {
                colorPicker.SelectedColor = activeColor;
                string formattedColor = ColorHex.Format(activeColor);
                if (hexColorBox.Text != formattedColor)
                    hexColorBox.Text = formattedColor;
                hexColorBox.BackColor = ButtonColor;
                foregroundButton.BackColor = foregroundColor;
                foregroundButton.ForeColor = foregroundColor.GetBrightness() < 0.55f ? Color.White : Color.Black;
                foregroundButton.FlatAppearance.BorderColor = foregroundIsActive
                    ? Color.FromArgb(54, 117, 204)
                    : Color.FromArgb(90, 90, 100);
                foregroundButton.FlatAppearance.BorderSize = foregroundIsActive ? 2 : 1;
                backgroundButton.BackColor = backgroundColor;
                backgroundButton.ForeColor = backgroundColor.GetBrightness() < 0.55f ? Color.White : Color.Black;
                backgroundButton.FlatAppearance.BorderColor = foregroundIsActive
                    ? Color.FromArgb(90, 90, 100)
                    : Color.FromArgb(54, 117, 204);
                backgroundButton.FlatAppearance.BorderSize = foregroundIsActive ? 1 : 2;
                UpdateLayerAdjustmentAvailability();
            }
            finally
            {
                updatingColorControls = false;
            }
        }

        void SetActiveColor(Color color)
        {
            if (foregroundIsActive)
                foregroundColor = color;
            else
                backgroundColor = color;
            SaveColorPreferences();
            canvas.DrawingColor = color;
            UpdateColorControls();
        }

        void SelectColorTarget(bool foreground)
        {
            foregroundIsActive = foreground;
            canvas.DrawingColor = ActiveColor();
            UpdateColorControls();
        }

        void RefreshPaletteSelector()
        {
            updatingPaletteSelector = true;
            try
            {
                paletteSelector.Items.Clear();
                foreach (UserPalette palette in palettes)
                    paletteSelector.Items.Add(palette.Name);
                paletteSelector.SelectedItem = activePalette.Name;
                createPaletteButton.Enabled = paletteStoreAvailable &&
                    palettes.Count < PaletteStore.MaximumPalettes;
                deletePaletteButton.Enabled = paletteStoreAvailable &&
                    palettes.Count > 1 &&
                    !IsBuiltInPalette(activePalette);
                paletteSelector.Enabled = paletteStoreAvailable;
            }
            finally { updatingPaletteSelector = false; }
        }

        bool PersistPalette()
        {
            if (!paletteStoreAvailable)
                return false;
            try
            {
                paletteStore.Save(palettes, activePalette.Name);
                return true;
            }
            catch (Exception exception) when (IsProjectFileError(exception))
            {
                MessageBox.Show(this, $"Could not save the color palettes:\n{exception.Message}",
                    "Color Palettes", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }

        string NextPaletteName()
        {
            for (int index = 1; index <= PaletteStore.MaximumPalettes; index++)
            {
                string candidate = $"Custom {index}";
                if (!palettes.Any(palette => string.Equals(palette.Name, candidate,
                    StringComparison.OrdinalIgnoreCase)))
                    return candidate;
            }
            throw new InvalidOperationException("No default palette name is available.");
        }

        void CreatePalette()
        {
            if (!paletteStoreAvailable)
                return;
            if (palettes.Count >= PaletteStore.MaximumPalettes)
            {
                MessageBox.Show(this, $"You can create up to {PaletteStore.MaximumPalettes} palettes.",
                    "Color Palettes", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            using var dialog = new Form
            {
                Text = "Create Palette",
                BackColor = BackColor,
                ForeColor = ForeColor,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(340, 125),
                MaximizeBox = false,
                MinimizeBox = false,
                ShowInTaskbar = false
            };
            dialog.Icon = Icon;
            var label = new Label
            {
                Text = "Palette name",
                AutoSize = true,
                Location = new Point(14, 14)
            };
            var nameBox = new TextBox
            {
                Text = NextPaletteName(),
                Location = new Point(14, 38),
                Width = 312,
                MaxLength = PaletteStore.MaximumNameLength,
                BackColor = ButtonColor,
                ForeColor = ForeColor
            };
            dialog.Shown += (_, _) =>
            {
                nameBox.SelectAll();
                nameBox.Focus();
            };
            var cancel = CreateButton("Cancel");
            cancel.AutoSize = true;
            cancel.DialogResult = DialogResult.Cancel;
            cancel.Location = new Point(166, 82);
            var create = CreateButton("Create");
            create.AutoSize = true;
            create.Location = new Point(250, 82);
            create.Click += (_, _) =>
            {
                string paletteName = nameBox.Text.Trim();
                if (paletteName.Length == 0)
                {
                    MessageBox.Show(dialog, "Enter a palette name.", "Create Palette",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    nameBox.Focus();
                    return;
                }
                if (palettes.Any(palette => string.Equals(palette.Name, paletteName,
                    StringComparison.OrdinalIgnoreCase)))
                {
                    MessageBox.Show(dialog, "A palette with that name already exists.", "Create Palette",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    nameBox.Focus();
                    return;
                }
                dialog.DialogResult = DialogResult.OK;
            };
            dialog.Controls.Add(label);
            dialog.Controls.Add(nameBox);
            dialog.Controls.Add(cancel);
            dialog.Controls.Add(create);
            dialog.AcceptButton = create;
            dialog.CancelButton = cancel;
            if (dialog.ShowDialog(this) != DialogResult.OK)
                return;

            var created = new UserPalette(nameBox.Text.Trim(), []);
            UserPalette previous = activePalette;
            palettes.Add(created);
            activePalette = created;
            if (!PersistPalette())
            {
                palettes.Remove(created);
                activePalette = previous;
                return;
            }
            RefreshPaletteSelector();
            RefreshPaletteSwatches();
        }

        void DeletePalette()
        {
            if (!paletteStoreAvailable || palettes.Count <= 1 ||
                IsBuiltInPalette(activePalette))
                return;
            if (MessageBox.Show(this, $"Delete the \"{activePalette.Name}\" palette and its swatches?",
                "Delete Palette", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;

            UserPalette removed = activePalette;
            int index = palettes.IndexOf(removed);
            palettes.RemoveAt(index);
            activePalette = palettes.FirstOrDefault(palette =>
                string.Equals(palette.Name, "Default", StringComparison.OrdinalIgnoreCase)) ?? palettes[0];
            if (!PersistPalette())
            {
                palettes.Insert(index, removed);
                activePalette = removed;
                return;
            }
            RefreshPaletteSelector();
            RefreshPaletteSwatches();
        }

        void RemovePaletteColor(Color color)
        {
            if (!paletteStoreAvailable)
                return;
            int index = paletteColors.FindIndex(item => item.ToArgb() == color.ToArgb());
            if (index < 0)
                return;
            paletteColors.RemoveAt(index);
            if (!PersistPalette())
            {
                paletteColors.Insert(index, color);
                return;
            }
            RefreshPaletteSwatches();
        }

        void AddPaletteColor(Color color)
        {
            if (paletteColors.Any(item => item.ToArgb() == color.ToArgb()))
                return;
            if (paletteColors.Count >= PaletteStore.MaximumColors)
            {
                MessageBox.Show(this, $"A palette can contain up to {PaletteStore.MaximumColors} colors.",
                    "Color Palette", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            paletteColors.Add(color);
            if (!PersistPalette())
            {
                paletteColors.RemoveAt(paletteColors.Count - 1);
                return;
            }
            RefreshPaletteSwatches();
        }

        void RefreshPaletteSwatches()
        {
            foreach (Control control in paletteSwatches.Controls.Cast<Control>().ToArray())
            {
                paletteSwatches.Controls.Remove(control);
                control.Dispose();
            }
            foreach (Color swatchColor in paletteColors)
            {
                var swatch = new Button
                {
                    Size = new Size(22, 22),
                    BackColor = swatchColor,
                    ForeColor = swatchColor.GetBrightness() < 0.55f ? Color.White : Color.Black,
                    FlatStyle = FlatStyle.Flat,
                    Margin = new Padding(1),
                    AccessibleName = $"Palette color {ColorHex.Format(swatchColor)}",
                    ContextMenuStrip = paletteContextMenu
                };
                swatch.FlatAppearance.BorderColor = Color.FromArgb(90, 90, 100);
                swatch.FlatAppearance.BorderSize = 1;
                swatch.Click += (_, _) => SetActiveColor(swatchColor);
                swatch.MouseDown += (_, e) =>
                {
                    if (e.Button == MouseButtons.Right)
                    {
                        contextSwatch = swatchColor;
                        removeSwatchItem.Enabled = paletteStoreAvailable;
                    }
                };
                paletteSwatches.Controls.Add(swatch);
            }
        }

        void CommitHexColor(bool reportInvalid)
        {
            if (!ColorHex.TryParse(hexColorBox.Text, out Color color))
            {
                if (reportInvalid)
                    MessageBox.Show(this, "Enter a color as #RRGGBB or #AARRGGBB.",
                        "Invalid Color", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                UpdateColorControls();
                return;
            }
            SetActiveColor(color);
        }

        void ChooseActiveColor()
        {
            using var dialog = new ColorDialog { Color = ActiveColor(), FullOpen = true };
            if (dialog.ShowDialog(this) == DialogResult.OK)
                SetActiveColor(dialog.Color);
        }

        void SwapColors()
        {
            (foregroundColor, backgroundColor) = (backgroundColor, foregroundColor);
            SaveColorPreferences();
            canvas.DrawingColor = ActiveColor();
            UpdateColorControls();
        }

        RefreshPaletteSwatches();
        RefreshPaletteSelector();
        addSwatchButton.Enabled = paletteStoreAvailable;
        colorPicker.SelectedColorChanged += (_, _) =>
        {
            if (!updatingColorControls)
                SetActiveColor(colorPicker.SelectedColor);
        };
        foregroundButton.Click += (_, _) => SelectColorTarget(true);
        backgroundButton.Click += (_, _) => SelectColorTarget(false);
        swapColorsButton.Click += (_, _) => SwapColors();
        addSwatchButton.Click += (_, _) => AddPaletteColor(ActiveColor());
        paletteSelector.SelectedIndexChanged += (_, _) =>
        {
            if (updatingPaletteSelector || paletteSelector.SelectedItem is not string paletteName)
                return;
            UserPalette? selected = palettes.FirstOrDefault(palette =>
                string.Equals(palette.Name, paletteName, StringComparison.OrdinalIgnoreCase));
            if (selected is null || ReferenceEquals(selected, activePalette))
                return;
            UserPalette previous = activePalette;
            activePalette = selected;
            if (!PersistPalette())
            {
                activePalette = previous;
                RefreshPaletteSelector();
                return;
            }
            RefreshPaletteSelector();
            RefreshPaletteSwatches();
        };
        createPaletteButton.Click += (_, _) => CreatePalette();
        deletePaletteButton.Click += (_, _) => DeletePalette();
        hexColorBox.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                CommitHexColor(reportInvalid: true);
                e.SuppressKeyPress = true;
            }
        };
        hexColorBox.Leave += (_, _) => CommitHexColor(reportInvalid: false);
        UpdateColorControls();

        void UpdateControls()
        {
            UpdateLayers();
            UpdateTimeline();
            pencil.BackColor = canvas.IsPencil ? Color.FromArgb(45, 93, 160) : ButtonColor;
            eraser.BackColor = canvas.IsEraser && !canvas.IsHand ? Color.FromArgb(45, 93, 160) : ButtonColor;
            hand.BackColor = canvas.IsHand ? Color.FromArgb(45, 93, 160) : ButtonColor;
            eyedropper.BackColor = canvas.IsEyedropper ? Color.FromArgb(45, 93, 160) : ButtonColor;
            line.BackColor = canvas.IsLine ? Color.FromArgb(45, 93, 160) : ButtonColor;
            fill.BackColor = canvas.IsFill ? Color.FromArgb(45, 93, 160) : ButtonColor;
            rectangle.BackColor = canvas.IsRectangle ? Color.FromArgb(45, 93, 160) : ButtonColor;
            cropExtend.BackColor = canvas.IsCropExtend ? Color.FromArgb(45, 93, 160) : ButtonColor;
            smudge.BackColor = canvas.IsSmudge ? Color.FromArgb(45, 93, 160) : ButtonColor;
            rectangle.Image = rectangleFilled ? rectangleFilledIcon : rectangleOutlineIcon;
            ellipse.BackColor = canvas.IsEllipse ? Color.FromArgb(45, 93, 160) : ButtonColor;
            ellipse.Image = ellipseFilled ? ellipseFilledIcon : ellipseOutlineIcon;
            select.BackColor = canvas.IsSelect ? Color.FromArgb(45, 93, 160) : ButtonColor;
            move.BackColor = canvas.IsMove ? Color.FromArgb(45, 93, 160) : ButtonColor;
            zoomTool.BackColor = canvas.IsZoom ? Color.FromArgb(45, 93, 160) : ButtonColor;
            colorButton.Text = "Color...";
            UpdateColorControls();
            undoButton.Enabled = project.CanUndo || canvas.CanUndoSelection;
            redoButton.Enabled = project.CanRedo || canvas.CanRedoSelection;
            updatingGridControls = true;
            isometricGrid.Enabled = project.GridSettings.Mode == ProjectGridMode.Isometric;
            isometricGrid.Checked = project.GridSettings.Visible;
            snapMode.SelectedIndex = (int)project.GridSettings.SnapMode;
            updatingGridControls = false;
            string modeText = project.GridSettings.Mode == ProjectGridMode.Isometric
                ? $"Isometric {project.GridSettings.TileWidth} x {project.GridSettings.TileHeight}"
                : "Standard";
            projectLabel.Text = $"{project.Name}{(project.IsDirty ? " *" : "")}  -  {project.Width} x {project.Height} px  -  {modeText}  -  Frame {project.ActiveFrameIndex + 1}/{project.Frames.Count}";
            Text = $"{project.Name}{(project.IsDirty ? " *" : "")} - Zainypix";
        }
        bool temporaryEyedropperActive = false;
        Button? temporaryEyedropperReturnTool = null;
        void SelectTool(Button tool)
        {
            if (temporaryEyedropperActive && tool != eyedropper)
            {
                temporaryEyedropperActive = false;
                temporaryEyedropperReturnTool = null;
            }
            if (tool != cropExtend && canvas.IsResizingCanvas)
                canvas.CancelCanvasResize();
            canvas.FinishStrokePreservingFloatingSelection();
            if (tool == cropExtend)
            {
                canvas.FinishStroke();
                canvas.ClearSelection();
            }
            canvas.IsPencil = tool == pencil;
            if (!canvas.IsPencil) canvas.ResetPencilAnchor();
            canvas.IsEraser = tool == eraser;
            canvas.IsHand = tool == hand;
            canvas.IsEyedropper = tool == eyedropper;
            canvas.IsZoom = tool == zoomTool;
            canvas.IsLine = tool == line;
            canvas.IsFill = tool == fill;
            canvas.IsRectangle = tool == rectangle;
            canvas.IsEllipse = tool == ellipse;
            if (tool == rectangle) canvas.ShapeFilled = rectangleFilled;
            else if (tool == ellipse) canvas.ShapeFilled = ellipseFilled;
            canvas.IsSelect = tool == select;
            canvas.IsMove = tool == move;
            canvas.IsCropExtend = tool == cropExtend;
            canvas.IsSmudge = tool == smudge;
            canvas.UpdateToolCursor();
            UpdateControls();
        }
        void ConfigureShapeModeButton(Button tool, bool isEllipse)
        {
            var menu = new ContextMenuStrip
            {
                Renderer = new ToolStripProfessionalRenderer(new EditorMenuColorTable())
            };
            ToolStripMenuItem hollowItem = new(isEllipse ? "Hollow ellipse" : "Hollow rectangle")
            {
                Checked = true,
                Image = isEllipse ? ellipseOutlineIcon : rectangleOutlineIcon
            };
            ToolStripMenuItem filledItem = new(isEllipse ? "Filled ellipse" : "Filled rectangle")
            {
                Image = isEllipse ? ellipseFilledIcon : rectangleFilledIcon
            };
            void SetFilled(bool isFilled)
            {
                if (isEllipse) ellipseFilled = isFilled;
                else rectangleFilled = isFilled;
                hollowItem.Checked = !isFilled;
                filledItem.Checked = isFilled;
                SelectTool(tool);
            }
            hollowItem.Click += (_, _) => SetFilled(false);
            filledItem.Click += (_, _) => SetFilled(true);
            menu.Items.AddRange([hollowItem, filledItem]);
            tool.ContextMenuStrip = menu;

            var holdTimer = new System.Windows.Forms.Timer { Interval = 500 };
            holdTimer.Tick += (_, _) =>
            {
                holdTimer.Stop();
                menu.Show(tool, new Point(0, tool.Height));
            };
            tool.MouseDown += (_, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                holdTimer.Start();
            };
            tool.MouseUp += (_, e) =>
            {
                if (e.Button == MouseButtons.Left) holdTimer.Stop();
            };
            tool.MouseLeave += (_, _) =>
            {
                if (holdTimer.Enabled) holdTimer.Stop();
            };
            tool.Click += (_, _) => SelectTool(tool);
            tool.Disposed += (_, _) =>
            {
                holdTimer.Dispose();
                menu.Dispose();
            };
        }
        void RestoreTemporaryEyedropper()
        {
            if (!temporaryEyedropperActive) return;
            temporaryEyedropperActive = false;
            Button? returnTool = temporaryEyedropperReturnTool;
            temporaryEyedropperReturnTool = null;
            if (canvas.IsEyedropper)
                SelectTool(returnTool ?? pencil);
        }
        foreach (Button tool in new[]
            { pencil, eraser, eyedropper, fill, zoomTool, line, rectangle, ellipse, select, move, hand, cropExtend, smudge })
        {
            if (tool == rectangle || tool == ellipse)
            {
                ConfigureShapeModeButton(tool, isEllipse: tool == ellipse);
            }
            else
            {
                tool.Click += (_, _) =>
                {
                    temporaryEyedropperActive = false;
                    SelectTool(tool);
                };
            }
        }
        canvas.ColorSampled += color =>
        {
            foregroundIsActive = true;
            SetActiveColor(color);
            if (!temporaryEyedropperActive)
                SelectTool(pencil);
        };
        colorButton.Click += (_, _) => ChooseActiveColor();
        bool CopySelection()
        {
            canvas.FinishStroke();
            if (canvas.Selection is not Rectangle region)
            {
                layerClipboard?.Dispose();
                layerClipboard = new LayerClipboard(project.ActiveLayer);
                layerClipboardActive = true;
                return true;
            }
            layerClipboard?.Dispose();
            layerClipboard = null;
            layerClipboardActive = false;
            try
            {
                using Bitmap image = canvas.CopySelectedRegion();
                using var png = new MemoryStream();
                image.Save(png, ImageFormat.Png);
                var data = new DataObject();
                data.SetData("PNG", false, png.ToArray());
                data.SetData(DataFormats.Bitmap, true, image);
                Clipboard.SetDataObject(data, true);
                return true;
            }
            catch (Exception exception) when (exception is ExternalException or InvalidOperationException)
            {
                MessageBox.Show(this, $"Could not copy to the clipboard:\n{exception.Message}", "Copy", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }
        void CutSelection()
        {
            if (canvas.Selection is not Rectangle selected || !CopySelection()) return;
            try
            {
                project.DeleteRegion(selected, canvas.SelectionMask);
            }
            catch (InvalidOperationException exception)
            {
                MessageBox.Show(this, exception.Message, "Cut",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        void PasteSelection()
        {
            canvas.FinishStroke();
            if (layerClipboardActive && layerClipboard is LayerClipboard copiedLayer)
            {
                try
                {
                    project.PasteLayer(copiedLayer.Image, copiedLayer.Name,
                        copiedLayer.Visible, copiedLayer.Locked, copiedLayer.Opacity,
                        copiedLayer.Effects);
                    canvas.ClearSelection();
                    SelectTool(move);
                }
                catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
                {
                    MessageBox.Show(this, exception.Message, "Paste Layer",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                return;
            }
            try
            {
                IDataObject? data = Clipboard.GetDataObject();
                Bitmap? image = null;
                if (data?.GetData("PNG", false) is byte[] pngBytes)
                {
                    using var png = new MemoryStream(pngBytes);
                    using (Image decoded = Image.FromStream(png))
                        image = ((Bitmap)decoded).Clone(new Rectangle(0, 0, decoded.Width, decoded.Height), PixelFormat.Format32bppArgb);
                }
                else if (Clipboard.ContainsImage())
                {
                    using Image? decoded = Clipboard.GetImage();
                    if (decoded is Bitmap bitmap)
                        image = bitmap.Clone(new Rectangle(0, 0, bitmap.Width, bitmap.Height), PixelFormat.Format32bppArgb);
                }
                if (image is null)
                {
                    MessageBox.Show(this, "The clipboard does not contain an image.", "Paste", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                using (image)
                {
                    Point destination = canvas.Selection?.Location ?? Point.Empty;
                    canvas.SetSelection(project.PasteRegion(image, destination));
                }
                SelectTool(move);
            }
            catch (Exception exception) when (exception is ExternalException or InvalidOperationException or ArgumentException)
            {
                MessageBox.Show(this, $"Could not paste the image:\n{exception.Message}", "Paste", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        void UndoEdit(bool redo)
        {
            canvas.FinishStroke();
            if (redo)
            {
                if (canvas.ShouldRedoSelection(project.Revision, project.CanRedo))
                    canvas.RedoSelection();
                else if (project.CanRedo)
                    project.Redo();
            }
            else
            {
                if (canvas.ShouldUndoSelection(project.Revision, project.CanUndo))
                    canvas.UndoSelection();
                else if (project.CanUndo)
                    project.Undo();
            }
            canvas.ResetPencilAnchor();
            UpdateControls();
        }
        copy.Click += (_, _) => CopySelection();
        paste.Click += (_, _) => PasteSelection();
        deselect.Click += (_, _) => { canvas.FinishStroke(); canvas.ClearSelection(); };
        undoButton.Click += (_, _) => UndoEdit(false);
        redoButton.Click += (_, _) => UndoEdit(true);
        EventHandler changed = (_, _) => UpdateControls();
        EventHandler selectionHistoryChanged = (_, _) => UpdateControls();
        project.Changed += changed;
        canvas.SelectionHistoryChanged += selectionHistoryChanged;
        layout.Disposed += (_, _) =>
        {
            project.Changed -= changed;
            canvas.SelectionHistoryChanged -= selectionHistoryChanged;
        };
        SelectTool(pencil);

        Control? FindFocusedControl(Control root)
        {
            if (root.Focused)
                return root;
            foreach (Control child in root.Controls)
            {
                if (child.ContainsFocus && FindFocusedControl(child) is Control focused)
                    return focused;
            }
            return null;
        }
        bool IsArrowInputFocused(Control root)
        {
            Control? focused = FindFocusedControl(root);
            return focused is TextBoxBase or ComboBox or UpDownBase or TrackBar or DateTimePicker or
                ListBox or ListView or TreeView;
        }

        bool IsTextInputFocused()
        {
            Control? focused = FindFocusedControl(this);
            return focused is TextBoxBase or UpDownBase ||
                focused is ComboBox combo && combo.DropDownStyle != ComboBoxStyle.DropDownList;
        }

        var shortcutMenuItems = new List<ToolStripMenuItem>();

        void OpenKeyboardShortcuts()
        {
            using var dialog = new KeyboardShortcutsDialog(keyboardShortcutConfiguration,
                candidate =>
                {
                    if (!TryApplyKeyboardShortcuts(candidate)) return false;
                    UpdateShortcutMenuDisplays();
                    return true;
                }, ImportKeyboardShortcutBackup, ExportKeyboardShortcutBackup);
            dialog.ShowDialog(this);
        }

        bool DeleteCanvasContent()
        {
            canvas.FinishStroke();
            try
            {
                if (canvas.IsSelect)
                {
                    if (canvas.Selection is not Rectangle selected)
                        return false;
                    project.DeleteRegion(selected, canvas.SelectionMask);
                }
                else
                {
                    PixelLayer[] selectedLayers = canvas.SelectedLayers
                        .Where(project.Layers.Contains).ToArray();
                    if (selectedLayers.Length == 0)
                        return false;
                    if (selectedLayers.Length > 1)
                        project.DeleteLayers(selectedLayers);
                    else
                        project.DeleteLayer();
                    canvas.ClearSelection();
                }
            }
            catch (InvalidOperationException exception)
            {
                MessageBox.Show(this, exception.Message,
                    canvas.IsSelect ? "Delete Selection" : "Delete Layer",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            return true;
        }

        bool DispatchShortcut(ShortcutCommandDefinition command)
        {
            switch (command.Id)
            {
                case "file.new": newButton.PerformClick(); break;
                case "file.open": openButton.PerformClick(); break;
                case "file.save": canvas.FinishStroke(); SaveProject(project, false); break;
                case "file.saveAs": canvas.FinishStroke(); SaveProject(project, true); break;
                case "file.close": backButton.PerformClick(); break;
                case "file.exportPng": exportButton.PerformClick(); break;
                case "file.exportCurrentFrame": exportButton.PerformClick(); break;
                case "file.exportAllFrames": exportFramesButton.PerformClick(); break;
                case "file.exportAnimation": exportAnimationButton.PerformClick(); break;
                case "shortcuts.import":
                    ImportAndApplyShortcuts();
                    break;
                case "shortcuts.export": ExportKeyboardShortcutBackup(keyboardShortcutConfiguration); break;
                case "edit.undo": UndoEdit(false); break;
                case "edit.redo": UndoEdit(true); break;
                case "edit.cut": CutSelection(); break;
                case "edit.copy": CopySelection(); break;
                case "edit.paste": PasteSelection(); break;
                case "edit.selectAll":
                    canvas.FinishStroke();
                    canvas.SetSelection(new Rectangle(0, 0, project.Width, project.Height));
                    break;
                case "edit.transform": canvas.BeginTransform(); break;
                case "edit.deselect": canvas.FinishStroke(); canvas.ClearSelection(); break;
                case "edit.delete": return DeleteCanvasContent();
                case "color.swap": swapColorsButton.PerformClick(); break;
                case "edit.preferences": ShowWorkspacePreferences(dockManager); break;
                case "edit.keyboardShortcuts": OpenKeyboardShortcuts(); break;
                case "tool.pencil": SelectTool(pencil); break;
                case "tool.eraser": SelectTool(eraser); break;
                case "tool.eyedropper": SelectTool(eyedropper); break;
                case "tool.fill": SelectTool(fill); break;
                case "tool.line": SelectTool(line); break;
                case "tool.rectangle": SelectTool(rectangle); break;
                case "tool.ellipse": SelectTool(ellipse); break;
                case "tool.selection": SelectTool(select); break;
                case "tool.move": SelectTool(move); break;
                case "tool.hand": SelectTool(hand); break;
                case "tool.zoom": SelectTool(zoomTool); break;
                case "tool.brushSizeDecrease":
                    if (!canvas.AdjustBrushSize(-1)) return false;
                    UpdateBrushSizeLabel();
                    break;
                case "tool.brushSizeIncrease":
                    if (!canvas.AdjustBrushSize(1)) return false;
                    UpdateBrushSizeLabel();
                    break;
                case "canvas.zoomIn": canvas.ZoomAtCenter(1.25f); break;
                case "canvas.zoomOut": canvas.ZoomAtCenter(0.8f); break;
                case "canvas.fit": canvas.FitCanvas(); break;
                case "canvas.resetView": canvas.FitCanvas(); break;
                case "canvas.actualSize": canvas.SetActualSize(); break;
                case "canvas.snapPixel": snapMode.SelectedIndex = (int)GridSnapMode.Pixel; break;
                case "canvas.snapTile":
                    if (project.GridSettings.Mode != ProjectGridMode.Isometric)
                        MessageBox.Show(this, "Tile snapping requires an isometric grid.",
                            "Grid Snap", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    else
                        snapMode.SelectedIndex = (int)GridSnapMode.Tile;
                    break;
                case "canvas.snapSubdivision":
                    if (project.GridSettings.Mode != ProjectGridMode.Isometric)
                        MessageBox.Show(this, "Subdivision snapping requires an isometric grid.",
                            "Grid Snap", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    else
                        snapMode.SelectedIndex = (int)GridSnapMode.Subdivision;
                    break;
                case "canvas.nudgeLeft": return NudgeCanvas(new Point(-1, 0));
                case "canvas.nudgeRight": return NudgeCanvas(new Point(1, 0));
                case "canvas.nudgeUp": return NudgeCanvas(new Point(0, -1));
                case "canvas.nudgeDown": return NudgeCanvas(new Point(0, 1));
                case "view.pixelGrid": pixelGrid.Checked = !pixelGrid.Checked; break;
                case "view.mainGrid":
                    if (project.GridSettings.Mode == ProjectGridMode.Isometric)
                        isometricGrid.Checked = !isometricGrid.Checked;
                    else
                        pixelGrid.Checked = !pixelGrid.Checked;
                    break;
                case "view.isometricGrid": isometricGrid.Checked = !isometricGrid.Checked; break;
                case "grid.cycleSnap": snapMode.SelectedIndex = (snapMode.SelectedIndex + 1) % snapMode.Items.Count; break;
                case "layer.add": addLayer.PerformClick(); break;
                case "layer.duplicate": duplicateLayer.PerformClick(); break;
                case "layer.delete": deleteLayer.PerformClick(); break;
                case "layer.moveUp": layerUp.PerformClick(); break;
                case "layer.moveDown": layerDown.PerformClick(); break;
                case "layer.toggleVisibility":
                    if (layerRowControls.TryGetValue(project.ActiveLayer, out var controls))
                        controls.Visibility.PerformClick();
                    break;
                case "frame.add": addFrame.PerformClick(); break;
                case "frame.duplicate": duplicateFrame.PerformClick(); break;
                case "frame.delete": deleteFrame.PerformClick(); break;
                case "frame.previous": previousFrame.PerformClick(); break;
                case "frame.next": nextFrame.PerformClick(); break;
                case "animation.playPause": playPause.PerformClick(); break;
                case "animation.toggleOnionSkin": onionSkinEnabled.Checked = !onionSkinEnabled.Checked; break;
                default: return false;
            }
            return true;
        }

        bool NudgeCanvas(Point offset)
        {
            if (!canvas.IsMove)
            {
                if (!canvas.IsSelect || canvas.Selection is null)
                    return false;
                SelectTool(move);
            }
            try
            {
                canvas.NudgeMove(offset);
                return true;
            }
            catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
            {
                MessageBox.Show(this, exception.Message, "Move",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return true;
            }
        }

        KeyEventHandler shortcuts = (sender, e) =>
        {
            if (e.KeyCode is Keys.Menu or Keys.LMenu or Keys.RMenu)
                suppressBareAltMenuActivation = !e.Control && !e.Shift;
            else if (e.Alt)
                suppressBareAltMenuActivation = false;
            if (e.KeyCode is Keys.ControlKey or Keys.LControlKey or Keys.RControlKey)
                UpdateAutoSelectMode(true);
            if (e.Alt || e.KeyCode is Keys.Menu or Keys.LMenu or Keys.RMenu)
                SetZoomModifierIcon(true);
            if ((e.KeyCode is Keys.Menu or Keys.LMenu or Keys.RMenu) &&
                (canvas.IsPencil || canvas.IsFill) && !IsArrowInputFocused(this))
            {
                temporaryEyedropperActive = true;
                temporaryEyedropperReturnTool = canvas.IsFill ? fill : pencil;
                SelectTool(eyedropper);
            }
            if (temporaryEyedropperActive &&
                (e.KeyCode is Keys.Menu or Keys.LMenu or Keys.RMenu))
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            if (e.KeyCode == Keys.Space && !e.Control && !e.Alt && !e.Shift)
            {
                canvas.SpaceDown = true;
                e.SuppressKeyPress = true;
            }
            else if (canvas.IsResizingCanvas && !IsTextInputFocused() &&
                !e.Control && !e.Alt && !e.Shift && e.KeyCode == Keys.Escape)
            {
                canvas.CancelCanvasResize();
                e.SuppressKeyPress = true;
            }
            else if (canvas.IsResizingCanvas && !IsTextInputFocused() &&
                !e.Control && !e.Alt && !e.Shift && e.KeyCode is Keys.Enter or Keys.Return)
            {
                canvas.CommitCanvasResize();
                e.SuppressKeyPress = true;
            }
            else if (canvas.IsTransforming && !IsTextInputFocused() &&
                !e.Control && !e.Alt && !e.Shift && e.KeyCode is Keys.Enter or Keys.Return)
            {
                canvas.CommitTransform();
                e.SuppressKeyPress = true;
            }
            else if (canvas.IsTransforming && !IsTextInputFocused() &&
                !e.Control && !e.Alt && !e.Shift && e.KeyCode == Keys.Escape)
            {
                canvas.CancelTransform();
                e.SuppressKeyPress = true;
            }
            else if (KeyboardShortcutBinding.TryCreate(e.KeyData, out KeyboardShortcutBinding binding, out _) &&
                keyboardShortcutConfiguration.FindMatch(binding,
                    timeline.ContainsFocus ? ShortcutContext.Timeline : ShortcutContext.Canvas) is
                    ShortcutCommandDefinition command)
            {
                bool editsFocusedText = IsTextInputFocused() && command.Id is
                    "edit.undo" or "edit.redo" or "edit.cut" or "edit.copy" or "edit.paste" or
                    "edit.selectAll" or "edit.transform" or "edit.delete" or "color.swap";
                if (!editsFocusedText &&
                    (command.Context == ShortcutContext.Global || !IsArrowInputFocused(this)) &&
                    DispatchShortcut(command))
                    e.SuppressKeyPress = true;
            }
            else if (e.Control && e.Shift && e.KeyCode == Keys.Z && !IsTextInputFocused())
            {
                UndoEdit(true);
                e.SuppressKeyPress = true;
            }
        };
        ToolStripMenuItem Command(string text, Action action, string? shortcut = null)
        {
            var item = new ToolStripMenuItem(text);
            if (shortcut is not null)
                item.ShortcutKeyDisplayString = shortcut;
            item.Click += (_, _) => action();
            return item;
        }
        ToolStripMenuItem ShortcutCommand(string text, string commandId, Action action)
        {
            ToolStripMenuItem item = Command(text, action);
            item.Tag = commandId;
            shortcutMenuItems.Add(item);
            item.ShortcutKeyDisplayString = keyboardShortcutConfiguration.GetBinding(commandId)?.DisplayText ?? "";
            return item;
        }
        void UpdateShortcutMenuDisplays()
        {
            foreach (ToolStripMenuItem item in shortcutMenuItems)
            {
                if (item.Tag is string commandId)
                    item.ShortcutKeyDisplayString =
                        keyboardShortcutConfiguration.GetBinding(commandId)?.DisplayText ?? "";
            }
        }
        void ImportAndApplyShortcuts()
        {
            if (ImportKeyboardShortcutBackup() is KeyboardShortcutConfiguration imported &&
                TryApplyKeyboardShortcuts(imported))
            {
                UpdateShortcutMenuDisplays();
                MessageBox.Show(this, "The shortcut backup was imported and saved.",
                    "Import Keyboard Shortcuts", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
        var fileMenu = new ToolStripMenuItem("File");
        fileMenu.DropDownItems.Add(ShortcutCommand("New...", "file.new", () => newButton.PerformClick()));
        fileMenu.DropDownItems.Add(ShortcutCommand("Open...", "file.open", () => openButton.PerformClick()));
        fileMenu.DropDownItems.Add(new ToolStripSeparator());
        fileMenu.DropDownItems.Add(ShortcutCommand("Save", "file.save", () => saveButton.PerformClick()));
        fileMenu.DropDownItems.Add(ShortcutCommand("Save As...", "file.saveAs", () => saveAsButton.PerformClick()));
        fileMenu.DropDownItems.Add(new ToolStripSeparator());
        fileMenu.DropDownItems.Add(ShortcutCommand("Export PNG...", "file.exportPng", () => exportButton.PerformClick()));
        fileMenu.DropDownItems.Add(ShortcutCommand("Export All Frames...", "file.exportAllFrames", () => exportFramesButton.PerformClick()));
        fileMenu.DropDownItems.Add(ShortcutCommand("Export Animation...", "file.exportAnimation", () => exportAnimationButton.PerformClick()));
        fileMenu.DropDownItems.Add(ShortcutCommand("Export Current Frame...", "file.exportCurrentFrame",
            () => exportButton.PerformClick()));
        fileMenu.DropDownItems.Add(new ToolStripSeparator());
        fileMenu.DropDownItems.Add(ShortcutCommand("Import Shortcuts...", "shortcuts.import", ImportAndApplyShortcuts));
        fileMenu.DropDownItems.Add(ShortcutCommand("Export Shortcut Backup...", "shortcuts.export",
            () => ExportKeyboardShortcutBackup(keyboardShortcutConfiguration)));
        fileMenu.DropDownItems.Add(new ToolStripSeparator());
        fileMenu.DropDownItems.Add(ShortcutCommand("Close Project", "file.close", () => backButton.PerformClick()));
        fileMenu.DropDownItems.Add(Command("Exit", Close));

        var editMenu = new ToolStripMenuItem("Edit");
        editMenu.DropDownItems.Add(ShortcutCommand("Undo", "edit.undo", () => undoButton.PerformClick()));
        editMenu.DropDownItems.Add(ShortcutCommand("Redo", "edit.redo", () => redoButton.PerformClick()));
        editMenu.DropDownItems.Add(new ToolStripSeparator());
        editMenu.DropDownItems.Add(ShortcutCommand("Cut", "edit.cut", CutSelection));
        editMenu.DropDownItems.Add(ShortcutCommand("Copy", "edit.copy", () => copy.PerformClick()));
        editMenu.DropDownItems.Add(ShortcutCommand("Paste", "edit.paste", () => paste.PerformClick()));
        editMenu.DropDownItems.Add(ShortcutCommand("Select All", "edit.selectAll", () =>
        {
            canvas.FinishStroke();
            canvas.SetSelection(new Rectangle(0, 0, project.Width, project.Height));
        }));
        editMenu.DropDownItems.Add(ShortcutCommand("Free Transform", "edit.transform",
            () => canvas.BeginTransform()));
        editMenu.DropDownItems.Add(ShortcutCommand("Deselect", "edit.deselect", () => deselect.PerformClick()));
        editMenu.DropDownItems.Add(ShortcutCommand("Delete", "edit.delete", () => DeleteCanvasContent()));
        editMenu.DropDownItems.Add(new ToolStripSeparator());
        hueSaturationMenuItem = Command("Hue / Saturation...", ShowLayerAdjustmentDialog);
        hueSaturationMenuItem.AccessibleName = "Adjust layer colors";
        editMenu.DropDownItems.Add(hueSaturationMenuItem);
        editMenu.DropDownItems.Add(new ToolStripSeparator());
        editMenu.DropDownItems.Add(ShortcutCommand("Keyboard Shortcuts...", "edit.keyboardShortcuts",
            OpenKeyboardShortcuts));
        var preferencesMenu = new ToolStripMenuItem("Preferences");
        preferencesMenu.DropDownItems.Add(ShortcutCommand("Workspace Preferences...", "edit.preferences",
            () => ShowWorkspacePreferences(dockManager)));
        preferencesMenu.DropDownItems.Add(ShortcutCommand("Keyboard Shortcuts...", "edit.keyboardShortcuts",
            OpenKeyboardShortcuts));
        editMenu.DropDownItems.Add(preferencesMenu);

        var effectsMenu = new ToolStripMenuItem("Effects");
        foreach (LayerEffectKind kind in Enum.GetValues<LayerEffectKind>())
        {
            string effectName = kind switch
            {
                LayerEffectKind.DropShadow => "Drop Shadow...",
                LayerEffectKind.OuterGlow => "Outer Glow...",
                LayerEffectKind.Blur => "Blur...",
                LayerEffectKind.OuterOutline => "Outer Outline...",
                LayerEffectKind.InnerOutline => "Inner Outline...",
                _ => throw new ArgumentOutOfRangeException(nameof(kind))
            };
            ToolStripMenuItem item = Command(effectName, () => ShowLayerEffectDialog(kind));
            item.AccessibleName = $"Layer effect: {kind}";
            effectMenuItems.Add(kind, item);
            effectsMenu.DropDownItems.Add(item);
        }
        effectsMenu.DropDownItems.Add(new ToolStripSeparator());
        clearLayerEffectsMenuItem = Command("Clear Layer Effects",
            () => RunLayerAction(() => project.SetLayerEffects(project.ActiveLayer, [])));
        clearLayerEffectsMenuItem.AccessibleName = "Clear layer effects";
        effectsMenu.DropDownItems.Add(clearLayerEffectsMenuItem);
        effectsMenu.DropDownOpening += (_, _) => UpdateEffectsMenuAvailability();

        var spriteMenu = new ToolStripMenuItem("Sprite");
        spriteMenu.DropDownItems.Add(Command("Grid Settings...", () => gridSettingsButton.PerformClick()));
        spriteMenu.DropDownItems.Add(Command("Export PNG...", () => exportButton.PerformClick()));
        spriteMenu.DropDownItems.Add(Command("Export Animation...", () => exportAnimationButton.PerformClick()));

        var layerMenu = new ToolStripMenuItem("Layer");
        layerMenu.DropDownItems.Add(Command("Add Layer", () => addLayer.PerformClick()));
        layerMenu.DropDownItems.Add(Command("Duplicate Layer", () => duplicateLayer.PerformClick()));
        layerMenu.DropDownItems.Add(Command("Rename Layer...", () => renameLayer.PerformClick()));
        layerMenu.DropDownItems.Add(Command("Delete Layer", () => deleteLayer.PerformClick()));
        layerMenu.DropDownItems.Add(new ToolStripSeparator());
        layerMenu.DropDownItems.Add(Command("Move Layer Up", () => layerUp.PerformClick()));
        layerMenu.DropDownItems.Add(Command("Move Layer Down", () => layerDown.PerformClick()));
        layerMenu.DropDownItems.Add(Command("Merge Layers", () => mergeLayer.PerformClick()));

        var frameMenu = new ToolStripMenuItem("Frame");
        frameMenu.DropDownItems.Add(Command("Add Frame", () => addFrame.PerformClick()));
        frameMenu.DropDownItems.Add(Command("Duplicate Frame", () => duplicateFrame.PerformClick()));
        frameMenu.DropDownItems.Add(Command("Delete Frame", () => deleteFrame.PerformClick()));
        frameMenu.DropDownItems.Add(Command("Rename Frame...", () => renameFrame.PerformClick()));
        frameMenu.DropDownItems.Add(new ToolStripSeparator());
        frameMenu.DropDownItems.Add(Command("Previous Frame", () => previousFrame.PerformClick()));
        frameMenu.DropDownItems.Add(Command("Next Frame", () => nextFrame.PerformClick()));
        frameMenu.DropDownItems.Add(Command("Play / Pause", () => playPause.PerformClick()));

        var selectMenu = new ToolStripMenuItem("Select");
        selectMenu.DropDownItems.Add(Command("Select All", () =>
        {
            canvas.FinishStroke();
            canvas.SetSelection(new Rectangle(0, 0, project.Width, project.Height));
        }, "Ctrl+A"));
        selectMenu.DropDownItems.Add(Command("Copy", () => copy.PerformClick(), "Ctrl+C"));
        selectMenu.DropDownItems.Add(Command("Paste", () => paste.PerformClick(), "Ctrl+V"));
        selectMenu.DropDownItems.Add(Command("Deselect", () => deselect.PerformClick(), "Ctrl+D"));

        var viewMenu = new ToolStripMenuItem("View");
        viewMenu.DropDownItems.Add(ShortcutCommand("Fit Canvas", "canvas.fit", () => fitCanvas.PerformClick()));
        viewMenu.DropDownItems.Add(ShortcutCommand("Actual Size", "canvas.actualSize", () => actualSize.PerformClick()));
        var pixelGridMenu = new ToolStripMenuItem("Pixel Grid") { CheckOnClick = true };
        pixelGridMenu.CheckedChanged += (_, _) => pixelGrid.Checked = pixelGridMenu.Checked;
        var isometricGridMenu = new ToolStripMenuItem("Isometric Grid") { CheckOnClick = true };
        isometricGridMenu.CheckedChanged += (_, _) => isometricGrid.Checked = isometricGridMenu.Checked;
        viewMenu.DropDownItems.Add(pixelGridMenu);
        viewMenu.DropDownItems.Add(isometricGridMenu);
        viewMenu.DropDownItems.Add(Command("Grid Settings...", () => gridSettingsButton.PerformClick()));
        viewMenu.DropDownItems.Add(new ToolStripSeparator());
        viewMenu.DropDownItems.Add(Command("Workspace Preferences...", () =>
            ShowWorkspacePreferences(dockManager)));
        viewMenu.DropDownItems.Add(Command("Reset Workspace", dockManager.ResetToDefaults));
        viewMenu.DropDownOpening += (_, _) =>
        {
            pixelGridMenu.Checked = pixelGrid.Checked;
            isometricGridMenu.Checked = isometricGrid.Checked;
            isometricGridMenu.Enabled = isometricGrid.Enabled;
        };

        var helpMenu = new ToolStripMenuItem("Help");
        helpMenu.DropDownItems.Add(Command("About Zainypix", () =>
            MessageBox.Show(this, "Zainypix", "About Zainypix",
                MessageBoxButtons.OK, MessageBoxIcon.Information)));
        UpdateShortcutMenuDisplays();
        menuStrip.Items.AddRange([fileMenu, editMenu, effectsMenu, spriteMenu, layerMenu, frameMenu, selectMenu, viewMenu, helpMenu]);
        UpdateLayerAdjustmentAvailability();
        UpdateEffectsMenuAvailability();

        KeyEventHandler releaseSpace = (_, e) =>
        {
            bool wasTemporaryEyedropperActive = temporaryEyedropperActive;
            if (e.KeyCode is Keys.Menu or Keys.LMenu or Keys.RMenu || !e.Alt)
            {
                SetZoomModifierIcon(false);
                RestoreTemporaryEyedropper();
            }
            if (wasTemporaryEyedropperActive &&
                (e.KeyCode is Keys.Menu or Keys.LMenu or Keys.RMenu))
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            if (e.KeyCode is Keys.ControlKey or Keys.LControlKey or Keys.RControlKey)
                UpdateAutoSelectMode((Control.ModifierKeys & Keys.Control) != 0);
            if (e.KeyCode == Keys.Space)
            {
                canvas.SpaceDown = false;
                e.SuppressKeyPress = true;
            }
        };
        EventHandler deactivate = (_, _) =>
        {
            suppressBareAltMenuActivation = false;
            canvas.SpaceDown = false;
            SetZoomModifierIcon(false);
            RestoreTemporaryEyedropper();
            UpdateAutoSelectMode(false);
        };
        KeyPreview = true;
        KeyDown += shortcuts;
        KeyUp += releaseSpace;
        Deactivate += deactivate;
        layout.Disposed += (_, _) => { KeyDown -= shortcuts; KeyUp -= releaseSpace; Deactivate -= deactivate; KeyPreview = false; };
        SetIconButtonToolTips(layout);
        Controls.Add(layout);
    }

    private void SetIconButtonToolTips(Control parent)
    {
        foreach (Control control in parent.Controls)
        {
            if (control is Button button)
            {
                if (button.Image is not null)
                    ConfigureDisabledButtonIcon(button);

                if (string.IsNullOrWhiteSpace(button.Text) && button.Image is not null)
                {
                    string description = button.AccessibleDescription ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(description))
                    {
                        string accessibleName = button.AccessibleName ?? string.Empty;
                        description = accessibleName switch
                        {
                            "New project" => "Create project.",
                            "Open project" => "Open project.",
                            "Save project" => "Save project.",
                            "Undo" => "Undo last edit.",
                            "Redo" => "Redo last edit.",
                            "Move" => "Move pixels or selection.",
                            "Selection" => "Select canvas area.",
                            "Pencil" => "Draw pixels.",
                            "Eraser" => "Erase pixels.",
                            "Fill bucket" => "Fill an area.",
                            "Eyedropper" => "Pick canvas color.",
                            "Zoom" => "Zoom in; Alt-click out.",
                            "Rectangle" => "Draw rectangle; hold for hollow or filled.",
                            "Ellipse" => "Draw ellipse; hold for hollow or filled.",
                            "Line" => "Draw line.",
                            "Hand / pan" => "Pan canvas.",
                            "Create palette" => "Create palette.",
                            "Swap foreground and background colors" => "Swap foreground/background colors.",
                            _ when accessibleName.StartsWith("Toggle visibility:", StringComparison.Ordinal) =>
                                "Show/hide layer.",
                            _ => accessibleName
                        };
                    }

                    if (!string.IsNullOrWhiteSpace(description))
                        toolTip.SetToolTip(button, description);
                }
            }

            if (control.HasChildren)
                SetIconButtonToolTips(control);
        }
    }

    private void ConfigureDisabledButtonIcon(Button button)
    {
        if (!disabledButtonIcons.TryGetValue(button, out DisabledButtonIconState? state))
        {
            state = new DisabledButtonIconState();
            disabledButtonIcons.Add(button, state);
            button.EnabledChanged += (_, _) => UpdateDisabledButtonIcon(button, state);
            button.Disposed += (_, _) =>
            {
                if (disabledButtonIcons.Remove(button, out DisabledButtonIconState? disposedState))
                    disposedState.DisabledImage?.Dispose();
            };
        }

        UpdateDisabledButtonIcon(button, state);
    }

    private static void UpdateDisabledButtonIcon(Button button, DisabledButtonIconState state)
    {
        if (button.Enabled)
        {
            if (state.DisabledImage is null)
                return;

            if (ReferenceEquals(button.Image, state.DisabledImage))
                button.Image = state.OriginalImage;
            else
                state.OriginalImage = button.Image;
            state.DisabledImage.Dispose();
            state.DisabledImage = null;
            return;
        }

        if (state.DisabledImage is not null && ReferenceEquals(button.Image, state.DisabledImage))
            return;

        state.DisabledImage?.Dispose();
        state.OriginalImage = button.Image;
        if (state.OriginalImage is null)
        {
            state.DisabledImage = null;
            return;
        }

        state.DisabledImage = CreateDisabledButtonIcon(state.OriginalImage);
        button.Image = state.DisabledImage;
    }

    private static Bitmap CreateDisabledButtonIcon(Image image)
    {
        var disabledImage = new Bitmap(image.Width, image.Height, PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(disabledImage);
        using var attributes = new ImageAttributes();
        attributes.SetColorMatrix(new ColorMatrix(new[]
        {
            new[] { 0.65f, 0f, 0f, 0f, 0f },
            new[] { 0f, 0.65f, 0f, 0f, 0f },
            new[] { 0f, 0f, 0.65f, 0f, 0f },
            new[] { 0f, 0f, 0f, 1f, 0f },
            new[] { 0f, 0f, 0f, 0f, 1f }
        }));
        graphics.DrawImage(image, new Rectangle(0, 0, image.Width, image.Height),
            0, 0, image.Width, image.Height, GraphicsUnit.Pixel, attributes);
        return disabledImage;
    }

    private sealed class DisabledButtonIconState
    {
        public Image? OriginalImage { get; set; }
        public Bitmap? DisabledImage { get; set; }
    }

    private bool TryApplyKeyboardShortcuts(KeyboardShortcutConfiguration configuration)
    {
        KeyboardShortcutConfiguration updated = configuration.Clone();
        try
        {
            keyboardShortcutStore.Save(updated, lastShortcutBackupDirectory);
            keyboardShortcutConfiguration = updated;
            return true;
        }
        catch (Exception exception) when (IsProjectFileError(exception))
        {
            MessageBox.Show(this, $"Could not save keyboard shortcuts:\n{exception.Message}",
                "Keyboard Shortcuts", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    private KeyboardShortcutConfiguration? ImportKeyboardShortcutBackup()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Import Keyboard Shortcuts",
            Filter = "Zainypix shortcut backups (*.zbitkeys)|*.zbitkeys|All files (*.*)|*.*",
            FilterIndex = 1,
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return null;

        try
        {
            KeyboardShortcutImport imported = keyboardShortcutStore.Import(dialog.FileName);
            string message = $"Profile: {imported.Profile}\nShortcuts included: {imported.ShortcutCount}" +
                $"\nRecognized commands: {imported.RecognizedCount}";
            if (imported.UnknownCommands.Count != 0)
                message += $"\nUnknown commands ignored: {string.Join(", ", imported.UnknownCommands)}";
            message += "\n\nReplace the current keyboard shortcut configuration?";
            return MessageBox.Show(this, message, "Import Keyboard Shortcuts",
                MessageBoxButtons.YesNo, imported.UnknownCommands.Count == 0
                    ? MessageBoxIcon.Question
                    : MessageBoxIcon.Warning) == DialogResult.Yes
                ? imported.Configuration
                : null;
        }
        catch (Exception exception) when (IsProjectFileError(exception))
        {
            MessageBox.Show(this, $"Could not import keyboard shortcuts:\n{exception.Message}",
                "Import Keyboard Shortcuts", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return null;
        }
    }

    private void ExportKeyboardShortcutBackup(KeyboardShortcutConfiguration configuration)
    {
        string initialDirectory = lastShortcutBackupDirectory is not null &&
            Directory.Exists(lastShortcutBackupDirectory)
            ? lastShortcutBackupDirectory
            : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        using var dialog = new SaveFileDialog
        {
            Title = "Export Keyboard Shortcuts",
            Filter = "Zainypix shortcut backups (*.zbitkeys)|*.zbitkeys",
            FilterIndex = 1,
            AddExtension = true,
            DefaultExt = KeyboardShortcutStore.BackupExtension.TrimStart('.'),
            FileName = KeyboardShortcutStore.SuggestedBackupFileName,
            InitialDirectory = initialDirectory,
            OverwritePrompt = false
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(dialog.FileName);
        }
        catch (Exception exception) when (IsProjectFileError(exception))
        {
            MessageBox.Show(this, $"The selected backup path is invalid:\n{exception.Message}",
                "Export Keyboard Shortcuts", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        if (!string.Equals(Path.GetExtension(fullPath), KeyboardShortcutStore.BackupExtension,
            StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, $"Shortcut backups must use the {KeyboardShortcutStore.BackupExtension} extension.",
                "Export Keyboard Shortcuts", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (MessageBox.Show(this, $"Save shortcut backup to this location?\n\n{fullPath}",
            "Confirm Backup Location", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;

        bool overwrite = File.Exists(fullPath);
        if (overwrite && MessageBox.Show(this, $"A file already exists at:\n\n{fullPath}\n\nReplace it?",
            "Confirm Overwrite", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            return;

        try
        {
            keyboardShortcutStore.Export(fullPath, configuration, overwrite);
        }
        catch (Exception exception) when (IsProjectFileError(exception))
        {
            MessageBox.Show(this, $"Could not export keyboard shortcuts:\n{exception.Message}",
                "Export Keyboard Shortcuts", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        lastShortcutBackupDirectory = Path.GetDirectoryName(fullPath);
        try
        {
            keyboardShortcutStore.Save(keyboardShortcutConfiguration, lastShortcutBackupDirectory);
        }
        catch (Exception exception) when (IsProjectFileError(exception))
        {
            MessageBox.Show(this, $"The backup was created, but its folder could not be saved in preferences:\n{exception.Message}",
                "Keyboard Shortcuts", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        ShowShortcutBackupSaved(fullPath);
    }

    private void ShowShortcutBackupSaved(string fullPath)
    {
        using var dialog = new Form
        {
            Text = "Shortcut Backup Created",
            BackColor = BackColor,
            ForeColor = ForeColor,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(560, 145),
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false
        };
        var path = new TextBox
        {
            Text = fullPath,
            ReadOnly = true,
            BackColor = ButtonColor,
            ForeColor = ForeColor,
            Margin = new Padding(12)
        };
        var heading = new Label
        {
            Text = "Keyboard shortcuts were saved to:",
            AutoSize = true,
            Location = new Point(12, 12),
            ForeColor = ForeColor
        };
        path.Location = new Point(12, 39);
        path.Width = dialog.ClientSize.Width - 24;
        dialog.Controls.Add(heading);
        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 48,
            FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(8)
        };
        var close = new Button { Text = "Done", AutoSize = true, DialogResult = DialogResult.OK };
        var copy = new Button { Text = "Copy Path", AutoSize = true };
        copy.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText(fullPath);
                MessageBox.Show(dialog, "The backup path was copied to the clipboard.",
                    "Shortcut Backup", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception exception) when (exception is ExternalException or InvalidOperationException)
            {
                MessageBox.Show(dialog, $"Could not copy the path:\n{exception.Message}",
                    "Shortcut Backup", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        };
        actions.Controls.Add(close);
        actions.Controls.Add(copy);
        dialog.Controls.Add(path);
        dialog.Controls.Add(actions);
        dialog.AcceptButton = close;
        dialog.ShowDialog(this);
    }

    private void ShowWorkspacePreferences(WorkspaceDockManager dockManager)
    {
        using var dialog = new Form
        {
            Text = "Workspace Preferences",
            BackColor = BackColor,
            ForeColor = ForeColor,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(480, 235),
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            Icon = Icon
        };
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(18),
            ColumnCount = 2,
            RowCount = 6
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        for (int index = 0; index < 4; index++)
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(new Label
        {
            Text = "Panel docking locations",
            AutoSize = true,
            Margin = new Padding(3, 0, 3, 8)
        }, 0, 0);
        layout.SetColumnSpan(layout.GetControlFromPosition(0, 0)!, 2);

        var controls = new Dictionary<string, ComboBox>();
        foreach (WorkspacePanelPreference preference in dockManager.GetPreferences())
        {
            string title = preference.Id switch
            {
                "tools" => "Tools",
                "layers" => "Layers",
                "preview" => "Preview",
                "timeline" => "Timeline",
                _ => preference.Id
            };
            int row = controls.Count + 1;
            layout.Controls.Add(new Label { Text = title, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
            var location = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Dock = DockStyle.Fill,
                BackColor = ButtonColor,
                ForeColor = ForeColor
            };
            location.Items.AddRange(["Left", "Left of Preview", "Right", "Bottom", "Floating"]);
            location.SelectedItem = preference.Location switch
            {
                WorkspaceDockLocation.Left => "Left",
                WorkspaceDockLocation.LeftOfPreview => "Left of Preview",
                WorkspaceDockLocation.Right => "Right",
                WorkspaceDockLocation.Bottom => "Bottom",
                WorkspaceDockLocation.Floating => "Floating",
                _ => throw new ArgumentOutOfRangeException(nameof(preference.Location))
            };
            controls.Add(preference.Id, location);
            layout.Controls.Add(location, 1, row);
        }

        var cancel = CreateButton("Cancel");
        cancel.AutoSize = true;
        cancel.DialogResult = DialogResult.Cancel;
        var apply = CreateButton("Apply");
        apply.AutoSize = true;
        apply.Anchor = AnchorStyles.Right;
        apply.Click += (_, _) =>
        {
            var updated = dockManager.GetPreferences().Select(preference =>
            {
                ComboBox location = controls[preference.Id];
                WorkspaceDockLocation selectedLocation = (string)location.SelectedItem! switch
                {
                    "Left" => WorkspaceDockLocation.Left,
                    "Left of Preview" => WorkspaceDockLocation.LeftOfPreview,
                    "Right" => WorkspaceDockLocation.Right,
                    "Bottom" => WorkspaceDockLocation.Bottom,
                    "Floating" => WorkspaceDockLocation.Floating,
                    string selected => throw new ArgumentException($"Unknown docking location: {selected}")
                };
                return preference with
                {
                    Location = selectedLocation
                };
            }).ToList();
            dockManager.ApplyPreferences(updated);
            dialog.DialogResult = DialogResult.OK;
        };
        layout.Controls.Add(cancel, 0, 5);
        layout.Controls.Add(apply, 1, 5);
        dialog.Controls.Add(layout);
        dialog.AcceptButton = apply;
        dialog.CancelButton = cancel;
        dialog.ShowDialog(this);
    }

    private void SaveWorkspacePreferences(WorkspacePreferences preferences, bool userInitiated)
    {
        if (!workspacePreferencesAvailable)
        {
            if (!userInitiated)
                return;
            if (MessageBox.Show(this,
                    "The saved workspace preferences could not be read. Replace them with the current layout?",
                    "Workspace Preferences", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;
            workspacePreferencesAvailable = true;
        }
        try
        {
            preferences = preferences with
            {
                Version = 3,
                Window = preferences.Window ?? workspacePreferences?.Window,
                Colors = preferences.Colors ?? workspacePreferences?.Colors
            };
            workspacePreferencesStore.Save(preferences);
            workspacePreferences = preferences;
        }
        catch (Exception exception) when (IsProjectFileError(exception))
        {
            workspacePreferencesAvailable = false;
            MessageBox.Show(this, $"Could not save workspace preferences:\n{exception.Message}",
                "Workspace Preferences", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void SaveColorPreferences()
    {
        WorkspacePreferences preferences = workspacePreferences ?? new WorkspacePreferences(3, []);
        SaveWorkspacePreferences(preferences with
        {
            Colors = new WorkspaceColorPreferences(foregroundColor.ToArgb(), backgroundColor.ToArgb())
        }, userInitiated: false);
    }

    private void ClearScreen()
    {
        while (Controls.Count > 0)
        {
            Controls[0].Dispose();
        }
        Text = "Zainypix";
    }

    private void OpenProject()
    {
        using var dialog = new OpenFileDialog
        {
            Filter = "Zainypix projects (*.zbit)|*.zbit",
            Title = "Open Project"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        OpenProjectPath(dialog.FileName);
    }

    private void OpenProjectPath(string requestedPath)
    {
        string path = Path.GetFullPath(requestedPath);
        PixelProject? existing = projects.FirstOrDefault(project =>
            SamePath(project.FilePath, path));
        if (existing is not null)
        {
            if (!recentProjects.Contains(existing)) recentProjects.Add(existing);
            if (!savedRecentProjects.Any(entry => SamePath(entry.Path, path)))
            {
                try
                {
                    using PixelProject saved = PixelProjectFile.Load(path);
                    saved.RestoreLastUpdated(File.GetLastWriteTime(path));
                    RememberRecent(saved);
                }
                catch (Exception exception) when (IsProjectFileError(exception))
                {
                    MessageBox.Show(this, $"The open project is available, but its saved thumbnail could not be loaded:\n{exception.Message}",
                        "Recent Projects", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            ShowProject(existing);
            return;
        }
        try
        {
            PixelProject project = PixelProjectFile.Load(path);
            RecentProjectEntry? entry = savedRecentProjects.FirstOrDefault(item => SamePath(item.Path, path));
            DateTime fileSaved = File.GetLastWriteTime(path);
            project.RestoreLastUpdated(entry is not null && fileSaved <= entry.LastSaved ? entry.LastEdited : fileSaved);
            projects.Add(project);
            recentProjects.Add(project);
            RememberRecent(project);
            ShowProject(project);
        }
        catch (Exception exception) when (IsProjectFileError(exception))
        {
            MessageBox.Show(this, $"Could not open the project:\n{exception.Message}",
                "Open Project", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private bool SaveProject(PixelProject project, bool saveAs)
    {
        string? path = project.FilePath;
        bool choosePath = saveAs || path is null;
        if (choosePath)
        {
            using var dialog = new SaveFileDialog
            {
                Filter = "Zainypix projects (*.zbit)|*.zbit",
                DefaultExt = "zbit",
                AddExtension = true,
                OverwritePrompt = false,
                Title = "Save Project",
                FileName = path ?? SafeFileName(project)
            };
            if (dialog.ShowDialog(this) != DialogResult.OK)
            {
                return false;
            }
            path = dialog.FileName;
        }
        try
        {
            string fullPath = Path.GetFullPath(path ?? throw new InvalidOperationException("No project destination was selected."));
            if (projects.Any(other => other != project && other.FilePath is not null &&
                string.Equals(other.FilePath, fullPath, StringComparison.OrdinalIgnoreCase)))
            {
                MessageBox.Show(this, "That project file is already open. Choose a different location.",
                    "Save Project", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            bool exists = File.Exists(fullPath);
            if (choosePath && exists && MessageBox.Show(this, $"Replace the existing file?\n\n{fullPath}",
                    "Save Project", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            {
                return false;
            }
            PixelProjectFile.Save(project, fullPath, exists);
            RemoveRecoverySnapshot(project);
            if (recentProjects.Contains(project)) RememberRecent(project);
            return true;
        }
        catch (Exception exception) when (IsProjectFileError(exception))
        {
            MessageBox.Show(this, $"Could not save the project:\n{exception.Message}",
                "Save Project", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    private bool CloseProject(PixelProject project)
    {
        int projectIndex = projects.IndexOf(project);
        if (projectIndex < 0)
            return false;
        bool wasActive = ReferenceEquals(activeProject, project);
        if (wasActive)
            activeCanvas?.FinishStroke();

        if (project.HasOffCanvasPixels &&
            MessageBox.Show(this,
                $"\"{project.Name}\" has pixels outside the canvas. They will be lost when this project closes, even if it is saved.\n\nClose anyway?",
                "Off-canvas Pixels", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            return false;

        if (project.IsDirty)
        {
            DialogResult result = MessageBox.Show(this, $"Save changes to {project.Name} before closing?",
                "Unsaved Project", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
            if (result == DialogResult.Cancel || (result == DialogResult.Yes && !SaveProject(project, false)))
                return false;
        }

        RemoveRecoverySnapshot(project);
        projects.Remove(project);
        recentProjects.Remove(project);
        project.Dispose();

        if (projects.Count == 0)
        {
            ShowMainMenu();
        }
        else
        {
            PixelProject nextProject = wasActive
                ? projects[Math.Min(projectIndex, projects.Count - 1)]
                : activeProject is not null && projects.Contains(activeProject)
                    ? activeProject
                    : projects[^1];
            ShowProject(nextProject);
        }
        return true;
    }

    private void ConfirmClose(object? sender, FormClosingEventArgs e)
    {
        autosaveTimer.Stop();
        activeCanvas?.FinishStroke();
        if (projects.Any(project => project.HasOffCanvasPixels) &&
            MessageBox.Show(this,
                "Some projects have pixels outside the canvas. These pixels are kept only for this session and will be lost when Zainypix closes, even if the projects are saved.\n\nClose anyway?",
                "Off-canvas Pixels", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            e.Cancel = true;
            autosaveTimer.Start();
            return;
        }
        foreach (PixelProject project in projects.Where(project => project.IsDirty))
        {
            DialogResult result = MessageBox.Show(this, $"Save changes to {project.Name} before exiting?",
                "Unsaved Project", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
            if (result == DialogResult.Cancel || (result == DialogResult.Yes && !SaveProject(project, false)))
            {
                e.Cancel = true;
                autosaveTimer.Start();
                return;
            }
        }
        foreach (PixelProject project in projects)
            RemoveRecoverySnapshot(project);
        activeDockManager?.PrepareForOwnerClose();
    }

    private void OfferRecovery(bool crashedOnly)
    {
        if (!recoveryStoreAvailable)
        {
            if (!crashedOnly)
                MessageBox.Show(this, "Project recovery is unavailable for this session.",
                    "Project Recovery", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        List<RecoveryEntry> pending;
        try
        {
            pending = recoveryStore.LoadPending()
                .Where(entry => !recoveryIds.ContainsValue(entry.Id) &&
                    (!crashedOnly || recoveryStore.IsFromCrashedSession(entry)))
                .ToList();
        }
        catch (Exception exception) when (IsProjectFileError(exception))
        {
            recoveryStoreAvailable = false;
            MessageBox.Show(this, $"Could not load the recovery list. Autosave and recovery are disabled so it will not be overwritten:\n{exception.Message}",
                "Project Recovery", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (pending.Count == 0)
        {
            if (!crashedOnly)
                MessageBox.Show(this, "There are no autosaved projects to recover.",
                    "Project Recovery", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        using var dialog = new Form
        {
            Text = "Project Recovery",
            ClientSize = new Size(440, 150),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false,
            MaximizeBox = false,
            ShowInTaskbar = false
        };
        var message = new Label
        {
            Text = $"Found {pending.Count} autosaved project{(pending.Count == 1 ? "" : "s")}. Recover them now?",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            Padding = new Padding(16)
        };
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 48,
            FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(8),
            WrapContents = false
        };
        var later = CreateButton("Later");
        later.DialogResult = DialogResult.Cancel;
        var discard = CreateButton("Discard All");
        discard.DialogResult = DialogResult.Abort;
        var recover = CreateButton("Recover All");
        recover.DialogResult = DialogResult.OK;
        foreach (Button button in new[] { later, discard, recover })
        {
            button.AutoSize = true;
            button.Padding = new Padding(6, 2, 6, 2);
        }
        buttons.Controls.Add(later);
        buttons.Controls.Add(discard);
        buttons.Controls.Add(recover);
        dialog.Controls.Add(message);
        dialog.Controls.Add(buttons);
        dialog.AcceptButton = recover;
        dialog.CancelButton = later;

        DialogResult choice = dialog.ShowDialog(this);
        if (choice == DialogResult.OK)
        {
            RecoverProjects(pending);
        }
        else if (choice == DialogResult.Abort)
        {
            DiscardRecoveryEntries(pending);
        }
    }

    private void RecoverProjects(IEnumerable<RecoveryEntry> entries)
    {
        var errors = new List<string>();
        foreach (RecoveryEntry entry in entries)
        {
            try
            {
                PixelProject project = PixelProjectFile.Load(recoveryStore.GetSnapshotPath(entry.Id));
                project.MarkRecovered(entry.OriginalPath);
                projects.Add(project);
                recentProjects.Add(project);
                recoveryIds.Add(project, entry.Id);
            }
            catch (Exception exception) when (IsProjectFileError(exception))
            {
                errors.Add($"{entry.ProjectName}: {exception.Message}");
            }
        }
        if (projects.Any(recoveryIds.ContainsKey))
            ShowMainMenu();
        if (errors.Count > 0)
        {
            MessageBox.Show(this, $"Some projects could not be recovered:\n{string.Join("\n", errors.Take(5))}",
                "Project Recovery", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void DiscardRecoveryEntries(IEnumerable<RecoveryEntry> entries)
    {
        var errors = new List<string>();
        foreach (RecoveryEntry entry in entries)
        {
            try
            {
                recoveryStore.Remove(entry.Id);
            }
            catch (Exception exception) when (IsProjectFileError(exception))
            {
                errors.Add($"{entry.ProjectName}: {exception.Message}");
            }
        }
        if (errors.Count > 0)
        {
            MessageBox.Show(this, $"Some recovery files could not be discarded:\n{string.Join("\n", errors.Take(5))}",
                "Project Recovery", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void AutosaveProjects()
    {
        if (!recoveryStoreAvailable)
            return;
        foreach (PixelProject project in projects.Where(project => project.IsDirty && !project.HasActiveStroke).ToArray())
        {
            Guid id = recoveryIds.TryGetValue(project, out Guid existingId) ? existingId : Guid.NewGuid();
            try
            {
                recoveryStore.SaveSnapshot(project, id);
                recoveryIds[project] = id;
                autosaveFailures.Remove(project);
            }
            catch (Exception exception) when (IsProjectFileError(exception))
            {
                if (autosaveFailures.Add(project))
                {
                    MessageBox.Show(this, $"Could not autosave {project.Name}:\n{exception.Message}",
                        "Autosave", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }
    }

    private bool RemoveRecoverySnapshot(PixelProject project)
    {
        if (!recoveryIds.TryGetValue(project, out Guid id))
            return true;
        if (!recoveryStoreAvailable)
            return false;
        try
        {
            recoveryStore.Remove(id);
            recoveryIds.Remove(project);
            autosaveFailures.Remove(project);
            return true;
        }
        catch (Exception exception) when (IsProjectFileError(exception))
        {
            MessageBox.Show(this, $"Could not remove the recovery snapshot for {project.Name}:\n{exception.Message}",
                "Project Recovery", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
    }

    private async Task ExportAllFramesAsync(PixelProject project)
    {
        var frameExports = project.Frames.Select((frame, index) =>
        {
            string fallback = $"Frame {index + 1:000}";
            string originalName = string.IsNullOrWhiteSpace(frame.Name) ? fallback : frame.Name;
            return (Frame: frame, OriginalName: originalName,
                FileName: PixelProjectFile.GetSafeFrameFileName(frame.Name, index + 1));
        }).ToList();

        var conflicts = frameExports
            .GroupBy(entry => entry.FileName + ".png", StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .ToList();
        if (conflicts.Count > 0)
        {
            string details = string.Join(Environment.NewLine, conflicts.Select(group =>
                $"{group.Key}: {string.Join(", ", group.Select(entry => entry.OriginalName))}"));
            MessageBox.Show(this,
                $"Some frame names produce duplicate filenames. Rename the conflicting frames before exporting:\n\n{details}",
                "Export All Frames", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var changedNames = frameExports.Where(entry => entry.OriginalName != entry.FileName).ToList();
        if (changedNames.Count > 0)
        {
            string details = string.Join(Environment.NewLine, changedNames.Take(10)
                .Select(entry => $"  {entry.OriginalName} -> {entry.FileName}.png"));
            if (changedNames.Count > 10)
                details += $"{Environment.NewLine}  ... and {changedNames.Count - 10} more";
            if (MessageBox.Show(this,
                    $"Windows cannot use some frame names unchanged. These filenames will be used instead:\n\n{details}\n\nContinue?",
                    "Export All Frames", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;
        }

        string initialFolder = project.FilePath is null
            ? Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)
            : Path.GetDirectoryName(project.FilePath) ?? Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        using var folderDialog = new FolderBrowserDialog
        {
            Description = "Choose where to export the frame PNG files.",
            UseDescriptionForTitle = true,
            SelectedPath = Directory.Exists(initialFolder)
                ? initialFolder
                : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            ShowNewFolderButton = true
        };
        if (folderDialog.ShowDialog(this) != DialogResult.OK)
            return;

        List<(PixelFrame Frame, string FileName, string Path)> outputFiles;
        try
        {
            outputFiles = frameExports.Select(entry =>
                (entry.Frame, entry.FileName, Path: Path.GetFullPath(Path.Combine(folderDialog.SelectedPath, entry.FileName + ".png"))))
                .ToList();
        }
        catch (Exception exception) when (IsProjectFileError(exception))
        {
            MessageBox.Show(this, $"Could not prepare the frame export paths:\n{exception.Message}",
                "Export All Frames", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        var projectFileCollisions = outputFiles.Where(output =>
            projects.Any(openProject => openProject.FilePath is not null && SamePath(output.Path, openProject.FilePath)))
            .ToList();
        if (projectFileCollisions.Count > 0)
        {
            string details = string.Join(Environment.NewLine, projectFileCollisions.Select(output => output.FileName + ".png"));
            MessageBox.Show(this,
                $"These output files match open project files and cannot be overwritten:\n\n{details}",
                "Export All Frames", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var existingPaths = outputFiles.Where(output => File.Exists(output.Path))
            .Select(output => output.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (existingPaths.Count > 0)
        {
            string details = string.Join(Environment.NewLine, outputFiles
                .Where(output => existingPaths.Contains(output.Path))
                .Select(output => output.FileName + ".png"));
            if (MessageBox.Show(this,
                    $"These files already exist and will be replaced:\n\n{details}\n\nContinue?",
                    "Export All Frames", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;
        }

        int exportedCount = 0;
        var failures = new List<string>();
        using var progressDialog = new Form
        {
            Text = "Exporting Frames",
            BackColor = BackColor,
            ForeColor = ForeColor,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(420, 100),
            MaximizeBox = false,
            MinimizeBox = false,
            ControlBox = false,
            ShowInTaskbar = false,
            Icon = Icon
        };
        var progressLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(16),
            RowCount = 2,
            ColumnCount = 1
        };
        progressLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        progressLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var progressLabel = new Label
        {
            Text = "Preparing export...",
            AutoEllipsis = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, 8)
        };
        var progressBar = new ProgressBar
        {
            Dock = DockStyle.Fill,
            Minimum = 0,
            Maximum = outputFiles.Count,
            AccessibleName = "Frame export progress"
        };
        progressLayout.Controls.Add(progressLabel, 0, 0);
        progressLayout.Controls.Add(progressBar, 0, 1);
        progressDialog.Controls.Add(progressLayout);
        progressDialog.Shown += async (_, _) =>
        {
            for (int index = 0; index < outputFiles.Count; index++)
            {
                var output = outputFiles[index];
                progressLabel.Text = $"Exporting frame {index + 1} of {outputFiles.Count}: {output.FileName}.png";
                try
                {
                    await Task.Run(() => PixelProjectFile.ExportFramePng(project, output.Frame, output.Path,
                        existingPaths.Contains(output.Path)));
                    exportedCount++;
                }
                catch (Exception exception) when (IsProjectFileError(exception))
                {
                    failures.Add($"{output.FileName}.png: {exception.Message}");
                }
                progressBar.Value = index + 1;
            }
            progressDialog.Close();
        };
        progressDialog.ShowDialog(this);

        string result = $"Exported {exportedCount} of {outputFiles.Count} frames.";
        if (failures.Count > 0)
            result += $"{Environment.NewLine}{Environment.NewLine}Files that could not be written:{Environment.NewLine}" +
                string.Join(Environment.NewLine, failures);
        MessageBox.Show(this, result, "Export All Frames",
            MessageBoxButtons.OK, failures.Count > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
    }

    private async Task ExportAnimationAsync(PixelProject project)
    {
        using var options = new Form
        {
            Text = "Animation Export Options",
            AccessibleName = "Animation export options dialog",
            BackColor = BackColor,
            ForeColor = ForeColor,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(440, 230),
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            Icon = Icon
        };
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(18),
            ColumnCount = 2,
            RowCount = 5
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
        for (int row = 0; row < 3; row++)
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var format = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Dock = DockStyle.Fill,
            BackColor = ButtonColor,
            ForeColor = ForeColor,
            AccessibleName = "Animation export format"
        };
        format.Items.AddRange(["Animated GIF", "Sprite Sheet PNG"]);
        format.SelectedIndex = 0;
        var scale = new NumericUpDown
        {
            Minimum = 1,
            Maximum = PixelProjectFile.MaximumExportDimension,
            Value = 1,
            Dock = DockStyle.Fill,
            BackColor = ButtonColor,
            ForeColor = ForeColor,
            AccessibleName = "Animation export scale"
        };
        int frameCount = project.Frames.Count;
        int minimumColumns = Math.Max(1, (frameCount +
            Math.Max(1, PixelProjectFile.MaximumExportDimension / project.Height) - 1) /
            Math.Max(1, PixelProjectFile.MaximumExportDimension / project.Height));
        int maximumColumns = Math.Max(1, Math.Min(frameCount,
            PixelProjectFile.MaximumExportDimension / project.Width));
        minimumColumns = Math.Min(minimumColumns, maximumColumns);
        var columns = new NumericUpDown
        {
            Minimum = minimumColumns,
            Maximum = maximumColumns,
            Value = Math.Clamp((int)Math.Ceiling(Math.Sqrt(frameCount)), minimumColumns, maximumColumns),
            Dock = DockStyle.Fill,
            BackColor = ButtonColor,
            ForeColor = ForeColor,
            AccessibleName = "Sprite sheet columns"
        };
        var columnsLabel = new Label { Text = "Columns", AutoSize = true, Margin = new Padding(3, 7, 3, 3) };
        var hint = new Label { AutoSize = true, Dock = DockStyle.Fill };
        layout.Controls.Add(new Label { Text = "Format", AutoSize = true, Margin = new Padding(3, 7, 3, 3) }, 0, 0);
        layout.Controls.Add(format, 1, 0);
        layout.Controls.Add(new Label { Text = "Scale multiplier", AutoSize = true, Margin = new Padding(3, 7, 3, 3) }, 0, 1);
        layout.Controls.Add(scale, 1, 1);
        layout.Controls.Add(columnsLabel, 0, 2);
        layout.Controls.Add(columns, 1, 2);
        layout.Controls.Add(hint, 0, 3);
        layout.SetColumnSpan(hint, 2);

        var cancel = CreateButton("Cancel");
        cancel.AutoSize = true;
        cancel.DialogResult = DialogResult.Cancel;
        cancel.AccessibleName = "Cancel animation export options";
        var choose = CreateButton("Choose file...");
        choose.AutoSize = true;
        choose.Anchor = AnchorStyles.Right;
        choose.DialogResult = DialogResult.OK;
        choose.AccessibleName = "Choose animation export file";
        layout.Controls.Add(cancel, 0, 4);
        layout.Controls.Add(choose, 1, 4);
        options.Controls.Add(layout);
        options.AcceptButton = choose;
        options.CancelButton = cancel;

        void UpdateOptions()
        {
            bool isSheet = format.SelectedIndex == 1;
            columnsLabel.Enabled = columns.Enabled = isSheet;
            int maximumScale = Math.Min(PixelProjectFile.MaximumExportDimension / project.Width,
                PixelProjectFile.MaximumExportDimension / project.Height);
            if (isSheet)
            {
                int columnCount = (int)columns.Value;
                int rowCount = (frameCount + columnCount - 1) / columnCount;
                maximumScale = Math.Min(PixelProjectFile.MaximumExportDimension / (project.Width * columnCount),
                    PixelProjectFile.MaximumExportDimension / (project.Height * rowCount));
            }
            if (maximumScale < 1)
            {
                choose.Enabled = false;
                hint.Text = "This frame layout exceeds the maximum export dimensions.";
                return;
            }
            choose.Enabled = true;
            scale.Maximum = maximumScale;
            if (scale.Value > maximumScale)
                scale.Value = maximumScale;
            if (isSheet)
            {
                int columnCount = (int)columns.Value;
                int rowCount = (frameCount + columnCount - 1) / columnCount;
                hint.Text = $"Output: {project.Width * columnCount * (int)scale.Value} x " +
                    $"{project.Height * rowCount * (int)scale.Value} px. A JSON metadata file will be included.";
            }
            else
            {
                hint.Text = "GIF uses a shared 255-color palette; alpha below 50% is transparent and delays round to 10 ms.";
            }
        }
        format.SelectedIndexChanged += (_, _) => UpdateOptions();
        columns.ValueChanged += (_, _) => UpdateOptions();
        scale.ValueChanged += (_, _) => UpdateOptions();
        UpdateOptions();
        if (options.ShowDialog(this) != DialogResult.OK)
            return;

        bool exportSheet = format.SelectedIndex == 1;
        using var dialog = new SaveFileDialog
        {
            Filter = exportSheet ? "PNG sprite sheets (*.png)|*.png" : "GIF animations (*.gif)|*.gif",
            DefaultExt = exportSheet ? "png" : "gif",
            AddExtension = true,
            OverwritePrompt = false,
            Title = exportSheet ? "Export Sprite Sheet" : "Export Animated GIF",
            FileName = exportSheet ? SafeFileName(project) + "_spritesheet.png" : SafeFileName(project) + ".gif"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;

        List<string> outputPaths;
        try
        {
            string outputPath = Path.GetFullPath(dialog.FileName);
            outputPaths = [outputPath];
            if (exportSheet)
                outputPaths.Add(Path.ChangeExtension(outputPath, ".json"));
        }
        catch (Exception exception) when (IsProjectFileError(exception))
        {
            MessageBox.Show(this, $"Could not prepare the animation export path:\n{exception.Message}",
                "Animation Export", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        if (outputPaths.Distinct(StringComparer.OrdinalIgnoreCase).Count() != outputPaths.Count)
        {
            MessageBox.Show(this, "The sprite sheet and metadata cannot use the same filename. Choose a different PNG filename.",
                "Animation Export", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var projectFileCollisions = outputPaths.Where(path =>
            projects.Any(openProject => openProject.FilePath is not null && SamePath(path, openProject.FilePath))).ToList();
        if (projectFileCollisions.Count > 0)
        {
            MessageBox.Show(this,
                $"These output files match open project files and cannot be overwritten:\n\n{string.Join(Environment.NewLine, projectFileCollisions.Select(Path.GetFileName))}",
                "Animation Export", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var existingPaths = outputPaths.Where(File.Exists).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (existingPaths.Count > 0 &&
            MessageBox.Show(this,
                $"These files already exist and will be replaced:\n\n{string.Join(Environment.NewLine, outputPaths.Where(existingPaths.Contains).Select(Path.GetFileName))}\n\nContinue?",
                "Animation Export", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            return;

        int selectedScale = (int)scale.Value;
        int selectedColumns = (int)columns.Value;
        Exception? exportError = null;
        using var progress = new Form
        {
            Text = "Exporting Animation",
            BackColor = BackColor,
            ForeColor = ForeColor,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(380, 90),
            MaximizeBox = false,
            MinimizeBox = false,
            ControlBox = false,
            ShowInTaskbar = false,
            Icon = Icon
        };
        progress.Controls.Add(new Label
        {
            Text = "Rendering animation frames...",
            AutoSize = true,
            Location = new Point(24, 34)
        });
        progress.Shown += async (_, _) =>
        {
            try
            {
                await Task.Run(() =>
                {
                    if (exportSheet)
                        PixelProjectFile.ExportSpriteSheetPng(project, outputPaths[0], existingPaths.Contains(outputPaths[0]),
                            existingPaths.Contains(outputPaths[1]), selectedColumns, selectedScale);
                    else
                        PixelProjectFile.ExportGif(project, outputPaths[0], existingPaths.Contains(outputPaths[0]), selectedScale);
                });
            }
            catch (Exception exception) when (IsProjectFileError(exception))
            {
                exportError = exception;
            }
            progress.Close();
        };
        progress.ShowDialog(this);

        if (exportError is not null)
            MessageBox.Show(this, $"Could not export the animation:\n{exportError.Message}",
                "Animation Export", MessageBoxButtons.OK, MessageBoxIcon.Error);
        else
            MessageBox.Show(this, $"Animation export complete:\n\n{string.Join(Environment.NewLine, outputPaths.Select(Path.GetFileName))}",
                "Animation Export", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void ExportPng(PixelProject project)
    {
        using var options = new Form
        {
            Text = "PNG Export Options",
            BackColor = BackColor,
            ForeColor = ForeColor,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(380, 210),
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            Icon = Icon
        };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(20), ColumnCount = 2, RowCount = 4 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(new Label { Text = "Scale multiplier", AutoSize = true, Margin = new Padding(3, 7, 3, 8) }, 0, 0);
        var scale = new NumericUpDown
        {
            Minimum = 1,
            Maximum = Math.Min(PixelProjectFile.MaximumExportDimension / project.Width, PixelProjectFile.MaximumExportDimension / project.Height),
            Value = 1,
            Dock = DockStyle.Fill,
            BackColor = ButtonColor,
            ForeColor = ForeColor
        };
        layout.Controls.Add(scale, 1, 0);
        var dimensions = new Label { AutoSize = true, Margin = new Padding(3, 3, 3, 8) };
        void UpdateDimensions() => dimensions.Text = $"Output: {project.Width * (int)scale.Value} x {project.Height * (int)scale.Value} pixels";
        scale.ValueChanged += (_, _) => UpdateDimensions();
        UpdateDimensions();
        layout.Controls.Add(dimensions, 0, 1);
        layout.SetColumnSpan(dimensions, 2);
        var solidBackground = new CheckBox { Text = "Solid background", AutoSize = true, Margin = new Padding(3, 7, 3, 3) };
        layout.Controls.Add(solidBackground, 0, 2);
        Color background = Color.White;
        var backgroundButton = CreateButton("Background...");
        backgroundButton.AutoSize = true;
        backgroundButton.Enabled = false;
        backgroundButton.Click += (_, _) =>
        {
            using var picker = new ColorDialog { Color = background, FullOpen = true };
            if (picker.ShowDialog(options) == DialogResult.OK) background = picker.Color;
        };
        solidBackground.CheckedChanged += (_, _) => backgroundButton.Enabled = solidBackground.Checked;
        layout.Controls.Add(backgroundButton, 1, 2);
        var cancel = CreateButton("Cancel");
        cancel.AutoSize = true;
        cancel.DialogResult = DialogResult.Cancel;
        cancel.Anchor = AnchorStyles.Left | AnchorStyles.Bottom;
        layout.Controls.Add(cancel, 0, 3);
        var next = CreateButton("Choose file...");
        next.AutoSize = true;
        next.DialogResult = DialogResult.OK;
        next.Anchor = AnchorStyles.Right | AnchorStyles.Bottom;
        layout.Controls.Add(next, 1, 3);
        options.Controls.Add(layout);
        options.AcceptButton = next;
        options.CancelButton = cancel;
        if (options.ShowDialog(this) != DialogResult.OK) return;

        using var dialog = new SaveFileDialog
        {
            Filter = "PNG images (*.png)|*.png",
            DefaultExt = "png",
            AddExtension = true,
            OverwritePrompt = false,
            Title = "Export PNG",
            FileName = SafeFileName(project)
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }
        try
        {
            string path = Path.GetFullPath(dialog.FileName);
            if (projects.Any(other => other.FilePath is not null &&
                string.Equals(other.FilePath, path, StringComparison.OrdinalIgnoreCase)))
            {
                MessageBox.Show(this, "Choose a different file so the editable project is not overwritten.",
                    "Export PNG", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            bool exists = File.Exists(path);
            if (exists && MessageBox.Show(this, $"Replace the existing file?\n\n{path}",
                    "Export PNG", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            {
                return;
            }
            PixelProjectFile.ExportPng(project, path, exists, (int)scale.Value, solidBackground.Checked ? background : null);
        }
        catch (Exception exception) when (IsProjectFileError(exception))
        {
            MessageBox.Show(this, $"Could not export the image:\n{exception.Message}",
                "Export PNG", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static List<UserPalette> CreateBuiltInPalettes() =>
    [
        new UserPalette("Default",
        [
            Color.Black, Color.White, Color.Gray, Color.LightGray,
            Color.Maroon, Color.Red, Color.Orange, Color.Yellow,
            Color.DarkGreen, Color.Green, Color.Lime, Color.Cyan,
            Color.Navy, Color.Blue, Color.Purple, Color.Magenta
        ]),
        new UserPalette("PICO-8",
        [
            Color.FromArgb(0, 0, 0), Color.FromArgb(29, 43, 83), Color.FromArgb(126, 37, 83),
            Color.FromArgb(0, 135, 81), Color.FromArgb(171, 82, 54), Color.FromArgb(95, 87, 79),
            Color.FromArgb(194, 195, 199), Color.FromArgb(255, 241, 232), Color.FromArgb(255, 0, 77),
            Color.FromArgb(255, 163, 0), Color.FromArgb(255, 236, 39), Color.FromArgb(0, 228, 54),
            Color.FromArgb(41, 173, 255), Color.FromArgb(131, 118, 156), Color.FromArgb(255, 119, 168),
            Color.FromArgb(255, 204, 170)
        ]),
        new UserPalette("DawnBringer 16",
        [
            Color.FromArgb(20, 12, 28), Color.FromArgb(68, 36, 52), Color.FromArgb(48, 52, 109),
            Color.FromArgb(78, 74, 78), Color.FromArgb(133, 76, 48), Color.FromArgb(52, 104, 86),
            Color.FromArgb(208, 70, 72), Color.FromArgb(117, 113, 97), Color.FromArgb(89, 125, 206),
            Color.FromArgb(210, 125, 44), Color.FromArgb(133, 149, 161), Color.FromArgb(109, 170, 44),
            Color.FromArgb(210, 170, 153), Color.FromArgb(109, 194, 202), Color.FromArgb(218, 212, 94),
            Color.FromArgb(222, 238, 214)
        ]),
        new UserPalette("Sweetie 16",
        [
            Color.FromArgb(26, 28, 44), Color.FromArgb(93, 39, 93), Color.FromArgb(177, 62, 83),
            Color.FromArgb(239, 125, 87), Color.FromArgb(255, 205, 117), Color.FromArgb(167, 240, 112),
            Color.FromArgb(56, 183, 100), Color.FromArgb(37, 113, 121), Color.FromArgb(41, 54, 111),
            Color.FromArgb(59, 93, 201), Color.FromArgb(65, 166, 246), Color.FromArgb(115, 239, 247),
            Color.FromArgb(244, 244, 244), Color.FromArgb(148, 176, 194), Color.FromArgb(86, 108, 134),
            Color.FromArgb(51, 60, 87)
        ]),
        new UserPalette("Game Boy",
        [
            Color.FromArgb(15, 56, 15), Color.FromArgb(48, 98, 48),
            Color.FromArgb(139, 172, 15), Color.FromArgb(155, 188, 15)
        ])
    ];

    private static bool IsBuiltInPalette(UserPalette palette) =>
        BuiltInPaletteNames.Contains(palette.Name, StringComparer.OrdinalIgnoreCase);

    private static string SafeFileName(PixelProject project) => new(project.Name.Select(character =>
        Path.GetInvalidFileNameChars().Contains(character) ? '_' : character).ToArray());

    private void RememberRecent(PixelProject project)
    {
        try
        {
            RecentProjectEntry entry = RecentProjectStore.CreateEntry(project);
            var updated = savedRecentProjects.Where(item => !SamePath(item.Path, entry.Path)).ToList();
            updated.Add(entry);
            UpdateStoredRecents(updated);
        }
        catch (Exception exception) when (IsProjectFileError(exception))
        {
            MessageBox.Show(this, $"The project is available, but the recent-project list could not be updated:\n{exception.Message}",
                "Recent Projects", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private bool RemoveStoredRecent(string path)
    {
        if (recentStoreAvailable && !savedRecentProjects.Any(entry => SamePath(entry.Path, path)))
        {
            return true;
        }
        return UpdateStoredRecents(savedRecentProjects.Where(entry => !SamePath(entry.Path, path)).ToList());
    }

    private bool UpdateStoredRecents(List<RecentProjectEntry> updated)
    {
        if (!recentStoreAvailable)
        {
            MessageBox.Show(this, "The recent-project list could not be loaded and will not be overwritten.",
                "Recent Projects", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        try
        {
            recentStore.Save(updated);
            savedRecentProjects.Clear();
            savedRecentProjects.AddRange(updated);
            return true;
        }
        catch (Exception exception) when (IsProjectFileError(exception))
        {
            MessageBox.Show(this, $"Could not update the recent-project list:\n{exception.Message}",
                "Recent Projects", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
    }

    private static bool SamePath(string? left, string? right) =>
        left is not null && right is not null && string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static bool IsProjectFileError(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or JsonException or ArgumentException or FormatException or ExternalException or NotSupportedException;

    private static void SetToolbarIcon(Button button, string name, int? iconSize = null)
    {
        string? resourceName = name switch
        {
            "move" or "select" or "open" or "save" or "undo" or "redo" or "new" or
                "add-frame" or "duplicate-frame" or "paste-frame" or "rename-frame" or
                "layer-up" or "layer-down" or "merge-layer" or
                "align-horizontal" or "align-vertical" or
                "pencil" or "eraser" or "fill" or "eyedropper" or
                "rectangle" or "ellipse" or "line" or "hand" or "plus" or "swap-colors" or
                        "crop-extend" or "smudge" => name,
            "trash" => "rename-frame",
            "zoom" => "zoom-in",
            "zoom-in" => "zoom-in",
            "zoom-out" => "zoom-out",
            _ => null
        };
        if (resourceName is not null)
        {
            Image icon = LoadToolbarImage(resourceName);
            if (iconSize is int size && (icon.Width != size || icon.Height != size))
            {
                var resizedIcon = new Bitmap(size, size, PixelFormat.Format32bppArgb);
                using (Graphics graphics = Graphics.FromImage(resizedIcon))
                {
                    graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    graphics.DrawImage(icon, new Rectangle(0, 0, size, size),
                        new Rectangle(0, 0, icon.Width, icon.Height), GraphicsUnit.Pixel);
                }
                icon.Dispose();
                icon = resizedIcon;
            }
            button.Image = icon;
            button.ImageAlign = ContentAlignment.MiddleCenter;
            button.Disposed += (_, _) => icon.Dispose();
            button.Text = "";
        }
        else
        {
            button.Text = name switch
            {

                _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Unknown toolbar icon.")
            };
        }
        button.Font = ToolbarIconFont;
        button.TextAlign = ContentAlignment.MiddleCenter;
        button.Padding = Padding.Empty;
    }

    private static Image LoadToolbarImage(string name)
    {
        using Stream iconStream = typeof(Form1).Assembly.GetManifestResourceStream(
            $"Zainypix.Assets.Toolbar.{name}.png")
            ?? throw new InvalidOperationException($"The {name} toolbar icon resource could not be loaded.");
        using Image source = Image.FromStream(iconStream);
        return new Bitmap(source);
    }

    private static Bitmap LoadLayerVisibilityIcon(string name)
    {
        using Image source = LoadToolbarImage(name);
        var icon = new Bitmap(16, 16, PixelFormat.Format32bppArgb);
        using Graphics graphics = Graphics.FromImage(icon);
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.DrawImage(source, new Rectangle(0, 0, icon.Width, icon.Height),
            new Rectangle(0, 0, source.Width, source.Height), GraphicsUnit.Pixel);
        return icon;
    }

    private static Button CreateButton(string text) => new()
    {
        Text = text,
        BackColor = ButtonColor,
        ForeColor = Color.FromArgb(204, 204, 204),
        FlatStyle = FlatStyle.Flat
    };

    private sealed class EditorMenuColorTable : ProfessionalColorTable
    {
        private static readonly Color Surface = Color.FromArgb(39, 39, 53);
        private static readonly Color Highlight = Color.FromArgb(61, 61, 82);

        public override Color ToolStripDropDownBackground => Surface;
        public override Color MenuBorder => Color.FromArgb(75, 75, 92);
        public override Color MenuItemBorder => Color.FromArgb(79, 111, 160);
        public override Color MenuItemSelected => Highlight;
        public override Color MenuItemSelectedGradientBegin => Highlight;
        public override Color MenuItemSelectedGradientEnd => Highlight;
        public override Color MenuItemPressedGradientBegin => Color.FromArgb(48, 48, 64);
        public override Color MenuItemPressedGradientMiddle => Color.FromArgb(48, 48, 64);
        public override Color MenuItemPressedGradientEnd => Color.FromArgb(48, 48, 64);
        public override Color ImageMarginGradientBegin => Surface;
        public override Color ImageMarginGradientMiddle => Surface;
        public override Color ImageMarginGradientEnd => Surface;
        public override Color SeparatorDark => Color.FromArgb(70, 70, 84);
        public override Color SeparatorLight => Surface;
    }

    private class CanvasPreview : Panel
    {
        private static readonly int DarkCheckerArgb = Color.FromArgb(145, 145, 145).ToArgb();
        private static readonly int LightCheckerArgb = Color.FromArgb(190, 190, 190).ToArgb();
        protected readonly PixelProject Project;
        private Bitmap? checkerBitmap;

        public CanvasPreview(PixelProject project)
        {
            Project = project;
            DoubleBuffered = true;
            ResizeRedraw = true;
            Padding = new Padding(20);
            Project.Changed += ProjectChanged;
        }

        protected virtual RectangleF CanvasBounds()
        {
            int availableWidth = Math.Max(0, ClientSize.Width - Padding.Horizontal);
            int availableHeight = Math.Max(0, ClientSize.Height - Padding.Vertical);
            float scale = Math.Min((float)availableWidth / Project.Width, (float)availableHeight / Project.Height);
            float width = Project.Width * scale;
            float height = Project.Height * scale;
            return new RectangleF((ClientSize.Width - width) / 2, (ClientSize.Height - height) / 2, width, height);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            RectangleF bounds = CanvasBounds();
            if (bounds.Width <= 0 || bounds.Height <= 0)
            {
                return;
            }
            float scale = bounds.Width / Project.Width;
            e.Graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            e.Graphics.PixelOffsetMode = PixelOffsetMode.Half;
            e.Graphics.SmoothingMode = SmoothingMode.None;
            DrawCheckerboard(e.Graphics, bounds, scale);
            foreach (PixelLayer layer in Project.Layers)
                DrawProjectLayer(e.Graphics, layer, bounds);
            DrawFrameOverlays(e.Graphics, bounds);
        }

        protected virtual void DrawProjectLayer(Graphics graphics, PixelLayer layer, RectangleF bounds) =>
            PixelProject.DrawLayer(graphics, layer, bounds, Project.Width, Project.Height);

        protected virtual void DrawFrameOverlays(Graphics graphics, RectangleF bounds)
        {
        }

        protected void DrawCheckerboard(Graphics graphics, RectangleF bounds, float scale)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0 || scale <= 0 ||
                bounds.Width <= 0 || bounds.Height <= 0)
                return;
            if (checkerBitmap?.Size != ClientSize)
            {
                checkerBitmap?.Dispose();
                checkerBitmap = new Bitmap(ClientSize.Width, ClientSize.Height, PixelFormat.Format32bppArgb);
            }

            BitmapData data = checkerBitmap.LockBits(
                new Rectangle(Point.Empty, checkerBitmap.Size), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                int[] row = new int[ClientSize.Width];
                for (int y = 0; y < ClientSize.Height; y++)
                {
                    float documentY = (y + 0.5f - bounds.Top) / scale;
                    bool insideY = documentY >= 0 && documentY < bounds.Height / scale;
                    for (int x = 0; x < ClientSize.Width; x++)
                    {
                        float documentX = (x + 0.5f - bounds.Left) / scale;
                        if (!insideY || documentX < 0 || documentX >= bounds.Width / scale)
                        {
                            row[x] = 0;
                            continue;
                        }
                        int pixelX = (int)Math.Floor(documentX);
                        int pixelY = (int)Math.Floor(documentY);
                        row[x] = ((pixelX + pixelY) & 1) == 0 ? DarkCheckerArgb : LightCheckerArgb;
                    }
                    Marshal.Copy(row, 0, IntPtr.Add(data.Scan0, y * data.Stride), row.Length);
                }
            }
            finally
            {
                checkerBitmap.UnlockBits(data);
            }
            graphics.DrawImageUnscaled(checkerBitmap, 0, 0);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Project.Changed -= ProjectChanged;
                checkerBitmap?.Dispose();
            }
            base.Dispose(disposing);
        }

        private void ProjectChanged(object? sender, EventArgs e) => Invalidate();
    }

    private sealed class ZoomableCanvasPreview : CanvasPreview
    {
        private float zoomFactor = 1;
        private PointF offset;
        private Point panStart;
        private PointF panOffset;
        private bool panning;

        internal ZoomableCanvasPreview(PixelProject project) : base(project)
        {
            TabStop = true;
            AccessibleDescription = "Use the mouse wheel to zoom and drag to pan.";
        }

        internal float ZoomFactor => zoomFactor;
        internal event EventHandler? ZoomChanged;

        protected override RectangleF CanvasBounds()
        {
            RectangleF fitBounds = base.CanvasBounds();
            float width = fitBounds.Width * zoomFactor;
            float height = fitBounds.Height * zoomFactor;
            return new RectangleF((ClientSize.Width - width) / 2 + offset.X,
                (ClientSize.Height - height) / 2 + offset.Y, width, height);
        }

        internal void ZoomBy(float factor, Point? anchor = null)
        {
            RectangleF currentBounds = CanvasBounds();
            RectangleF fitBounds = base.CanvasBounds();
            if (currentBounds.Width <= 0 || currentBounds.Height <= 0 ||
                fitBounds.Width <= 0 || fitBounds.Height <= 0)
                return;

            float newZoom = Math.Clamp(zoomFactor * factor, 0.25f, 16f);
            if (newZoom == zoomFactor)
                return;
            float ratio = newZoom / zoomFactor;
            PointF zoomAnchor = anchor is Point point
                ? point
                : new PointF(ClientSize.Width / 2f, ClientSize.Height / 2f);
            float newWidth = fitBounds.Width * newZoom;
            float newHeight = fitBounds.Height * newZoom;
            float left = zoomAnchor.X - (zoomAnchor.X - currentBounds.Left) * ratio;
            float top = zoomAnchor.Y - (zoomAnchor.Y - currentBounds.Top) * ratio;
            offset = new PointF(left - (ClientSize.Width - newWidth) / 2,
                top - (ClientSize.Height - newHeight) / 2);
            zoomFactor = newZoom;
            Invalidate();
            ZoomChanged?.Invoke(this, EventArgs.Empty);
        }

        internal void FitToPreview()
        {
            if (zoomFactor == 1 && offset.IsEmpty)
                return;
            zoomFactor = 1;
            offset = PointF.Empty;
            Invalidate();
            ZoomChanged?.Invoke(this, EventArgs.Empty);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (e.Delta != 0)
                ZoomBy((float)Math.Pow(1.25, e.Delta / 120.0), e.Location);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left)
                return;
            Focus();
            panning = true;
            panStart = e.Location;
            panOffset = offset;
            Cursor = Cursors.Hand;
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!panning)
                return;
            offset = new PointF(panOffset.X + e.X - panStart.X,
                panOffset.Y + e.Y - panStart.Y);
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left)
                return;
            panning = false;
            Capture = false;
            Cursor = Cursors.Default;
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture)
            {
                panning = false;
                Cursor = Cursors.Default;
            }
        }
    }

    private sealed class EditorCanvas : CanvasPreview
    {
        private readonly System.Windows.Forms.Timer selectionMarchTimer = new() { Interval = 90 };
        private float selectionMarchOffset;
        private bool drawing;
        private bool rightErasing;
        private bool panning;
        private bool fit = true;
        private float zoom = 1;
        private PointF origin;
        private Point panStart;
        private Point? previous;
        private Point? lineStart;
        private Point lineEnd;
        private Color lineColor;
        private PixelShape? previewShape;
        private bool previewFilled;
        private Rectangle? selection;
        private Bitmap? selectionMask;
        private Point? selectionStart;
        private Rectangle? selectionAtDragStart;
        private int[]? selectionMaskAtDragStart;
        private SelectionSnapshot? selectionSnapshotAtDragStart;
        private readonly Stack<SelectionHistoryEntry> selectionUndo = new();
        private readonly Stack<SelectionHistoryEntry> selectionRedo = new();
        private Rectangle? selectionPreview;
        private SelectionOperation selectionOperation;
        private bool selectionMoved;
        private bool movingSelection;
        private bool floatingSelection;
        private Rectangle? floatingSelectionOrigin;
        private bool movingWholeLayer;
        private bool duplicateWholeLayerOnMove;
        private bool duplicateWholeLayerUndo;
        private bool duplicateSelectionOnMove;
        private Point? brushCursorLocation;
        private int brushSize = 1;
        private Bitmap? movingPreview;
        private Dictionary<PixelLayer, Bitmap>? movingLayerPreviews;
        private PixelLayer[] selectedLayersForMove = [];
        private PixelLayer[] movingLayers = [];
        private Bitmap? transformSourcePixels;
        private Bitmap? transformSourceMask;
        private Bitmap? transformPreview;
        private Bitmap? transformPreviewMask;
        private readonly ContextMenuStrip transformContextMenu = new();
        private Rectangle transformSourceBounds;
        private Rectangle transformBounds;
        private Rectangle transformDragBounds;
        private bool transformWholeLayer;
        private bool transformFlipHorizontal;
        private bool transformFlipVertical;
        private bool transformMoving;
        private TransformHandle? transformHandle;
        private CanvasResizeHandle? canvasResizeHandle;
        private bool canvasResizePreviewActive;
        private Rectangle canvasResizeStartBounds;
        private Rectangle canvasResizePreviewBounds;
        private Point transformMoveStart;
        private Point moveStart;
        private Point moveOffset;
        private Point? lastPencilPoint;
        private Point? pencilStrokeStart;
        private bool isPlaybackPreview;
        private PixelLayer? layerColorAdjustmentLayer;
        private Bitmap? layerColorAdjustmentPreview;
        private PixelLayer? layerEffectPreviewLayer;
        private Bitmap? layerEffectPreview;
        private enum SelectionOperation
        {
            Replace,
            Add,
            Subtract
        }

        private enum TransformHandle
        {
            TopLeft,
            Top,
            TopRight,
            Right,
            BottomRight,
            Bottom,
            BottomLeft,
            Left
        }

        private enum CanvasResizeHandle
        {
            TopLeft,
            Top,
            TopRight,
            Right,
            BottomRight,
            Bottom,
            BottomLeft,
            Left
        }

        private sealed class SelectionSnapshot(Rectangle? region, Bitmap? mask) : IDisposable
        {
            public Rectangle? Region { get; } = region;
            public Bitmap? Mask { get; } = mask;

            public void Dispose() => Mask?.Dispose();
        }

        private sealed class SelectionHistoryEntry(
            SelectionSnapshot before,
            SelectionSnapshot after,
            long projectRevision) : IDisposable
        {
            public SelectionSnapshot Before { get; } = before;
            public SelectionSnapshot After { get; } = after;
            public long ProjectRevision { get; } = projectRevision;

            public void Dispose()
            {
                Before.Dispose();
                After.Dispose();
            }
        }

        public EditorCanvas(PixelProject project) : base(project)
        {
            Project.EditCommitted += ProjectEditCommitted;
            transformContextMenu.Items.Add("Flip Horizontal", null, (_, _) => FlipTransform(horizontal: true));
            transformContextMenu.Items.Add("Flip Vertical", null, (_, _) => FlipTransform(horizontal: false));
            selectionMarchTimer.Tick += (_, _) =>
            {
                selectionMarchOffset = (selectionMarchOffset + 1) % 4;
                Invalidate();
            };
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal bool IsPencil { get; set; } = true;
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal bool IsEraser { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal bool IsSmudge { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal bool IsHand { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal bool IsEyedropper { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal bool IsLine { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal bool IsFill { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal bool IsRectangle { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal bool IsEllipse { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal bool IsSelect { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal bool IsMove { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal bool IsCropExtend { get; set; }
        internal bool IsResizingCanvas => canvasResizePreviewActive;
        internal bool IsTransforming => transformSourcePixels is not null;
        internal void SetLayerColorAdjustmentPreview(PixelLayer? layer, Bitmap? preview)
        {
            layerColorAdjustmentLayer = layer;
            layerColorAdjustmentPreview = preview;
            if (!IsDisposed)
                Invalidate();
        }
        internal void SetLayerEffectPreview(PixelLayer? layer, Bitmap? preview)
        {
            if (!ReferenceEquals(layerEffectPreview, preview))
                layerEffectPreview?.Dispose();
            layerEffectPreviewLayer = layer;
            layerEffectPreview = preview;
            if (!IsDisposed)
                Invalidate();
        }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal bool AutoSelectEnabled { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal bool IsZoom { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal bool IsPickingOrigin { get; set; }
        internal void UpdateToolCursor()
        {
            Cursor = IsPickingOrigin ? Cursors.Cross : panning ? Cursors.Hand :
                IsMove ? Cursors.SizeAll : IsHand ? Cursors.Hand : Cursors.Cross;
            Invalidate();
        }
        internal int BrushSize => brushSize;
        internal bool AdjustBrushSize(int amount)
        {
            if ((!IsPencil && !IsEraser && !IsSmudge) || amount is not (-1 or 1))
                return false;
            int updatedSize = Math.Clamp(brushSize + amount, 1, PixelProject.MaximumBrushSize);
            if (updatedSize != brushSize)
            {
                brushSize = updatedSize;
                Invalidate();
            }
            return true;
        }

        private void DrawBrushCursor(Graphics graphics, Point location)
        {
            if ((!IsPencil && !IsEraser && !IsSmudge) || IsPlaybackPreview || IsPickingOrigin || panning ||
                !TryGetPixel(location, out Point pixel))
                return;

            pixel = SnapPoint(pixel);
            RectangleF canvasBounds = CanvasBounds();
            float scale = canvasBounds.Width / Project.Width;
            if (scale <= 0) return;
            int left = pixel.X - brushSize / 2;
            int top = pixel.Y - brushSize / 2;
            var footprint = new RectangleF(
                canvasBounds.Left + left * scale,
                canvasBounds.Top + top * scale,
                brushSize * scale,
                brushSize * scale);

            GraphicsState state = graphics.Save();
            try
            {
                graphics.SetClip(canvasBounds, CombineMode.Intersect);
                using var halo = new Pen(Color.White, 2);
                using var outline = new Pen(Color.Black, 1);
                graphics.DrawRectangle(halo, footprint.X, footprint.Y, footprint.Width, footprint.Height);
                graphics.DrawRectangle(outline, footprint.X, footprint.Y, footprint.Width, footprint.Height);
            }
            finally
            {
                graphics.Restore(state);
            }
        }
        private void RestoreToolCursor() => UpdateToolCursor();
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal Rectangle? Selection => selection;
        internal PixelLayer[] SelectedLayers => (PixelLayer[])selectedLayersForMove.Clone();
        internal void SetSelectedLayers(IEnumerable<PixelLayer> layers)
        {
            PixelLayer[] next = layers.Distinct().ToArray();
            if (next.Length == selectedLayersForMove.Length &&
                next.All(selectedLayersForMove.Contains))
                return;
            selectedLayersForMove = next;
            Invalidate();
        }

        private PixelLayer[] GetMovableLayers(bool activeLayerOnly)
        {
            IEnumerable<PixelLayer> candidates = activeLayerOnly
                ? [Project.ActiveLayer]
                : selectedLayersForMove.Length == 0
                    ? [Project.ActiveLayer]
                    : selectedLayersForMove;
            return candidates.Where(layer => Project.Layers.Contains(layer) &&
                layer.Visible && !layer.Locked).ToArray();
        }

        private void ClearMovingLayerPreviews()
        {
            if (movingLayerPreviews is not null)
                foreach (Bitmap preview in movingLayerPreviews.Values.Distinct())
                    preview.Dispose();
            movingLayerPreviews = null;
            movingLayers = [];
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal Bitmap? SelectionMask => selectionMask;
        internal bool CanUndoSelection => selectionUndo.Count != 0;
        internal bool CanRedoSelection => selectionRedo.Count != 0;
        internal event EventHandler? SelectionHistoryChanged;

        internal bool ShouldUndoSelection(long projectRevision, bool canUndoProject) =>
            selectionUndo.TryPeek(out SelectionHistoryEntry? entry) &&
            (!canUndoProject || entry.ProjectRevision >= projectRevision);

        internal bool ShouldRedoSelection(long projectRevision, bool canRedoProject) =>
            selectionRedo.TryPeek(out SelectionHistoryEntry? entry) &&
            (!canRedoProject || entry.ProjectRevision <= projectRevision);

        internal void UndoSelection()
        {
            SelectionHistoryEntry entry = selectionUndo.Pop();
            ApplySelectionSnapshot(entry.Before);
            selectionRedo.Push(entry);
            SelectionHistoryChanged?.Invoke(this, EventArgs.Empty);
        }

        internal void RedoSelection()
        {
            SelectionHistoryEntry entry = selectionRedo.Pop();
            ApplySelectionSnapshot(entry.After);
            selectionUndo.Push(entry);
            SelectionHistoryChanged?.Invoke(this, EventArgs.Empty);
        }

        private void ApplySelectionSnapshot(SelectionSnapshot snapshot)
        {
            Bitmap? mask = snapshot.Mask is null ? null : new Bitmap(snapshot.Mask);
            selectionMask?.Dispose();
            selectionMask = mask;
            selection = snapshot.Region;
            UpdateSelectionAnimation();
            Invalidate();
        }

        private SelectionSnapshot CaptureSelectionSnapshot() =>
            new(selection, selectionMask is null ? null : new Bitmap(selectionMask));

        private void RecordSelectionChange(SelectionSnapshot before, bool undoable)
        {
            SelectionSnapshot after = CaptureSelectionSnapshot();
            if (SelectionSnapshotsEqual(before, after))
            {
                before.Dispose();
                after.Dispose();
                return;
            }

            if (!undoable)
            {
                before.Dispose();
                after.Dispose();
                DisposeSelectionHistory(selectionUndo);
                DisposeSelectionHistory(selectionRedo);
                SelectionHistoryChanged?.Invoke(this, EventArgs.Empty);
                return;
            }

            Project.DiscardRedoForExternalEdit();
            selectionUndo.Push(new SelectionHistoryEntry(before, after, Project.Revision));
            SelectionHistoryChanged?.Invoke(this, EventArgs.Empty);
        }

        private static bool SelectionSnapshotsEqual(SelectionSnapshot first, SelectionSnapshot second)
        {
            if (first.Region != second.Region)
                return false;
            if (first.Mask is null || second.Mask is null)
                return first.Mask is null && second.Mask is null;
            if (first.Mask.Size != second.Mask.Size)
                return false;
            return ReadBitmapPixels(first.Mask).AsSpan().SequenceEqual(ReadBitmapPixels(second.Mask));
        }

        private void ProjectEditCommitted(object? sender, EventArgs e)
        {
            DisposeSelectionHistory(selectionRedo);
        }

        private void DiscardSelectionHistory()
        {
            DisposeSelectionHistory(selectionUndo);
            DisposeSelectionHistory(selectionRedo);
            SelectionHistoryChanged?.Invoke(this, EventArgs.Empty);
        }

        private static void DisposeSelectionHistory(Stack<SelectionHistoryEntry> history)
        {
            while (history.TryPop(out SelectionHistoryEntry? entry))
                entry.Dispose();
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal bool ShapeFilled { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal bool ShowPixelGrid { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal bool IsPlaybackPreview
        {
            get => isPlaybackPreview;
            set
            {
                if (isPlaybackPreview == value)
                    return;
                isPlaybackPreview = value;
                UpdateSelectionAnimation();
            }
        }
        private void UpdateSelectionAnimation()
        {
            if (selection is not null && !movingWholeLayer && !IsPlaybackPreview &&
                Visible && !IsDisposed)
            {
                if (!selectionMarchTimer.Enabled)
                    selectionMarchTimer.Start();
                return;
            }
            selectionMarchTimer.Stop();
            if (selection is null)
                selectionMarchOffset = 0;
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            UpdateSelectionAnimation();
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal bool OnionSkinEnabled { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal bool ShowPreviousOnionFrames { get; set; } = true;
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal bool ShowNextOnionFrames { get; set; } = true;
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal int OnionSkinFrameCount { get; set; } = 1;
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal byte OnionSkinOpacity { get; set; } = 96;
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal Color PreviousOnionTint { get; set; } = Color.FromArgb(235, 80, 80);
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal Color NextOnionTint { get; set; } = Color.FromArgb(75, 170, 245);
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal bool SpaceDown { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal Color DrawingColor { get; set; } = Color.Black;
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal float Zoom => fit ? CanvasBounds().Width / Project.Width : zoom;
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal RectangleF ViewBounds => CanvasBounds();

        internal event EventHandler? ViewChanged;
        internal event Action<Color>? ColorSampled;
        internal event Action<PixelLayer, Keys>? AutoSelectLayerRequested;

        internal void AutoSelectLayerAt(Point point, Keys modifiers)
        {
            if (!IsMove || selection is not null ||
                (!AutoSelectEnabled && (modifiers & Keys.Control) == 0))
                return;
            if (Project.FindTopmostVisibleLayer(point) is PixelLayer layer)
                AutoSelectLayerRequested?.Invoke(layer, modifiers);
        }

        protected override void DrawFrameOverlays(Graphics graphics, RectangleF bounds)
        {
            if (IsPlaybackPreview || !OnionSkinEnabled || Project.Frames.Count < 2) return;
            int neighbors = OnionSkinFrameCount;
            for (int distance = neighbors; distance >= 1; distance--)
            {
                byte opacity = (byte)Math.Round(OnionSkinOpacity *
                    (neighbors - distance + 1) / (double)neighbors);
                if (ShowPreviousOnionFrames)
                {
                    int previousIndex = Project.ActiveFrameIndex - distance;
                    if (previousIndex >= 0)
                        DrawTintedFrame(graphics, Project.Frames[previousIndex], bounds, PreviousOnionTint, opacity);
                }
                if (ShowNextOnionFrames)
                {
                    int nextIndex = Project.ActiveFrameIndex + distance;
                    if (nextIndex < Project.Frames.Count)
                        DrawTintedFrame(graphics, Project.Frames[nextIndex], bounds, NextOnionTint, opacity);
                }
            }
        }

        private void DrawTintedFrame(Graphics graphics, PixelFrame frame, RectangleF bounds, Color tint, byte opacity)
        {
            if (opacity == 0) return;
            foreach (PixelLayer layer in frame.Layers)
            {
                if (!layer.Visible || layer.Opacity == 0) continue;
                var matrix = new ColorMatrix
                {
                    Matrix00 = 0,
                    Matrix11 = 0,
                    Matrix22 = 0,
                    Matrix33 = layer.Opacity / 255f * opacity / 255f,
                    Matrix40 = tint.R / 255f,
                    Matrix41 = tint.G / 255f,
                    Matrix42 = tint.B / 255f
                };
                using var attributes = new ImageAttributes();
                attributes.SetColorMatrix(matrix);
                graphics.DrawImage(layer.Image,
                    [new PointF(bounds.Left, bounds.Top), new PointF(bounds.Right, bounds.Top),
                        new PointF(bounds.Left, bounds.Bottom)],
                    new RectangleF(0, 0, Project.Width, Project.Height), GraphicsUnit.Pixel, attributes);
            }
        }

        protected override void DrawProjectLayer(Graphics graphics, PixelLayer layer, RectangleF bounds)
        {
            if (ReferenceEquals(layer, layerEffectPreviewLayer) && layerEffectPreview is Bitmap effectPreview)
            {
                if (!layer.Visible || layer.Opacity == 0) return;
                var matrix = new ColorMatrix { Matrix33 = layer.Opacity / 255f };
                using var attributes = new ImageAttributes();
                attributes.SetColorMatrix(matrix);
                graphics.DrawImage(effectPreview,
                    [new PointF(bounds.Left, bounds.Top), new PointF(bounds.Right, bounds.Top),
                        new PointF(bounds.Left, bounds.Bottom)],
                    new RectangleF(0, 0, Project.Width, Project.Height), GraphicsUnit.Pixel, attributes);
                return;
            }

            if (ReferenceEquals(layer, layerColorAdjustmentLayer) &&
                layerColorAdjustmentPreview is Bitmap adjustmentPreview)
            {
                if (!layer.Visible || layer.Opacity == 0) return;
                var matrix = new ColorMatrix { Matrix33 = layer.Opacity / 255f };
                using var attributes = new ImageAttributes();
                attributes.SetColorMatrix(matrix);
                graphics.DrawImage(adjustmentPreview,
                    [new PointF(bounds.Left, bounds.Top), new PointF(bounds.Right, bounds.Top),
                        new PointF(bounds.Left, bounds.Bottom)],
                    new RectangleF(0, 0, Project.Width, Project.Height), GraphicsUnit.Pixel, attributes);
                return;
            }

            if (IsTransforming && ReferenceEquals(layer, Project.ActiveLayer))
            {
                float transformScale = bounds.Width / Project.Width;
                using GraphicsPath transformedPixels = CreateTransformSourcePath(bounds, transformScale);
                using var visibleLayer = new Region(bounds);
                visibleLayer.Exclude(transformedPixels);
                GraphicsState sourceState = graphics.Save();
                try
                {
                    graphics.SetClip(visibleLayer, CombineMode.Replace);
                    base.DrawProjectLayer(graphics, layer, bounds);
                }
                finally { graphics.Restore(sourceState); }
                return;
            }

            if (floatingSelection && ReferenceEquals(layer, Project.ActiveLayer) &&
                movingPreview is not null && floatingSelectionOrigin is Rectangle source)
            {
                float selectionScale = bounds.Width / Project.Width;
                using GraphicsPath selectedPixels = CreateSelectionPath(source, bounds, selectionScale);
                using var visibleLayer = new Region(bounds);
                visibleLayer.Exclude(selectedPixels);
                GraphicsState sourceState = graphics.Save();
                try
                {
                    graphics.SetClip(visibleLayer, CombineMode.Replace);
                    base.DrawProjectLayer(graphics, layer, bounds);
                }
                finally { graphics.Restore(sourceState); }
                return;
            }

            if (movingWholeLayer && movingLayerPreviews is not null &&
                movingLayerPreviews.TryGetValue(layer, out Bitmap? preview))
            {
                DrawMovingLayerPreview(graphics, layer, preview, bounds);
                return;
            }
            base.DrawProjectLayer(graphics, layer, bounds);
        }

        private void DrawMovingLayerPreview(Graphics graphics, PixelLayer layer, Bitmap preview, RectangleF bounds)
        {
            if (!layer.Visible || layer.Opacity == 0) return;

            float scale = bounds.Width / Project.Width;
            float left = bounds.Left + moveOffset.X * scale;
            float top = bounds.Top + moveOffset.Y * scale;
            var destination = new RectangleF(left, top, bounds.Width, bounds.Height);
            var matrix = new ColorMatrix { Matrix33 = layer.Opacity / 255f };
            using var attributes = new ImageAttributes();
            attributes.SetColorMatrix(matrix);
            GraphicsState state = graphics.Save();
            try
            {
                graphics.SetClip(bounds);
                graphics.DrawImage(preview,
                    [new PointF(destination.Left, destination.Top), new PointF(destination.Right, destination.Top),
                        new PointF(destination.Left, destination.Bottom)],
                    new RectangleF(0, 0, Project.Width, Project.Height), GraphicsUnit.Pixel, attributes);
                foreach (var (tile, pixels) in layer.OffCanvasTiles)
                {
                    float tileLeft = bounds.Left + ((long)tile.X * PixelLayer.TileSize + moveOffset.X) * scale;
                    float tileTop = bounds.Top + ((long)tile.Y * PixelLayer.TileSize + moveOffset.Y) * scale;
                    float tileSize = PixelLayer.TileSize * scale;
                    var tileBounds = new RectangleF(tileLeft, tileTop, tileSize, tileSize);
                    if (!tileBounds.IntersectsWith(bounds)) continue;
                    using Bitmap tileImage = PixelLayer.CreateTileBitmap(pixels);
                    graphics.DrawImage(tileImage,
                        [new PointF(tileBounds.Left, tileBounds.Top), new PointF(tileBounds.Right, tileBounds.Top),
                            new PointF(tileBounds.Left, tileBounds.Bottom)],
                        new RectangleF(0, 0, PixelLayer.TileSize, PixelLayer.TileSize), GraphicsUnit.Pixel, attributes);
                }
            }
            finally { graphics.Restore(state); }
        }

        private GraphicsPath CreateSelectionPath(Rectangle selected, RectangleF bounds, float scale)
        {
            var path = new GraphicsPath();
            if (selectionMask is null) return path;
            int[] maskPixels = ReadBitmapPixels(selectionMask);
            int width = selectionMask.Width;
            int height = selectionMask.Height;
            for (int y = 0; y < height; y++)
            {
                int x = 0;
                while (x < width)
                {
                    while (x < width && (maskPixels[y * width + x] >> 24) == 0) x++;
                    int runStart = x;
                    while (x < width && (maskPixels[y * width + x] >> 24) != 0) x++;
                    if (runStart == x) continue;
                    path.AddRectangle(new RectangleF(
                        bounds.Left + (selected.X + runStart) * scale,
                        bounds.Top + (selected.Y + y) * scale,
                        (x - runStart) * scale,
                        scale));
                }
            }
            return path;
        }

        private void DrawSelectionRectangleOutline(Graphics graphics, Rectangle selected, RectangleF bounds, float scale)
        {
            var outline = new RectangleF(bounds.Left + selected.X * scale, bounds.Top + selected.Y * scale,
                selected.Width * scale, selected.Height * scale);
            using var dark = new Pen(Color.Black, 1);
            using var light = new Pen(Color.White, 1)
            {
                DashStyle = DashStyle.Dash,
                DashOffset = selectionMarchOffset
            };
            graphics.DrawRectangle(dark, outline.X, outline.Y, outline.Width, outline.Height);
            graphics.DrawRectangle(light, outline.X, outline.Y, outline.Width, outline.Height);
        }

        private void DrawSelectionOutline(Graphics graphics, Rectangle selected, RectangleF bounds, float scale)
        {
            if (selectionMask is null)
            {
                DrawSelectionRectangleOutline(graphics, selected, bounds, scale);
                return;
            }

            int[] maskPixels = ReadBitmapPixels(selectionMask);
            int width = selectionMask.Width;
            int height = selectionMask.Height;
            bool IsSelected(int x, int y) =>
                x >= 0 && x < width && y >= 0 && y < height &&
                (maskPixels[y * width + x] >> 24) != 0;
            using var darkEdge = new Pen(Color.Black, 1);
            using var lightEdge = new Pen(Color.White, 1)
            {
                DashStyle = DashStyle.Dash,
                DashOffset = selectionMarchOffset
            };
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    if (!IsSelected(x, y)) continue;
                    float left = bounds.Left + (selected.X + x) * scale;
                    float top = bounds.Top + (selected.Y + y) * scale;
                    float right = left + scale;
                    float bottom = top + scale;
                    if (!IsSelected(x, y - 1))
                    {
                        graphics.DrawLine(darkEdge, left, top, right, top);
                        graphics.DrawLine(lightEdge, left, top, right, top);
                    }
                    if (!IsSelected(x + 1, y))
                    {
                        graphics.DrawLine(darkEdge, right, top, right, bottom);
                        graphics.DrawLine(lightEdge, right, top, right, bottom);
                    }
                    if (!IsSelected(x, y + 1))
                    {
                        graphics.DrawLine(darkEdge, left, bottom, right, bottom);
                        graphics.DrawLine(lightEdge, left, bottom, right, bottom);
                    }
                    if (!IsSelected(x - 1, y))
                    {
                        graphics.DrawLine(darkEdge, left, top, left, bottom);
                        graphics.DrawLine(lightEdge, left, top, left, bottom);
                    }
                }
            }
        }

        private static int[] ReadBitmapPixels(Bitmap bitmap)
        {
            int[] pixels = new int[checked(bitmap.Width * bitmap.Height)];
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

        private static Bitmap CreateSelectionMask(Bitmap pixels)
        {
            var mask = new Bitmap(pixels.Width, pixels.Height, PixelFormat.Format32bppArgb);
            try
            {
                int[] row = new int[pixels.Width];
                BitmapData? source = null;
                BitmapData? destination = null;
                try
                {
                    source = pixels.LockBits(new Rectangle(0, 0, pixels.Width, pixels.Height),
                        ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                    destination = mask.LockBits(new Rectangle(0, 0, mask.Width, mask.Height),
                        ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                    for (int y = 0; y < pixels.Height; y++)
                    {
                        Marshal.Copy(IntPtr.Add(source.Scan0, y * source.Stride), row, 0, row.Length);
                        for (int x = 0; x < row.Length; x++)
                            row[x] = (row[x] >> 24) != 0 ? unchecked((int)0xFFFFFFFF) : 0;
                        Marshal.Copy(row, 0, IntPtr.Add(destination.Scan0, y * destination.Stride), row.Length);
                    }
                }
                finally
                {
                    if (destination is not null) mask.UnlockBits(destination);
                    if (source is not null) pixels.UnlockBits(source);
                }
                return mask;
            }
            catch
            {
                mask.Dispose();
                throw;
            }
        }

        internal bool BeginTransform()
        {
            if (IsTransforming)
                return false;
            if (floatingSelection && !CommitFloatingSelection())
                return false;
            FinishStroke();

            PixelLayer layer = Project.ActiveLayer;
            if (layer.Locked || !layer.Visible)
            {
                MessageBox.Show(this, layer.Locked
                    ? "Unlock the selected layer before transforming it."
                    : "Show the selected layer before transforming it.",
                    "Free Transform", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }

            Rectangle sourceBounds;
            Bitmap? sourcePixels;
            Bitmap? sourceMask = null;
            bool wholeLayer = selection is null;
            if (selection is Rectangle selected)
            {
                if (Rectangle.Intersect(selected, new Rectangle(0, 0, Project.Width, Project.Height)) != selected)
                {
                    MessageBox.Show(this, "Move the selection fully onto the canvas before transforming it.",
                        "Free Transform", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return false;
                }
                sourceBounds = selected;
                sourcePixels = selectionMask is Bitmap mask
                    ? Project.CopyMaskedRegion(sourceBounds, mask)
                    : Project.CopyRegionForMove(sourceBounds);
                sourceMask = selectionMask is Bitmap currentMask ? new Bitmap(currentMask) : null;
            }
            else
            {
                if (layer.OffCanvasTiles.Count > 0)
                {
                    MessageBox.Show(this, "Move the selected layer fully onto the canvas before transforming it.",
                        "Free Transform", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return false;
                }
                sourcePixels = Project.CopyOpaqueRegion(
                    new Rectangle(0, 0, Project.Width, Project.Height), out sourceBounds);
                if (sourcePixels is null)
                {
                    MessageBox.Show(this, "The selected layer has no visible pixels to transform.",
                        "Free Transform", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return false;
                }
            }

            transformSourcePixels = sourcePixels;
            transformSourceMask = sourceMask;
            transformSourceBounds = sourceBounds;
            transformBounds = sourceBounds;
            transformWholeLayer = wholeLayer;
            transformFlipHorizontal = false;
            transformFlipVertical = false;
            RebuildTransformPreview();
            UpdateTransformCursor(PointToClient(Cursor.Position));
            Invalidate();
            return true;
        }

        internal bool CommitTransform()
        {
            if (!IsTransforming || transformPreview is null)
                return false;
            try
            {
                Project.TransformRegion(Project.ActiveLayer, transformSourceBounds, transformBounds,
                    transformPreview, transformSourceMask, transformPreviewMask);
            }
            catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
            {
                MessageBox.Show(this, exception.Message, "Free Transform",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }

            if (transformWholeLayer)
            {
                selectionMask?.Dispose();
                selectionMask = null;
                selection = null;
            }
            else
            {
                selection = transformBounds;
                selectionMask?.Dispose();
                selectionMask = transformPreviewMask is null ? null : new Bitmap(transformPreviewMask);
            }
            ClearTransformState();
            UpdateSelectionAnimation();
            Invalidate();
            return true;
        }

        internal void CancelTransform()
        {
            if (!IsTransforming)
                return;
            ClearTransformState();
            Invalidate();
        }

        internal void FlipTransform(bool horizontal)
        {
            if (!IsTransforming)
                return;
            if (horizontal)
                transformFlipHorizontal = !transformFlipHorizontal;
            else
                transformFlipVertical = !transformFlipVertical;
            RebuildTransformPreview();
            Invalidate();
        }

        private void ClearTransformState(bool restoreCursor = true)
        {
            transformSourcePixels?.Dispose();
            transformSourcePixels = null;
            transformSourceMask?.Dispose();
            transformSourceMask = null;
            transformPreview?.Dispose();
            transformPreview = null;
            transformPreviewMask?.Dispose();
            transformPreviewMask = null;
            transformHandle = null;
            transformMoving = false;
            transformWholeLayer = false;
            Capture = false;
            if (restoreCursor)
                RestoreToolCursor();
        }

        private void RebuildTransformPreview()
        {
            if (transformSourcePixels is null)
                return;
            Bitmap? preview = null;
            Bitmap? previewMask = null;
            try
            {
                preview = ResizeTransformBitmap(transformSourcePixels, transformBounds.Size,
                    transformFlipHorizontal, transformFlipVertical);
                if (transformSourceMask is not null)
                    previewMask = ResizeTransformBitmap(transformSourceMask, transformBounds.Size,
                        transformFlipHorizontal, transformFlipVertical);
                transformPreview?.Dispose();
                transformPreview = preview;
                preview = null;
                transformPreviewMask?.Dispose();
                transformPreviewMask = previewMask;
                previewMask = null;
            }
            finally
            {
                preview?.Dispose();
                previewMask?.Dispose();
            }
        }

        private static Bitmap ResizeTransformBitmap(
            Bitmap source, Size destinationSize, bool flipHorizontal, bool flipVertical)
        {
            using var oriented = new Bitmap(source);
            if (flipHorizontal && flipVertical)
                oriented.RotateFlip(RotateFlipType.RotateNoneFlipXY);
            else if (flipHorizontal)
                oriented.RotateFlip(RotateFlipType.RotateNoneFlipX);
            else if (flipVertical)
                oriented.RotateFlip(RotateFlipType.RotateNoneFlipY);

            var result = new Bitmap(destinationSize.Width, destinationSize.Height, PixelFormat.Format32bppArgb);
            try
            {
                using Graphics graphics = Graphics.FromImage(result);
                graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
                graphics.PixelOffsetMode = PixelOffsetMode.Half;
                graphics.DrawImage(oriented, new Rectangle(Point.Empty, destinationSize),
                    new Rectangle(0, 0, oriented.Width, oriented.Height), GraphicsUnit.Pixel);
                return result;
            }
            catch
            {
                result.Dispose();
                throw;
            }
        }

        private RectangleF GetCanvasResizeScreenBounds(Rectangle documentBounds, RectangleF canvasBounds)
        {
            float scale = canvasBounds.Width / Project.Width;
            return new RectangleF(
                canvasBounds.Left + documentBounds.X * scale,
                canvasBounds.Top + documentBounds.Y * scale,
                documentBounds.Width * scale,
                documentBounds.Height * scale);
        }

        private PointF[] GetCanvasResizeHandlePoints(Rectangle documentBounds)
        {
            RectangleF bounds = GetCanvasResizeScreenBounds(documentBounds, CanvasBounds());
            float middleX = (bounds.Left + bounds.Right) / 2;
            float middleY = (bounds.Top + bounds.Bottom) / 2;
            return
            [
                new(bounds.Left, bounds.Top), new(middleX, bounds.Top), new(bounds.Right, bounds.Top),
                new(bounds.Right, middleY), new(bounds.Right, bounds.Bottom), new(middleX, bounds.Bottom),
                new(bounds.Left, bounds.Bottom), new(bounds.Left, middleY)
            ];
        }

        private CanvasResizeHandle? GetCanvasResizeHandleAt(Point location)
        {
            Rectangle bounds = canvasResizePreviewActive
                ? canvasResizePreviewBounds
                : new Rectangle(0, 0, Project.Width, Project.Height);
            PointF[] handles = GetCanvasResizeHandlePoints(bounds);
            for (int index = 0; index < handles.Length; index++)
            {
                float dx = location.X - handles[index].X;
                float dy = location.Y - handles[index].Y;
                if (dx * dx + dy * dy <= 144)
                    return (CanvasResizeHandle)index;
            }
            return null;
        }

        private void UpdateCanvasResizeCursor(Point location)
        {
            Cursor = GetCanvasResizeHandleAt(location) switch
            {
                CanvasResizeHandle.TopLeft or CanvasResizeHandle.BottomRight => Cursors.SizeNWSE,
                CanvasResizeHandle.TopRight or CanvasResizeHandle.BottomLeft => Cursors.SizeNESW,
                CanvasResizeHandle.Top or CanvasResizeHandle.Bottom => Cursors.SizeNS,
                CanvasResizeHandle.Left or CanvasResizeHandle.Right => Cursors.SizeWE,
                _ => Cursors.Cross
            };
        }

        private bool BeginCanvasResize(Point location)
        {
            if (GetCanvasResizeHandleAt(location) is not CanvasResizeHandle handle)
                return false;
            canvasResizeHandle = handle;
            canvasResizeStartBounds = canvasResizePreviewActive
                ? canvasResizePreviewBounds
                : new Rectangle(0, 0, Project.Width, Project.Height);
            canvasResizePreviewBounds = canvasResizeStartBounds;
            canvasResizePreviewActive = true;
            Capture = true;
            UpdateCanvasResizePreview(location);
            return true;
        }

        private void UpdateCanvasResizePreview(Point location)
        {
            if (canvasResizeHandle is not CanvasResizeHandle handle)
                return;
            Rectangle start = canvasResizeStartBounds;
            Point point = GetPixelPosition(location);
            int left = start.Left;
            int top = start.Top;
            int right = start.Right;
            int bottom = start.Bottom;
            switch (handle)
            {
                case CanvasResizeHandle.TopLeft:
                    left = Math.Clamp(point.X, right - PixelProject.MaximumCanvasDimension, right - 1);
                    top = Math.Clamp(point.Y, bottom - PixelProject.MaximumCanvasDimension, bottom - 1);
                    break;
                case CanvasResizeHandle.Top:
                    top = Math.Clamp(point.Y, bottom - PixelProject.MaximumCanvasDimension, bottom - 1);
                    break;
                case CanvasResizeHandle.TopRight:
                    right = Math.Clamp(point.X, left + 1, left + PixelProject.MaximumCanvasDimension);
                    top = Math.Clamp(point.Y, bottom - PixelProject.MaximumCanvasDimension, bottom - 1);
                    break;
                case CanvasResizeHandle.Right:
                    right = Math.Clamp(point.X, left + 1, left + PixelProject.MaximumCanvasDimension);
                    break;
                case CanvasResizeHandle.BottomRight:
                    right = Math.Clamp(point.X, left + 1, left + PixelProject.MaximumCanvasDimension);
                    bottom = Math.Clamp(point.Y, top + 1, top + PixelProject.MaximumCanvasDimension);
                    break;
                case CanvasResizeHandle.Bottom:
                    bottom = Math.Clamp(point.Y, top + 1, top + PixelProject.MaximumCanvasDimension);
                    break;
                case CanvasResizeHandle.BottomLeft:
                    left = Math.Clamp(point.X, right - PixelProject.MaximumCanvasDimension, right - 1);
                    bottom = Math.Clamp(point.Y, top + 1, top + PixelProject.MaximumCanvasDimension);
                    break;
                case CanvasResizeHandle.Left:
                    left = Math.Clamp(point.X, right - PixelProject.MaximumCanvasDimension, right - 1);
                    break;
            }
            canvasResizePreviewBounds = Rectangle.FromLTRB(left, top, right, bottom);
            Invalidate();
        }

        internal void CancelCanvasResize()
        {
            if (!canvasResizePreviewActive)
                return;
            canvasResizeHandle = null;
            canvasResizePreviewActive = false;
            Capture = false;
            Invalidate();
            RestoreToolCursor();
        }

        internal void CommitCanvasResize()
        {
            if (!canvasResizePreviewActive)
                return;
            Rectangle target = canvasResizePreviewBounds;
            RectangleF previousCanvasBounds = CanvasBounds();
            float scale = previousCanvasBounds.Width / Project.Width;
            canvasResizeHandle = null;
            canvasResizePreviewActive = false;
            Capture = false;
            if (target == new Rectangle(0, 0, Project.Width, Project.Height))
            {
                Invalidate();
                RestoreToolCursor();
                return;
            }

            try
            {
                Project.ResizeCanvas(target);
                if (!fit)
                    origin = new PointF(previousCanvasBounds.Left + target.X * scale,
                        previousCanvasBounds.Top + target.Y * scale);
                ClearSelection();
                Invalidate();
                ViewChanged?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception exception) when (exception is ArgumentException or
                InvalidOperationException or ExternalException or OutOfMemoryException)
            {
                MessageBox.Show(this, $"Could not resize the canvas:\n{exception.Message}",
                    "Crop / Extend", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            RestoreToolCursor();
        }

        private void DrawCanvasResizeOverlay(Graphics graphics, RectangleF canvasBounds)
        {
            if (!IsCropExtend || IsTransforming)
                return;

            Rectangle original = new(0, 0, Project.Width, Project.Height);
            Rectangle target = canvasResizePreviewActive ? canvasResizePreviewBounds : original;
            RectangleF originalScreen = canvasBounds;
            RectangleF targetScreen = GetCanvasResizeScreenBounds(target, canvasBounds);
            if (target != original)
            {
                GraphicsState state = graphics.Save();
                using (var removed = new Region(originalScreen))
                using (var shade = new SolidBrush(Color.FromArgb(145, 12, 14, 22)))
                {
                    removed.Exclude(targetScreen);
                    graphics.SetClip(removed, CombineMode.Replace);
                    graphics.FillRectangle(shade, ClientRectangle);
                }
                graphics.Restore(state);

                state = graphics.Save();
                using (var added = new Region(targetScreen))
                using (var tint = new SolidBrush(Color.FromArgb(48, 40, 205, 220)))
                {
                    added.Exclude(originalScreen);
                    graphics.SetClip(added, CombineMode.Replace);
                    DrawCheckerboard(graphics, targetScreen, targetScreen.Width / target.Width);
                    graphics.FillRectangle(tint, targetScreen);
                }
                graphics.Restore(state);
            }

            using var originalPen = new Pen(Color.FromArgb(235, 244, 173, 66), 1.5f)
            {
                DashStyle = DashStyle.Dot
            };
            using var boundaryPen = new Pen(Color.FromArgb(255, 62, 226, 232), 2)
            {
                DashStyle = canvasResizePreviewActive ? DashStyle.Dash : DashStyle.Solid
            };
            if (target != original)
                graphics.DrawRectangle(originalPen, originalScreen.X, originalScreen.Y,
                    originalScreen.Width, originalScreen.Height);
            graphics.DrawRectangle(boundaryPen, targetScreen.X, targetScreen.Y,
                targetScreen.Width, targetScreen.Height);

            using var handleFill = new SolidBrush(Color.FromArgb(24, 178, 191, 205));
            using var handleOutline = new Pen(Color.FromArgb(255, 62, 226, 232), 2);
            foreach (PointF point in GetCanvasResizeHandlePoints(target))
            {
                var grip = new RectangleF(point.X - 6, point.Y - 6, 12, 12);
                graphics.FillEllipse(handleFill, grip);
                graphics.DrawEllipse(handleOutline, grip);
            }

            string label = !canvasResizePreviewActive
                ? "Crop / Extend - drag an edge or corner"
                : $"New canvas: {target.Width} x {target.Height} px - Enter accepts, Esc cancels";
            SizeF textSize = graphics.MeasureString(label, Font);
            float labelX = Math.Clamp(targetScreen.Left + 6, 4,
                Math.Max(4, ClientSize.Width - textSize.Width - 12));
            float labelY = Math.Clamp(targetScreen.Top + 6, 4,
                Math.Max(4, ClientSize.Height - textSize.Height - 10));
            var labelBounds = new RectangleF(labelX, labelY, textSize.Width + 10, textSize.Height + 4);
            using var labelBackground = new SolidBrush(Color.FromArgb(225, 28, 35, 48));
            using var labelOutline = new Pen(Color.FromArgb(220, 62, 226, 232), 1);
            using var labelText = new SolidBrush(Color.FromArgb(240, 240, 245));
            graphics.FillRectangle(labelBackground, labelBounds);
            graphics.DrawRectangle(labelOutline, labelBounds.X, labelBounds.Y,
                labelBounds.Width, labelBounds.Height);
            graphics.DrawString(label, Font, labelText, labelBounds.X + 5, labelBounds.Y + 2);
        }

        private Point GetTransformHandlePoint(Point location)
        {
            RectangleF bounds = CanvasBounds();
            float scale = bounds.Width / Project.Width;
            int x = Math.Clamp((int)Math.Floor((location.X - bounds.Left) / scale), 0, Project.Width);
            int y = Math.Clamp((int)Math.Floor((location.Y - bounds.Top) / scale), 0, Project.Height);
            return new Point(x, y);
        }

        private PointF[] GetTransformHandlePoints()
        {
            RectangleF canvas = CanvasBounds();
            float scale = canvas.Width / Project.Width;
            float left = canvas.Left + transformBounds.Left * scale;
            float top = canvas.Top + transformBounds.Top * scale;
            float right = canvas.Left + transformBounds.Right * scale;
            float bottom = canvas.Top + transformBounds.Bottom * scale;
            float middleX = (left + right) / 2;
            float middleY = (top + bottom) / 2;
            return
            [
                new(left, top), new(middleX, top), new(right, top), new(right, middleY),
                new(right, bottom), new(middleX, bottom), new(left, bottom), new(left, middleY)
            ];
        }

        private TransformHandle? GetTransformHandleAt(Point location)
        {
            PointF[] handles = GetTransformHandlePoints();
            for (int i = 0; i < handles.Length; i++)
            {
                float dx = location.X - handles[i].X;
                float dy = location.Y - handles[i].Y;
                if (dx * dx + dy * dy <= 64)
                    return (TransformHandle)i;
            }
            return null;
        }

        private void UpdateTransformCursor(Point location)
        {
            Cursor = GetTransformHandleAt(location) switch
            {
                TransformHandle.TopLeft or TransformHandle.BottomRight => Cursors.SizeNWSE,
                TransformHandle.TopRight or TransformHandle.BottomLeft => Cursors.SizeNESW,
                TransformHandle.Top or TransformHandle.Bottom => Cursors.SizeNS,
                TransformHandle.Left or TransformHandle.Right => Cursors.SizeWE,
                _ when IsInsideTransformBounds(location) => Cursors.SizeAll,
                _ => Cursors.Default
            };
        }

        private bool IsInsideTransformBounds(Point location)
        {
            RectangleF canvas = CanvasBounds();
            float scale = canvas.Width / Project.Width;
            var bounds = new RectangleF(
                canvas.Left + transformBounds.Left * scale,
                canvas.Top + transformBounds.Top * scale,
                transformBounds.Width * scale,
                transformBounds.Height * scale);
            return bounds.Contains(location);
        }

        private void UpdateTransformBounds(Point point)
        {
            Rectangle start = transformDragBounds;
            int left = start.Left;
            int top = start.Top;
            int right = start.Right;
            int bottom = start.Bottom;
            switch (transformHandle)
            {
                case TransformHandle.TopLeft:
                    left = Math.Clamp(point.X, 0, right - 1);
                    top = Math.Clamp(point.Y, 0, bottom - 1);
                    break;
                case TransformHandle.Top:
                    top = Math.Clamp(point.Y, 0, bottom - 1);
                    break;
                case TransformHandle.TopRight:
                    right = Math.Clamp(point.X, left + 1, Project.Width);
                    top = Math.Clamp(point.Y, 0, bottom - 1);
                    break;
                case TransformHandle.Right:
                    right = Math.Clamp(point.X, left + 1, Project.Width);
                    break;
                case TransformHandle.BottomRight:
                    right = Math.Clamp(point.X, left + 1, Project.Width);
                    bottom = Math.Clamp(point.Y, top + 1, Project.Height);
                    break;
                case TransformHandle.Bottom:
                    bottom = Math.Clamp(point.Y, top + 1, Project.Height);
                    break;
                case TransformHandle.BottomLeft:
                    left = Math.Clamp(point.X, 0, right - 1);
                    bottom = Math.Clamp(point.Y, top + 1, Project.Height);
                    break;
                case TransformHandle.Left:
                    left = Math.Clamp(point.X, 0, right - 1);
                    break;
                default:
                    return;
            }
            transformBounds = Rectangle.FromLTRB(left, top, right, bottom);
            RebuildTransformPreview();
            Invalidate();
        }

        private void UpdateTransformPosition(Point point)
        {
            long x = (long)transformDragBounds.X + point.X - transformMoveStart.X;
            long y = (long)transformDragBounds.Y + point.Y - transformMoveStart.Y;
            int left = (int)Math.Clamp(x, 0, Project.Width - transformDragBounds.Width);
            int top = (int)Math.Clamp(y, 0, Project.Height - transformDragBounds.Height);
            transformBounds = new Rectangle(left, top, transformDragBounds.Width, transformDragBounds.Height);
            RebuildTransformPreview();
            Invalidate();
        }

        private void ShowTransformContextMenu(Point location)
        {
            transformContextMenu.Show(this, location);
        }

        private void DrawTransformOverlay(Graphics graphics, RectangleF canvasBounds)
        {
            if (!IsTransforming || transformPreview is null)
                return;
            float scale = canvasBounds.Width / Project.Width;
            var destination = new RectangleF(
                canvasBounds.Left + transformBounds.X * scale,
                canvasBounds.Top + transformBounds.Y * scale,
                transformBounds.Width * scale,
                transformBounds.Height * scale);
            graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            using var attributes = new ImageAttributes();
            attributes.SetColorMatrix(new ColorMatrix { Matrix33 = Project.ActiveLayer.Opacity / 255f });
            graphics.DrawImage(transformPreview,
                [new PointF(destination.Left, destination.Top), new PointF(destination.Right, destination.Top),
                    new PointF(destination.Left, destination.Bottom)],
                new RectangleF(0, 0, transformPreview.Width, transformPreview.Height),
                GraphicsUnit.Pixel, attributes);

            using var darkPen = new Pen(Color.Black, 3);
            using var lightPen = new Pen(Color.White, 1);
            graphics.DrawRectangle(darkPen, destination.X, destination.Y, destination.Width, destination.Height);
            graphics.DrawRectangle(lightPen, destination.X, destination.Y, destination.Width, destination.Height);
            const float handleSize = 8;
            foreach (PointF point in GetTransformHandlePoints())
            {
                var handle = new RectangleF(point.X - handleSize / 2, point.Y - handleSize / 2,
                    handleSize, handleSize);
                graphics.FillRectangle(Brushes.White, handle);
                graphics.DrawRectangle(Pens.Black, handle.X, handle.Y, handle.Width, handle.Height);
            }
        }

        private GraphicsPath CreateTransformSourcePath(RectangleF bounds, float scale)
        {
            var path = new GraphicsPath();
            if (transformSourceMask is null)
            {
                path.AddRectangle(new RectangleF(
                    bounds.Left + transformSourceBounds.X * scale,
                    bounds.Top + transformSourceBounds.Y * scale,
                    transformSourceBounds.Width * scale,
                    transformSourceBounds.Height * scale));
                return path;
            }

            int[] maskPixels = ReadBitmapPixels(transformSourceMask);
            for (int y = 0; y < transformSourceMask.Height; y++)
            {
                int x = 0;
                while (x < transformSourceMask.Width)
                {
                    while (x < transformSourceMask.Width &&
                        (maskPixels[y * transformSourceMask.Width + x] >> 24) == 0) x++;
                    int runStart = x;
                    while (x < transformSourceMask.Width &&
                        (maskPixels[y * transformSourceMask.Width + x] >> 24) != 0) x++;
                    if (runStart == x) continue;
                    path.AddRectangle(new RectangleF(
                        bounds.Left + (transformSourceBounds.X + runStart) * scale,
                        bounds.Top + (transformSourceBounds.Y + y) * scale,
                        (x - runStart) * scale, scale));
                }
            }
            return path;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            RectangleF bounds = CanvasBounds();
            float scale = bounds.Width / Project.Width;
            if (!IsPlaybackPreview && ShowPixelGrid && scale >= 4)
            {
                int firstX = Math.Max(0, (int)Math.Ceiling((e.ClipRectangle.Left - bounds.Left) / scale));
                int lastX = Math.Min(Project.Width, (int)Math.Floor((e.ClipRectangle.Right - bounds.Left) / scale));
                int firstY = Math.Max(0, (int)Math.Ceiling((e.ClipRectangle.Top - bounds.Top) / scale));
                int lastY = Math.Min(Project.Height, (int)Math.Floor((e.ClipRectangle.Bottom - bounds.Top) / scale));
                using var pen = new Pen(Color.FromArgb(90, 0, 0, 0));
                for (int x = firstX; x <= lastX; x++)
                {
                    float position = bounds.Left + x * scale;
                    e.Graphics.DrawLine(pen, position, bounds.Top, position, bounds.Bottom);
                }
                for (int y = firstY; y <= lastY; y++)
                {
                    float position = bounds.Top + y * scale;
                    e.Graphics.DrawLine(pen, bounds.Left, position, bounds.Right, position);
                }
            }
            ProjectGridSettings grid = Project.GridSettings;
            if (!IsPlaybackPreview && grid.Mode == ProjectGridMode.Isometric &&
                (grid.Visible || grid.ShowSubdivisions) && scale > 0)
            {
                var documentClip = new RectangleF(
                    (e.ClipRectangle.Left - bounds.Left) / scale,
                    (e.ClipRectangle.Top - bounds.Top) / scale,
                    e.ClipRectangle.Width / scale,
                    e.ClipRectangle.Height / scale);
                documentClip = RectangleF.Intersect(documentClip, new RectangleF(0, 0, Project.Width, Project.Height));
                if (documentClip.Width > 0 && documentClip.Height > 0)
                {
                    Color color = Color.FromArgb(grid.ColorArgb);
                    if (grid.Visible && grid.HighlightOrigin)
                    {
                        PointF[] diamond = IsometricGrid.GetOriginDiamond(grid)
                            .Select(point => new PointF(bounds.Left + point.X * scale, bounds.Top + point.Y * scale)).ToArray();
                        using var highlight = new SolidBrush(Color.FromArgb(Math.Min(55, color.A / 3), color.R, color.G, color.B));
                        using var originPen = new Pen(Color.FromArgb(Math.Min(220, color.A + 40), color.R, color.G, color.B), 1.5f);
                        e.Graphics.FillPolygon(highlight, diamond);
                        e.Graphics.DrawPolygon(originPen, diamond);
                    }
                    using var majorPen = new Pen(color, 1);
                    using var minorPen = new Pen(Color.FromArgb(grid.SubdivisionColorArgb), 1);
                    foreach (GridLine line in IsometricGrid.GetLines(grid, documentClip, scale))
                    {
                        if (line.IsMajor ? !grid.Visible : !grid.ShowSubdivisions)
                            continue;
                        Pen pen = line.IsMajor ? majorPen : minorPen;
                        e.Graphics.DrawLine(pen,
                            bounds.Left + line.Start.X * scale, bounds.Top + line.Start.Y * scale,
                            bounds.Left + line.End.X * scale, bounds.Top + line.End.Y * scale);
                    }
                }
            }
            if (!IsPlaybackPreview && lineStart is Point start && scale > 0)
            {
                using var brush = new SolidBrush(Color.FromArgb(180, lineColor.R, lineColor.G, lineColor.B));
                if (previewShape is PixelShape shape)
                {
                    foreach (PixelSpan span in PixelShapes.GetSpans(shape, start, lineEnd, previewFilled))
                    {
                        e.Graphics.FillRectangle(brush, bounds.Left + span.X * scale, bounds.Top + span.Y * scale, span.Length * scale, scale);
                    }
                }
                else
                {
                    foreach (Point point in PixelProject.LinePixels(start, lineEnd))
                    {
                        e.Graphics.FillRectangle(brush, bounds.Left + point.X * scale, bounds.Top + point.Y * scale, scale, scale);
                    }
                }
            }
            if (!IsPlaybackPreview && !IsTransforming && !movingWholeLayer &&
                selection is Rectangle selected && scale > 0)
            {
                if (movingSelection) selected.Offset(moveOffset);
                if ((movingSelection || floatingSelection) && movingPreview is not null)
                {
                    var destination = new RectangleF(bounds.Left + selected.X * scale, bounds.Top + selected.Y * scale,
                        selected.Width * scale, selected.Height * scale);
                    e.Graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
                    e.Graphics.PixelOffsetMode = PixelOffsetMode.Half;
                    var matrix = new ColorMatrix { Matrix33 = Project.ActiveLayer.Opacity / 255f };
                    using var attributes = new ImageAttributes();
                    attributes.SetColorMatrix(matrix);
                    e.Graphics.DrawImage(movingPreview,
                        [new PointF(destination.Left, destination.Top), new PointF(destination.Right, destination.Top),
                            new PointF(destination.Left, destination.Bottom)],
                        new RectangleF(0, 0, movingPreview.Width, movingPreview.Height),
                        GraphicsUnit.Pixel, attributes);
                }
                DrawSelectionOutline(e.Graphics, selected, bounds, scale);
            }
            if (!IsPlaybackPreview && selectionStart is not null &&
                selectionOperation != SelectionOperation.Replace && selectionPreview is Rectangle preview &&
                scale > 0)
                DrawSelectionRectangleOutline(e.Graphics, preview, bounds, scale);
            if (!IsPlaybackPreview)
                DrawTransformOverlay(e.Graphics, bounds);
            if (!IsPlaybackPreview)
                DrawCanvasResizeOverlay(e.Graphics, bounds);
            if (brushCursorLocation is Point cursorLocation)
                DrawBrushCursor(e.Graphics, cursorLocation);
        }

        internal void SetSelection(Rectangle region)
        {
            if (!CommitFloatingSelection())
                return;
            selectionMask?.Dispose();
            selectionMask = null;
            selection = region;
            DiscardSelectionHistory();
            UpdateSelectionAnimation();
            Invalidate();
        }

        internal void BeginSelection(Point point, Keys modifiers)
        {
            if (!CommitFloatingSelection())
                return;
            selectionAtDragStart = selection;
            selectionSnapshotAtDragStart = CaptureSelectionSnapshot();
            selectionOperation = selection is null
                ? SelectionOperation.Replace
                : (modifiers & Keys.Alt) != 0
                    ? SelectionOperation.Subtract
                    : (modifiers & Keys.Shift) != 0
                        ? SelectionOperation.Add
                        : SelectionOperation.Replace;
            selectionMaskAtDragStart = selectionOperation != SelectionOperation.Replace && selectionMask is not null
                ? ReadBitmapPixels(selectionSnapshotAtDragStart.Mask!)
                : null;
            selectionPreview = null;
            selectionMoved = false;
            selectionStart = point;
            if (selectionOperation == SelectionOperation.Replace)
                ClearSelectionState();
            Capture = true;
            Invalidate();
        }

        internal void ClearSelection()
        {
            if (!CommitFloatingSelection())
                return;
            ClearSelectionState();
            DiscardSelectionHistory();
        }

        private void ClearSelectionState()
        {
            selectionMask?.Dispose();
            selectionMask = null;
            selection = null;
            UpdateSelectionAnimation();
            Invalidate();
        }

        private void ApplySelectionOperation(Rectangle originalSelection, int[]? originalMask, Rectangle operand)
        {
            var canvasBounds = new Rectangle(0, 0, Project.Width, Project.Height);
            Rectangle previousArea = Rectangle.Intersect(originalSelection, canvasBounds);
            Rectangle operandArea = Rectangle.Intersect(operand, canvasBounds);
            Rectangle resultBounds = selectionOperation == SelectionOperation.Add
                ? previousArea.IsEmpty ? operandArea
                    : operandArea.IsEmpty ? previousArea
                    : Rectangle.Union(previousArea, operandArea)
                : previousArea;
            if (resultBounds.IsEmpty)
            {
                ClearSelectionState();
                return;
            }

            var resultMask = new Bitmap(resultBounds.Width, resultBounds.Height, PixelFormat.Format32bppArgb);
            bool anySelected = false;
            bool allSelected = true;
            BitmapData data = resultMask.LockBits(new Rectangle(0, 0, resultMask.Width, resultMask.Height),
                ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                var row = new int[resultBounds.Width];
                for (int y = resultBounds.Top; y < resultBounds.Bottom; y++)
                {
                    for (int x = resultBounds.Left; x < resultBounds.Right; x++)
                    {
                        bool wasSelected = previousArea.Contains(x, y) &&
                            (originalMask is null ||
                                (originalMask[(y - originalSelection.Y) * originalSelection.Width +
                                    x - originalSelection.X] >> 24) != 0);
                        bool inOperand = operandArea.Contains(x, y);
                        bool isSelected = selectionOperation == SelectionOperation.Add
                            ? wasSelected || inOperand
                            : wasSelected && !inOperand;
                        row[x - resultBounds.Left] = isSelected ? Color.White.ToArgb() : 0;
                        anySelected |= isSelected;
                        allSelected &= isSelected;
                    }
                    Marshal.Copy(row, 0, IntPtr.Add(data.Scan0, (y - resultBounds.Top) * data.Stride), row.Length);
                }
            }
            finally
            {
                resultMask.UnlockBits(data);
            }

            if (!anySelected)
            {
                resultMask.Dispose();
                ClearSelectionState();
                return;
            }

            selectionMask?.Dispose();
            selection = resultBounds;
            selectionMask = allSelected ? null : resultMask;
            if (allSelected)
                resultMask.Dispose();
            UpdateSelectionAnimation();
            Invalidate();
        }

        internal void NudgeMove(Point offset)
        {
            if (offset == Point.Empty)
                return;
            FinishStrokePreservingFloatingSelection();
            if (selection is not Rectangle selected)
            {
                Project.MoveLayersContents(GetMovableLayers(activeLayerOnly: false), offset);
                return;
            }

            if (!floatingSelection)
            {
                if (Project.ActiveLayer.Locked)
                    throw new InvalidOperationException("Unlock the selected layer before moving pixels.");
                if (!Project.ActiveLayer.Visible)
                    throw new InvalidOperationException("Show the selected layer before moving pixels.");
                if (!StartFloatingSelection(selected))
                    return;
                selected = selection!.Value;
            }

            long x = (long)selected.X + offset.X;
            long y = (long)selected.Y + offset.Y;
            if (x < int.MinValue || x > int.MaxValue || y < int.MinValue || y > int.MaxValue)
                throw new InvalidOperationException("The selected pixels cannot be moved any farther.");
            var destination = new Rectangle((int)x, (int)y, selected.Width, selected.Height);
            selection = destination;
            UpdateSelectionAnimation();
            Invalidate();
        }

        internal Bitmap CopySelectedRegion()
        {
            if (selection is not Rectangle region)
                throw new InvalidOperationException("Select an area to copy.");
            if (floatingSelection && movingPreview is not null)
                return new Bitmap(movingPreview);
            return selectionMask is Bitmap mask
                ? Project.CopyMaskedRegion(region, mask)
                : Project.CopyRegionForMove(region);
        }

        protected override RectangleF CanvasBounds()
        {
            if (fit)
            {
                return base.CanvasBounds();
            }
            return new RectangleF(origin.X, origin.Y, Project.Width * zoom, Project.Height * zoom);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (Project is not null)
            {
                ViewChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        internal void FitCanvas()
        {
            FinishStrokePreservingFloatingSelection();
            fit = true;
            Invalidate();
            ViewChanged?.Invoke(this, EventArgs.Empty);
        }

        internal void SetActualSize() => SetZoom(1, new PointF(ClientSize.Width / 2f, ClientSize.Height / 2f));

        internal void ZoomAtCenter(float factor) =>
            SetZoom(Zoom * factor, new PointF(ClientSize.Width / 2f, ClientSize.Height / 2f));

        internal void SetZoomAtCenter(float value) =>
            SetZoom(value, new PointF(ClientSize.Width / 2f, ClientSize.Height / 2f));

        internal void ScrollTo(int value, bool horizontal)
        {
            RectangleF bounds = CanvasBounds();
            zoom = bounds.Width / Project.Width;
            origin = horizontal ? new PointF(-value, bounds.Top) : new PointF(bounds.Left, -value);
            fit = false;
            Invalidate();
            ViewChanged?.Invoke(this, EventArgs.Empty);
        }

        private void SetZoom(float value, PointF anchor)
        {
            RectangleF bounds = CanvasBounds();
            if (bounds.Width <= 0 || bounds.Height <= 0)
            {
                return;
            }
            float oldZoom = bounds.Width / Project.Width;
            float newZoom = Math.Clamp(value, 0.01f, 64f);
            origin = new PointF(
                anchor.X - (anchor.X - bounds.Left) * newZoom / oldZoom,
                anchor.Y - (anchor.Y - bounds.Top) * newZoom / oldZoom);
            zoom = newZoom;
            fit = false;
            Invalidate();
            ViewChanged?.Invoke(this, EventArgs.Empty);
        }

        private void ZoomAtPointer(Point location, Keys modifiers)
        {
            FinishStrokePreservingFloatingSelection();
            bool zoomOut = (modifiers & Keys.Alt) != 0;
            SetZoom(Zoom * (zoomOut ? 1 / 1.25f : 1.25f), location);
        }

        private void BeginRightErase(Point location)
        {
            FinishStrokePreservingFloatingSelection();
            if (floatingSelection && !CommitFloatingSelection())
                return;
            if (!Project.ActiveLayer.Visible)
            {
                MessageBox.Show(this, "Show the selected layer before erasing.", "Layer Hidden",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (Project.ActiveLayer.Locked)
            {
                MessageBox.Show(this, "Unlock the selected layer before erasing.", "Layer Locked",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (!TryGetPixel(location, out Point point))
                return;

            point = SnapPoint(point);
            Project.BeginStroke(Color.FromArgb(0, 0, 0, 0));
            rightErasing = true;
            drawing = true;
            Capture = true;
            previous = point;
            Project.DrawLine(point, point, brushSize, selection, selectionMask);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (e.Delta != 0)
            {
                FinishStrokePreservingFloatingSelection();
                SetZoom(Zoom * (float)Math.Pow(1.25, e.Delta / 120.0), e.Location);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            brushCursorLocation = e.Location;
            Invalidate();
            base.OnMouseDown(e);
            Focus();
            if (IsTransforming)
            {
                if (IsCropExtend && e.Button == MouseButtons.Left)
                {
                    MessageBox.Show(this, "Commit or cancel the current transform before resizing the canvas.",
                        "Crop / Extend", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                if (e.Button == MouseButtons.Right)
                    ShowTransformContextMenu(e.Location);
                else if (e.Button == MouseButtons.Left &&
                    GetTransformHandleAt(e.Location) is TransformHandle handle)
                {
                    transformHandle = handle;
                    transformDragBounds = transformBounds;
                    Capture = true;
                }
                else if (e.Button == MouseButtons.Left && IsInsideTransformBounds(e.Location))
                {
                    transformMoving = true;
                    transformMoveStart = GetTransformHandlePoint(e.Location);
                    transformDragBounds = transformBounds;
                    Capture = true;
                }
                return;
            }
            if (IsPickingOrigin && e.Button == MouseButtons.Left && TryGetPixel(e.Location, out Point originPoint))
            {
                ProjectGridSettings settings = Project.GridSettings;
                Project.SetGridSettings(settings with { Origin = originPoint, Mode = ProjectGridMode.Isometric });
                IsPickingOrigin = false;
                RestoreToolCursor();
                return;
            }
            if (e.Button == MouseButtons.Right)
            {
                if (!IsCropExtend)
                    BeginRightErase(e.Location);
                return;
            }
            if (e.Button == MouseButtons.Middle || (e.Button == MouseButtons.Left && (SpaceDown || IsHand)))
            {
                FinishStrokePreservingFloatingSelection();
                RectangleF bounds = CanvasBounds();
                zoom = bounds.Width / Project.Width;
                origin = bounds.Location;
                fit = false;
                panning = true;
                panStart = e.Location;
                Capture = true;
                Cursor = Cursors.Hand;
                return;
            }
            if (IsZoom && e.Button == MouseButtons.Left)
            {
                ZoomAtPointer(e.Location, ModifierKeys);
                return;
            }
            if (IsCropExtend)
            {
                if (e.Button == MouseButtons.Left)
                {
                    FinishStroke();
                    BeginCanvasResize(e.Location);
                }
                return;
            }
            if (e.Button != MouseButtons.Left)
            {
                return;
            }
            if (IsSelect)
            {
                BeginSelection(GetClampedPixel(e.Location), ModifierKeys);
                return;
            }
            bool wholeLayer = IsMove && selection is null;
            bool selectedMove = IsMove && selection is not null;
            Point point;
            if (wholeLayer || selectedMove)
                point = GetPixelPosition(e.Location);
            else if (!TryGetPixel(e.Location, out point))
            {
                return;
            }
            if (IsEyedropper)
            {
                using Bitmap composite = Project.CreateComposite();
                Color sampledColor = composite.GetPixel(point.X, point.Y);
                if (sampledColor.A != 0)
                    ColorSampled?.Invoke(sampledColor);
                return;
            }
            if (IsMove)
            {
                Keys modifiers = ModifierKeys;
                if (floatingSelection && (modifiers & Keys.Control) != 0 &&
                    !CommitFloatingSelection())
                    return;
                AutoSelectLayerAt(point, modifiers);
                BeginMove(point, (modifiers & Keys.Alt) != 0);
                return;
            }
            if (floatingSelection && !CommitFloatingSelection())
                return;
            if (!Project.ActiveLayer.Visible)
            {
                MessageBox.Show(this, "Show the selected layer before drawing.", "Layer Hidden",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (IsLine || IsRectangle || IsEllipse)
            {
                point = SnapPoint(point);
                lineStart = point;
                lineEnd = point;
                lineColor = DrawingColor;
                previewShape = IsRectangle ? PixelShape.Rectangle : IsEllipse ? PixelShape.Ellipse : null;
                previewFilled = ShapeFilled;
                Capture = true;
                Invalidate();
                return;
            }
            if (IsFill)
            {
                Project.FloodFill(point, DrawingColor);
                return;
            }
            if (Project.ActiveLayer.Locked)
            {
                MessageBox.Show(this, "Unlock the selected layer before drawing.", "Layer Locked",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            point = SnapPoint(point);
            if (IsPencil && TryDrawShiftLine(point, ModifierKeys)) return;
            if (IsSmudge)
                Project.BeginSmudgeStroke(point);
            else
                Project.BeginStroke(IsEraser ? Color.FromArgb(0, 0, 0, 0) : DrawingColor);
            drawing = true;
            Capture = true;
            previous = point;
            pencilStrokeStart = IsPencil ? point : null;
            if (IsPencil) lastPencilPoint = point;
            if (IsSmudge)
                Project.SmudgeLine(point, point, brushSize, selection, selectionMask);
            else
                Project.DrawLine(point, point, brushSize, selection, selectionMask);
        }

        internal void BeginMove(Point point, bool altDrag)
        {
            bool wholeLayer = selection is null;
            Rectangle selected = selection ?? new Rectangle(0, 0, Project.Width, Project.Height);
            if (!wholeLayer && !selected.Contains(point))
            {
                MessageBox.Show(this, "Select an area, then drag inside it to move pixels.", "Move",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            PixelLayer[] layersToMove = wholeLayer ? GetMovableLayers(altDrag) : [];
            if (wholeLayer && layersToMove.Length == 0)
            {
                string message = Project.ActiveLayer.Locked
                    ? "Unlock the selected layer before moving it."
                    : Project.ActiveLayer.Visible
                        ? "Select at least one visible, unlocked layer to move."
                        : "Show the selected layer before moving it.";
                MessageBox.Show(this, message, "Move", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (!wholeLayer && Project.ActiveLayer.Locked)
            {
                MessageBox.Show(this, "Unlock the selected layer before moving pixels.", "Move",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (!wholeLayer && !Project.ActiveLayer.Visible)
            {
                MessageBox.Show(this, "Show the selected layer before moving pixels.", "Move",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (wholeLayer && altDrag && Project.Layers.Count >= PixelProject.MaximumLayers)
            {
                MessageBox.Show(this, $"A project can have at most {PixelProject.MaximumLayers} layers.",
                    "Move", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (!wholeLayer)
            {
                if (floatingSelection && altDrag && !CommitFloatingSelection())
                    return;
                ClearMovingLayerPreviews();
                if (floatingSelection)
                {
                    if (movingPreview is null)
                        throw new InvalidOperationException("The floating selection preview is missing.");
                }
                else if (altDrag)
                {
                    if (!CreateMovePreview(selected))
                        return;
                }
                else if (!StartFloatingSelection(selected))
                {
                    return;
                }
            }
            else
            {
                movingPreview?.Dispose();
                movingPreview = null;
                ClearMovingLayerPreviews();
                movingLayers = layersToMove;
                movingLayerPreviews = [];
                try
                {
                    foreach (PixelLayer layer in movingLayers)
                        movingLayerPreviews.Add(layer, Project.CopyRegionForMove(layer, selected));
                }
                catch
                {
                    ClearMovingLayerPreviews();
                    throw;
                }
            }
            movingWholeLayer = wholeLayer;
            duplicateWholeLayerOnMove = wholeLayer && altDrag;
            duplicateWholeLayerUndo = false;
            duplicateSelectionOnMove = !wholeLayer && altDrag;
            if (wholeLayer) selection = selected;
            UpdateSelectionAnimation();
            movingSelection = true;
            moveStart = point;
            moveOffset = Point.Empty;
            Capture = true;
        }

        private bool StartFloatingSelection(Rectangle selected)
        {
            if (!CreateMovePreview(selected))
                return false;
            floatingSelectionOrigin = selection;
            floatingSelection = true;
            return true;
        }

        private bool CreateMovePreview(Rectangle selected)
        {
            if (selectionMask is Bitmap mask)
            {
                movingPreview = Project.CopyMaskedRegion(selected, mask);
                return true;
            }

            Bitmap? preview = Project.CopyOpaqueRegion(selected, out Rectangle contentBounds);
            if (preview is null)
            {
                selection = null;
                UpdateSelectionAnimation();
                Invalidate();
                return false;
            }
            try
            {
                selectionMask = CreateSelectionMask(preview);
            }
            catch
            {
                preview.Dispose();
                throw;
            }
            selected = contentBounds;
            selection = contentBounds;
            UpdateSelectionAnimation();
            movingPreview = preview;
            return true;
        }

        private bool CommitFloatingSelection()
        {
            if (!floatingSelection)
                return true;
            if (floatingSelectionOrigin is not Rectangle source || selection is not Rectangle destination)
                throw new InvalidOperationException("The floating selection has no valid source or destination.");

            try
            {
                Project.MoveRegion(source, destination.Location, selectionMask);
            }
            catch (InvalidOperationException exception)
            {
                MessageBox.Show(this, exception.Message, "Move",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }

            floatingSelection = false;
            floatingSelectionOrigin = null;
            movingPreview?.Dispose();
            movingPreview = null;
            UpdateSelectionAnimation();
            Invalidate();
            return true;
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button == MouseButtons.Left && IsCropExtend && canvasResizePreviewActive)
                CommitCanvasResize();
            else if (IsTransforming && e.Button == MouseButtons.Left &&
                (GetTransformHandleAt(e.Location) is not null || IsInsideTransformBounds(e.Location)))
                CommitTransform();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (brushCursorLocation != e.Location)
            {
                brushCursorLocation = e.Location;
                Invalidate();
            }
            base.OnMouseMove(e);
            if (transformHandle is not null)
            {
                UpdateTransformBounds(GetTransformHandlePoint(e.Location));
                return;
            }
            if (transformMoving)
            {
                UpdateTransformPosition(GetTransformHandlePoint(e.Location));
                return;
            }
            if (IsTransforming)
            {
                UpdateTransformCursor(e.Location);
                return;
            }
            if (canvasResizeHandle is not null)
            {
                UpdateCanvasResizePreview(e.Location);
                return;
            }
            if (panning)
            {
                origin = new PointF(origin.X + e.X - panStart.X, origin.Y + e.Y - panStart.Y);
                panStart = e.Location;
                Invalidate();
                ViewChanged?.Invoke(this, EventArgs.Empty);
                return;
            }
            if (rightErasing)
            {
                if (TryGetPixel(e.Location, out Point erasePoint))
                {
                    erasePoint = SnapPoint(erasePoint);
                    Project.DrawLine(previous ?? erasePoint, erasePoint, brushSize, selection, selectionMask);
                    previous = erasePoint;
                }
                else
                {
                    previous = null;
                }
                return;
            }
            if (selectionStart is Point selectionAnchor)
            {
                Point end = GetClampedPixel(e.Location);
                if (end != selectionAnchor)
                {
                    selectionMoved = true;
                    selectionPreview = Rectangle.FromLTRB(Math.Min(selectionAnchor.X, end.X), Math.Min(selectionAnchor.Y, end.Y),
                        Math.Max(selectionAnchor.X, end.X) + 1, Math.Max(selectionAnchor.Y, end.Y) + 1);
                    if (selectionOperation == SelectionOperation.Replace)
                        selection = selectionPreview;
                    UpdateSelectionAnimation();
                }
                Invalidate();
                return;
            }
            if (movingSelection && selection is Rectangle selected)
            {
                Point end = GetPixelPosition(e.Location);
                Point offset = new(end.X - moveStart.X, end.Y - moveStart.Y);
                if (duplicateWholeLayerOnMove && offset != Point.Empty)
                {
                    PixelLayer sourceLayer = Project.ActiveLayer;
                    Project.DuplicateLayer();
                    PixelLayer duplicate = Project.ActiveLayer;
                    if (movingLayerPreviews is not null &&
                        movingLayerPreviews.Remove(sourceLayer, out Bitmap? preview))
                        movingLayerPreviews.Add(duplicate, preview);
                    movingLayers = [duplicate];
                    duplicateWholeLayerUndo = true;
                    duplicateWholeLayerOnMove = false;
                }
                moveOffset = offset;
                Invalidate();
                return;
            }
            if (lineStart is not null)
            {
                lineEnd = SnapPoint(GetClampedPixel(e.Location));
                Invalidate();
                return;
            }
            if (IsCropExtend && !drawing)
            {
                UpdateCanvasResizeCursor(e.Location);
                return;
            }
            if (!drawing)
            {
                return;
            }
            if (TryGetPixel(e.Location, out Point point))
            {
                point = SnapPoint(point);
                if (IsPencil && (ModifierKeys & Keys.Shift) != 0 && pencilStrokeStart is Point start)
                    point = ConstrainPencilPoint(start, point);
                if (IsSmudge)
                    Project.SmudgeLine(previous ?? point, point, brushSize, selection, selectionMask);
                else
                    Project.DrawLine(previous ?? point, point, brushSize, selection, selectionMask);
                previous = point;
                if (IsPencil) lastPencilPoint = point;
            }
            else
            {
                previous = null;
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            brushCursorLocation = e.Location;
            Invalidate();
            base.OnMouseUp(e);
            if (canvasResizeHandle is not null && e.Button == MouseButtons.Left)
            {
                UpdateCanvasResizePreview(e.Location);
                canvasResizeHandle = null;
                canvasResizePreviewActive = true;
                Capture = false;
                Invalidate();
                RestoreToolCursor();
                return;
            }
            if (transformHandle is not null && e.Button == MouseButtons.Left)
            {
                UpdateTransformBounds(GetTransformHandlePoint(e.Location));
                transformHandle = null;
                Capture = false;
                return;
            }
            if (transformMoving && e.Button == MouseButtons.Left)
            {
                UpdateTransformPosition(GetTransformHandlePoint(e.Location));
                transformMoving = false;
                Capture = false;
                return;
            }
            if (IsTransforming)
                return;
            if (e.Button == MouseButtons.Right && rightErasing)
            {
                rightErasing = false;
                FinishStroke();
                return;
            }
            if (panning && (e.Button == MouseButtons.Left || e.Button == MouseButtons.Middle))
            {
                panning = false;
                Capture = false;
                RestoreToolCursor();
            }
            else if (e.Button == MouseButtons.Left)
            {
                if (selectionStart is not null || movingSelection) OnMouseMove(e);
                if (lineStart is not null) lineEnd = SnapPoint(GetClampedPixel(e.Location));
                FinishStroke();
            }
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            brushCursorLocation = PointToClient(Cursor.Position);
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            brushCursorLocation = null;
            Invalidate();
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (drawing && !Capture)
            {
                FinishStroke();
            }
            if (lineStart is not null && !Capture)
            {
                FinishStroke();
            }
            if ((selectionStart is not null || movingSelection) && !Capture)
                FinishStroke();
            if (transformHandle is not null && !Capture)
                transformHandle = null;
            if (canvasResizeHandle is not null && !Capture)
            {
                canvasResizeHandle = null;
                canvasResizePreviewActive = true;
                Invalidate();
                RestoreToolCursor();
            }
            if (panning && !Capture)
            {
                panning = false;
                RestoreToolCursor();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Cursor = Cursors.Default;
                FinishStroke();
                Project.EditCommitted -= ProjectEditCommitted;
                selectionMarchTimer.Stop();
                selectionMarchTimer.Dispose();
                selectionSnapshotAtDragStart?.Dispose();
                selectionSnapshotAtDragStart = null;
                while (selectionUndo.TryPop(out SelectionHistoryEntry? undoEntry))
                    undoEntry.Dispose();
                while (selectionRedo.TryPop(out SelectionHistoryEntry? redoEntry))
                    redoEntry.Dispose();
                selectionMask?.Dispose();
                selectionMask = null;
                SetLayerEffectPreview(null, null);
                movingPreview?.Dispose();
                movingPreview = null;
                ClearTransformState(restoreCursor: false);
                transformContextMenu.Dispose();
                ClearMovingLayerPreviews();
            }
            base.Dispose(disposing);
        }

        public void FinishStroke() => FinishStrokeCore(commitFloatingSelection: true);

        internal void FinishStrokePreservingFloatingSelection() =>
            FinishStrokeCore(commitFloatingSelection: false);

        private void FinishStrokeCore(bool commitFloatingSelection)
        {
            if (selectionStart is not null)
            {
                selectionStart = null;
                SelectionSnapshot? before = selectionSnapshotAtDragStart;
                selectionSnapshotAtDragStart = null;
                try
                {
                    if (!selectionMoved)
                    {
                        if (selectionOperation == SelectionOperation.Replace)
                            ClearSelectionState();
                    }
                    else if (selectionOperation != SelectionOperation.Replace &&
                        selectionAtDragStart is Rectangle originalSelection &&
                        selectionPreview is Rectangle operand)
                    {
                        ApplySelectionOperation(originalSelection, selectionMaskAtDragStart, operand);
                    }

                    if (before is not null)
                    {
                        SelectionSnapshot committedBefore = before;
                        before = null;
                        RecordSelectionChange(committedBefore,
                            selectionOperation != SelectionOperation.Replace);
                    }
                }
                finally
                {
                    before?.Dispose();
                    selectionMoved = false;
                    selectionAtDragStart = null;
                    selectionMaskAtDragStart = null;
                    selectionPreview = null;
                    selectionOperation = SelectionOperation.Replace;
                    UpdateSelectionAnimation();
                    Capture = false;
                    Invalidate();
                }
                return;
            }
            if (movingSelection && selection is Rectangle selected)
            {
                bool moveWholeLayer = movingWholeLayer;
                bool duplicateSelection = duplicateSelectionOnMove;
                PixelLayer[] layersToMove = movingLayers;
                movingSelection = false;
                Capture = false;
                Point destination = new(selected.X + moveOffset.X, selected.Y + moveOffset.Y);
                if (!moveWholeLayer && !duplicateSelection && floatingSelection)
                {
                    selection = new Rectangle(destination, selected.Size);
                    moveOffset = Point.Empty;
                    UpdateSelectionAnimation();
                    Invalidate();
                    return;
                }
                try
                {
                    if (moveWholeLayer)
                    {
                        Project.MoveLayersContents(layersToMove, moveOffset);
                        if (duplicateWholeLayerUndo && layersToMove.Length == 1)
                            Project.CombineLastLayerDuplicateMove(layersToMove[0]);
                    }
                    else if (duplicateSelection)
                        Project.CopyRegionToSameLayer(selected, destination, selectionMask);
                    else Project.MoveRegion(selected, destination, selectionMask);
                }
                catch (InvalidOperationException exception)
                {
                    MessageBox.Show(this, exception.Message, "Move", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                finally
                {
                    movingWholeLayer = false;
                    duplicateWholeLayerOnMove = false;
                    duplicateWholeLayerUndo = false;
                    duplicateSelectionOnMove = false;
                    movingPreview?.Dispose();
                    movingPreview = null;
                    ClearMovingLayerPreviews();
                }
                selection = moveWholeLayer ? null : new Rectangle(destination, selected.Size);
                UpdateSelectionAnimation();
                Invalidate();
                return;
            }
            if (floatingSelection && commitFloatingSelection && !CommitFloatingSelection())
                return;
            if (lineStart is Point start)
            {
                Point end = lineEnd;
                lineStart = null;
                Capture = false;
                if (previewShape is PixelShape shape)
                {
                    Project.DrawShape(shape, start, end, previewFilled, lineColor);
                }
                else
                {
                    Project.BeginStroke(lineColor);
                    Project.DrawLine(start, end);
                    Project.EndStroke();
                }
                Invalidate();
                return;
            }
            if (!drawing)
            {
                return;
            }
            drawing = false;
            rightErasing = false;
            previous = null;
            pencilStrokeStart = null;
            Capture = false;
            Project.EndStroke();
        }

        internal bool TryDrawShiftLine(Point point, Keys modifiers)
        {
            if (!IsPencil || (modifiers & Keys.Shift) == 0 || lastPencilPoint is not Point start)
                return false;

            Project.BeginStroke(DrawingColor);
            Project.DrawLine(start, point, brushSize, selection, selectionMask);
            Project.EndStroke();
            lastPencilPoint = point;
            return true;
        }

        internal void ResetPencilAnchor()
        {
            lastPencilPoint = null;
            pencilStrokeStart = null;
        }

        internal static Point ConstrainPencilPoint(Point start, Point point)
        {
            long deltaX = (long)point.X - start.X;
            long deltaY = (long)point.Y - start.Y;
            return Math.Abs(deltaX) >= Math.Abs(deltaY)
                ? new Point(point.X, start.Y)
                : new Point(start.X, point.Y);
        }

        private Point SnapPoint(Point point) =>
            IsometricGrid.SnapPoint(point, Project.GridSettings, Project.Width, Project.Height);

        private Point GetClampedPixel(Point position)
        {
            Point point = GetPixelPosition(position);
            return new Point(Math.Clamp(point.X, 0, Project.Width - 1),
                Math.Clamp(point.Y, 0, Project.Height - 1));
        }

        private Point GetPixelPosition(Point position)
        {
            RectangleF bounds = CanvasBounds();
            if (bounds.Width <= 0 || bounds.Height <= 0) return Point.Empty;
            int x = (int)Math.Floor((position.X - bounds.Left) * Project.Width / bounds.Width);
            int y = (int)Math.Floor((position.Y - bounds.Top) * Project.Height / bounds.Height);
            return new Point(x, y);
        }

        private bool TryGetPixel(Point position, out Point pixel)
        {
            RectangleF bounds = CanvasBounds();
            if (bounds.Width > 0 && bounds.Height > 0 && bounds.Contains(position))
            {
                int x = (int)((position.X - bounds.Left) * Project.Width / bounds.Width);
                int y = (int)((position.Y - bounds.Top) * Project.Height / bounds.Height);
                pixel = new Point(Math.Min(x, Project.Width - 1), Math.Min(y, Project.Height - 1));
                return true;
            }
            pixel = Point.Empty;
            return false;
        }
    }
}
