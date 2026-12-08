using System.Text.Json;

namespace Zainypix;

internal enum WorkspaceDockLocation
{
    Left,
    Right,
    Bottom,
    Floating,
    LeftOfPreview
}

internal sealed record WorkspacePanelDefinition(
    string Id, string Title, Control Content, WorkspaceDockLocation DefaultLocation);

internal sealed record WorkspacePanelPreference(
    string Id, WorkspaceDockLocation Location, bool Visible, Rectangle FloatingBounds);

internal sealed record WindowPreference(Rectangle Bounds, bool Maximized);

internal sealed record WorkspaceColorPreferences(int ForegroundArgb, int BackgroundArgb);

internal sealed record WorkspacePreferences(int Version, List<WorkspacePanelPreference> Panels,
    WindowPreference? Window = null, WorkspaceColorPreferences? Colors = null);

internal sealed class WorkspacePreferencesStore(string path)
{
    public WorkspacePreferences? Load()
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
            WorkspacePreferences preferences = JsonSerializer.Deserialize<WorkspacePreferences>(stream)
                ?? throw new InvalidDataException("The workspace preferences file is empty or invalid.");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            if (preferences.Version is not (1 or 2 or 3) || preferences.Panels is null)
                throw new InvalidDataException("The workspace preferences format is not supported.");
            foreach (WorkspacePanelPreference preference in preferences.Panels)
            {
                if (preference is null || preference.Id is not ("tools" or "layers" or "preview" or "timeline") ||
                    !ids.Add(preference.Id) || !Enum.IsDefined(preference.Location) ||
                    preference.FloatingBounds.Width is < 0 or > 8192 ||
                    preference.FloatingBounds.Height is < 0 or > 8192 ||
                    Math.Abs((long)preference.FloatingBounds.X) > 100000 ||
                    Math.Abs((long)preference.FloatingBounds.Y) > 100000)
                    throw new InvalidDataException("The workspace preferences contain an invalid panel setting.");
            }
            if (preferences.Window is WindowPreference window &&
                (window.Bounds.Width is < 1 or > 32768 || window.Bounds.Height is < 1 or > 32768 ||
                 Math.Abs((long)window.Bounds.X) > 100000 || Math.Abs((long)window.Bounds.Y) > 100000))
                throw new InvalidDataException("The workspace preferences contain invalid window bounds.");
            return preferences;
        }
    }

    public void Save(WorkspacePreferences preferences)
    {
        string fullPath = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(fullPath)
            ?? throw new IOException("The workspace preferences file has no directory.");
        Directory.CreateDirectory(directory);
        AtomicFile.Write(fullPath, File.Exists(fullPath), stream =>
            JsonSerializer.Serialize(stream, preferences));
    }
}

internal sealed class WorkspaceDockManager : IDisposable
{
    private static readonly Color PanelColor = Color.FromArgb(45, 45, 61);
    private static readonly Color PanelBorderColor = Color.FromArgb(58, 58, 74);
    private readonly Form owner;
    private readonly TableLayoutPanel workspace;
    private readonly WorkspaceDockZone leftZone;
    private readonly WorkspaceDockZone leftOfPreviewZone;
    private readonly WorkspaceDockZone rightZone;
    private readonly WorkspaceDockZone bottomZone;
    private readonly Panel hiddenPanelHost = new() { Visible = false };
    private readonly Dictionary<string, PanelState> panels;
    private readonly List<PanelState> panelOrder;
    private readonly Action<WorkspacePreferences, bool> persist;
    private readonly System.Windows.Forms.Timer boundsSaveTimer = new() { Interval = 500 };
    private bool disposed;
    private bool ownerClosing;

