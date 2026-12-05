using System.Drawing;
using System.Drawing.Imaging;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;
using Z_Bit;

internal static class Program
{
[DllImport("user32.dll", SetLastError = true)]
private static extern bool PostMessage(IntPtr handle, uint message, IntPtr wParam, IntPtr lParam);

[STAThread]
private static void Main()
{
static void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}

static IEnumerable<Control> ControlsWithin(Control root)
{
    yield return root;
    foreach (Control child in root.Controls)
        foreach (Control descendant in ControlsWithin(child))
            yield return descendant;
}

static void Draw(PixelProject project, Color color)
{
    project.BeginStroke(color);
    project.DrawLine(Point.Empty, Point.Empty);
    project.EndStroke();
}

static void CheckComposite(PixelProject project, int red, int blue)
{
    using Bitmap bitmap = project.CreateComposite();
    Color pixel = bitmap.GetPixel(0, 0);
    Check(pixel.A == 255 && Math.Abs(pixel.R - red) <= 1 && Math.Abs(pixel.B - blue) <= 1,
        "Composite does not reflect layer order, visibility, or opacity.");
}

using (var emptyProject = new PixelProject("Empty", 2, 2))
{
    Check(!emptyProject.IsDirty && !emptyProject.HasEdits,
        "A new empty canvas should not prompt for saving when the application closes.");
}

using (var project = new PixelProject("Layers", 2, 2))
{
    PixelLayer bottom = project.ActiveLayer;
    Draw(project, Color.Red);
    project.AddLayer();
    PixelLayer top = project.ActiveLayer;
    project.RenameLayer("Ink");
    Draw(project, Color.Blue);
    CheckComposite(project, 0, 255);
    project.SetLayerVisible(false);
    CheckComposite(project, 255, 0);
    try { project.BeginStroke(Color.Black); throw new Exception("Hidden layer was editable."); }
    catch (InvalidOperationException) { }
    project.SetLayerVisible(true);
    project.SetLayerOpacity(128);
    CheckComposite(project, 127, 128);
    project.SetLayerLocked(true);
    try { project.BeginStroke(Color.Black); throw new Exception("Locked layer was editable."); }
    catch (InvalidOperationException) { }
    project.SetLayerLocked(false);
    project.DuplicateLayer();
    PixelLayer copy = project.ActiveLayer;
    Check(copy.Name == "Ink copy" && copy.Opacity == 128 && copy.Image.GetPixel(0, 0).ToArgb() == Color.Blue.ToArgb(),
        "Duplicating a layer lost its content or settings.");
    copy.Image.SetPixel(1, 1, Color.Green);
    Check(top.Image.GetPixel(1, 1).A == 0, "Duplicated layer shares pixels with the original.");
    project.MoveLayer(-1);
    Check(project.Layers[1] == copy, "Layer reorder failed.");
    project.Undo();
    Check(project.Layers[2] == copy, "Layer reorder undo failed.");
    project.DeleteLayer();
    project.Undo();
    Check(project.Layers.Count == 3 && project.ActiveLayer == copy, "Layer delete undo failed.");
    project.Redo();
    project.SelectLayer(bottom);
    project.Undo();
    project.Undo();
    project.SelectLayer(bottom);
    project.Undo();
    Check(top.Locked, "Undo modified the wrong layer.");
    project.Undo();
    project.Undo();
    project.Undo();
    project.Undo();
    project.Undo();
    Check(top.Image.GetPixel(0, 0).A == 0 && bottom.Image.GetPixel(0, 0).ToArgb() == Color.Red.ToArgb(),
        "Undo of drawing modified the currently selected layer instead of the original layer.");
}

using (var project = new PixelProject("Discarded redo", 2, 2))
{
    project.AddLayer();
    PixelLayer abandoned = project.ActiveLayer;
    project.Undo();
    Draw(project, Color.Red);
    Check(!project.CanRedo, "A new edit did not discard redo.");
    try { abandoned.Image.GetPixel(0, 0); throw new Exception("Abandoned layer bitmap was not released."); }
    catch (ArgumentException) { }
}

using (var project = new PixelProject("Selection", 5, 3))
{
    Color translucent = Color.FromArgb(110, 30, 80, 190);
    project.Image.SetPixel(0, 0, translucent);
    project.Image.SetPixel(1, 0, Color.Red);
    project.Image.SetPixel(2, 0, Color.Green);
    project.MarkSaved("selection.zbit");
    using Bitmap copied = project.CopyRegion(new Rectangle(0, 0, 2, 1));
    Check(copied.GetPixel(0, 0).ToArgb() == translucent.ToArgb() && copied.GetPixel(1, 0).ToArgb() == Color.Red.ToArgb(),
        "Copy did not preserve the selected pixels and alpha.");
    project.MoveRegion(new Rectangle(0, 0, 2, 1), new Point(1, 0));
    Check(project.Image.GetPixel(0, 0).A == 0 && project.Image.GetPixel(1, 0).ToArgb() == translucent.ToArgb() &&
        project.Image.GetPixel(2, 0).ToArgb() == Color.Red.ToArgb(), "Overlapping move produced incorrect pixels.");
    Check(project.IsDirty, "Move did not mark the project dirty.");
    project.Undo();
    Check(!project.IsDirty && project.Image.GetPixel(0, 0).ToArgb() == translucent.ToArgb() &&
        project.Image.GetPixel(1, 0).ToArgb() == Color.Red.ToArgb() &&
        project.Image.GetPixel(2, 0).ToArgb() == Color.Green.ToArgb(), "Move undo did not restore overwritten pixels.");
    project.MoveRegion(new Rectangle(0, 0, 2, 1), Point.Empty);
    Check(project.CanRedo, "No-op move cleared redo.");
    project.Redo();
    Check(project.Image.GetPixel(1, 0).ToArgb() == translucent.ToArgb(), "Move redo lost alpha.");
    project.AddLayer();
    PixelLayer top = project.ActiveLayer;
    Rectangle pasted = project.PasteRegion(copied, new Point(4, 2));
    Check(pasted == new Rectangle(4, 2, 1, 1) && top.Image.GetPixel(4, 2).ToArgb() == translucent.ToArgb(),
        "Paste did not clip correctly or preserve alpha.");
    project.SelectLayer(project.Layers[0]);
    project.Undo();
    Check(top.Image.GetPixel(4, 2).A == 0 && project.Image.GetPixel(1, 0).ToArgb() == translucent.ToArgb(),
        "Paste undo changed the selected layer rather than its original layer.");
    project.Redo();
    Check(top.Image.GetPixel(4, 2).ToArgb() == translucent.ToArgb(), "Paste redo failed.");
    project.SelectLayer(top);
    project.SetLayerLocked(true);
    try { project.MoveRegion(new Rectangle(4, 2, 1, 1), Point.Empty); throw new Exception("Locked layer moved."); }
    catch (InvalidOperationException) { }
    try { project.PasteRegion(copied, Point.Empty); throw new Exception("Locked layer accepted paste."); }
    catch (InvalidOperationException) { }
}

using (var project = new PixelProject("Transparent selection", 3, 1))
{
    project.Image.SetPixel(1, 0, Color.Blue);
    project.Image.SetPixel(2, 0, Color.Red);
    project.MoveRegion(new Rectangle(0, 0, 2, 1), new Point(1, 0));
    Check(project.Image.GetPixel(1, 0).A == 0 && project.Image.GetPixel(2, 0).ToArgb() == Color.Blue.ToArgb(),
        "Transparent pixels did not replace the destination.");
    project.Undo();
    Check(project.Image.GetPixel(1, 0).ToArgb() == Color.Blue.ToArgb() &&
        project.Image.GetPixel(2, 0).ToArgb() == Color.Red.ToArgb(), "Transparent move undo failed.");
    using Bitmap copy = project.CopyRegion(new Rectangle(0, 0, 1, 1));
    project.PasteRegion(copy, Point.Empty);
    Check(project.CanRedo, "No-op paste cleared redo.");
}

using (var project = new PixelProject("Delete selection", 4, 2))
{
    Color translucent = Color.FromArgb(95, 40, 100, 220);
    project.Image.SetPixel(0, 0, Color.Red);
    project.Image.SetPixel(1, 0, translucent);
    project.Image.SetPixel(3, 1, Color.Blue);
    project.MarkSaved("delete-selection.zbit");
    project.DeleteRegion(new Rectangle(0, 0, 2, 1));
    Check(project.Image.GetPixel(0, 0).A == 0 && project.Image.GetPixel(1, 0).A == 0 &&
        project.Image.GetPixel(3, 1).ToArgb() == Color.Blue.ToArgb() && project.IsDirty,
        "Deleting a selection did not clear only its pixels.");
    project.Undo();
    Check(project.Image.GetPixel(0, 0).ToArgb() == Color.Red.ToArgb() &&
        project.Image.GetPixel(1, 0).ToArgb() == translucent.ToArgb(),
        "Undo did not restore deleted selection pixels.");
    project.Redo();
    Check(project.Image.GetPixel(0, 0).A == 0 && project.Image.GetPixel(1, 0).A == 0,
        "Redo did not reapply the deleted selection.");
    project.MarkSaved("delete-selection.zbit");
    project.DeleteRegion(new Rectangle(2, 0, 1, 1));
    Check(!project.IsDirty, "Deleting a blank selection created an edit.");
}

using (var project = new PixelProject("Move whole layer", 4, 3))
{
    project.Image.SetPixel(0, 0, Color.Green);
    project.AddLayer();
    PixelLayer movedLayer = project.ActiveLayer;
    movedLayer.Image.SetPixel(0, 0, Color.Red);
    movedLayer.Image.SetPixel(3, 2, Color.Blue);
    project.MarkSaved("move-layer.zbit");
    project.MoveLayerContents(new Point(1, 1));
    Check(movedLayer.Image.GetPixel(0, 0).A == 0 &&
        movedLayer.Image.GetPixel(1, 1).ToArgb() == Color.Red.ToArgb() &&
        movedLayer.Image.GetPixel(3, 2).A == 0 &&
        project.Layers[0].Image.GetPixel(0, 0).ToArgb() == Color.Green.ToArgb(),
        "Moving the active layer did not translate and clip only its pixels.");
    project.Undo();
    Check(!project.IsDirty && movedLayer.Image.GetPixel(0, 0).ToArgb() == Color.Red.ToArgb() &&
        movedLayer.Image.GetPixel(3, 2).ToArgb() == Color.Blue.ToArgb(),
        "Undo did not restore the full-layer move.");
    project.Redo();
    Check(movedLayer.Image.GetPixel(1, 1).ToArgb() == Color.Red.ToArgb() &&
        movedLayer.Image.GetPixel(3, 2).A == 0,
        "Redo did not reapply the full-layer move.");
    project.SetLayerLocked(true);
    try { project.MoveLayerContents(new Point(-1, 0)); throw new Exception("Locked layer moved."); }
    catch (InvalidOperationException) { }
}

using (var project = new PixelProject("Off-canvas move", 4, 3))
{
    project.Image.SetPixel(0, 0, Color.Red);
    project.Image.SetPixel(3, 2, Color.FromArgb(128, 0, 0, 255));
    project.MarkSaved("off-canvas.zbit");
    project.MoveLayerContents(new Point(1, 1));
    Check(project.HasOffCanvasPixels && project.Image.GetPixel(1, 1).ToArgb() == Color.Red.ToArgb(),
        "Moving a layer outside the canvas did not preserve its off-canvas pixels.");
    project.MoveLayerContents(new Point(-1, -1));
    Check(!project.HasOffCanvasPixels && project.Image.GetPixel(0, 0).ToArgb() == Color.Red.ToArgb() &&
        project.Image.GetPixel(3, 2).ToArgb() == Color.FromArgb(128, 0, 0, 255).ToArgb(),
        "Moving a layer back did not restore its clipped pixels and alpha.");
    project.Undo();
    Check(project.HasOffCanvasPixels && project.Image.GetPixel(3, 2).A == 0,
        "Undo did not restore the off-canvas layer state.");
    project.Redo();
    Check(!project.HasOffCanvasPixels && project.Image.GetPixel(3, 2).A == 128,
        "Redo did not restore pixels moved back onto the canvas.");
    project.MoveLayerContents(new Point(-4, 0));
    Check(project.HasOffCanvasPixels && project.Image.GetPixel(0, 0).A == 0,
        "Moving an entire layer off-canvas lost its pixels.");
    project.DuplicateLayer();
    project.MoveLayerContents(new Point(4, 0));
    Check(project.Image.GetPixel(0, 0).ToArgb() == Color.Red.ToArgb() &&
        project.Layers[0].OffCanvasTiles.Count != 0,
        "Duplicating or moving a layer changed another layer's off-canvas pixels.");
    project.DeleteLayer();
    project.MoveLayerContents(new Point(4, 0));
    Check(project.Image.GetPixel(3, 2).A == 128,
        "The original layer lost off-canvas pixels after duplicating it.");
}

using (var project = new PixelProject("Off-canvas merge", 2, 1))
{
    project.Image.SetPixel(1, 0, Color.Red);
    project.MoveLayerContents(new Point(1, 0));
    project.AddLayer();
    project.Image.SetPixel(1, 0, Color.Blue);
    project.SetLayerOpacity(128);
    using var reference = new PixelProject("Merge reference", 1, 1);
    reference.Image.SetPixel(0, 0, Color.Red);
    reference.AddLayer();
    reference.Image.SetPixel(0, 0, Color.Blue);
    reference.SetLayerOpacity(128);
    using Bitmap expected = reference.CreateComposite();
    project.MoveLayerContents(new Point(1, 0));
    project.MergeDown();
    project.MoveLayerContents(new Point(-1, 0));
    Check(project.Image.GetPixel(1, 0).ToArgb() == expected.GetPixel(0, 0).ToArgb(),
        "Merging layers did not preserve their off-canvas compositing.");
}

using (var project = new PixelProject("Off-canvas frames", 2, 1))
{
    project.Image.SetPixel(1, 0, Color.Green);
    project.MoveLayerContents(new Point(1, 0));
    project.DuplicateFrame();
    project.MoveLayerContents(new Point(-1, 0));
    Check(project.Image.GetPixel(1, 0).ToArgb() == Color.Green.ToArgb(),
        "Duplicating a frame lost its off-canvas pixels.");
    project.SelectFrame(0);
    project.MoveLayerContents(new Point(-1, 0));
    Check(project.Image.GetPixel(1, 0).ToArgb() == Color.Green.ToArgb(),
        "Moving a duplicated frame modified the original frame's off-canvas pixels.");
}

using (var project = new PixelProject("Off-canvas limits", 1, 1))
{
    project.Image.SetPixel(0, 0, Color.Red);
    project.MoveLayerContents(new Point(int.MaxValue, 0));
    project.MoveLayerContents(new Point(-1, 0));
    project.Undo();
    project.Redo();
    project.Undo();
    try { project.MoveLayerContents(new Point(1, 0)); throw new Exception("Overflowing move was accepted."); }
    catch (InvalidOperationException) { }
    project.MoveLayerContents(new Point(-int.MaxValue, 0));
    Check(project.Image.GetPixel(0, 0).ToArgb() == Color.Red.ToArgb(),
        "A rejected move damaged the off-canvas pixels.");
}

string directory = Path.Combine(Path.GetTempPath(), $"zbit-layer-tests-{Guid.NewGuid():N}");
Directory.CreateDirectory(directory);
string path = Path.Combine(directory, "layers.zbit");
string offCanvasPath = Path.Combine(directory, "off-canvas.zbit");
string recoveryDirectory = Path.Combine(directory, "recovery");
string recoveryOriginalPath = Path.Combine(directory, "recovery-original.zbit");
string palettePath = Path.Combine(directory, "palette.json");
string workspacePath = Path.Combine(directory, "workspace.json");
string formStateDirectory = Path.Combine(directory, "form-state");
string legacyPath = Path.Combine(directory, "legacy.zbit");
string version2Path = Path.Combine(directory, "version2.zbit");
string version3Path = Path.Combine(directory, "version3.zbit");
string version4Path = Path.Combine(directory, "version4.zbit");
string animationPath = Path.Combine(directory, "animation.zbit");
string idleFramePngPath = Path.Combine(directory, "Idle.png");
string idleCopyFramePngPath = Path.Combine(directory, "Idle copy.png");
string pngPath = Path.Combine(directory, "export.png");
string gifPath = Path.Combine(directory, "animation.gif");
string quantizedGifPath = Path.Combine(directory, "quantized.gif");
string sheetPath = Path.Combine(directory, "spritesheet.png");
string sheetMetadataPath = Path.ChangeExtension(sheetPath, ".json");
try
{
    using (var offCanvasProject = new PixelProject("Session-only pixels", 2, 1))
    {
        offCanvasProject.Image.SetPixel(1, 0, Color.Red);
        offCanvasProject.MoveLayerContents(new Point(1, 0));
        PixelProjectFile.Save(offCanvasProject, offCanvasPath, false);
        Check(offCanvasProject.HasOffCanvasPixels, "Saving removed session-only off-canvas pixels.");
        using PixelProject reopened = PixelProjectFile.Load(offCanvasPath);
        reopened.MoveLayerContents(new Point(-1, 0));
        Check(!reopened.HasOffCanvasPixels && reopened.Image.GetPixel(1, 0).A == 0,
            "Off-canvas pixels were unexpectedly persisted in the project file.");
        offCanvasProject.MoveLayerContents(new Point(-1, 0));
        Check(offCanvasProject.Image.GetPixel(1, 0).ToArgb() == Color.Red.ToArgb(),
            "Saving prevented off-canvas pixels from being moved back during the session.");
    }

    var expectedWorkspace = new WorkspacePreferences(1,
    [
        new WorkspacePanelPreference("tools", WorkspaceDockLocation.Left, true, Rectangle.Empty),
        new WorkspacePanelPreference("layers", WorkspaceDockLocation.Floating, true, new Rectangle(80, 90, 360, 420)),
        new WorkspacePanelPreference("timeline", WorkspaceDockLocation.Bottom, false, Rectangle.Empty)
    ], new WindowPreference(new Rectangle(100, 120, 900, 600), true));
    var workspaceStore = new WorkspacePreferencesStore(workspacePath);
    workspaceStore.Save(expectedWorkspace);
    WorkspacePreferences restoredWorkspace = workspaceStore.Load()
        ?? throw new Exception("Workspace preferences were not saved.");
    Check(restoredWorkspace.Version == expectedWorkspace.Version &&
        restoredWorkspace.Panels.SequenceEqual(expectedWorkspace.Panels) &&
        restoredWorkspace.Window == expectedWorkspace.Window,
        "Dock and window preferences did not persist.");
    var paletteStore = new PaletteStore(palettePath);
    Color[] expectedPalette = [Color.FromArgb(128, 12, 34, 56), Color.Crimson, Color.Cyan];
    paletteStore.Save(expectedPalette);
    Check(paletteStore.Load()!.Select(color => color.ToArgb()).SequenceEqual(
        expectedPalette.Select(color => color.ToArgb())),
        "Saved palette colors or alpha values did not round-trip.");
    Check(ColorHex.TryParse("#123456", out Color opaqueHex) &&
        opaqueHex.ToArgb() == Color.FromArgb(255, 18, 52, 86).ToArgb() &&
        ColorHex.TryParse("#80123456", out Color alphaHex) &&
        alphaHex.ToArgb() == Color.FromArgb(128, 18, 52, 86).ToArgb() &&
        !ColorHex.TryParse("#12XY56", out _),
        "Hex color parsing did not accept supported formats or reject invalid input.");
    using (var colorPicker = new ColorPickerControl { Size = new Size(120, 100) })
    {
        colorPicker.CreateControl();
        colorPicker.SelectedColor = Color.FromArgb(128, Color.Black);
        var mouseDown = typeof(ColorPickerControl).GetMethod("OnMouseDown",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var mouseUp = typeof(ColorPickerControl).GetMethod("OnMouseUp",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        mouseDown.Invoke(colorPicker, [new MouseEventArgs(MouseButtons.Left, 1, 110, 0, 0)]);
        mouseUp.Invoke(colorPicker, [new MouseEventArgs(MouseButtons.Left, 1, 110, 0, 0)]);
        mouseDown.Invoke(colorPicker, [new MouseEventArgs(MouseButtons.Left, 1, 100, 0, 0)]);
        mouseUp.Invoke(colorPicker, [new MouseEventArgs(MouseButtons.Left, 1, 100, 0, 0)]);
        using var renderedPicker = new Bitmap(120, 100);
        colorPicker.DrawToBitmap(renderedPicker, new Rectangle(0, 0, 120, 100));
        Check(colorPicker.SelectedColor.ToArgb() == Color.FromArgb(128, 255, 0, 0).ToArgb(),
            "The hue strip and color field did not update the selected color while preserving alpha.");
    }
    using (var owner = new Form())
    {
        var unattachedWorkspace = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 2 };
        unattachedWorkspace.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 230));
        unattachedWorkspace.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        unattachedWorkspace.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 250));
        unattachedWorkspace.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        unattachedWorkspace.RowStyles.Add(new RowStyle(SizeType.Absolute, 180));
        owner.Show();
        using (var initialDockManager = new WorkspaceDockManager(owner, unattachedWorkspace,
        [
            new WorkspacePanelDefinition("tools", "Tools", new FlowLayoutPanel(), WorkspaceDockLocation.Left),
            new WorkspacePanelDefinition("layers", "Preview", new FlowLayoutPanel(), WorkspaceDockLocation.Right),
            new WorkspacePanelDefinition("timeline", "Animation", new TableLayoutPanel(), WorkspaceDockLocation.Bottom)
        ], null, (_, _) => { }))
        {
            owner.Controls.Add(unattachedWorkspace);
            Application.DoEvents();
            var zone = unattachedWorkspace.GetControlFromPosition(0, 0)!;
            var tabs = zone.Controls.OfType<TabControl>().Single();
            var tabStyles = (CreateParams)typeof(Control).GetProperty("CreateParams",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .GetValue(tabs)!;
            Check((tabStyles.Style & 0x00800000) == 0 && (tabStyles.ExStyle & 0x00000200) == 0 &&
                zone.Padding == new Padding(1) &&
                zone.BackColor == Color.FromArgb(58, 58, 74) &&
                tabs.TabPages[0].BackColor == Color.FromArgb(45, 45, 61),
                $"Dock panel outline mismatch: style={tabStyles.Style:X8}, exStyle={tabStyles.ExStyle:X8}, " +
                $"padding={zone.Padding}, zone={zone.BackColor}, page={tabs.TabPages[0].BackColor}.");
            using (var tabImage = new Bitmap(tabs.Width, tabs.Height))
            {
                tabs.DrawToBitmap(tabImage, new Rectangle(Point.Empty, tabImage.Size));
                Rectangle page = tabs.DisplayRectangle;
                Color borderPixel = tabImage.GetPixel(page.Left - 1, page.Top + page.Height / 2);
                Check(borderPixel.ToArgb() == Color.FromArgb(58, 58, 74).ToArgb(),
                    $"The rendered dock page border is still bright: {borderPixel}.");
            }
            Check(tabs.TabPages.Count == 1 && tabs.ItemSize.Width <= zone.ClientSize.Width,
                "Initial dock tab sizing did not stabilize within its dock zone.");
            owner.Width += 100;
            Application.DoEvents();
            Check(tabs.ItemSize.Width <= zone.ClientSize.Width,
                "Dock tab sizing did not stabilize after resizing the window.");

            var mouseDown = typeof(Control).GetMethod("OnMouseDown",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            Rectangle header = tabs.GetTabRect(0);
            var menuClick = new MouseEventArgs(MouseButtons.Left, 1, header.Right - 10,
                header.Top + header.Height / 2, 0);
            mouseDown.Invoke(tabs, [menuClick]);
            var menu = (ContextMenuStrip)tabs.GetType().GetField("dockMenu",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(tabs)!;
            Check(menu.Visible, "Clicking the dock menu button did not open its menu.");
            Check(PostMessage(owner.Handle, 0x0201, new IntPtr(1), IntPtr.Zero),
                "Could not post a click outside the dock menu.");
            Check(PostMessage(owner.Handle, 0x0202, IntPtr.Zero, IntPtr.Zero),
                "Could not post a mouse release outside the dock menu.");
            Application.DoEvents();
            Check(!menu.Visible && !menu.IsDisposed,
                "Closing the dock menu disposed it during Windows Forms menu processing.");
            mouseDown.Invoke(tabs, [menuClick]);
            Check(menu.Visible, "The dock menu could not be reopened after dismissal.");
            menu.Items.OfType<ToolStripMenuItem>().Single(item => item.Text == "Dock Right").PerformClick();
            menu.Close();
            Check(initialDockManager.GetPreferences().Single(preference => preference.Id == "tools").Location ==
                WorkspaceDockLocation.Right, "The reopened dock menu did not move the panel.");
        }
        owner.Controls.Remove(unattachedWorkspace);
        unattachedWorkspace.Dispose();

        var workspace = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 2 };
        workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
        workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 220));
        workspace.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        workspace.RowStyles.Add(new RowStyle(SizeType.Absolute, 240));
        owner.Controls.Add(workspace);
        Application.DoEvents();
        var definitions = new[]
        {
            new WorkspacePanelDefinition("tools", "Tools", new Panel(), WorkspaceDockLocation.Left),
            new WorkspacePanelDefinition("layers", "Preview", new Panel(), WorkspaceDockLocation.Right),
            new WorkspacePanelDefinition("timeline", "Animation", new Panel(), WorkspaceDockLocation.Bottom)
        };
        using var dockManager = new WorkspaceDockManager(owner, workspace, definitions, null, (_, _) => { });
        Check(workspace.ColumnStyles[0].Width == 230 && workspace.ColumnStyles[2].Width == 250 &&
            workspace.RowStyles[1].Height == Math.Clamp(workspace.ClientSize.Height / 2, 192, 225) &&
            workspace.GetRowSpan(workspace.GetControlFromPosition(0, 0)!) == 2 &&
            workspace.GetColumnSpan(workspace.GetControlFromPosition(1, 1)!) == 2,
            "The default workspace layout does not match the reference proportions.");
        dockManager.ApplyPreferences(dockManager.GetPreferences().Select(preference => preference.Id switch
        {
            "tools" => preference with { Location = WorkspaceDockLocation.Right },
            "layers" => preference with { Location = WorkspaceDockLocation.Left },
            "timeline" => preference with { Visible = false },
            _ => preference
        }).ToList());
        var dockedPreferences = dockManager.GetPreferences().ToDictionary(preference => preference.Id);
        Check(dockedPreferences["tools"].Location == WorkspaceDockLocation.Right &&
            dockedPreferences["layers"].Location == WorkspaceDockLocation.Left &&
            !dockedPreferences["timeline"].Visible,
            "Workspace preferences did not move or hide docked panels.");
        dockManager.DragFinished("tools", WorkspaceDockLocation.Right, DragDropEffects.None);
        Check(dockManager.GetPreferences().Single(preference => preference.Id == "tools").Location ==
            WorkspaceDockLocation.Floating,
            "Dragging a docked panel outside the zones did not float it.");
        dockManager.DockPanel("tools", WorkspaceDockLocation.Left);
        Application.DoEvents();
        Check(dockManager.GetPreferences().Single(preference => preference.Id == "tools").Location ==
            WorkspaceDockLocation.Left,
            "A floating panel did not redock into a workspace zone.");
        dockManager.ApplyPreferences(dockedPreferences.Values.Select(preference =>
            preference.Id == "timeline" ? preference with { Visible = true } : preference).ToList());
        Check(dockManager.GetPreferences().Single(preference => preference.Id == "timeline").Visible,
            "Workspace preferences did not restore a hidden panel.");
        dockManager.SetPanelVisibility("tools", false);
        Check(!dockManager.GetPreferences().Single(preference => preference.Id == "tools").Visible,
            "The panel hide action did not update visibility.");
        dockManager.SetPanelVisibility("tools", true);
        Check(dockManager.GetPreferences().Single(preference => preference.Id == "tools").Visible,
            "A hidden panel could not be restored.");
    }

    Form1 CreateTestForm() => new(
        new RecentProjectStore(Path.Combine(formStateDirectory, "recent.json")),
        new RecoveryStore(Path.Combine(formStateDirectory, "recovery")),
        new PaletteStore(Path.Combine(formStateDirectory, "palette.json")),
        new WorkspacePreferencesStore(Path.Combine(formStateDirectory, "workspace.json")));
    string savedRecentsDirectory = Path.Combine(formStateDirectory, "saved-recents");
    Directory.CreateDirectory(savedRecentsDirectory);
    string savedProjectPath = Path.Combine(savedRecentsDirectory, "Saved Project.zbit");
    using (var savedProject = new PixelProject("Saved Project", 2, 2))
    {
        PixelProjectFile.Save(savedProject, savedProjectPath, false);
        var savedRecentStore = new RecentProjectStore(Path.Combine(savedRecentsDirectory, "recent.json"));
        savedRecentStore.Save([RecentProjectStore.CreateEntry(savedProject)]);
        using var unsavedProject = new PixelProject("Unsaved Draft", 2, 2);
        using var recentForm = new Form1(savedRecentStore,
            new RecoveryStore(Path.Combine(savedRecentsDirectory, "recovery")),
            new PaletteStore(Path.Combine(savedRecentsDirectory, "palette.json")),
            new WorkspacePreferencesStore(Path.Combine(savedRecentsDirectory, "workspace.json")));
        var recentProjectsForTest = (List<PixelProject>)typeof(Form1).GetField("recentProjects",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(recentForm)!;
        recentProjectsForTest.Add(unsavedProject);
        typeof(Form1).GetMethod("ShowMainMenu",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(recentForm, null);
        Button[] recentButtons = ControlsWithin(recentForm).OfType<Button>().ToArray();
        Check(recentButtons.Any(button => button.Text == "Saved Project") &&
            recentButtons.All(button => button.Text != "Unsaved Draft"),
            "The recent-project list includes unsaved projects or omits saved projects.");
    }
    using (var moveProject = new PixelProject("Move Outside Canvas", 16, 16))
    using (Form1 moveForm = CreateTestForm())
    {
        moveProject.Image.SetPixel(0, 0, Color.Red);
        moveForm.StartPosition = FormStartPosition.Manual;
        moveForm.Bounds = new Rectangle(100, 100, 900, 600);
        moveForm.Show();
        typeof(Form1).GetMethod("ShowProject",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(moveForm, [moveProject]);
        Application.DoEvents();
        Control canvas = ControlsWithin(moveForm).Single(control => control.GetType().Name == "EditorCanvas");
        Type canvasType = canvas.GetType();
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        canvasType.GetMethod("SetActualSize", flags)!.Invoke(canvas, null);
        canvasType.GetProperty("IsMove", flags)!.SetValue(canvas, true);
        RectangleF canvasBounds = (RectangleF)canvasType.GetProperty("ViewBounds", flags)!.GetValue(canvas)!;
        Point start = new((int)Math.Floor(canvasBounds.Left) - 3, (int)Math.Floor(canvasBounds.Top) + 2);
        Point end = new(start.X + 5, start.Y);
        var mouseDown = canvasType.GetMethod("OnMouseDown", flags)!;
        var mouseMove = canvasType.GetMethod("OnMouseMove", flags)!;
        var mouseUp = canvasType.GetMethod("OnMouseUp", flags)!;
        mouseDown.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, start.X, start.Y, 0)]);
        mouseMove.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 0, end.X, end.Y, 0)]);
        mouseUp.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, end.X, end.Y, 0)]);
        Check(moveProject.Image.GetPixel(5, 0).ToArgb() == Color.Red.ToArgb(),
            "The move tool did not move the active layer when dragging from outside the canvas.");

        canvasType.GetProperty("IsMove", flags)!.SetValue(canvas, false);
        canvasType.GetProperty("IsSelect", flags)!.SetValue(canvas, true);
        Point selectionStart = new((int)Math.Floor(canvasBounds.Left) - 3, (int)Math.Floor(canvasBounds.Top) + 2);
        Point selectionEnd = new((int)Math.Ceiling(canvasBounds.Left) + 4, selectionStart.Y);
        mouseDown.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, selectionStart.X, selectionStart.Y, 0)]);
        mouseMove.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 0, selectionEnd.X, selectionEnd.Y, 0)]);
        mouseUp.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, selectionEnd.X, selectionEnd.Y, 0)]);
        Rectangle selected = (Rectangle)canvasType.GetProperty("Selection", flags)!.GetValue(canvas)!;
        Check(selected.X == 0 && selected.Right == 5,
            "A rectangular selection could not be dragged in from outside the canvas.");
        canvasType.GetMethod("ClearSelection", flags)!.Invoke(canvas, null);
        Point insideStart = new((int)Math.Ceiling(canvasBounds.Left) + 10, selectionStart.Y);
        Point outsideEnd = new((int)Math.Ceiling(canvasBounds.Right) + 3, selectionStart.Y);
        mouseDown.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, insideStart.X, insideStart.Y, 0)]);
        mouseMove.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 0, outsideEnd.X, outsideEnd.Y, 0)]);
        mouseUp.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, outsideEnd.X, outsideEnd.Y, 0)]);
        selected = (Rectangle)canvasType.GetProperty("Selection", flags)!.GetValue(canvas)!;
        Check(selected.X > 0 && selected.Right == moveProject.Width,
            "Dragging a rectangular selection outside the canvas did not extend it to the edge.");
        canvasType.GetMethod("ClearSelection", flags)!.Invoke(canvas, null);
        canvasType.GetMethod("SetSelection", flags)!.Invoke(canvas, [new Rectangle(5, 0, 1, 1)]);
        var deleteKey = new KeyEventArgs(Keys.Delete);
        typeof(Form1).GetMethod("OnKeyDown", flags)!.Invoke(moveForm, [deleteKey]);
        Check(moveProject.Image.GetPixel(5, 0).A == 0 && deleteKey.SuppressKeyPress,
            "Pressing Delete did not clear the selected pixels.");
        Control toolbarButton = ControlsWithin(moveForm).Single(control => control.AccessibleName == "New project");
        var toolbar = (ScrollableControl)toolbarButton.Parent!;
        int zoomTools = ControlsWithin(moveForm).Count(control => control.AccessibleName == "Zoom");
        string zoomButtonTexts = string.Join(",", toolbar.Controls.OfType<Button>()
            .Where(button => button.AccessibleName != "New project").Select(button => button.Text));
        Check(toolbar.Controls.OfType<Button>().Where(button => button.AccessibleName != "New project")
                .All(button => button.Text is not ("+" or "-")) &&
            zoomTools == 1,
            $"Expected one canvas zoom tool without +/- buttons; found {zoomTools} tools and buttons [{zoomButtonTexts}].");

        var zoomAtPointer = canvasType.GetMethod("ZoomAtPointer", flags)!;
        float initialZoom = (float)canvasType.GetProperty("Zoom", flags)!.GetValue(canvas)!;
        Point zoomAnchor = new((int)canvasBounds.Left, (int)canvasBounds.Top);
        zoomAtPointer.Invoke(canvas, [zoomAnchor, Keys.None]);
        float zoomedIn = (float)canvasType.GetProperty("Zoom", flags)!.GetValue(canvas)!;
        zoomAtPointer.Invoke(canvas, [zoomAnchor, Keys.Alt]);
        float zoomedBack = (float)canvasType.GetProperty("Zoom", flags)!.GetValue(canvas)!;
        Check(zoomedIn > initialZoom && Math.Abs(zoomedBack - initialZoom) < 0.001f,
            "Zoom click and Alt-click did not zoom in and out at the pointer.");
    }
    using (var editorProject = new PixelProject("Layout", 32, 32))
    {
        for (int index = 0; index < 7; index++) editorProject.AddFrame();
        editorProject.MarkSaved(Path.Combine(formStateDirectory, "layout.zbit"));
        using (Form1 editor = CreateTestForm())
        {
            editor.StartPosition = FormStartPosition.Manual;
            editor.Bounds = new Rectangle(100, 100, 900, 600);
            editor.Show();
            typeof(Form1).GetMethod("ShowProject",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(editor, [editorProject]);
            Application.DoEvents();
            Control toolbarButton = ControlsWithin(editor).Single(control => control.AccessibleName == "New project");
            var toolbar = (ScrollableControl)toolbarButton.Parent!;
            var animationControls = (ScrollableControl)ControlsWithin(editor)
                .Single(control => control.AccessibleName == "Animation controls");
            var frameStrip = (ScrollableControl)ControlsWithin(editor)
                .Single(control => control.AccessibleName == "Animation frames");
            Check(toolbarButton.Bottom <= toolbar.ClientSize.Height && toolbar.HorizontalScroll.Visible,
                "The compact toolbar clips its buttons or cannot scroll.");
            Check(frameStrip.HorizontalScroll.Visible && animationControls.HorizontalScroll.Visible &&
                frameStrip.Controls[0].Bottom <= frameStrip.ClientSize.Height,
                "The compact timeline hides its frames or cannot scroll its controls.");
            editor.Bounds = new Rectangle(100, 100, 700, 450);
            Application.DoEvents();
            Control frameCard = frameStrip.Controls[0];
            Check(toolbarButton.Bottom <= toolbar.ClientSize.Height && frameCard.Bottom <= frameStrip.ClientSize.Height,
                "The minimum-size window clips the toolbar or animation frames.");
            Check(frameCard.Text.Contains("100 ms") && frameStrip.HorizontalScroll.Visible,
                "The compact frame cards hide their duration or cannot scroll.");
            editor.Bounds = new Rectangle(100, 100, 900, 600);
            editor.WindowState = FormWindowState.Maximized;
            Application.DoEvents();
            editor.WindowState = FormWindowState.Minimized;
            Application.DoEvents();
            editor.Close();
        }
        Check(new WorkspacePreferencesStore(Path.Combine(formStateDirectory, "workspace.json"))
            .Load()?.Panels.Count > 0, "Saving the window state discarded dock preferences.");
        using (Form1 editor = CreateTestForm())
        {
            editor.Show();
            Application.DoEvents();
            Check(editor.WindowState == FormWindowState.Maximized &&
                editor.RestoreBounds.Size == new Size(900, 600),
                "The maximized state or normal restore size was not remembered after minimizing.");
            editor.WindowState = FormWindowState.Normal;
            editor.Bounds = new Rectangle(110, 110, 750, 500);
            Application.DoEvents();
            editor.Close();
        }
        using (Form1 editor = CreateTestForm())
        {
            editor.Show();
            Application.DoEvents();
            Check(editor.WindowState == FormWindowState.Normal && editor.Size == new Size(750, 500),
                "The normal window size was not remembered.");
            editor.Close();
        }
    }
    string formRecoveryDirectory = Path.Combine(formStateDirectory, "recovery");
    Guid deferredId = Guid.NewGuid();
    using (var crashedSession = new RecoveryStore(formRecoveryDirectory))
    using (var pendingProject = new PixelProject("Deferred recovery", 2, 2))
    {
        crashedSession.StartSession();
        crashedSession.SaveSnapshot(pendingProject, deferredId);
    }
    int recoveryDialogs = 0;
    using (var dismissRecovery = new System.Windows.Forms.Timer { Interval = 30 })
    {
        dismissRecovery.Tick += (_, _) =>
        {
            Form? dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(form => form.Text == "Project Recovery");
            if (dialog is null) return;
            recoveryDialogs++;
            dialog.DialogResult = DialogResult.Cancel;
        };
        dismissRecovery.Start();
        using (Form1 editor = CreateTestForm())
        {
            editor.Show();
            Application.DoEvents();
            Check(recoveryDialogs == 1, "A crashed session did not prompt for recovery.");
            editor.Close();
        }
        using (Form1 editor = CreateTestForm())
        {
            editor.Show();
            System.Threading.Thread.Sleep(60);
            Application.DoEvents();
            Check(recoveryDialogs == 1, "A normal exit incorrectly prompted for recovery on the next launch.");
            ControlsWithin(editor).OfType<Button>().Single(button => button.Text == "Recover Autosaves...").PerformClick();
            Check(recoveryDialogs == 2, "Deferred autosaves were not available from the project screen.");
            editor.Close();
        }
        dismissRecovery.Stop();
    }
    Check(new RecoveryStore(formRecoveryDirectory).LoadPending().Single().Id == deferredId,
        "Closing normally deleted a deferred recovery snapshot.");

    using var project = new PixelProject("Saved layers", 2, 2);
    Draw(project, Color.Red);
    project.AddLayer();
    project.RenameLayer("Overlay");
    Draw(project, Color.Blue);
    project.SetLayerOpacity(128);
    project.SetLayerLocked(true);
    ProjectGridSettings expectedGrid = project.GridSettings with
    {
        Mode = ProjectGridMode.Isometric,
        TileWidth = 96,
        TileHeight = 48,
        Origin = new Point(17, 9),
        Visible = true,
        HighlightOrigin = false,
        ColorArgb = Color.FromArgb(120, 25, 100, 220).ToArgb(),
        SubdivisionColorArgb = Color.FromArgb(85, 180, 90, 40).ToArgb(),
        HorizontalDivisions = 3,
        VerticalDivisions = 2,
        ShowSubdivisions = true,
        SnapMode = GridSnapMode.Subdivision
    };
    project.SetGridSettings(expectedGrid);
    PixelProjectFile.Save(project, path, false);
    using (PixelProject reopened = PixelProjectFile.Load(path))
    {
        Check(reopened.Layers.Count == 2 && reopened.ActiveLayer.Name == "Overlay" &&
            reopened.ActiveLayer.Locked && reopened.ActiveLayer.Visible && reopened.ActiveLayer.Opacity == 128,
            "Layer metadata did not round-trip.");
        Check(reopened.Layers[0].Image.GetPixel(0, 0).ToArgb() == Color.Red.ToArgb() &&
            reopened.Layers[1].Image.GetPixel(0, 0).ToArgb() == Color.Blue.ToArgb(), "Saving flattened editable layers.");
        Check(reopened.GridSettings == expectedGrid && !reopened.IsDirty && !reopened.HasEdits,
            "Grid settings did not round-trip as saved project metadata.");
        PixelProjectFile.ExportPng(reopened, pngPath, false);
        using (var png = new Bitmap(pngPath))
        {
            Color pixel = png.GetPixel(0, 0);
            Check(pixel.A == 255 && Math.Abs(pixel.R - 127) <= 1 && Math.Abs(pixel.B - 128) <= 1,
                "PNG export did not flatten layers correctly.");
        }
        reopened.SetLayerLocked(false);
        using var before = reopened.CreateComposite();
        reopened.MergeDown();
        using var after = reopened.CreateComposite();
        Check(reopened.Layers.Count == 1 && before.GetPixel(0, 0).ToArgb() == after.GetPixel(0, 0).ToArgb(),
            "Merge changed the composite.");
        reopened.Undo();
        Check(reopened.Layers.Count == 2 && reopened.Layers[1].Opacity == 128, "Undo did not restore merged layers.");
        reopened.Redo();
        Check(reopened.Layers.Count == 1, "Redo did not restore the merge.");
    }

    project.SetLayerVisible(false);
    PixelProjectFile.Save(project, path, true);
    using (PixelProject reopened = PixelProjectFile.Load(path))
    {
        Check(!reopened.ActiveLayer.Visible, "Hidden layer state did not round-trip.");
        CheckComposite(reopened, 255, 0);
    }

    var recoveryStore = new RecoveryStore(recoveryDirectory);
    Guid recoveryId = Guid.NewGuid();
    using (var recoverable = new PixelProject("Recovery", 2, 2))
    {
        Draw(recoverable, Color.Red);
        PixelProjectFile.Save(recoverable, recoveryOriginalPath, false);
        Draw(recoverable, Color.Blue);
        recoveryStore.SaveSnapshot(recoverable, recoveryId);
        Check(recoverable.IsDirty && recoverable.FilePath == recoveryOriginalPath,
            "Writing a recovery snapshot changed the project's save path or dirty state.");
        RecoveryEntry recoveryEntry = new RecoveryStore(recoveryDirectory).LoadPending().Single();
        Check(recoveryEntry.Id == recoveryId && recoveryEntry.OriginalPath == recoveryOriginalPath,
            "Recovery metadata did not preserve the project identity and original path.");
        using PixelProject recovered = PixelProjectFile.Load(recoveryStore.GetSnapshotPath(recoveryId));
        recovered.MarkRecovered(recoveryEntry.OriginalPath);
        Check(recovered.IsDirty && recovered.FilePath == recoveryOriginalPath &&
            recovered.Image.GetPixel(0, 0).ToArgb() == Color.Blue.ToArgb(),
            "Recovered artwork, source path, or dirty state was not restored.");
        PixelProjectFile.Save(recovered, recoveryOriginalPath, true);
        Check(!recovered.IsDirty, "Saving a recovered project did not clear its recovered dirty state.");
        recoveryStore.Remove(recoveryId);
        Check(new RecoveryStore(recoveryDirectory).LoadPending().Count == 0,
            "Removing a recovery entry left it pending.");
    }

    using (var recoverable = new PixelProject("Crash session", 2, 2))
    {
        Guid id = Guid.NewGuid();
        using var crashed = new RecoveryStore(recoveryDirectory);
        crashed.StartSession();
        crashed.SaveSnapshot(recoverable, id);
        using (var concurrent = new RecoveryStore(recoveryDirectory))
        {
            concurrent.StartSession();
            Check(!concurrent.IsFromCrashedSession(concurrent.LoadPending().Single()),
                "A running session was mistaken for a crash.");
            concurrent.EndSession();
        }
        crashed.Dispose();
        using (var afterCrash = new RecoveryStore(recoveryDirectory))
        {
            afterCrash.StartSession();
            Check(afterCrash.IsFromCrashedSession(afterCrash.LoadPending().Single()),
                "A crashed session's snapshot was not offered for recovery.");
            afterCrash.EndSession();
        }
        using (var afterCleanExit = new RecoveryStore(recoveryDirectory))
        {
            afterCleanExit.StartSession();
            RecoveryEntry deferred = afterCleanExit.LoadPending().Single();
            Check(!afterCleanExit.IsFromCrashedSession(deferred),
                "A deferred recovery was offered automatically after a clean exit.");
            Check(deferred.Id == id, "A deferred recovery snapshot was deleted on clean exit.");
            afterCleanExit.Remove(id);
            afterCleanExit.EndSession();
        }
    }

    using (var activeStroke = new PixelProject("Active stroke", 2, 2))
    {
        activeStroke.BeginStroke(Color.Red);
        Check(activeStroke.HasActiveStroke, "An active drawing stroke was not exposed to autosave.");
        activeStroke.EndStroke();
        Check(!activeStroke.HasActiveStroke, "Ending a drawing stroke did not clear its active state.");
    }

    using (var stream = File.Create(legacyPath))
    using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
    {
        using (var writer = new StreamWriter(archive.CreateEntry("manifest.json").Open()))
            writer.Write("{\"Version\":1,\"Name\":\"Legacy\",\"Width\":2,\"Height\":2}");
        using Stream artwork = archive.CreateEntry("artwork.png").Open();
        project.Layers[0].Image.Save(artwork, ImageFormat.Png);
    }
    using PixelProject legacy = PixelProjectFile.Load(legacyPath);
    Check(legacy.Layers.Count == 1 && legacy.Image.GetPixel(0, 0).ToArgb() == Color.Red.ToArgb(),
        "Version 1 project did not open as a single layer.");
    using (var stream = File.Create(version2Path))
    using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
    {
        using (var writer = new StreamWriter(archive.CreateEntry("manifest.json").Open()))
            writer.Write("{\"Version\":2,\"Name\":\"Version 2\",\"Width\":2,\"Height\":2,\"Layers\":[{\"Name\":\"Base\",\"Visible\":true,\"Locked\":false,\"Opacity\":255}],\"ActiveLayer\":0}");
        using Stream artwork = archive.CreateEntry("layers/0.png").Open();
        project.Layers[0].Image.Save(artwork, ImageFormat.Png);
    }
    using (PixelProject version2 = PixelProjectFile.Load(version2Path))
        Check(version2.Layers.Count == 1 && version2.GridSettings.Mode == ProjectGridMode.Standard,
            "Version 2 project did not retain the default standard grid.");
    using (var stream = File.Create(version3Path))
    using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
    {
        using (var writer = new StreamWriter(archive.CreateEntry("manifest.json").Open()))
            writer.Write("{\"Version\":3,\"Name\":\"Version 3\",\"Width\":2,\"Height\":2,\"Layers\":[{\"Name\":\"Base\",\"Visible\":true,\"Locked\":false,\"Opacity\":255}],\"ActiveLayer\":0,\"Grid\":{\"Mode\":\"Isometric\",\"TileWidth\":96,\"TileHeight\":48,\"OriginX\":1,\"OriginY\":1,\"Visible\":true,\"HighlightOrigin\":true,\"ColorArgb\":-1}}");
        using Stream artwork = archive.CreateEntry("layers/0.png").Open();
        project.Layers[0].Image.Save(artwork, ImageFormat.Png);
    }
    using (PixelProject version3 = PixelProjectFile.Load(version3Path))
        Check(version3.GridSettings.Mode == ProjectGridMode.Isometric &&
            version3.GridSettings.HorizontalDivisions == 1 && version3.GridSettings.VerticalDivisions == 1 &&
            !version3.GridSettings.ShowSubdivisions && version3.GridSettings.SnapMode == GridSnapMode.Off,
            "Version 3 grid settings did not migrate to version 5 defaults.");
    using (var stream = File.Create(version4Path))
    using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
    {
        using (var writer = new StreamWriter(archive.CreateEntry("manifest.json").Open()))
            writer.Write("{\"Version\":4,\"Name\":\"Version 4\",\"Width\":2,\"Height\":2,\"Layers\":[{\"Name\":\"Base\",\"Visible\":true,\"Locked\":false,\"Opacity\":255}],\"ActiveLayer\":0,\"Grid\":{\"Mode\":\"Isometric\",\"TileWidth\":64,\"TileHeight\":32,\"OriginX\":1,\"OriginY\":1,\"Visible\":true,\"HighlightOrigin\":true,\"ColorArgb\":-1,\"HorizontalDivisions\":3,\"VerticalDivisions\":2,\"ShowSubdivisions\":true,\"SnapMode\":\"Tile\"}}");
        using Stream artwork = archive.CreateEntry("layers/0.png").Open();
        project.Layers[0].Image.Save(artwork, ImageFormat.Png);
    }
    using (PixelProject version4 = PixelProjectFile.Load(version4Path))
        Check(version4.GridSettings.HorizontalDivisions == 3 && version4.GridSettings.VerticalDivisions == 2 &&
            version4.GridSettings.ShowSubdivisions && version4.GridSettings.SnapMode == GridSnapMode.Tile &&
            version4.GridSettings.SubdivisionColorArgb == Color.FromArgb(127, 255, 255, 255).ToArgb(),
            "Version 4 subdivision settings did not migrate to the new color setting.");

    using (var animation = new PixelProject("Animation", 2, 2))
    {
        Draw(animation, Color.Red);
        animation.AddLayer();
        animation.RenameLayer("Ink");
        animation.SetLayerOpacity(180);
        animation.SelectLayer(animation.Layers[0]);
        animation.RenameFrame("Idle");
        animation.SetFrameDuration(120);
        animation.DuplicateFrame();
        Check(animation.Frames.Count == 2 && animation.ActiveFrameIndex == 1 &&
            animation.ActiveFrame.Name == "Idle copy" && animation.ActiveFrame.DurationMilliseconds == 120,
            "Duplicating a frame did not copy its metadata.");
        animation.BeginStroke(Color.Blue);
        animation.DrawLine(new Point(1, 1), new Point(1, 1));
        animation.EndStroke();
        animation.SelectFrame(0);
        Check(!animation.CanUndo && animation.Image.GetPixel(0, 0).ToArgb() == Color.Red.ToArgb() &&
            animation.Image.GetPixel(1, 1).A == 0 && animation.ActiveLayer.Name == "Layer 1",
            "Switching frames did not preserve independent artwork or clear frame-local history.");
        animation.AddFrame();
        Check(animation.Frames.Count == 3 && animation.ActiveFrameIndex == 1 &&
            animation.Image.GetPixel(0, 0).A == 0 && animation.Layers.Count == 2,
            "Adding a frame did not create an empty frame with a matching layer structure.");
        animation.RenameFrame("Attack");
        animation.SetFrameDuration(75);
        animation.MoveFrame(-1);
        Check(animation.ActiveFrameIndex == 0 && animation.ActiveFrame.Name == "Attack",
            "Reordering a frame changed the active frame.");
        animation.MoveFrame(1);
        animation.DeleteFrame();
        Check(animation.Frames.Count == 2 && animation.ActiveFrameIndex == 1 &&
            animation.ActiveFrame.Name == "Idle copy",
            "Deleting a frame did not select a valid neighboring frame.");
        PixelProjectFile.Save(animation, animationPath, false);
        using PixelProject reopenedAnimation = PixelProjectFile.Load(animationPath);
        Check(reopenedAnimation.Frames.Count == 2 && reopenedAnimation.ActiveFrameIndex == 1 &&
            reopenedAnimation.ActiveFrame.Name == "Idle copy" &&
            reopenedAnimation.Frames[0].DurationMilliseconds == 120 &&
            reopenedAnimation.Layers.Count == 2 && reopenedAnimation.Layers[1].Name == "Ink" &&
            reopenedAnimation.Layers[1].Opacity == 180 && reopenedAnimation.ActiveLayer.Name == "Layer 1" &&
            reopenedAnimation.Frames[0].Layers[0].Image.GetPixel(0, 0).ToArgb() == Color.Red.ToArgb() &&
            reopenedAnimation.Frames[1].Layers[0].Image.GetPixel(1, 1).ToArgb() == Color.Blue.ToArgb(),
            "Animation frames did not save and reopen with independent artwork and timing.");
        Check(PixelProjectFile.GetSafeFrameFileName("Frame: 1.", 1) == "Frame_ 1" &&
            PixelProjectFile.GetSafeFrameFileName("CON", 2) == "CON_" &&
            PixelProjectFile.GetSafeFrameFileName("CON.notes", 3) == "CON_.notes" &&
            PixelProjectFile.GetSafeFrameFileName(null, 4) == "Frame 004",
            "Frame export filename handling did not preserve safe names or handle unsafe and missing names.");
        int selectedFrameBeforeExport = animation.ActiveFrameIndex;
        PixelProjectFile.ExportFramePng(animation, animation.Frames[0], idleFramePngPath, false);
        PixelProjectFile.ExportFramePng(animation, animation.Frames[1], idleCopyFramePngPath, false);
        using (var idlePng = new Bitmap(idleFramePngPath))
        using (var idleCopyPng = new Bitmap(idleCopyFramePngPath))
            Check(idlePng.GetPixel(0, 0).ToArgb() == Color.Red.ToArgb() &&
                idlePng.GetPixel(1, 1).A == 0 &&
                idleCopyPng.GetPixel(0, 0).ToArgb() == Color.Red.ToArgb() &&
                idleCopyPng.GetPixel(1, 1).ToArgb() == Color.Blue.ToArgb() &&
                animation.ActiveFrameIndex == selectedFrameBeforeExport,
                "Exporting individual frames flattened the wrong frame or changed the selected frame.");
        PixelProjectFile.ExportSpriteSheetPng(animation, sheetPath, false, false, columns: 2, scale: 2);
        using (var sheet = new Bitmap(sheetPath))
        using (JsonDocument metadata = JsonDocument.Parse(File.ReadAllText(sheetMetadataPath)))
        {
            JsonElement root = metadata.RootElement;
            JsonElement exportedFrames = root.GetProperty("frames");
            Check(sheet.Width == 8 && sheet.Height == 4 &&
                sheet.GetPixel(0, 0).ToArgb() == Color.Red.ToArgb() &&
                sheet.GetPixel(6, 2).ToArgb() == Color.Blue.ToArgb() &&
                sheet.GetPixel(2, 2).A == 0 &&
                root.GetProperty("frameWidth").GetInt32() == 4 &&
                root.GetProperty("frameHeight").GetInt32() == 4 &&
                exportedFrames[1].GetProperty("name").GetString() == "Idle copy" &&
                exportedFrames[1].GetProperty("durationMilliseconds").GetInt32() == 120 &&
                exportedFrames[1].GetProperty("x").GetInt32() == 4,
                "Sprite-sheet pixels or companion frame metadata were incorrect.");
        }
        PixelProjectFile.ExportGif(animation, gifPath, false);
        using (var gif = new Bitmap(gifPath))
        {
            FrameDimension time = FrameDimension.Time;
            Check(gif.GetFrameCount(time) == 2,
                "Animated GIF did not contain every project frame.");
            gif.SelectActiveFrame(time, 0);
            Check(gif.GetPixel(0, 0).ToArgb() == Color.Red.ToArgb() && gif.GetPixel(1, 1).A == 0,
                "Animated GIF did not preserve first-frame colors or transparency.");
            gif.SelectActiveFrame(time, 1);
            Check(gif.GetPixel(1, 1).ToArgb() == Color.Blue.ToArgb(),
                "Animated GIF did not preserve the second frame's artwork.");
            PropertyItem delayProperty = gif.GetPropertyItem(0x5100)
                ?? throw new Exception("Animated GIF frame delay metadata was missing.");
            byte[] delays = delayProperty.Value
                ?? throw new Exception("Animated GIF frame delay metadata was missing.");
            Check(BitConverter.ToInt32(delays, 0) == 12 && BitConverter.ToInt32(delays, 4) == 12,
                "Animated GIF did not preserve frame durations.");
        }
        using (var colorProject = new PixelProject("GIF palette", 128, 128))
        {
            var random = new Random(23);
            for (int y = 0; y < colorProject.Height; y++)
                for (int x = 0; x < colorProject.Width; x++)
                    colorProject.Image.SetPixel(x, y, Color.FromArgb(255,
                        random.Next(256), random.Next(256), random.Next(256)));
            PixelProjectFile.ExportGif(colorProject, quantizedGifPath, false);
            using var quantizedGif = new Bitmap(quantizedGifPath);
            Check(quantizedGif.Width == 128 && quantizedGif.Height == 128 &&
                quantizedGif.GetFrameCount(FrameDimension.Time) == 1,
                "Quantized GIF dimensions or frame structure were invalid.");
            for (int y = 0; y < colorProject.Height; y += 7)
            {
                for (int x = 0; x < colorProject.Width; x += 7)
                {
                    Color expected = colorProject.Image.GetPixel(x, y);
                    Color actual = quantizedGif.GetPixel(x, y);
                    Check(Math.Abs(expected.R - actual.R) <= 55 &&
                        Math.Abs(expected.G - actual.G) <= 55 &&
                        Math.Abs(expected.B - actual.B) <= 55,
                        $"Quantized GIF pixel ({x},{y}) differed: expected {expected}, decoded {actual}.");
                }
            }
        }
        try { animation.DeleteFrame(); animation.DeleteFrame(); throw new Exception("The last frame was deleted."); }
        catch (InvalidOperationException) { }
    }

    using (var clipboardProject = new PixelProject("Frame clipboard", 2, 2))
    {
        PixelLayer sourceBase = clipboardProject.ActiveLayer;
        Draw(clipboardProject, Color.Red);
        clipboardProject.AddLayer();
        PixelLayer sourceOverlay = clipboardProject.ActiveLayer;
        clipboardProject.RenameLayer("Ink");
        Draw(clipboardProject, Color.Blue);
        clipboardProject.SetLayerVisible(false);
        clipboardProject.SetLayerLocked(true);
        clipboardProject.SetLayerOpacity(128);
        clipboardProject.SelectLayer(sourceBase);
        clipboardProject.RenameFrame("Source");
        clipboardProject.SetFrameDuration(140);
        clipboardProject.MarkSaved("frame-clipboard.zbit");
        using PixelFrameClipboard clipboard = clipboardProject.CopyFrameContents();
        Check(!clipboardProject.IsDirty && clipboard.ActiveLayerIndex == 0 &&
            clipboard.Layers[1].Image.GetPixel(0, 0).ToArgb() == Color.Blue.ToArgb() &&
            !clipboard.Layers[1].Visible && clipboard.Layers[1].Locked && clipboard.Layers[1].Opacity == 128,
            "Copying frame contents changed project state or lost source layer state.");

        clipboardProject.AddFrame();
        clipboardProject.RenameFrame("Target");
        clipboardProject.SetFrameDuration(350);
        PixelLayer targetOverlay = clipboardProject.Layers[1];
        clipboardProject.SelectLayer(targetOverlay);
        clipboardProject.SetLayerVisible(true);
        clipboardProject.SetLayerLocked(false);
        clipboardProject.SetLayerOpacity(255);
        clipboardProject.SelectLayer(clipboardProject.Layers[0]);
        clipboardProject.PasteFrameContents(clipboard);
        Check(clipboardProject.ActiveFrame.Name == "Target" &&
            clipboardProject.ActiveFrame.DurationMilliseconds == 350 &&
            clipboardProject.Layers.Count == 2 && clipboardProject.ActiveLayer == clipboardProject.Layers[0] &&
            clipboardProject.Layers[0].Image.GetPixel(0, 0).ToArgb() == Color.Red.ToArgb() &&
            clipboardProject.Layers[1].Image.GetPixel(0, 0).ToArgb() == Color.Blue.ToArgb() &&
            !clipboardProject.Layers[1].Visible && clipboardProject.Layers[1].Locked &&
            clipboardProject.Layers[1].Opacity == 128,
            "Pasting frame contents failed to copy artwork/layer state or changed destination metadata.");

        clipboardProject.BeginStroke(Color.Green);
        clipboardProject.DrawLine(new Point(1, 1), new Point(1, 1));
        clipboardProject.EndStroke();
        Check(sourceBase.Image.GetPixel(1, 1).A == 0,
            "Pasted frame contents share artwork with the source frame.");
        clipboardProject.Undo();
        clipboardProject.Undo();
        Check(clipboardProject.ActiveFrame.Name == "Target" &&
            clipboardProject.ActiveFrame.DurationMilliseconds == 350 &&
            clipboardProject.Layers[0].Image.GetPixel(0, 0).A == 0 &&
            clipboardProject.Layers[1].Visible && !clipboardProject.Layers[1].Locked &&
            clipboardProject.Layers[1].Opacity == 255,
            "Undo did not restore the destination frame's previous contents.");
        clipboardProject.Redo();
        Check(clipboardProject.Layers[0].Image.GetPixel(0, 0).ToArgb() == Color.Red.ToArgb() &&
            !clipboardProject.Layers[1].Visible && clipboardProject.Layers[1].Opacity == 128,
            "Redo did not restore copied frame contents.");

        using var differentSizeProject = new PixelProject("Different size", 3, 2);
        try
        {
            differentSizeProject.PasteFrameContents(clipboard);
            throw new Exception("Frame contents were pasted into a mismatched canvas.");
        }
        catch (ArgumentException) { }
    }
}
finally
{
    if (File.Exists(path)) File.Delete(path);
    if (File.Exists(offCanvasPath)) File.Delete(offCanvasPath);
    if (File.Exists(recoveryOriginalPath)) File.Delete(recoveryOriginalPath);
    if (File.Exists(palettePath)) File.Delete(palettePath);
    if (File.Exists(workspacePath)) File.Delete(workspacePath);
    if (File.Exists(legacyPath)) File.Delete(legacyPath);
    if (File.Exists(version2Path)) File.Delete(version2Path);
    if (File.Exists(version3Path)) File.Delete(version3Path);
    if (File.Exists(version4Path)) File.Delete(version4Path);
    if (File.Exists(animationPath)) File.Delete(animationPath);
    if (File.Exists(idleFramePngPath)) File.Delete(idleFramePngPath);
    if (File.Exists(idleCopyFramePngPath)) File.Delete(idleCopyFramePngPath);
    if (File.Exists(pngPath)) File.Delete(pngPath);
    if (File.Exists(gifPath)) File.Delete(gifPath);
    if (File.Exists(quantizedGifPath)) File.Delete(quantizedGifPath);
    if (File.Exists(sheetPath)) File.Delete(sheetPath);
    if (File.Exists(sheetMetadataPath)) File.Delete(sheetMetadataPath);
    if (Directory.Exists(recoveryDirectory)) Directory.Delete(recoveryDirectory, true);
    if (Directory.Exists(formStateDirectory)) Directory.Delete(formStateDirectory, true);
    Directory.Delete(directory);
}

Console.WriteLine("Layer tests passed.");

var gridSettings = new ProjectGridSettings(ProjectGridMode.Isometric, 96, 48, new Point(50, 40), true, true,
    Color.FromArgb(175, 70, 130, 210).ToArgb(), Color.FromArgb(85, 180, 90, 40).ToArgb(),
    3, 2, true, GridSnapMode.Subdivision);
using (var gridProject = new PixelProject("Isometric", 100, 80, gridSettings))
{
    Check(gridProject.GridSettings == gridSettings && !gridProject.HasEdits,
        "Creating an isometric project changed its initial edit state.");
    gridProject.MarkSaved("isometric.zbit");
    gridProject.SetGridSettings(gridSettings with { Visible = false });
    Check(gridProject.IsDirty && !gridProject.GridSettings.Visible, "Grid setting change did not mark the project dirty.");
    gridProject.Undo();
    Check(!gridProject.IsDirty && gridProject.GridSettings.Visible, "Grid setting undo failed.");
    gridProject.Redo();
    Check(!gridProject.GridSettings.Visible, "Grid setting redo failed.");
    try
    {
        gridProject.SetGridSettings(gridSettings with { TileWidth = 0 });
        throw new Exception("Invalid tile width was accepted.");
    }
    catch (ArgumentOutOfRangeException) { }
}
GridLine[] gridLines = IsometricGrid.GetLines(gridSettings, new RectangleF(0, 0, 200, 120)).ToArray();
Check(gridLines.Length > 0, "Isometric grid produced no clipped lines.");
Check(gridLines.All(line => line.Start.X >= 0 && line.Start.X <= 200 && line.End.X >= 0 && line.End.X <= 200 &&
    line.Start.Y >= 0 && line.Start.Y <= 120 && line.End.Y >= 0 && line.End.Y <= 120),
    "Isometric grid lines escaped the clip bounds.");