    public WorkspaceDockManager(Form owner, TableLayoutPanel workspace,
        IReadOnlyList<WorkspacePanelDefinition> definitions, WorkspacePreferences? preferences,
        Action<WorkspacePreferences, bool> persist)
    {
        this.owner = owner;
        this.workspace = workspace;
        this.persist = persist;
        leftZone = new WorkspaceDockZone(this, WorkspaceDockLocation.Left);
        leftOfPreviewZone = new WorkspaceDockZone(this, WorkspaceDockLocation.LeftOfPreview);
        rightZone = new WorkspaceDockZone(this, WorkspaceDockLocation.Right);
        bottomZone = new WorkspaceDockZone(this, WorkspaceDockLocation.Bottom);

        workspace.Controls.Add(leftZone, 0, 0);
        workspace.SetRowSpan(leftZone, 2);
        workspace.Controls.Add(leftOfPreviewZone, 2, 0);
        workspace.Controls.Add(rightZone, 3, 0);
        workspace.Controls.Add(bottomZone, 1, 1);
        workspace.SetColumnSpan(bottomZone, 3);
        workspace.Controls.Add(hiddenPanelHost, 0, 0);
        hiddenPanelHost.SendToBack();
        workspace.SizeChanged += WorkspaceSizeChanged;

        Dictionary<string, WorkspacePanelPreference> saved = preferences?.Panels
            .ToDictionary(preference => preference.Id, StringComparer.Ordinal) ?? [];
        if (preferences?.Version == 1 &&
            definitions.Any(definition => definition.Id == "preview") &&
            saved.TryGetValue("layers", out WorkspacePanelPreference? previousLayersPanel))
        {
            if (!saved.ContainsKey("preview"))
            {
                saved.Remove("layers");
                saved.Add("preview", previousLayersPanel with { Id = "preview" });
            }
            else if (saved["preview"].Location == WorkspaceDockLocation.Right &&
                previousLayersPanel.Location == WorkspaceDockLocation.Right)
            {
                saved["layers"] = previousLayersPanel with
                {
                    Location = WorkspaceDockLocation.LeftOfPreview
                };
            }
        }
        panelOrder = [];
        foreach (WorkspacePanelDefinition definition in definitions)
        {
            WorkspacePanelPreference preference = saved.TryGetValue(definition.Id, out WorkspacePanelPreference? stored)
                ? stored
                : new WorkspacePanelPreference(definition.Id, definition.DefaultLocation, true, Rectangle.Empty);
            var state = new PanelState(definition, preference.Location, preference.Visible, preference.FloatingBounds);
            panelOrder.Add(state);
        }
        panels = panelOrder.ToDictionary(state => state.Definition.Id, StringComparer.Ordinal);
        boundsSaveTimer.Tick += (_, _) =>
        {
            boundsSaveTimer.Stop();
            SavePreferences(userInitiated: true);
        };

        foreach (PanelState state in panelOrder)
        {
            if (state.Visible)
                AttachPanel(state);
            else
                hiddenPanelHost.Controls.Add(state.Definition.Content);
        }
        UpdateZones();
    }

    public IReadOnlyList<WorkspacePanelPreference> GetPreferences() =>
        panelOrder.Select(ToPreference).ToList();

    public void PrepareForOwnerClose() => ownerClosing = true;

    internal void SetPanelVisibility(string panelId, bool visible)
    {
        if (!panels.TryGetValue(panelId, out PanelState? state) || state.Visible == visible)
            return;
        if (visible)
        {
            state.Visible = true;
            AttachPanel(state);
            UpdateZones();
            SavePreferences(userInitiated: true);
        }
        else
        {
            HidePanel(state, save: true);
        }
    }

    public void ApplyPreferences(IReadOnlyCollection<WorkspacePanelPreference> preferences)
    {
        foreach (WorkspacePanelPreference preference in preferences)
        {
            if (!panels.TryGetValue(preference.Id, out PanelState? state))
                continue;

            state.FloatingBounds = preference.FloatingBounds;
            if (!preference.Visible)
            {
                if (state.Visible)
                    HidePanel(state, save: false);
                state.Location = preference.Location;
                continue;
            }

            if (!state.Visible)
            {
                state.Location = preference.Location;
                state.Visible = true;
                AttachPanel(state);
            }
            else if (state.Location != preference.Location)
            {
                DetachPanel(state);
                state.Location = preference.Location;
                AttachPanel(state);
            }
            else if (state.Location == WorkspaceDockLocation.Floating &&
                state.FloatingWindow is not null && IsUsableBounds(state.FloatingBounds))
            {
                state.FloatingWindow.Bounds = state.FloatingBounds;
            }
        }
        UpdateZones();
        SavePreferences(userInitiated: true);
    }

    public void ResetToDefaults()
    {
        foreach (PanelState state in panelOrder)
        {
            if (state.Visible)
                DetachPanel(state);
            state.Location = state.Definition.DefaultLocation;
            state.Visible = true;
            state.FloatingBounds = Rectangle.Empty;
            AttachPanel(state);
        }
        UpdateZones();
        SavePreferences(userInitiated: true);
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        workspace.SizeChanged -= WorkspaceSizeChanged;
        boundsSaveTimer.Stop();
        SavePreferences(userInitiated: false);
        foreach (PanelState state in panelOrder)
        {
            if (state.FloatingWindow is not null)
            {
                state.FloatingWindow.allowClose = true;
                state.FloatingWindow.Close();
                state.FloatingWindow = null;
            }
        }
        boundsSaveTimer.Dispose();
    }

    internal bool CanMove(string panelId) => panels.TryGetValue(panelId, out PanelState? state) && state.Visible;

    internal void DockPanel(string panelId, WorkspaceDockLocation location)
    {
        if (!panels.TryGetValue(panelId, out PanelState? state) || !state.Visible ||
            location == WorkspaceDockLocation.Floating)
            return;
        DetachPanel(state);
        state.Location = location;
        AttachPanel(state);
        UpdateZones();
        SavePreferences(userInitiated: true);
    }

    internal void DragFinished(string panelId, WorkspaceDockLocation? sourceLocation, DragDropEffects effect)
    {
        if (effect != DragDropEffects.None || sourceLocation is null or WorkspaceDockLocation.Floating)
            return;
        if (panels.TryGetValue(panelId, out PanelState? state) && state.Visible)
        {
            DetachPanel(state);
            state.Location = WorkspaceDockLocation.Floating;
            AttachPanel(state);
            UpdateZones();
            SavePreferences(userInitiated: true);
        }
    }

    private void HidePanel(PanelState state, bool save)
    {
        DetachPanel(state);
        state.Visible = false;
        state.Definition.Content.Dock = DockStyle.Fill;
        hiddenPanelHost.Controls.Add(state.Definition.Content);
        UpdateZones();
        if (save)
            SavePreferences(userInitiated: true);
    }

    private void DetachPanel(PanelState state)
    {
        Control content = state.Definition.Content;
        if (state.Page is not null)
        {
            TabPage page = state.Page;
            TabControl tabs = state.Tabs!;
            if (content.Parent == page)
                page.Controls.Remove(content);
            tabs.TabPages.Remove(page);
            if (tabs is DockTabControl dockTabs)
                dockTabs.RefreshTabSizing();
            page.Dispose();
            state.Page = null;
            state.Tabs = null;

            if (state.FloatingWindow is not null && state.FloatingWindow.Tabs.TabPages.Count == 0)
            {
                FloatingPanelWindow floating = state.FloatingWindow;
                state.FloatingWindow = null;
                floating.allowClose = true;
                owner.BeginInvoke((Action)floating.Close);
            }
        }
        if (content.Parent == hiddenPanelHost)
            hiddenPanelHost.Controls.Remove(content);
        UpdateZones();
    }