Check(gridLines.Any(line => Math.Abs((line.End.Y - line.Start.Y) / (line.End.X - line.Start.X) - 0.5) < 0.001) &&
    gridLines.Any(line => Math.Abs((line.End.Y - line.Start.Y) / (line.End.X - line.Start.X) + 0.5) < 0.001),
    "Isometric grid line slopes do not match the custom tile ratio.");
Check(gridLines.Any(line => !line.IsMajor), "Configured subdivisions were not rendered.");
Check(IsometricGrid.GetLines(gridSettings with { ShowSubdivisions = false }, new RectangleF(0, 0, 200, 120))
    .All(line => line.IsMajor), "Hidden subdivisions still appear in the grid.");
PointF[] diamond = IsometricGrid.GetOriginDiamond(gridSettings);
Check(diamond.SequenceEqual([new PointF(50, 16), new PointF(98, 40), new PointF(50, 64), new PointF(2, 40)]),
    "Origin tile geometry does not match configured dimensions.");
GridLine[] shiftedGrid = IsometricGrid.GetLines(gridSettings with { Origin = new Point(60, 40) },
    new RectangleF(0, 0, 200, 120)).ToArray();
GridLine OriginalPlus(GridLine[] lines) => lines.First(line =>
    Math.Abs((line.End.Y - line.Start.Y) / (line.End.X - line.Start.X) - 0.5) < 0.001);