    private void AttachPanel(PanelState state)
    {
        Control content = state.Definition.Content;
        content.Parent?.Controls.Remove(content);
        content.Dock = DockStyle.Fill;

        if (state.Location == WorkspaceDockLocation.Floating)
        {
            var floating = new FloatingPanelWindow(this, state.Definition.Title);
            state.FloatingWindow = floating;
            AddPage(state, floating.Tabs);
            Rectangle bounds = IsUsableBounds(state.FloatingBounds)
                ? state.FloatingBounds
                : new Rectangle(owner.Left + 120, owner.Top + 120, 330, 420);
            floating.Bounds = ClampToScreen(bounds);
            void SaveFloatingBounds(object? sender, EventArgs e)
            {
                if (state.FloatingWindow != floating || disposed)
                    return;
                state.FloatingBounds = floating.Bounds;
                boundsSaveTimer.Stop();
                boundsSaveTimer.Start();
            }
            floating.LocationChanged += SaveFloatingBounds;
            floating.SizeChanged += SaveFloatingBounds;
            floating.FormClosing += (_, e) =>
            {
                if (ownerClosing)
                {
                    floating.allowClose = true;
                }
                else if (!floating.allowClose)
                {
                    e.Cancel = true;
                    HidePanel(state, save: true);
                }
            };
            floating.Show(owner);
            return;
        }

        DockTabControl tabs = GetZone(state.Location).Tabs;
        AddPage(state, tabs);
    }

    private void AddPage(PanelState state, DockTabControl tabs)
    {
        var page = new TabPage(state.Definition.Title)
        {
            BackColor = PanelColor,
            Tag = state.Definition.Id
        };
        page.Controls.Add(state.Definition.Content);
        tabs.TabPages.Add(page);
        tabs.SelectedTab = page;
        tabs.RefreshTabSizing();
        state.Page = page;
        state.Tabs = tabs;
        UpdateZones();
    }

    private void HandleDrop(string panelId, WorkspaceDockLocation location) => DockPanel(panelId, location);

    private void HandleDragEnter(DragEventArgs e)
    {
        string? panelId = GetPanelId(e.Data);
        e.Effect = panelId is not null && CanMove(panelId) ? DragDropEffects.Move : DragDropEffects.None;
    }

    private void HandleDragDrop(DragEventArgs e, WorkspaceDockLocation location)
    {
        string? panelId = GetPanelId(e.Data);
        if (panelId is not null)
            HandleDrop(panelId, location);
    }

    private static string? GetPanelId(IDataObject? data) =>
        data?.GetDataPresent(DataFormats.StringFormat) == true
            ? data.GetData(DataFormats.StringFormat) as string
            : null;

    private void UpdateZones()
    {
        leftZone.UpdateContent();
        leftOfPreviewZone.UpdateContent();
        rightZone.UpdateContent();
        bottomZone.UpdateContent();
        int bottomHeight = bottomZone.HasPanels ? Math.Clamp(workspace.ClientSize.Height / 2, 192, 225) : 28;
        if (workspace.ColumnStyles[0].Width != (leftZone.HasPanels ? 230 : 28))
            workspace.ColumnStyles[0].Width = leftZone.HasPanels ? 230 : 28;
        if (workspace.ColumnStyles[2].Width != (leftOfPreviewZone.HasPanels ? 270 : 28))
            workspace.ColumnStyles[2].Width = leftOfPreviewZone.HasPanels ? 270 : 28;
        if (workspace.ColumnStyles[3].Width != (rightZone.HasPanels ? 200 : 28))
            workspace.ColumnStyles[3].Width = rightZone.HasPanels ? 200 : 28;
        if (workspace.RowStyles[1].Height != bottomHeight)
            workspace.RowStyles[1].Height = bottomHeight;
    }

    private void WorkspaceSizeChanged(object? sender, EventArgs e) => UpdateZones();

    private WorkspaceDockZone GetZone(WorkspaceDockLocation location) => location switch
    {
        WorkspaceDockLocation.Left => leftZone,
        WorkspaceDockLocation.LeftOfPreview => leftOfPreviewZone,
        WorkspaceDockLocation.Right => rightZone,
        WorkspaceDockLocation.Bottom => bottomZone,
        _ => throw new ArgumentOutOfRangeException(nameof(location))
    };

    private void SavePreferences(bool userInitiated)
    {
        if (disposed && userInitiated)
            return;
        persist(new WorkspacePreferences(3, panelOrder.Select(ToPreference).ToList()), userInitiated);
    }

    private WorkspacePanelPreference ToPreference(PanelState state) => new(
        state.Definition.Id,
        state.Location,
        state.Visible,
        state.FloatingWindow?.Bounds ?? state.FloatingBounds);

    private static bool IsUsableBounds(Rectangle bounds) => bounds.Width is >= 160 and <= 8192 &&
        bounds.Height is >= 120 and <= 8192;

    private static Rectangle ClampToScreen(Rectangle bounds)
    {
        Rectangle workingArea = Screen.AllScreens.FirstOrDefault(screen => screen.WorkingArea.IntersectsWith(bounds))
            ?.WorkingArea ?? Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 800);
        int width = Math.Clamp(bounds.Width, 240, workingArea.Width);
        int height = Math.Clamp(bounds.Height, 180, workingArea.Height);
        int x = Math.Clamp(bounds.X, workingArea.Left, workingArea.Right - width);
        int y = Math.Clamp(bounds.Y, workingArea.Top, workingArea.Bottom - height);
        return new Rectangle(x, y, width, height);
    }

    private sealed class PanelState(
        WorkspacePanelDefinition definition,
        WorkspaceDockLocation location,
        bool visible,
        Rectangle floatingBounds)
    {
        public WorkspacePanelDefinition Definition { get; } = definition;
        public WorkspaceDockLocation Location { get; set; } = location;
        public bool Visible { get; set; } = visible;
        public Rectangle FloatingBounds { get; set; } = floatingBounds;
        public TabPage? Page { get; set; }
        public DockTabControl? Tabs { get; set; }
        public FloatingPanelWindow? FloatingWindow { get; set; }
    }

    private sealed class WorkspaceDockZone : Panel
    {
        private readonly WorkspaceDockManager manager;
        private readonly Label emptyLabel;
        public DockTabControl Tabs { get; }
        public bool HasPanels => Tabs.TabPages.Count > 0;

        public WorkspaceDockZone(WorkspaceDockManager manager, WorkspaceDockLocation location)
        {
            this.manager = manager;
            DoubleBuffered = true;
            Dock = DockStyle.Fill;
            BackColor = PanelBorderColor;
            Padding = new Padding(1);
            Tabs = new DockTabControl(manager, location, acceptDrop: true) { Dock = DockStyle.Fill };
            emptyLabel = new Label
            {
                Text = location switch
                {
                    WorkspaceDockLocation.Left => "L",
                    WorkspaceDockLocation.LeftOfPreview => "LP",
                    WorkspaceDockLocation.Right => "R",
                    WorkspaceDockLocation.Bottom => "B",
                    _ => ""
                },
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = Color.Silver,
                BackColor = PanelColor,
                AccessibleName = $"{location} docking zone",
                AccessibleDescription = "Drop a panel here. Use Reset Workspace to restore the default layout.",
                AllowDrop = true
            };
            emptyLabel.DragEnter += (_, e) => manager.HandleDragEnter(e);
            emptyLabel.DragOver += (_, e) => manager.HandleDragEnter(e);
            emptyLabel.DragDrop += (_, e) => manager.HandleDragDrop(e, location);
            Controls.Add(Tabs);
            Controls.Add(emptyLabel);
        }

        public void UpdateContent()
        {
            Tabs.Visible = HasPanels;
            emptyLabel.Visible = !HasPanels;
        }
    }

    private sealed class DockTabControl : TabControl
    {
        private const int WindowStyleBorder = 0x00800000;
        private const int ExtendedStyleClientEdge = 0x00000200;
        private const int WindowMessagePaint = 0x000F;
        private const int WindowMessagePrintClient = 0x0318;
        private readonly WorkspaceDockManager manager;
        private readonly WorkspaceDockLocation? location;
        private readonly bool acceptDrop;
        private Point dragOrigin;
        private string? dragPanelId;
        private bool updatingTabSizing;
        private ContextMenuStrip? dockMenu;

        protected override void WndProc(ref Message message)
        {
            base.WndProc(ref message);
            if (message.Msg == WindowMessagePaint)
            {
                using Graphics graphics = Graphics.FromHwnd(Handle);
                DrawPageBorder(graphics);
            }
            else if (message.Msg == WindowMessagePrintClient && message.WParam != IntPtr.Zero)
            {
                using Graphics graphics = Graphics.FromHdc(message.WParam);
                DrawPageBorder(graphics);
            }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams parameters = base.CreateParams;
                parameters.Style &= ~WindowStyleBorder;
                parameters.ExStyle &= ~ExtendedStyleClientEdge;
                return parameters;
            }
        }

        private void DrawPageBorder(Graphics graphics)
        {
            Rectangle page = DisplayRectangle;
            if (page.Width <= 0 || page.Height <= 0) return;
            Rectangle border = page;
            border.Inflate(2, 2);
            using var brush = new SolidBrush(PanelBorderColor);
            graphics.FillRectangle(brush, border.Left, border.Top, border.Width, 2);
            graphics.FillRectangle(brush, border.Left, border.Bottom - 2, border.Width, 2);
            graphics.FillRectangle(brush, border.Left, border.Top + 2, 2, border.Height - 4);
            graphics.FillRectangle(brush, border.Right - 2, border.Top + 2, 2, border.Height - 4);
        }

        public DockTabControl(WorkspaceDockManager manager, WorkspaceDockLocation? location, bool acceptDrop)
        {
            this.manager = manager;
            this.location = location;
            this.acceptDrop = acceptDrop;
            DoubleBuffered = true;
            AllowDrop = acceptDrop;
            HotTrack = true;
            DrawMode = TabDrawMode.OwnerDrawFixed;
            SizeMode = TabSizeMode.Fixed;
            ItemSize = new Size(180, 28);
            ForeColor = Color.FromArgb(230, 230, 240);
            DrawItem += (_, e) =>
            {
                if (e.Index < 0 || e.Index >= TabPages.Count)
                    return;
                Rectangle bounds = GetTabRect(e.Index);
                bool selected = e.Index == SelectedIndex;
                using (var background = new SolidBrush(selected
                    ? Color.FromArgb(45, 45, 61)
                    : Color.FromArgb(39, 39, 53)))
                    e.Graphics.FillRectangle(background, bounds);
                var textBounds = new Rectangle(bounds.X + 6, bounds.Y,
                    Math.Max(0, bounds.Width - 36), bounds.Height);
                TextRenderer.DrawText(e.Graphics, TabPages[e.Index].Text, Font, textBounds, ForeColor,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
                using (var border = new Pen(Color.FromArgb(105, 105, 115)))
                    e.Graphics.DrawRectangle(border, bounds.X, bounds.Y, bounds.Width - 1, bounds.Height - 1);
                using var menuPen = new Pen(Color.FromArgb(205, 205, 215), 1.5f);
                int menuX = bounds.Right - 16;
                int menuY = bounds.Top + bounds.Height / 2;
                for (int line = -1; line <= 1; line++)
                    e.Graphics.DrawLine(menuPen, menuX - 5, menuY + line * 4, menuX + 5, menuY + line * 4);
            };
            MouseDown += (_, e) =>
            {
                dragPanelId = null;
                int index = Enumerable.Range(0, TabPages.Count)
                    .FirstOrDefault(tabIndex => GetTabRect(tabIndex).Contains(e.Location), -1);
                if (e.Button != MouseButtons.Left || index < 0 ||
                    TabPages[index].Tag is not string id)
                    return;
                Rectangle tabBounds = GetTabRect(index);
                if (GetHeaderMenuBounds(tabBounds).Contains(e.Location))
                {
                    ShowDockMenu(id, e.Location);
                    return;
                }
                dragOrigin = e.Location;
                dragPanelId = id;
            };
            MouseMove += (_, e) =>
            {
                if (dragPanelId is null || e.Button != MouseButtons.Left ||
                    Math.Abs(e.X - dragOrigin.X) < SystemInformation.DragSize.Width / 2 &&
                    Math.Abs(e.Y - dragOrigin.Y) < SystemInformation.DragSize.Height / 2)
                    return;
                string id = dragPanelId;
                dragPanelId = null;
                DragDropEffects effect = DoDragDrop(id, DragDropEffects.Move);
                manager.DragFinished(id, location, effect);
            };
            DragEnter += (_, e) =>
            {
                if (this.acceptDrop)
                    manager.HandleDragEnter(e);
            };
            DragOver += (_, e) =>
            {
                if (this.acceptDrop)
                    manager.HandleDragEnter(e);
            };
            DragDrop += (_, e) =>
            {
                if (this.acceptDrop && location is WorkspaceDockLocation dockLocation)
                    manager.HandleDragDrop(e, dockLocation);
            };
        }

        internal void RefreshTabSizing() => UpdateTabSizing();

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            UpdateTabSizing();
        }

        private void UpdateTabSizing()
        {
            if (updatingTabSizing || TabPages.Count == 0) return;
            // Changing ItemSize can resize the tab control; use its dock container to avoid a sizing feedback loop.
            int width = Math.Max(120, ((Parent?.DisplayRectangle.Width ?? ClientSize.Width) - 8) / TabPages.Count);
            Size size = new(width, 28);
            if (ItemSize != size)
            {
                updatingTabSizing = true;
                try { ItemSize = size; }
                finally { updatingTabSizing = false; }
            }
        }

        private void ShowDockMenu(string panelId, Point locationInControl)
        {
            dockMenu ??= new ContextMenuStrip
            {
                BackColor = Color.FromArgb(39, 39, 53),
                ForeColor = Color.FromArgb(230, 230, 240),
                ShowImageMargin = false
            };
            foreach (ToolStripItem oldItem in dockMenu.Items.Cast<ToolStripItem>().ToArray())
                oldItem.Dispose();
            foreach (WorkspaceDockLocation destination in new[]
                {
                    WorkspaceDockLocation.Left, WorkspaceDockLocation.LeftOfPreview,
                    WorkspaceDockLocation.Right, WorkspaceDockLocation.Bottom
                })
            {
                WorkspaceDockLocation target = destination;
                string title = target == WorkspaceDockLocation.LeftOfPreview
                    ? "Dock Left of Preview"
                    : $"Dock {target}";
                var item = new ToolStripMenuItem(title)
                {
                    Enabled = location != target
                };
                item.Click += (_, _) => manager.DockPanel(panelId, target);
                dockMenu.Items.Add(item);
            }
            if (location is WorkspaceDockLocation source && source != WorkspaceDockLocation.Floating)
            {
                dockMenu.Items.Add(new ToolStripSeparator());
                var floatItem = new ToolStripMenuItem("Float Panel");
                floatItem.Click += (_, _) => manager.DragFinished(panelId, source, DragDropEffects.None);
                dockMenu.Items.Add(floatItem);
            }
            dockMenu.Show(this, locationInControl);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                dockMenu?.Dispose();
            base.Dispose(disposing);
        }

        private static Rectangle GetHeaderMenuBounds(Rectangle tabBounds) =>
            new(tabBounds.Right - 29, tabBounds.Top, 28, tabBounds.Height);

    }

    private sealed class FloatingPanelWindow : Form
    {
        public DockTabControl Tabs { get; }
        internal bool allowClose;

        public FloatingPanelWindow(WorkspaceDockManager manager, string title)
        {
            Text = $"{title} - Zainypix";
            DoubleBuffered = true;
            FormBorderStyle = FormBorderStyle.SizableToolWindow;
            StartPosition = FormStartPosition.Manual;
            MinimumSize = new Size(240, 180);
            ShowInTaskbar = false;
            Tabs = new DockTabControl(manager, WorkspaceDockLocation.Floating, acceptDrop: false)
            {
                Dock = DockStyle.Fill
            };
            Controls.Add(Tabs);
            AccessibleName = $"{title} floating panel";
        }
    }
}