double Intercept(GridLine line, double slope) => line.Start.Y - slope * line.Start.X;
Check(Math.Abs(Intercept(OriginalPlus(shiftedGrid), 0.5) - Intercept(OriginalPlus(gridLines), 0.5) + 5) < 0.001,
    "Grid origin did not shift the grid in document coordinates.");
Point source = new(90, 30);
ProjectGridSettings tileSnap = gridSettings with { SnapMode = GridSnapMode.Tile };
Check(IsometricGrid.SnapPoint(source, tileSnap, 200, 120) == new Point(98, 40),
    "Tile snapping did not select the nearest diamond corner.");
Check(IsometricGrid.SnapPoint(source, gridSettings, 200, 120) == new Point(82, 32),
    "Subdivision snapping did not select an intersection of the configured divisions.");
Check(IsometricGrid.SnapPoint(source, gridSettings with { SnapMode = GridSnapMode.Pixel }, 200, 120) == source &&
    IsometricGrid.SnapPoint(source, gridSettings with { SnapMode = GridSnapMode.Off }, 200, 120) == source,
    "Off or pixel snapping changed document coordinates.");
Check(IsometricGrid.SnapPoint(new Point(0, 0), tileSnap, 200, 120) is { X: >= 0 and < 200, Y: >= 0 and < 120 },
    "Snapping outside the canvas did not clamp to valid document pixels.");
Console.WriteLine("Isometric grid geometry tests passed.");
}
}
