using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;
using Zainypix;

internal static class Program
{
[DllImport("user32.dll", SetLastError = true)]
private static extern bool PostMessage(IntPtr handle, uint message, IntPtr wParam, IntPtr lParam);

[DllImport("user32.dll", CharSet = CharSet.Unicode)]
private static extern IntPtr FindWindow(string? className, string? windowName);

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

static Rectangle OpaqueBounds(Image image)
{
    if (image is not Bitmap bitmap) return Rectangle.Empty;
    int left = bitmap.Width;
    int top = bitmap.Height;
    int right = 0;
    int bottom = 0;
    for (int y = 0; y < bitmap.Height; y++)
    {
        for (int x = 0; x < bitmap.Width; x++)
        {
            if (bitmap.GetPixel(x, y).A == 0) continue;
            left = Math.Min(left, x);
            top = Math.Min(top, y);
            right = Math.Max(right, x + 1);
            bottom = Math.Max(bottom, y + 1);
        }
    }
    return right > left && bottom > top ? Rectangle.FromLTRB(left, top, right, bottom) : Rectangle.Empty;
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

static void CheckApplicationIcon()
{
    using Stream resource = typeof(Form1).Assembly.GetManifestResourceStream("Zainypix.Assets.Zainypix.ico")
        ?? throw new Exception("The application icon resource is missing.");
    using var resourceBytes = new MemoryStream();
    resource.CopyTo(resourceBytes);
    byte[] data = resourceBytes.ToArray();
    int count = BitConverter.ToUInt16(data, 4);
    var sizes = new HashSet<int>();
    for (int i = 0; i < count; i++)
    {
        int directoryOffset = 6 + 16 * i;
        int width = data[directoryOffset] == 0 ? 256 : data[directoryOffset];
        int height = data[directoryOffset + 1] == 0 ? 256 : data[directoryOffset + 1];
        int length = checked((int)BitConverter.ToUInt32(data, directoryOffset + 8));
        int offset = checked((int)BitConverter.ToUInt32(data, directoryOffset + 12));
        Check(width == height && offset >= 0 && length > 0 && offset + length <= data.Length,
            "The application icon contains an invalid square image entry.");
        sizes.Add(width);
        if (width is not (16 or 32)) continue;

        using var imageStream = new MemoryStream(data, offset, length);
        using var image = Image.FromStream(imageStream);
        using var bitmap = new Bitmap(image);
        int left = width;
        int top = height;
        int right = 0;
        int bottom = 0;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                if (bitmap.GetPixel(x, y).A < 32) continue;
                left = Math.Min(left, x);
                top = Math.Min(top, y);
                right = Math.Max(right, x + 1);
                bottom = Math.Max(bottom, y + 1);
            }
        }
        Check(right - left >= width * 0.9 && bottom - top >= height * 0.9,
            $"The {width}x{height} taskbar icon artwork has excessive empty padding.");
    }

    Check(sizes.SetEquals([16, 24, 32, 48, 64, 128, 256]),
        "The application icon is missing a standard Windows icon resolution.");
}

CheckApplicationIcon();

using (var startupSplash = new StartupSplashForm())
using (var updateSplash = new StartupSplashForm("Downloading version 1.0.4..."))
{
    startupSplash.Show();
    updateSplash.Show();
    Application.DoEvents();
    Control[] startupSplashControls = ControlsWithin(startupSplash).ToArray();
    Control[] updateSplashControls = ControlsWithin(updateSplash).ToArray();
    bool hasStartupTip = startupSplashControls.Any(control => control.AccessibleName == "Startup tip");
    bool hidesProgressOnStartup = !startupSplashControls
        .Single(control => control.AccessibleName == "Update installation progress").Visible;
    bool showsProgressForUpdates = updateSplashControls
        .Single(control => control.AccessibleName == "Update installation progress").Visible;
    Check(startupSplash.Icon is not null && updateSplash.Icon is not null &&
        startupSplash.BackgroundImage is not null &&
        hasStartupTip && hidesProgressOnStartup &&
        updateSplash.BackgroundImage is not null &&
        showsProgressForUpdates,
        "The startup banner, tip, or themed update progress indicator is missing.");
    startupSplash.Close();
    updateSplash.Close();
}

using (var emptyProject = new PixelProject("Empty", 2, 2))
{
    Check(!emptyProject.IsDirty && !emptyProject.HasEdits,
        "A new empty canvas should not prompt for saving when the application closes.");
}

using (var newProject = PixelProject.CreateNew("Default layers", 2, 2,
    ProjectGridSettings.Standard(2, 2)))
{
    Check(newProject.Layers.Count == 2 &&
        newProject.Layers[0].Name == "Background" &&
        newProject.Layers[0].Locked &&
        newProject.Layers[0].Image.GetPixel(0, 0).ToArgb() == Color.FromArgb(96, 96, 96).ToArgb() &&
        newProject.ActiveLayer == newProject.Layers[1] &&
        newProject.ActiveLayer.Name == "Layer1" &&
        !newProject.ActiveLayer.Locked &&
        newProject.ActiveLayer.Image.GetPixel(0, 0).A == 0 &&
        !newProject.IsDirty && !newProject.HasEdits,
        "A new project did not start with a locked gray Background and selected, empty Layer1.");
}

using (var brushProject = new PixelProject("Brush size", 5, 5))
{
    brushProject.BeginStroke(Color.Red);
    brushProject.DrawLine(new Point(2, 2), new Point(2, 2), 3);
    brushProject.EndStroke();
    Check(Enumerable.Range(1, 3).All(y => Enumerable.Range(1, 3).All(x =>
            brushProject.Image.GetPixel(x, y).ToArgb() == Color.Red.ToArgb())) &&
        brushProject.Image.GetPixel(0, 0).A == 0,
        "A three-pixel brush did not draw a centered square footprint.");
    brushProject.Undo();
    Check(brushProject.Image.GetPixel(2, 2).A == 0 && brushProject.CanRedo,
        "Undo did not reverse the entire brush stroke.");
}

using (var smudgeProject = new PixelProject("Smudge stroke", 5, 1))
{
    smudgeProject.Image.SetPixel(0, 0, Color.Red);
    smudgeProject.Image.SetPixel(1, 0, Color.Red);
    smudgeProject.Image.SetPixel(2, 0, Color.Blue);
    smudgeProject.Image.SetPixel(3, 0, Color.Blue);
    smudgeProject.Image.SetPixel(4, 0, Color.Blue);
    smudgeProject.BeginSmudgeStroke(new Point(1, 0));
    smudgeProject.SmudgeLine(new Point(1, 0), new Point(3, 0), 1);
    smudgeProject.EndStroke();
    int[] smudgedPixels = Enumerable.Range(0, 5)
        .Select(x => smudgeProject.Image.GetPixel(x, 0).ToArgb()).ToArray();
    Check(smudgedPixels[1] == Color.Red.ToArgb() &&
        smudgedPixels[2] != Color.Blue.ToArgb() &&
        smudgedPixels[3] != Color.Blue.ToArgb() &&
        smudgedPixels[4] == Color.Blue.ToArgb(),
        "The smudge stroke did not blend colors along its path while preserving untouched pixels.");
    smudgeProject.Undo();
    Check(Enumerable.Range(0, 5).Select(x => smudgeProject.Image.GetPixel(x, 0).ToArgb())
        .SequenceEqual([Color.Red.ToArgb(), Color.Red.ToArgb(), Color.Blue.ToArgb(),
            Color.Blue.ToArgb(), Color.Blue.ToArgb()]),
        "Undo did not restore every pixel changed by the smudge stroke.");
    smudgeProject.Redo();
    Check(Enumerable.Range(0, 5).Select(x => smudgeProject.Image.GetPixel(x, 0).ToArgb())
        .SequenceEqual(smudgedPixels),
        "Redo did not reproduce the smudge stroke.");
}

using (var smudgeTransparencyProject = new PixelProject("Smudge transparency", 2, 1))
{
    smudgeTransparencyProject.Image.SetPixel(0, 0, Color.Red);
    smudgeTransparencyProject.BeginSmudgeStroke(Point.Empty);
    smudgeTransparencyProject.SmudgeLine(Point.Empty, new Point(1, 0), 1);
    smudgeTransparencyProject.EndStroke();
    Color smearedEdge = smudgeTransparencyProject.Image.GetPixel(1, 0);
    Check(smearedEdge.A > 0 && smearedEdge.R == 255,
        "Smudging color onto transparency introduced a dark color fringe.");
}

using (var crispPixelProject = new PixelProject("Crisp pixel rendering", 2, 1))
using (var scaledCanvas = new Bitmap(8, 4, PixelFormat.Format32bppArgb))
using (Graphics graphics = Graphics.FromImage(scaledCanvas))
{
    crispPixelProject.Image.SetPixel(0, 0, Color.Red);
    crispPixelProject.Image.SetPixel(1, 0, Color.Blue);
    graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
    PixelProject.DrawLayer(graphics, crispPixelProject.ActiveLayer, new RectangleF(0, 0, 8, 4), 2, 1);
    Check(scaledCanvas.GetPixel(3, 1).ToArgb() == Color.Red.ToArgb() &&
        scaledCanvas.GetPixel(4, 1).ToArgb() == Color.Blue.ToArgb() &&
        graphics.InterpolationMode == System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic,
        "Layer rendering blurred pixel boundaries or changed the caller's graphics settings.");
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

using (var lockedFillProject = new PixelProject("Fill locked layer", 2, 2))
{
    lockedFillProject.SetLayerLocked(true);
    lockedFillProject.FloodFill(Point.Empty, Color.Red);
    Check(lockedFillProject.Image.GetPixel(0, 0).ToArgb() == Color.Red.ToArgb(),
        "Flood fill could not edit a locked layer.");
    lockedFillProject.Undo();
    Check(lockedFillProject.Image.GetPixel(0, 0).A == 0,
        "Undo did not reverse a fill on a locked layer.");
    lockedFillProject.Redo();
    Check(lockedFillProject.Image.GetPixel(1, 1).ToArgb() == Color.Red.ToArgb(),
        "Redo did not restore a fill on a locked layer.");
    lockedFillProject.SetLayerVisible(false);
    try { lockedFillProject.FloodFill(Point.Empty, Color.Blue); throw new Exception("A hidden layer accepted a fill."); }
    catch (InvalidOperationException) { }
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

using (var project = new PixelProject("Delete sole layer", 2, 2))
{
    PixelLayer original = project.ActiveLayer;
    original.Image.SetPixel(0, 0, Color.Red);
    project.DeleteLayer();
    PixelLayer replacement = project.ActiveLayer;
    Check(project.Layers.Count == 1 && replacement != original &&
        replacement.Name == "Layer 1" && replacement.Image.GetPixel(0, 0).A == 0,
        "Deleting the only layer did not replace it with a blank Layer 1.");
    project.Undo();
    Check(project.ActiveLayer == original && project.Image.GetPixel(0, 0).ToArgb() == Color.Red.ToArgb(),
        "Undo did not restore the layer deleted from a single-layer project.");
    project.Redo();
    Check(project.ActiveLayer == replacement && project.ActiveLayer.Name == "Layer 1",
        "Redo did not restore the replacement Layer 1.");
}

using (var project = new PixelProject("Delete selected layers", 4, 3))
{
    PixelLayer first = project.ActiveLayer;
    first.Image.SetPixel(0, 0, Color.Red);
    project.AddLayer();
    PixelLayer middle = project.ActiveLayer;
    middle.Image.SetPixel(1, 0, Color.Green);
    project.AddLayer();
    PixelLayer top = project.ActiveLayer;
    top.Image.SetPixel(2, 0, Color.Blue);
    project.DeleteLayers([first, top]);
    Check(project.Layers.SequenceEqual([middle]) && project.ActiveLayer == middle &&
        middle.Image.GetPixel(1, 0).ToArgb() == Color.Green.ToArgb(),
        "Deleting multiple selected layers did not preserve the unselected layer.");
    project.Undo();
    Check(project.Layers.SequenceEqual([first, middle, top]) && project.ActiveLayer == top,
        "Undo did not restore multiple deleted layers in order.");
    project.Redo();
    Check(project.Layers.SequenceEqual([middle]) && project.ActiveLayer == middle,
        "Redo did not delete the selected layers again.");
}

using (var project = new PixelProject("Delete all selected layers", 3, 3))
{
    PixelLayer first = project.ActiveLayer;
    project.AddLayer();
    PixelLayer second = project.ActiveLayer;
    project.SetLayerLocked(first, true);
    try
    {
        project.DeleteLayers([first, second]);
        throw new Exception("Deleting a selection containing a locked layer succeeded.");
    }
    catch (InvalidOperationException) { }
    Check(project.Layers.SequenceEqual([first, second]),
        "A failed multi-delete partially removed unlocked layers.");
    project.SetLayerLocked(first, false);
    project.DeleteLayers([first, second]);
    Check(project.Layers.Count == 1 && project.ActiveLayer.Name == "Layer 1",
        "Deleting all selected layers did not leave a blank Layer 1.");
    project.Undo();
    Check(project.Layers.SequenceEqual([first, second]) && project.ActiveLayer == second,
        "Undo did not restore all layers deleted together.");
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

using (var project = new PixelProject("Off-canvas selection move", 6, 4))
{
    project.Image.SetPixel(2, 1, Color.Red);
    project.Image.SetPixel(4, 2, Color.Blue);
    using Bitmap? trimmed = project.CopyOpaqueRegion(new Rectangle(0, 0, 6, 4), out Rectangle contentBounds);
    Check(trimmed is not null && contentBounds == new Rectangle(2, 1, 3, 2) &&
    trimmed.Size == contentBounds.Size,
    "Moving a rectangular selection did not trim transparent margins.");

    project.MoveRegion(contentBounds, new Point(-1, 1));
    Check(project.HasOffCanvasPixels && project.Image.GetPixel(1, 2).ToArgb() == Color.Blue.ToArgb(),
    "Moving a selected region outside the canvas lost its off-canvas pixels.");
    project.Undo();
    Check(!project.HasOffCanvasPixels && project.Image.GetPixel(2, 1).ToArgb() == Color.Red.ToArgb() &&
    project.Image.GetPixel(4, 2).ToArgb() == Color.Blue.ToArgb(),
    "Undo did not restore the source and destination pixels for the move.");
    project.Redo();
    Check(project.HasOffCanvasPixels && project.Image.GetPixel(1, 2).ToArgb() == Color.Blue.ToArgb(),
    "Redo did not reapply the source and destination pixels for the move.");
    project.MoveRegion(new Rectangle(-1, 1, 3, 2), new Point(1, 1));
    Check(!project.HasOffCanvasPixels && project.Image.GetPixel(1, 1).ToArgb() == Color.Red.ToArgb() &&
    project.Image.GetPixel(3, 2).ToArgb() == Color.Blue.ToArgb(),
    "Moving an off-canvas selection back did not restore its pixels.");
    project.MoveRegion(new Rectangle(1, 1, 3, 2), new Point(-1, 1));
    Check(project.HasOffCanvasPixels,
    "Pixels outside the canvas were not retained for the session after another move.");
}

using (var project = new PixelProject("Masked selection move", 8, 3))
using (var mask = new Bitmap(3, 1, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
{
    project.Image.SetPixel(0, 1, Color.Red);
    project.Image.SetPixel(2, 1, Color.Blue);
    project.Image.SetPixel(5, 1, Color.Green);
    mask.SetPixel(0, 0, Color.White);
    mask.SetPixel(2, 0, Color.White);
    project.MoveRegion(new Rectangle(0, 1, 3, 1), new Point(4, 1), mask);
    Check(project.Image.GetPixel(0, 1).A == 0 &&
    project.Image.GetPixel(4, 1).ToArgb() == Color.Red.ToArgb() &&
    project.Image.GetPixel(5, 1).ToArgb() == Color.Green.ToArgb() &&
    project.Image.GetPixel(6, 1).ToArgb() == Color.Blue.ToArgb(),
    "Moving an alpha-shaped selection overwrote pixels inside transparent gaps.");
    project.Undo();
    Check(project.Image.GetPixel(0, 1).ToArgb() == Color.Red.ToArgb() &&
    project.Image.GetPixel(5, 1).ToArgb() == Color.Green.ToArgb() &&
    project.Image.GetPixel(6, 1).A == 0,
    "Undo did not restore both sides of a masked move.");
    project.Redo();
    Check(project.Image.GetPixel(4, 1).ToArgb() == Color.Red.ToArgb() &&
    project.Image.GetPixel(5, 1).ToArgb() == Color.Green.ToArgb() &&
    project.Image.GetPixel(6, 1).ToArgb() == Color.Blue.ToArgb(),
    "Redo did not reapply both sides of a masked move.");
}

using (var project = new PixelProject("Layer transform", 8, 4))
using (var transformed = new Bitmap(4, 2, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
{
    project.Image.SetPixel(1, 1, Color.Red);
    project.Image.SetPixel(2, 1, Color.Blue);
    transformed.SetPixel(0, 0, Color.Red);
    transformed.SetPixel(1, 0, Color.Red);
    transformed.SetPixel(2, 0, Color.Blue);
    transformed.SetPixel(3, 0, Color.Blue);
    transformed.SetPixel(0, 1, Color.Red);
    transformed.SetPixel(1, 1, Color.Red);
    transformed.SetPixel(2, 1, Color.Blue);
    transformed.SetPixel(3, 1, Color.Blue);
    project.TransformRegion(project.ActiveLayer, new Rectangle(1, 1, 2, 1),
        new Rectangle(1, 1, 4, 2), transformed, null, null);
    Check(project.Image.GetPixel(1, 1).ToArgb() == Color.Red.ToArgb() &&
        project.Image.GetPixel(2, 1).ToArgb() == Color.Red.ToArgb() &&
        project.Image.GetPixel(3, 1).ToArgb() == Color.Blue.ToArgb() &&
        project.Image.GetPixel(4, 2).ToArgb() == Color.Blue.ToArgb(),
        "Scaling a layer region did not place the transformed pixels.");
    project.Undo();
    Check(project.Image.GetPixel(1, 1).ToArgb() == Color.Red.ToArgb() &&
        project.Image.GetPixel(2, 1).ToArgb() == Color.Blue.ToArgb() &&
        project.Image.GetPixel(3, 1).A == 0,
        "Undo did not restore the layer before its transform.");
    project.Redo();
    Check(project.Image.GetPixel(4, 2).ToArgb() == Color.Blue.ToArgb(),
        "Redo did not restore the transformed layer pixels.");
}

using (var project = new PixelProject("Masked transform", 8, 3))
using (var sourceMask = new Bitmap(3, 1, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
using (var targetMask = new Bitmap(3, 1, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
using (var transformed = new Bitmap(3, 1, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
{
    project.Image.SetPixel(0, 1, Color.Red);
    project.Image.SetPixel(1, 1, Color.Yellow);
    project.Image.SetPixel(2, 1, Color.Blue);
    project.Image.SetPixel(5, 1, Color.Green);
    sourceMask.SetPixel(0, 0, Color.White);
    sourceMask.SetPixel(2, 0, Color.White);
    targetMask.SetPixel(0, 0, Color.White);
    targetMask.SetPixel(2, 0, Color.White);
    transformed.SetPixel(0, 0, Color.Red);
    transformed.SetPixel(2, 0, Color.Blue);
    project.TransformRegion(project.ActiveLayer, new Rectangle(0, 1, 3, 1),
        new Rectangle(4, 1, 3, 1), transformed, sourceMask, targetMask);
    Check(project.Image.GetPixel(0, 1).A == 0 &&
        project.Image.GetPixel(1, 1).ToArgb() == Color.Yellow.ToArgb() &&
        project.Image.GetPixel(4, 1).ToArgb() == Color.Red.ToArgb() &&
        project.Image.GetPixel(5, 1).ToArgb() == Color.Green.ToArgb() &&
        project.Image.GetPixel(6, 1).ToArgb() == Color.Blue.ToArgb(),
        "Transforming a masked selection changed unselected pixels or transparent gaps.");
    project.Undo();
    Check(project.Image.GetPixel(0, 1).ToArgb() == Color.Red.ToArgb() &&
        project.Image.GetPixel(1, 1).ToArgb() == Color.Yellow.ToArgb() &&
        project.Image.GetPixel(4, 1).A == 0,
        "Undo did not restore a transformed masked selection.");
}

using (var project = new PixelProject("Masked selection copy", 9, 3))
using (var mask = new Bitmap(3, 1, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
{
    project.Image.SetPixel(0, 1, Color.Red);
    project.Image.SetPixel(2, 1, Color.Blue);
    project.Image.SetPixel(5, 1, Color.Green);
    project.Image.SetPixel(6, 1, Color.Yellow);
    mask.SetPixel(0, 0, Color.White);
    mask.SetPixel(2, 0, Color.White);
    project.CopyRegionToSameLayer(new Rectangle(0, 1, 3, 1), new Point(4, 1), mask);
    Check(project.Layers.Count == 1 &&
        project.Image.GetPixel(0, 1).ToArgb() == Color.Red.ToArgb() &&
        project.Image.GetPixel(2, 1).ToArgb() == Color.Blue.ToArgb() &&
        project.Image.GetPixel(4, 1).ToArgb() == Color.Red.ToArgb() &&
        project.Image.GetPixel(5, 1).ToArgb() == Color.Green.ToArgb() &&
        project.Image.GetPixel(6, 1).ToArgb() == Color.Blue.ToArgb(),
        "Copying a masked selection did not preserve the source and transparent destination gaps.");
    project.Undo();
    Check(project.Image.GetPixel(0, 1).ToArgb() == Color.Red.ToArgb() &&
        project.Image.GetPixel(2, 1).ToArgb() == Color.Blue.ToArgb() &&
        project.Image.GetPixel(4, 1).A == 0 &&
        project.Image.GetPixel(5, 1).ToArgb() == Color.Green.ToArgb() &&
        project.Image.GetPixel(6, 1).ToArgb() == Color.Yellow.ToArgb(),
        "Undo did not reverse the masked selection copy.");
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

using (var project = new PixelProject("Align selected layers", 10, 8))
{
    PixelLayer first = project.ActiveLayer;
    first.Image.SetPixel(1, 1, Color.Red);
    project.AddLayer();
    PixelLayer second = project.ActiveLayer;
    second.Image.SetPixel(7, 5, Color.Blue);
    project.AlignLayers([first, second], horizontal: true, vertical: true);
    Check(first.Image.GetPixel(4, 3).ToArgb() == Color.Red.ToArgb() &&
        second.Image.GetPixel(4, 3).ToArgb() == Color.Blue.ToArgb(),
        "Selected unlocked layers were not centered with each other.");
    project.Undo();
    Check(first.Image.GetPixel(1, 1).ToArgb() == Color.Red.ToArgb() &&
        second.Image.GetPixel(7, 5).ToArgb() == Color.Blue.ToArgb(),
        "Undo did not reverse alignment of selected layers.");
    project.Redo();
    Check(first.Image.GetPixel(4, 3).ToArgb() == Color.Red.ToArgb() &&
        second.Image.GetPixel(4, 3).ToArgb() == Color.Blue.ToArgb(),
        "Redo did not restore alignment of selected layers.");
}

using (var project = new PixelProject("Align to locked layer", 12, 8))
{
    PixelLayer reference = project.ActiveLayer;
    reference.Image.SetPixel(2, 1, Color.Red);
    project.AddLayer();
    PixelLayer movable = project.ActiveLayer;
    movable.Image.SetPixel(9, 6, Color.Blue);
    project.SetLayerLocked(reference, true);
    project.AlignLayers([reference, movable], horizontal: true, vertical: true);
    Check(reference.Locked && reference.Image.GetPixel(2, 1).ToArgb() == Color.Red.ToArgb() &&
        movable.Image.GetPixel(2, 1).ToArgb() == Color.Blue.ToArgb(),
        "An unlocked selected layer did not align to the selected locked layer.");
    project.Undo();
    Check(movable.Image.GetPixel(9, 6).ToArgb() == Color.Blue.ToArgb(),
        "Undo did not restore a layer aligned to a locked reference.");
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

using (var project = new PixelProject("Merge selected layers", 4, 1))
{
    PixelLayer bottom = project.ActiveLayer;
    bottom.Image.SetPixel(0, 0, Color.Red);
    project.AddLayer();
    PixelLayer middle = project.ActiveLayer;
    middle.Image.SetPixel(1, 0, Color.Blue);
    project.AddLayer();
    PixelLayer selectedMiddle = project.ActiveLayer;
    selectedMiddle.Image.SetPixel(2, 0, Color.Yellow);
    project.AddLayer();
    PixelLayer top = project.ActiveLayer;
    top.Image.SetPixel(3, 0, Color.Green);

    project.MergeLayers([top, selectedMiddle, bottom]);
    Check(project.Layers.Count == 2 && project.Layers[0].Name == bottom.Name &&
        project.Layers[1] == middle && project.ActiveLayer == project.Layers[0] &&
        project.ActiveLayer.Image.GetPixel(0, 0).ToArgb() == Color.Red.ToArgb() &&
        project.ActiveLayer.Image.GetPixel(2, 0).ToArgb() == Color.Yellow.ToArgb() &&
        project.ActiveLayer.Image.GetPixel(3, 0).ToArgb() == Color.Green.ToArgb(),
        "Merging non-contiguous selected layers did not keep one merged layer at the bottommost selected position.");
    using (Bitmap mergedComposite = project.CreateComposite())
        Check(mergedComposite.GetPixel(0, 0).ToArgb() == Color.Red.ToArgb() &&
            mergedComposite.GetPixel(1, 0).ToArgb() == Color.Blue.ToArgb() &&
            mergedComposite.GetPixel(2, 0).ToArgb() == Color.Yellow.ToArgb() &&
            mergedComposite.GetPixel(3, 0).ToArgb() == Color.Green.ToArgb(),
            "Merging selected layers changed the composite with intervening unselected layers.");

    project.Undo();
    Check(project.Layers.SequenceEqual([bottom, middle, selectedMiddle, top]) &&
        project.ActiveLayer == top,
        "Undo did not restore the original selected layers and order.");
    project.Redo();
    Check(project.Layers.Count == 2 && project.Layers[1] == middle &&
        project.ActiveLayer == project.Layers[0],
        "Redo did not reapply the selected-layer merge.");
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

using (var project = new PixelProject("Canvas resize", 3, 2))
{
    project.Image.SetPixel(0, 0, Color.Red);
    project.Image.SetPixel(2, 1, Color.Blue);
    project.AddFrame();
    project.Image.SetPixel(0, 1, Color.Green);
    project.SelectFrame(0);
    project.SetGridSettings(project.GridSettings with { Origin = new Point(1, 1) });
    project.ResizeCanvas(new Rectangle(-1, -1, 5, 4));
    Check(project.Width == 5 && project.Height == 4 &&
        project.Image.GetPixel(1, 1).ToArgb() == Color.Red.ToArgb() &&
        project.Image.GetPixel(3, 2).ToArgb() == Color.Blue.ToArgb() &&
        project.Frames[1].Layers[0].Image.GetPixel(1, 2).ToArgb() == Color.Green.ToArgb() &&
        project.GridSettings.Origin == new Point(2, 2),
        "Extending the canvas did not preserve artwork across frames or reposition the grid origin.");
    project.Undo();
    Check(project.Width == 3 && project.Height == 2 &&
        project.Image.GetPixel(0, 0).ToArgb() == Color.Red.ToArgb() &&
        project.Image.GetPixel(2, 1).ToArgb() == Color.Blue.ToArgb() &&
        project.GridSettings.Origin == new Point(1, 1),
        "Undo did not restore the original canvas size, pixels, and grid origin.");
    project.Redo();
    project.ResizeCanvas(new Rectangle(1, 1, 3, 2));
    Check(project.Width == 3 && project.Height == 2 &&
        project.Image.GetPixel(0, 0).ToArgb() == Color.Red.ToArgb() &&
        project.Image.GetPixel(2, 1).ToArgb() == Color.Blue.ToArgb() &&
        project.Frames[1].Layers[0].Image.GetPixel(0, 1).ToArgb() == Color.Green.ToArgb(),
        "Cropping the canvas did not retain the pixels inside the new bounds.");
    project.Undo();
    Check(project.Width == 5 && project.Height == 4,
        "Undo did not restore the previous canvas after cropping.");
}

string directory = Path.Combine(Path.GetTempPath(), $"zbit-layer-tests-{Guid.NewGuid():N}");
Directory.CreateDirectory(directory);
string path = Path.Combine(directory, "layers.zbit");
string offCanvasPath = Path.Combine(directory, "off-canvas.zbit");
string effectsPath = Path.Combine(directory, "effects.zbit");
string recoveryDirectory = Path.Combine(directory, "recovery");
string recoveryOriginalPath = Path.Combine(directory, "recovery-original.zbit");
string palettePath = Path.Combine(directory, "palette.json");
string legacyPalettePath = Path.Combine(directory, "legacy-palette.json");
string workspacePath = Path.Combine(directory, "workspace.json");
string keyboardShortcutsPath = Path.Combine(directory, "keyboard-shortcuts.json");
string keyboardShortcutBackupPath = Path.Combine(directory, KeyboardShortcutStore.SuggestedBackupFileName);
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
    using (var artwork = new Bitmap(5, 5, PixelFormat.Format32bppArgb))
    {
        for (int y = 1; y <= 3; y++)
            for (int x = 1; x <= 3; x++)
                artwork.SetPixel(x, y, Color.Red);

        using Bitmap outerOutline = LayerEffectsRenderer.Render(artwork,
            [new LayerEffect(LayerEffectKind.OuterOutline, 1, 100, Color.Blue.ToArgb())]);
        using Bitmap innerOutline = LayerEffectsRenderer.Render(artwork,
            [new LayerEffect(LayerEffectKind.InnerOutline, 1, 100, Color.Lime.ToArgb())]);
        using Bitmap dropShadow = LayerEffectsRenderer.Render(artwork,
            [new LayerEffect(LayerEffectKind.DropShadow, 0, 100, Color.Black.ToArgb(), 1, 0)]);
        using Bitmap outerGlow = LayerEffectsRenderer.Render(artwork,
            [new LayerEffect(LayerEffectKind.OuterGlow, 1, 100, Color.Blue.ToArgb())]);
        using Bitmap blur = LayerEffectsRenderer.Render(artwork,
            [new LayerEffect(LayerEffectKind.Blur, 1, 100, Color.White.ToArgb())]);
        Check(outerOutline.GetPixel(0, 2).ToArgb() == Color.Blue.ToArgb() &&
            outerOutline.GetPixel(1, 2).ToArgb() == Color.Red.ToArgb() &&
            innerOutline.GetPixel(1, 2).ToArgb() == Color.Lime.ToArgb() &&
            innerOutline.GetPixel(2, 2).ToArgb() == Color.Red.ToArgb() &&
            dropShadow.GetPixel(4, 2).ToArgb() == Color.Black.ToArgb() &&
            outerGlow.GetPixel(0, 2).A > 0 && outerGlow.GetPixel(0, 2).B > 0 &&
            blur.GetPixel(0, 2).A > 0 && artwork.GetPixel(0, 2).A == 0,
            "One or more layer effects rendered incorrectly or modified their source artwork.");
    }

    using (var effectsProject = new PixelProject("Layer effects", 5, 5))
    {
        for (int y = 1; y <= 3; y++)
            for (int x = 1; x <= 3; x++)
                effectsProject.ActiveLayer.Image.SetPixel(x, y, Color.Red);
        var outerOutline = new LayerEffect(LayerEffectKind.OuterOutline, 1, 100, Color.Blue.ToArgb());
        effectsProject.SetLayerEffects(effectsProject.ActiveLayer, [outerOutline]);
        Bitmap firstRender = effectsProject.ActiveLayer.RenderedImage;
        using (Bitmap composite = effectsProject.CreateComposite())
            Check(composite.GetPixel(0, 2).ToArgb() == Color.Blue.ToArgb(),
                "The project composite did not include non-destructive layer effects.");
        effectsProject.Undo();
        Check(effectsProject.ActiveLayer.Effects.Count == 0 &&
            !ReferenceEquals(firstRender, effectsProject.ActiveLayer.RenderedImage),
            "Undo did not remove the layer effect or invalidate its render cache.");
        effectsProject.Redo();
        PixelProjectFile.Save(effectsProject, effectsPath, false);
        using PixelProject reopenedEffects = PixelProjectFile.Load(effectsPath);
        Check(reopenedEffects.ActiveLayer.Effects.SequenceEqual([outerOutline]) &&
            reopenedEffects.ActiveLayer.Image.GetPixel(0, 2).A == 0,
            "Layer effects did not persist separately from source pixels.");
    }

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

    var expectedWorkspace = new WorkspacePreferences(3,
    [
        new WorkspacePanelPreference("tools", WorkspaceDockLocation.Left, true, Rectangle.Empty),
        new WorkspacePanelPreference("layers", WorkspaceDockLocation.LeftOfPreview, true, Rectangle.Empty),
        new WorkspacePanelPreference("preview", WorkspaceDockLocation.Right, true, Rectangle.Empty),
        new WorkspacePanelPreference("timeline", WorkspaceDockLocation.Bottom, false, Rectangle.Empty)
    ], new WindowPreference(new Rectangle(100, 120, 900, 600), true),
        new WorkspaceColorPreferences(Color.Red.ToArgb(), Color.Blue.ToArgb()));
    var workspaceStore = new WorkspacePreferencesStore(workspacePath);
    workspaceStore.Save(expectedWorkspace);
    WorkspacePreferences restoredWorkspace = workspaceStore.Load()
        ?? throw new Exception("Workspace preferences were not saved.");
    Check(restoredWorkspace.Version == expectedWorkspace.Version &&
        restoredWorkspace.Panels.SequenceEqual(expectedWorkspace.Panels) &&
        restoredWorkspace.Window == expectedWorkspace.Window &&
        restoredWorkspace.Colors == expectedWorkspace.Colors,
        "Dock, window, and color preferences did not persist.");
    workspaceStore.Save(expectedWorkspace with { Version = 2, Colors = null });
    Check(workspaceStore.Load()?.Version == 2,
        "Workspace preferences saved by the previous version were not accepted.");
    workspaceStore.Save(expectedWorkspace);
    KeyboardShortcutConfiguration shortcutDefaults = KeyboardShortcutConfiguration.CreateDefaults();
    Check(shortcutDefaults.GetBinding("tool.pencil")?.Key == Keys.B &&
        shortcutDefaults.GetBinding("tool.eraser")?.Key == Keys.E &&
        shortcutDefaults.GetBinding("tool.fill")?.Key == Keys.G &&
        shortcutDefaults.GetBinding("tool.zoom")?.Key == Keys.Z &&
        shortcutDefaults.GetBinding("tool.selection")?.Key == Keys.Q &&
        shortcutDefaults.GetBinding("tool.move")?.Key == Keys.V &&
        shortcutDefaults.GetBinding("color.swap")?.Key == Keys.X &&
        shortcutDefaults.GetBinding("view.pixelGrid") ==
            new KeyboardShortcutBinding(Keys.H, Keys.Control) &&
        shortcutDefaults.GetBinding("layer.duplicate") ==
            new KeyboardShortcutBinding(Keys.J, Keys.Control) &&
        shortcutDefaults.GetBinding("tool.brushSizeDecrease")?.Key == Keys.OemOpenBrackets &&
        shortcutDefaults.GetBinding("tool.brushSizeIncrease")?.Key == Keys.OemCloseBrackets,
        "The requested default tool shortcuts were not registered.");
    KeyboardShortcutConfiguration shortcutConflict = shortcutDefaults.Clone();
    Check(!shortcutConflict.TrySetBinding("tool.zoom",
        new KeyboardShortcutBinding(Keys.N, Keys.Control), out ShortcutCommandDefinition? conflict,
        out _) && conflict?.Id == "file.new" &&
        shortcutConflict.GetBinding("tool.zoom") == shortcutDefaults.GetBinding("tool.zoom"),
        "Shortcut conflicts were not rejected without changing the existing configuration.");
    KeyboardShortcutConfiguration swappedShortcuts = shortcutDefaults.Clone();
    Check(swappedShortcuts.TrySetBinding("file.new", null, out _, out _) &&
        swappedShortcuts.TrySetBinding("file.open", null, out _, out _) &&
        swappedShortcuts.TrySetBinding("file.new", new KeyboardShortcutBinding(Keys.O, Keys.Control),
            out _, out _) &&
        swappedShortcuts.TrySetBinding("file.open", new KeyboardShortcutBinding(Keys.N, Keys.Control),
            out _, out _),
        "A conflict-free shortcut swap could not be prepared.");
    var shortcutStore = new KeyboardShortcutStore(keyboardShortcutsPath);
    shortcutStore.Save(swappedShortcuts, directory);
    KeyboardShortcutSettings restoredShortcuts = shortcutStore.Load()
        ?? throw new Exception("Saved keyboard shortcuts were not loaded.");
    Check(restoredShortcuts.LastBackupDirectory == directory &&
        restoredShortcuts.Configuration.GetBinding("file.new")?.Key == Keys.O &&
        restoredShortcuts.Configuration.GetBinding("file.open")?.Key == Keys.N,
        "Keyboard shortcut settings did not persist.");
    shortcutStore.Export(keyboardShortcutBackupPath, swappedShortcuts, overwriteExisting: false);
    using (JsonDocument shortcutBackupJson = JsonDocument.Parse(File.ReadAllText(keyboardShortcutBackupPath)))
    {
        JsonElement backupRoot = shortcutBackupJson.RootElement;
        JsonElement saveBinding = backupRoot.GetProperty("bindings").EnumerateArray()
            .Single(binding => binding.GetProperty("command").GetString() == "file.new");
        Check(backupRoot.GetProperty("format").GetString() == "zbit-shortcuts" &&
            backupRoot.GetProperty("formatVersion").GetInt32() == KeyboardShortcutStore.CurrentVersion &&
            saveBinding.GetProperty("context").GetString() == "global" &&
            saveBinding.GetProperty("keys").EnumerateArray().Select(key => key.GetString())
                .SequenceEqual(["Ctrl", "O"]),
            "The portable shortcut backup did not use the documented JSON format.");
    }
    KeyboardShortcutImport importedShortcuts = shortcutStore.Import(keyboardShortcutBackupPath);
    Check(importedShortcuts.ShortcutCount == swappedShortcuts.GetBindings().Values.Count(binding => binding is not null) &&
        importedShortcuts.RecognizedCount == ShortcutCommandRegistry.Commands.Count &&
        importedShortcuts.UnknownCommands.Count == 0 &&
        importedShortcuts.Configuration.GetBinding("file.new")?.Key == Keys.O &&
        importedShortcuts.Configuration.GetBinding("file.open")?.Key == Keys.N,
        "Shortcut backup import did not preserve custom bindings or handle swapped defaults.");
    var paletteStore = new PaletteStore(palettePath);
    Color[] expectedPalette = [Color.FromArgb(128, 12, 34, 56), Color.Crimson, Color.Cyan];
    UserPalette[] expectedPalettes =
    [
        new UserPalette("Warm", expectedPalette.ToList()),
        new UserPalette("Cool", [Color.Blue])
    ];
    paletteStore.Save(expectedPalettes, "Cool");
    PaletteState savedPalettes = paletteStore.Load()
        ?? throw new Exception("Saved palettes were not loaded.");
    Check(savedPalettes.ActivePaletteName == "Cool" &&
        savedPalettes.Palettes.Select(palette => palette.Name).SequenceEqual(["Warm", "Cool"]) &&
        savedPalettes.Palettes[0].Colors.Select(color => color.ToArgb()).SequenceEqual(
            expectedPalette.Select(color => color.ToArgb())) &&
        savedPalettes.Palettes[1].Colors.Single().ToArgb() == Color.Blue.ToArgb(),
        "Named palettes, selected palette, or color alpha values did not round-trip.");
    File.WriteAllText(legacyPalettePath, JsonSerializer.Serialize(new
    {
        Version = 1,
        Colors = expectedPalette.Select(color => color.ToArgb()).ToArray()
    }));
    PaletteState migratedPalette = new PaletteStore(legacyPalettePath).Load()
        ?? throw new Exception("The legacy palette was not migrated.");
    Check(migratedPalette.ActivePaletteName == "Custom" &&
        migratedPalette.Palettes.Single().Name == "Custom" &&
        migratedPalette.Palettes.Single().Colors.Select(color => color.ToArgb()).SequenceEqual(
            expectedPalette.Select(color => color.ToArgb())),
        "The single-palette format was not migrated to a named custom palette.");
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
        colorPicker.SelectedColor = Color.Red;
        using var redField = new Bitmap(120, 100);
        colorPicker.DrawToBitmap(redField, new Rectangle(0, 0, 120, 100));
        colorPicker.SelectedColor = Color.Blue;
        using var blueField = new Bitmap(120, 100);
        colorPicker.DrawToBitmap(blueField, new Rectangle(0, 0, 120, 100));
        Check(redField.GetPixel(80, 20).ToArgb() != blueField.GetPixel(80, 20).ToArgb(),
            "The color field did not refresh its hue after selecting a different palette color.");
    }
    using (var adjustmentSource = new Bitmap(3, 1, PixelFormat.Format32bppArgb))
    using (var preview = new Bitmap(3, 1, PixelFormat.Format32bppArgb))
    using (var mask = new Bitmap(2, 1, PixelFormat.Format32bppArgb))
    {
        for (int x = 0; x < adjustmentSource.Width; x++)
        {
            adjustmentSource.SetPixel(x, 0, Color.Red);
            preview.SetPixel(x, 0, Color.Red);
        }
        mask.SetPixel(0, 0, Color.Transparent);
        mask.SetPixel(1, 0, Color.White);
        LayerColorAdjustment.RenderPreview(adjustmentSource, preview, new Rectangle(1, 0, 2, 1),
            new Rectangle(1, 0, 2, 1), mask, 120, 100, 100);
        Check(preview.GetPixel(0, 0).ToArgb() == Color.Red.ToArgb() &&
            preview.GetPixel(1, 0).ToArgb() == Color.Red.ToArgb() &&
            preview.GetPixel(2, 0).ToArgb() == Color.Lime.ToArgb(),
            "The layer adjustment preview did not preserve pixels outside the active selection mask.");
    }
    using (var owner = new Form())
    {
        var unattachedWorkspace = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 2 };
        unattachedWorkspace.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 230));
        unattachedWorkspace.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        unattachedWorkspace.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 270));
        unattachedWorkspace.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 200));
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

        var workspace = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 2 };
        workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
        workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 270));
        workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 200));
        workspace.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        workspace.RowStyles.Add(new RowStyle(SizeType.Absolute, 240));
        owner.Controls.Add(workspace);
        Application.DoEvents();
        var definitions = new[]
        {
            new WorkspacePanelDefinition("tools", "Tools", new Panel(), WorkspaceDockLocation.Left),
            new WorkspacePanelDefinition("layers", "Layers", new Panel(), WorkspaceDockLocation.LeftOfPreview),
            new WorkspacePanelDefinition("preview", "Preview", new Panel(), WorkspaceDockLocation.Right),
            new WorkspacePanelDefinition("timeline", "Animation", new Panel(), WorkspaceDockLocation.Bottom)
        };
        var savedSideBySideWorkspace = new WorkspacePreferences(1,
        [
            new WorkspacePanelPreference("tools", WorkspaceDockLocation.Left, true, Rectangle.Empty),
            new WorkspacePanelPreference("layers", WorkspaceDockLocation.Right, true, Rectangle.Empty),
            new WorkspacePanelPreference("preview", WorkspaceDockLocation.Right, true, Rectangle.Empty),
            new WorkspacePanelPreference("timeline", WorkspaceDockLocation.Bottom, true, Rectangle.Empty)
        ]);
        using var dockManager = new WorkspaceDockManager(owner, workspace, definitions,
            savedSideBySideWorkspace, (_, _) => { });
        Check(workspace.ColumnStyles[0].Width == 230 && workspace.ColumnStyles[2].Width == 270 &&
            workspace.ColumnStyles[3].Width == 200 &&
            workspace.RowStyles[1].Height == Math.Clamp(workspace.ClientSize.Height / 2, 192, 225) &&
            workspace.GetRowSpan(workspace.GetControlFromPosition(0, 0)!) == 2 &&
            workspace.GetColumnSpan(workspace.GetControlFromPosition(1, 1)!) == 3,
            "The default workspace layout does not match the reference proportions.");
        var initialDockPreferences = dockManager.GetPreferences().ToDictionary(preference => preference.Id);
        Check(initialDockPreferences["layers"].Location == WorkspaceDockLocation.LeftOfPreview &&
            initialDockPreferences["preview"].Location == WorkspaceDockLocation.Right,
            "The previous Preview-and-Layers tab layout was not upgraded to side-by-side panels.");
        dockManager.ApplyPreferences(dockManager.GetPreferences().Select(preference => preference.Id switch
        {
            "tools" => preference with { Location = WorkspaceDockLocation.Right },
            "layers" => preference with { Location = WorkspaceDockLocation.Left },
            "preview" => preference with { Location = WorkspaceDockLocation.Right },
            "timeline" => preference with { Visible = false },
            _ => preference
        }).ToList());
        var dockedPreferences = dockManager.GetPreferences().ToDictionary(preference => preference.Id);
        Check(dockedPreferences["tools"].Location == WorkspaceDockLocation.Right &&
            dockedPreferences["layers"].Location == WorkspaceDockLocation.Left &&
            dockedPreferences["preview"].Location == WorkspaceDockLocation.Right &&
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
        new WorkspacePreferencesStore(Path.Combine(formStateDirectory, "workspace.json")),
        new KeyboardShortcutStore(Path.Combine(formStateDirectory, "keyboard-shortcuts.json")));
    using (var duplicateShortcutProject = new PixelProject("Duplicate shortcut", 4, 4))
    using (Form1 duplicateShortcutForm = CreateTestForm())
    {
        duplicateShortcutProject.ActiveLayer.Image.SetPixel(1, 1, Color.Magenta);
        duplicateShortcutForm.Show();
        typeof(Form1).GetMethod("ShowProject",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(duplicateShortcutForm, [duplicateShortcutProject]);
        var duplicateShortcut = new KeyEventArgs(Keys.Control | Keys.J);
        typeof(Form1).GetMethod("OnKeyDown",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(duplicateShortcutForm, [duplicateShortcut]);
        Check(duplicateShortcut.SuppressKeyPress && duplicateShortcutProject.Layers.Count == 2 &&
            duplicateShortcutProject.ActiveLayer.Name == "Layer 1 copy" &&
            duplicateShortcutProject.ActiveLayer.Image.GetPixel(1, 1).ToArgb() == Color.Magenta.ToArgb(),
            "Ctrl+J did not duplicate the active layer.");
    }
    using (Form1 freshInstallForm = CreateTestForm())
    {
        var freshInstallFlags = System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic;
        var openProjects = (List<PixelProject>)typeof(Form1).GetField("projects", freshInstallFlags)!
            .GetValue(freshInstallForm)!;
        var recentProjects = (List<PixelProject>)typeof(Form1).GetField("recentProjects", freshInstallFlags)!
            .GetValue(freshInstallForm)!;
        var savedRecentProjects = (List<RecentProjectEntry>)typeof(Form1)
            .GetField("savedRecentProjects", freshInstallFlags)!.GetValue(freshInstallForm)!;
        Check(openProjects.Count == 0 && recentProjects.Count == 0 && savedRecentProjects.Count == 0 &&
            !ControlsWithin(freshInstallForm).Any(control => control.GetType().Name == "EditorCanvas"),
            "A fresh install opened or displayed a project before the user created or opened one.");
    }
    using (var defaultColorsProject = new PixelProject("Default colors", 2, 2))
    using (Form1 defaultColorsForm = CreateTestForm())
    {
        defaultColorsForm.Show();
        typeof(Form1).GetMethod("ShowProject",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(defaultColorsForm, [defaultColorsProject]);
        Application.DoEvents();
        Button foregroundButton = (Button)ControlsWithin(defaultColorsForm).Single(control =>
            control.AccessibleName == "Foreground color");
        Button backgroundButton = (Button)ControlsWithin(defaultColorsForm).Single(control =>
            control.AccessibleName == "Background color");
        Check(foregroundButton.BackColor.ToArgb() == Color.Black.ToArgb() &&
            backgroundButton.BackColor.ToArgb() == Color.White.ToArgb(),
            "A first launch without saved colors did not start with black foreground and white background.");
    }
    using (var panProject = new PixelProject("Pan checkerboard", 2, 2))
    using (Form1 panForm = CreateTestForm())
    {
        panForm.StartPosition = FormStartPosition.Manual;
        panForm.Bounds = new Rectangle(100, 100, 900, 600);
        panForm.Show();
        typeof(Form1).GetMethod("ShowProject",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(panForm, [panProject]);
        Application.DoEvents();

        var panCanvasType = typeof(Form1).GetNestedType("EditorCanvas",
            System.Reflection.BindingFlags.NonPublic)!;
        Control panCanvas = ControlsWithin(panForm).Single(control => control.GetType() == panCanvasType);
        var panFlags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        RectangleF boundsBeforePan = (RectangleF)panCanvasType.GetProperty("ViewBounds", panFlags)!
            .GetValue(panCanvas)!;
        float scaleBeforePan = boundsBeforePan.Width / panProject.Width;
        Point sampleBeforePan = new(
            (int)Math.Floor(boundsBeforePan.Left + scaleBeforePan / 2),
            (int)Math.Floor(boundsBeforePan.Top + scaleBeforePan / 2));
        using var beforePan = new Bitmap(panCanvas.ClientSize.Width, panCanvas.ClientSize.Height);
        panCanvas.DrawToBitmap(beforePan, panCanvas.ClientRectangle);
        int checkerColor = beforePan.GetPixel(sampleBeforePan.X, sampleBeforePan.Y).ToArgb();
        Point sameCheckerCellSample = new(
            (int)Math.Floor(boundsBeforePan.Left + scaleBeforePan * 0.75f),
            sampleBeforePan.Y);
        int sameCellColor = beforePan.GetPixel(
            sameCheckerCellSample.X, sameCheckerCellSample.Y).ToArgb();
        Check(checkerColor == sameCellColor,
            "The transparency checkerboard varied in color inside a single pixel cell.");

        Point panStart = new(panCanvas.ClientSize.Width / 2, panCanvas.ClientSize.Height / 2);
        const int panDeltaX = 9;
        const int panDeltaY = 7;
        Point panEnd = new(panStart.X + panDeltaX, panStart.Y + panDeltaY);
        panCanvasType.GetMethod("OnMouseDown", panFlags)!.Invoke(panCanvas,
            [new MouseEventArgs(MouseButtons.Middle, 1, panStart.X, panStart.Y, 0)]);
        panCanvasType.GetMethod("OnMouseMove", panFlags)!.Invoke(panCanvas,
            [new MouseEventArgs(MouseButtons.Middle, 0, panEnd.X, panEnd.Y, 0)]);
        panCanvasType.GetMethod("OnMouseUp", panFlags)!.Invoke(panCanvas,
            [new MouseEventArgs(MouseButtons.Middle, 1, panEnd.X, panEnd.Y, 0)]);
        Application.DoEvents();

        Point sampleAfterPan = new(sampleBeforePan.X + panDeltaX, sampleBeforePan.Y + panDeltaY);
        using var afterPan = new Bitmap(panCanvas.ClientSize.Width, panCanvas.ClientSize.Height);
        panCanvas.DrawToBitmap(afterPan, panCanvas.ClientRectangle);
        Check((checkerColor == Color.FromArgb(145, 145, 145).ToArgb() ||
                checkerColor == Color.FromArgb(190, 190, 190).ToArgb()) &&
            afterPan.GetPixel(sampleAfterPan.X, sampleAfterPan.Y).ToArgb() == checkerColor,
            "Panning changed the checkerboard color at a fixed canvas pixel.");
    }
    string savedRecentsDirectory = Path.Combine(formStateDirectory, "saved-recents");
    Directory.CreateDirectory(savedRecentsDirectory);
    string savedProjectPath = Path.Combine(savedRecentsDirectory, "Saved Project.zbit");
    using (var savedProject = new PixelProject("Saved Project", 2, 2))
    {
        savedProject.AddLayer();
        savedProject.RenameLayer("Top");
        PixelProjectFile.Save(savedProject, savedProjectPath, false);
        var savedRecentStore = new RecentProjectStore(Path.Combine(savedRecentsDirectory, "recent.json"));
        savedRecentStore.Save([RecentProjectStore.CreateEntry(savedProject)]);
        using var unsavedProject = new PixelProject("Unsaved Draft", 2, 2);
        using var recentForm = new Form1(savedRecentStore,
            new RecoveryStore(Path.Combine(savedRecentsDirectory, "recovery")),
            new PaletteStore(Path.Combine(savedRecentsDirectory, "palette.json")),
            new WorkspacePreferencesStore(Path.Combine(savedRecentsDirectory, "workspace.json")),
            new KeyboardShortcutStore(Path.Combine(savedRecentsDirectory, "keyboard-shortcuts.json")));
        var recentProjectsForTest = (List<PixelProject>)typeof(Form1).GetField("recentProjects",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(recentForm)!;
        recentProjectsForTest.Add(unsavedProject);
        typeof(Form1).GetMethod("ShowMainMenu",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(recentForm, null);
        Control[] mainMenuControls = ControlsWithin(recentForm).ToArray();
        TableLayoutPanel recentProjectCard = mainMenuControls.OfType<TableLayoutPanel>()
            .Single(panel => panel.AccessibleName == "Recent project Saved Project");
        Control recentThumbnail = mainMenuControls.Single(control =>
            control.AccessibleName == "Canvas preview for Saved Project");
        Label recentTitle = mainMenuControls.OfType<Label>().Single(label =>
            label.AccessibleName == "Open project Saved Project");
        Label recentEdited = mainMenuControls.OfType<Label>().Single(label => label.Text == "just now");
        recentProjectCard.PerformLayout();
        Check(recentThumbnail.Left == recentTitle.Left &&
            recentThumbnail.Left == recentEdited.Left &&
            recentThumbnail.Width == recentProjectCard.ClientSize.Width &&
            recentThumbnail.Width == recentTitle.Width &&
            recentThumbnail.Width == recentEdited.Width &&
            recentThumbnail.Left + recentThumbnail.Width / 2 == recentProjectCard.ClientSize.Width / 2,
            "Recent project thumbnail and labels are not aligned within the card.");
        Panel mainMenuSidebar = mainMenuControls.OfType<Panel>()
            .Single(panel => panel.AccessibleName == "Main menu sidebar");
        TableLayoutPanel mainMenuContent = mainMenuControls.OfType<TableLayoutPanel>()
            .Single(panel => panel.AccessibleName == "Main menu content");
        Check(mainMenuSidebar.BackColor == Color.FromArgb(45, 45, 61) &&
            mainMenuContent.BackColor == recentForm.BackColor,
            "The main menu colors do not match the editor theme.");
        string expectedAppVersion = typeof(Form1).Assembly.GetName().Version!.ToString(3);
        TableLayoutPanel sidebarBranding = mainMenuControls.OfType<TableLayoutPanel>()
            .Single(panel => panel.AccessibleName == "Sidebar branding");
        PictureBox appLogo = mainMenuControls.OfType<PictureBox>()
            .Single(pictureBox => pictureBox.AccessibleName == "Zainypix logo");
        Button homeNavigationButton = mainMenuControls.OfType<Button>()
            .Single(button => button.Text == "Home");
        Label versionLabel = mainMenuControls.OfType<Label>()
            .Single(label => label.AccessibleName == "Application version");
        Check(versionLabel.Text == $"Version {expectedAppVersion}" &&
            sidebarBranding.GetRow(appLogo) < sidebarBranding.GetRow(versionLabel) &&
            appLogo.Image is Image logoArtwork && logoArtwork.Width > logoArtwork.Height &&
            appLogo.Width == homeNavigationButton.Width && appLogo.Anchor.HasFlag(AnchorStyles.Left) &&
            versionLabel.Width == homeNavigationButton.Width &&
            versionLabel.TextAlign == ContentAlignment.MiddleCenter,
            "The main menu logo or its version label is missing.");
        Check(mainMenuControls.OfType<Label>().Any(label => label.Text == "Recent") &&
            mainMenuControls.OfType<Button>().Any(button => button.Text == "Check for Updates") &&
            mainMenuControls.OfType<Button>().Any(button => button.Text == "Create New"),
            "The main menu gallery or its left-side actions are missing.");
        Check(mainMenuControls.OfType<Label>().Any(label =>
                label.AccessibleName == "Open project Saved Project") &&
            mainMenuControls.All(control => control.AccessibleName != "Open project Unsaved Draft"),
            "The recent-project list includes unsaved projects or omits saved projects.");
        Check(mainMenuControls.OfType<Label>().Where(label =>
                label.AccessibleName == "Open project Saved Project" || label.Text == "just now")
                .All(label => label.TextAlign == ContentAlignment.MiddleCenter),
            "Recent project card text is not centered beneath its thumbnail.");
        TextBox recentFilter = mainMenuControls.OfType<TextBox>()
            .Single(textBox => textBox.AccessibleName == "Filter recent projects");
        recentFilter.Text = "no matching project";
        Check(ControlsWithin(recentForm).OfType<Label>()
                .Any(label => label.Text == "No recent projects match your filter."),
            "The recent-project filter did not show an empty result state.");
        var openProjectPath = typeof(Form1).GetMethod("OpenProjectPath",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        openProjectPath.Invoke(recentForm, [savedProjectPath]);
        var openedProjects = (List<PixelProject>)typeof(Form1).GetField("projects",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(recentForm)!;
        Check(openedProjects.Count == 1 &&
            openedProjects[0].Layers.Select(layer => layer.Name).SequenceEqual(["Layer 1", "Top"]) &&
            openedProjects[0].ActiveLayer.Name == "Top",
            "Opening a saved project added a layer or changed its active layer.");
        openProjectPath.Invoke(recentForm, [savedProjectPath]);
        Check(openedProjects.Count == 1 && openedProjects[0].Layers.Count == 2,
            "Reopening an already open project added another layer.");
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
        MenuStrip editorMenuStrip = ControlsWithin(moveForm).OfType<MenuStrip>().Single();
        Check(!ControlsWithin(moveForm).OfType<Label>().Any(label => label.Text == "≡"),
            "Decorative section-menu icons were still shown in the tools panel.");
        ToolStripMenuItem editMenuItem = editorMenuStrip.Items.OfType<ToolStripMenuItem>()
            .Single(item => item.Text == "Edit");
        ToolStripMenuItem preferencesMenuItem = editMenuItem.DropDownItems.OfType<ToolStripMenuItem>()
            .Single(item => item.Text == "Preferences");
        Check(editMenuItem.DropDownItems.OfType<ToolStripMenuItem>()
                .Any(item => item.Text == "Keyboard Shortcuts...") &&
            preferencesMenuItem.DropDownItems.OfType<ToolStripMenuItem>()
                .Any(item => item.Text == "Keyboard Shortcuts...") &&
            editorMenuStrip.Items.OfType<ToolStripMenuItem>().Single(item => item.Text == "File")
                .DropDownItems.OfType<ToolStripMenuItem>().Any(item => item.Text == "Import Shortcuts..."),
            "The keyboard shortcuts editor is not accessible from the Edit and File menus.");
        bool shortcutEditorOpened = false;
        using (var closeShortcutEditor = new System.Windows.Forms.Timer { Interval = 25 })
        {
            closeShortcutEditor.Tick += (_, _) =>
            {
                KeyboardShortcutsDialog? dialog = Application.OpenForms.Cast<Form>()
                    .OfType<KeyboardShortcutsDialog>().FirstOrDefault();
                if (dialog is null) return;
                shortcutEditorOpened = ControlsWithin(dialog).OfType<TextBox>()
                    .Any(textBox => textBox.PlaceholderText == "Search commands...") &&
                    ControlsWithin(dialog).OfType<DataGridView>().Any(grid => grid.Columns.Count == 4);
                closeShortcutEditor.Stop();
                dialog.Close();
            };
            closeShortcutEditor.Start();
            editMenuItem.DropDownItems.OfType<ToolStripMenuItem>()
                .Single(item => item.Text == "Keyboard Shortcuts...").PerformClick();
        }
        Check(shortcutEditorOpened, "The Keyboard Shortcuts menu did not open its searchable editor.");
        Control canvas = ControlsWithin(moveForm).Single(control => control.GetType().Name == "EditorCanvas");
        Type canvasType = canvas.GetType();
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var pencilCursorButton = (Button)ControlsWithin(moveForm).Single(control =>
            control.AccessibleName == "Pencil");
        Check((bool)canvasType.GetProperty("IsPencil", flags)!.GetValue(canvas)! &&
            canvas.Cursor == Cursors.Cross &&
            pencilCursorButton.BackColor == Color.FromArgb(45, 93, 160),
            "A newly opened project did not select Pencil with its crosshair cursor.");
        var moveCursorButton = (Button)ControlsWithin(moveForm).Single(control =>
            control.AccessibleName == "Move");
        moveCursorButton.PerformClick();
        Check(canvas.Cursor == Cursors.SizeAll,
            "The Move tool did not use a standard move cursor.");
        var handCursorButton = (Button)ControlsWithin(moveForm).Single(control =>
            control.AccessibleName == "Hand / pan");
        handCursorButton.PerformClick();
        Check(canvas.Cursor == Cursors.Hand,
            "The Hand tool did not use the standard hand cursor.");
        pencilCursorButton.PerformClick();
        Check(canvas.Cursor == Cursors.Cross,
            "The Pencil tool did not use the standard crosshair cursor.");
        canvasType.GetMethod("SetActualSize", flags)!.Invoke(canvas, null);
        canvasType.GetProperty("IsMove", flags)!.SetValue(canvas, true);
        RectangleF canvasBounds = (RectangleF)canvasType.GetProperty("ViewBounds", flags)!.GetValue(canvas)!;
        Point start = new((int)Math.Floor(canvasBounds.Left) - 3, (int)Math.Floor(canvasBounds.Top) + 2);
        Point end = new(start.X + 5, start.Y);
        var mouseDown = canvasType.GetMethod("OnMouseDown", flags)!;
        var mouseMove = canvasType.GetMethod("OnMouseMove", flags)!;
        var mouseUp = canvasType.GetMethod("OnMouseUp", flags)!;
        Point ScreenPointForPixel(int x, int y) => new(
            (int)Math.Floor(canvasBounds.Left + (x + 0.5f) * canvasBounds.Width / moveProject.Width),
            (int)Math.Floor(canvasBounds.Top + (y + 0.5f) * canvasBounds.Height / moveProject.Height));
        mouseDown.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, start.X, start.Y, 0)]);
        mouseMove.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 0, end.X, end.Y, 0)]);
        mouseUp.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, end.X, end.Y, 0)]);
        Check(moveProject.Image.GetPixel(5, 0).ToArgb() == Color.Red.ToArgb(),
            "The move tool did not move the active layer when dragging from outside the canvas.");
        canvas.Focus();
        Application.DoEvents();
        var formKeyDown = typeof(Form1).GetMethod("OnKeyDown", flags)!;
        var layerNudge = new KeyEventArgs(Keys.Right);
        formKeyDown.Invoke(moveForm, [layerNudge]);
        Check(layerNudge.SuppressKeyPress &&
            moveProject.Image.GetPixel(5, 0).A == 0 &&
            moveProject.Image.GetPixel(6, 0).ToArgb() == Color.Red.ToArgb(),
            "The Move tool did not nudge the active layer one pixel with the Right arrow.");
        moveProject.Undo();
        Check(moveProject.Image.GetPixel(5, 0).ToArgb() == Color.Red.ToArgb() &&
            moveProject.Image.GetPixel(6, 0).A == 0,
            "Undo did not reverse the layer keyboard nudge.");

        var formKeyUp = typeof(Form1).GetMethod("OnKeyUp", flags)!;
        void CheckToolShortcut(Keys key, string propertyName)
        {
            var keyEvent = new KeyEventArgs(key);
            formKeyDown.Invoke(moveForm, [keyEvent]);
            Check(keyEvent.SuppressKeyPress &&
                (bool)canvasType.GetProperty(propertyName, flags)!.GetValue(canvas)!,
                $"The {key} shortcut did not select its tool.");
        }
        CheckToolShortcut(Keys.G, "IsFill");
        CheckToolShortcut(Keys.Z, "IsZoom");
        CheckToolShortcut(Keys.Q, "IsSelect");
        CheckToolShortcut(Keys.V, "IsMove");
        CheckToolShortcut(Keys.E, "IsEraser");
        CheckToolShortcut(Keys.B, "IsPencil");
        for (int y = 0; y < 4; y++)
            for (int x = 4; x < 8; x++)
                moveProject.Image.SetPixel(x, y, Color.Transparent);
        moveProject.Image.SetPixel(4, 0, Color.Red);
        moveProject.Image.SetPixel(5, 0, Color.Blue);
        moveProject.Image.SetPixel(4, 1, Color.Green);
        moveProject.Image.SetPixel(5, 1, Color.Yellow);
        canvasType.GetMethod("SetZoomAtCenter", flags)!.Invoke(canvas, [16f]);
        canvas.Focus();
        var transformShortcut = new KeyEventArgs(Keys.Control | Keys.T);
        formKeyDown.Invoke(moveForm, [transformShortcut]);
        Check(transformShortcut.SuppressKeyPress &&
            (bool)canvasType.GetProperty("IsTransforming", flags)!.GetValue(canvas)!,
            "Ctrl+T did not enter Free Transform mode.");
        RectangleF transformView = (RectangleF)canvasType.GetProperty("ViewBounds", flags)!.GetValue(canvas)!;
        Point ScreenPointForEdge(int x, int y) => new(
            (int)Math.Floor(transformView.Left + x * transformView.Width / moveProject.Width + 0.5f),
            (int)Math.Floor(transformView.Top + y * transformView.Height / moveProject.Height + 0.5f));
        Point topLeftHandle = ScreenPointForEdge(4, 0);
        mouseMove.Invoke(canvas, [new MouseEventArgs(MouseButtons.None, 0,
            topLeftHandle.X, topLeftHandle.Y, 0)]);
        Check(canvas.Cursor == Cursors.SizeNWSE,
            "The top-left transform handle did not show a diagonal resize cursor.");
        Point rightHandle = ScreenPointForEdge(6, 1);
        mouseMove.Invoke(canvas, [new MouseEventArgs(MouseButtons.None, 0,
            rightHandle.X, rightHandle.Y, 0)]);
        Check(canvas.Cursor == Cursors.SizeWE,
            "The right transform handle did not show a horizontal resize cursor.");
        Point topHandle = ScreenPointForEdge(5, 0);
        mouseMove.Invoke(canvas, [new MouseEventArgs(MouseButtons.None, 0,
            topHandle.X, topHandle.Y, 0)]);
        Check(canvas.Cursor == Cursors.SizeNS,
            "The top transform handle did not show a vertical resize cursor.");
        Point resizeStart = ScreenPointForEdge(6, 2);
        Point resizeEnd = ScreenPointForEdge(8, 4);
        mouseDown.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, resizeStart.X, resizeStart.Y, 0)]);
        mouseMove.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 0, resizeEnd.X, resizeEnd.Y, 0)]);
        mouseUp.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, resizeEnd.X, resizeEnd.Y, 0)]);
        canvasType.GetMethod("FlipTransform", flags)!.Invoke(canvas, [true]);
        canvasType.GetMethod("FlipTransform", flags)!.Invoke(canvas, [false]);
        Point transformCenter = ScreenPointForEdge(6, 2);
        var transformDoubleClick = new MouseEventArgs(
            MouseButtons.Left, 2, transformCenter.X, transformCenter.Y, 0);
        canvasType.GetMethod("OnMouseDoubleClick", flags)!.Invoke(canvas, [transformDoubleClick]);
        mouseUp.Invoke(canvas, [transformDoubleClick]);
        Check(!(bool)canvasType.GetProperty("IsTransforming", flags)!.GetValue(canvas)! &&
            moveProject.Image.GetPixel(4, 0).ToArgb() == Color.Yellow.ToArgb() &&
            moveProject.Image.GetPixel(7, 1).ToArgb() == Color.Green.ToArgb() &&
            moveProject.Image.GetPixel(4, 2).ToArgb() == Color.Blue.ToArgb() &&
            moveProject.Image.GetPixel(7, 3).ToArgb() == Color.Red.ToArgb(),
            "Free Transform did not scale and flip the active layer.");
        moveProject.Undo();
        Check(moveProject.Image.GetPixel(4, 0).ToArgb() == Color.Red.ToArgb() &&
            moveProject.Image.GetPixel(5, 0).ToArgb() == Color.Blue.ToArgb(),
            "Undo did not reverse the Free Transform.");
        moveProject.Redo();
        var moveTransformShortcut = new KeyEventArgs(Keys.Control | Keys.T);
        formKeyDown.Invoke(moveForm, [moveTransformShortcut]);
        Point moveTransformStart = ScreenPointForEdge(6, 2);
        Point moveTransformEnd = ScreenPointForEdge(7, 2);
        mouseDown.Invoke(canvas, [new MouseEventArgs(
            MouseButtons.Left, 1, moveTransformStart.X, moveTransformStart.Y, 0)]);
        mouseMove.Invoke(canvas, [new MouseEventArgs(
            MouseButtons.Left, 0, moveTransformEnd.X, moveTransformEnd.Y, 0)]);
        mouseUp.Invoke(canvas, [new MouseEventArgs(
            MouseButtons.Left, 1, moveTransformEnd.X, moveTransformEnd.Y, 0)]);
        var moveTransformCommit = new KeyEventArgs(Keys.Enter);
        formKeyDown.Invoke(moveForm, [moveTransformCommit]);
        Check(moveTransformShortcut.SuppressKeyPress && moveTransformCommit.SuppressKeyPress &&
            moveProject.Image.GetPixel(4, 0).A == 0 &&
            moveProject.Image.GetPixel(5, 0).ToArgb() == Color.Yellow.ToArgb() &&
            moveProject.Image.GetPixel(8, 0).ToArgb() == Color.Green.ToArgb(),
            "Dragging inside the transform rectangle did not move its pixels.");
        moveProject.Undo();
        Check(moveProject.Image.GetPixel(4, 0).ToArgb() == Color.Yellow.ToArgb() &&
            moveProject.Image.GetPixel(5, 0).ToArgb() == Color.Yellow.ToArgb(),
            "Undo did not reverse moving the transform rectangle.");
        moveProject.Redo();
        var cancelTransform = new KeyEventArgs(Keys.Control | Keys.T);
        formKeyDown.Invoke(moveForm, [cancelTransform]);
        var cancelKey = new KeyEventArgs(Keys.Escape);
        formKeyDown.Invoke(moveForm, [cancelKey]);
        Check(cancelTransform.SuppressKeyPress && cancelKey.SuppressKeyPress &&
            !(bool)canvasType.GetProperty("IsTransforming", flags)!.GetValue(canvas)! &&
            moveProject.Image.GetPixel(5, 0).ToArgb() == Color.Yellow.ToArgb(),
            "Escape did not cancel transform mode without changing the layer.");
        var brushSizeProperty = canvasType.GetProperty("BrushSize", flags)!;
        var increaseBrushSize = new KeyEventArgs(Keys.OemCloseBrackets);
        formKeyDown.Invoke(moveForm, [increaseBrushSize]);
        Check(increaseBrushSize.SuppressKeyPress && (int)brushSizeProperty.GetValue(canvas)! == 2 &&
            ControlsWithin(moveForm).OfType<Label>().Any(label => label.Text == "Brush: 2 px"),
            "The ] key did not increase and display the pencil brush size.");
        var decreaseBrushSize = new KeyEventArgs(Keys.OemOpenBrackets);
        formKeyDown.Invoke(moveForm, [decreaseBrushSize]);
        Check(decreaseBrushSize.SuppressKeyPress && (int)brushSizeProperty.GetValue(canvas)! == 1,
            "The [ key did not decrease the brush size to one pixel.");
        CheckToolShortcut(Keys.E, "IsEraser");
        formKeyDown.Invoke(moveForm, [new KeyEventArgs(Keys.OemCloseBrackets)]);
        Check((int)brushSizeProperty.GetValue(canvas)! == 2,
            "The brush size shortcut did not also adjust the Eraser.");
        CheckToolShortcut(Keys.B, "IsPencil");
        var altDown = new KeyEventArgs(Keys.Menu);
        formKeyDown.Invoke(moveForm, [altDown]);
        Check(altDown.SuppressKeyPress &&
            (bool)canvasType.GetProperty("IsEyedropper", flags)!.GetValue(canvas)!,
            "Holding Alt while using Pencil did not select Eyedropper and suppress the menu accelerator.");
        Point samplePixel = ScreenPointForPixel(5, 0);
        mouseDown.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, samplePixel.X, samplePixel.Y, 0)]);
        Check((bool)canvasType.GetProperty("IsEyedropper", flags)!.GetValue(canvas)!,
            "Sampling a color restored Pencil before Alt was released.");
        mouseUp.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, samplePixel.X, samplePixel.Y, 0)]);
        var altUp = new KeyEventArgs(Keys.Menu);
        formKeyUp.Invoke(moveForm, [altUp]);
        Check(altUp.SuppressKeyPress &&
            (bool)canvasType.GetProperty("IsPencil", flags)!.GetValue(canvas)!,
            "Releasing Alt did not restore the Pencil tool.");
        var suppressAltMenuField = typeof(Form1).GetField("suppressBareAltMenuActivation", flags)!;
        Check((bool)suppressAltMenuField.GetValue(moveForm)!,
            "Releasing bare Alt did not retain the menu-suppression state.");
        Message bareAltMenuCommand = Message.Create(moveForm.Handle, 0x0112, (IntPtr)0xF100, IntPtr.Zero);
        typeof(Form1).GetMethod("WndProc", flags)!.Invoke(moveForm, [bareAltMenuCommand]);
        Check(!(bool)suppressAltMenuField.GetValue(moveForm)! && !editorMenuStrip.Focused,
            "The bare Alt system command activated the menu strip.");
        ((Button)ControlsWithin(moveForm).Single(control =>
            control.AccessibleName == "Fill bucket")).PerformClick();
        Check((bool)canvasType.GetProperty("IsFill", flags)!.GetValue(canvas)!,
            "The Fill bucket tool was not selected before testing its temporary Eyedropper.");
        using Bitmap fillSampleComposite = moveProject.CreateComposite();
        Color expectedFillSample = fillSampleComposite.GetPixel(5, 0);
        RectangleF fillSampleBounds = (RectangleF)canvasType.GetProperty("ViewBounds", flags)!.GetValue(canvas)!;
        Point fillSamplePoint = new(
            (int)Math.Floor(fillSampleBounds.Left + 5.5f * fillSampleBounds.Width / moveProject.Width),
            (int)Math.Floor(fillSampleBounds.Top + 0.5f * fillSampleBounds.Height / moveProject.Height));
        var fillAltDown = new KeyEventArgs(Keys.Menu);
        formKeyDown.Invoke(moveForm, [fillAltDown]);
        Check(fillAltDown.SuppressKeyPress &&
            (bool)canvasType.GetProperty("IsEyedropper", flags)!.GetValue(canvas)!,
            "Holding Alt while using Fill did not temporarily select Eyedropper.");
        mouseDown.Invoke(canvas, [new MouseEventArgs(
            MouseButtons.Left, 1, fillSamplePoint.X, fillSamplePoint.Y, 0)]);
        Check((bool)canvasType.GetProperty("IsEyedropper", flags)!.GetValue(canvas)! &&
            ((Color)canvasType.GetProperty("DrawingColor", flags)!.GetValue(canvas)!).ToArgb() ==
                expectedFillSample.ToArgb(),
            "Alt-clicking while using Fill did not sample the canvas color.");
        var fillAltUp = new KeyEventArgs(Keys.Menu);
        formKeyUp.Invoke(moveForm, [fillAltUp]);
        Check(fillAltUp.SuppressKeyPress &&
            (bool)canvasType.GetProperty("IsFill", flags)!.GetValue(canvas)!,
            "Releasing Alt did not restore the Fill bucket tool.");
        CheckToolShortcut(Keys.V, "IsMove");

        PixelLayer bottomLayer = moveProject.ActiveLayer;
        bottomLayer.Image.SetPixel(0, 0, Color.White);
        moveProject.AddLayer();
        PixelLayer lockedLayer = moveProject.ActiveLayer;
        lockedLayer.Image.SetPixel(0, 1, Color.Blue);
        moveProject.SetLayerLocked(true);
        moveProject.AddLayer();
        PixelLayer hiddenLayer = moveProject.ActiveLayer;
        hiddenLayer.Image.SetPixel(0, 2, Color.Green);
        moveProject.SetLayerVisible(false);
        moveProject.AddLayer();
        PixelLayer topLayer = moveProject.ActiveLayer;
        topLayer.Image.SetPixel(0, 3, Color.Yellow);
        var autoSelect = (CheckBox)ControlsWithin(moveForm).Single(control =>
            control.AccessibleName == "Auto select sprite layers");
        var autoSelectLayerAt = canvasType.GetMethod("AutoSelectLayerAt", flags)!;
        Check(!autoSelect.Checked, "Auto Select should be off by default.");
        autoSelectLayerAt.Invoke(canvas, [new Point(0, 0), Keys.None]);
        Check(moveProject.ActiveLayer == topLayer,
            "Auto Select changed the active layer while disabled and Ctrl was not held.");
        formKeyDown.Invoke(moveForm, [new KeyEventArgs(Keys.ControlKey)]);
        Check(autoSelect.Checked,
            "Holding Ctrl did not temporarily check Auto Select.");
        typeof(Form1).GetMethod("OnKeyUp", flags)!.Invoke(moveForm, [new KeyEventArgs(Keys.ControlKey)]);
        Check(!autoSelect.Checked,
            "Auto Select remained temporarily checked after Ctrl was released.");
        autoSelectLayerAt.Invoke(canvas, [new Point(0, 0), Keys.Control]);
        Check(moveProject.ActiveLayer == bottomLayer,
            "Holding Ctrl did not temporarily enable sprite-layer selection.");
        autoSelectLayerAt.Invoke(canvas, [new Point(0, 3), Keys.Control | Keys.Shift]);
        PixelLayer[] autoSelectedLayers = (PixelLayer[])canvasType.GetField("selectedLayersForMove", flags)!
            .GetValue(canvas)!;
        Check(moveProject.ActiveLayer == topLayer && autoSelectedLayers.Length == 2 &&
            autoSelectedLayers.Contains(bottomLayer) && autoSelectedLayers.Contains(topLayer),
            "Ctrl+Shift-click did not add the clicked sprite layer to the selection.");
        var groupNudge = new KeyEventArgs(Keys.Right);
        formKeyDown.Invoke(moveForm, [groupNudge]);
        Check(groupNudge.SuppressKeyPress &&
            bottomLayer.Image.GetPixel(1, 0).ToArgb() == Color.White.ToArgb() &&
            topLayer.Image.GetPixel(1, 3).ToArgb() == Color.Yellow.ToArgb() &&
            lockedLayer.Image.GetPixel(0, 1).ToArgb() == Color.Blue.ToArgb() &&
            hiddenLayer.Image.GetPixel(0, 2).ToArgb() == Color.Green.ToArgb(),
            "Arrow-key movement did not move only visible, unlocked selected layers.");
        moveProject.Undo();
        Check(bottomLayer.Image.GetPixel(0, 0).ToArgb() == Color.White.ToArgb() &&
            topLayer.Image.GetPixel(0, 3).ToArgb() == Color.Yellow.ToArgb() &&
            bottomLayer.Image.GetPixel(1, 0).A == 0 && topLayer.Image.GetPixel(1, 3).A == 0,
            "Undo did not reverse the selected-layer group move as one operation.");
        canvasType.GetMethod("BeginMove", flags)!.Invoke(canvas, [new Point(-1, 0), false]);
        canvasType.GetField("moveOffset", flags)!.SetValue(canvas, new Point(1, 0));
        canvasType.GetMethod("FinishStroke")!.Invoke(canvas, null);
        Check(bottomLayer.Image.GetPixel(1, 0).ToArgb() == Color.White.ToArgb() &&
            topLayer.Image.GetPixel(1, 3).ToArgb() == Color.Yellow.ToArgb() &&
            lockedLayer.Image.GetPixel(0, 1).ToArgb() == Color.Blue.ToArgb() &&
            hiddenLayer.Image.GetPixel(0, 2).ToArgb() == Color.Green.ToArgb(),
            "Dragging did not move the selected visible, unlocked layers together.");
        moveProject.Undo();
        topLayer.Image.SetPixel(0, 3, Color.Transparent);
        autoSelect.Checked = true;
        autoSelectLayerAt.Invoke(canvas, [new Point(0, 0), Keys.None]);
        Check(moveProject.ActiveLayer == bottomLayer,
            "The Auto Select checkbox did not select the sprite layer under the pointer.");
        moveProject.SelectLayer(topLayer);

        canvasType.GetMethod("SetZoomAtCenter", flags)!.Invoke(canvas, [4f]);
        canvasBounds = (RectangleF)canvasType.GetProperty("ViewBounds", flags)!.GetValue(canvas)!;
        canvasType.GetProperty("IsMove", flags)!.SetValue(canvas, false);
        canvasType.GetProperty("IsSelect", flags)!.SetValue(canvas, true);
        int selectionRow = 1;
        Point selectionStart = ScreenPointForPixel(-1, selectionRow);
        moveProject.Image.SetPixel(1, selectionRow, Color.Red);
        moveProject.Image.SetPixel(2, selectionRow + 1, Color.Green);
        moveProject.Image.SetPixel(3, selectionRow + 2, Color.Blue);
        Point selectionEnd = ScreenPointForPixel(4, selectionRow + 2);
        mouseDown.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, selectionStart.X, selectionStart.Y, 0)]);
        mouseMove.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 0, selectionEnd.X, selectionEnd.Y, 0)]);
        mouseUp.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, selectionEnd.X, selectionEnd.Y, 0)]);
        Rectangle selected = (Rectangle)canvasType.GetProperty("Selection", flags)!.GetValue(canvas)!;
        Check(selected.X == 0 && selected.Right == 5,
            "A rectangular selection could not be dragged in from outside the canvas.");
        Point selectionInterior = ScreenPointForPixel(2, selectionRow + 1);
        canvas.Focus();
        var selectToolNudge = new KeyEventArgs(Keys.Right);
        formKeyDown.Invoke(moveForm, [selectToolNudge]);
        Check(selectToolNudge.SuppressKeyPress &&
            (bool)canvasType.GetProperty("IsMove", flags)!.GetValue(canvas)! &&
            !(bool)canvasType.GetProperty("IsSelect", flags)!.GetValue(canvas)! &&
            canvasType.GetProperty("Selection", flags)!.GetValue(canvas) is Rectangle autoMovedSelection &&
            autoMovedSelection == new Rectangle(2, selectionRow, 3, 3) &&
            moveProject.Image.GetPixel(1, selectionRow).ToArgb() == Color.Red.ToArgb(),
            "Arrow-key nudging with the Select tool did not switch to Move and start moving the selection.");
        canvas.Focus();
        formKeyDown.Invoke(moveForm, [new KeyEventArgs(Keys.Left)]);
        selected = (Rectangle)canvasType.GetProperty("Selection", flags)!.GetValue(canvas)!;
        Check(selected == new Rectangle(1, selectionRow, 3, 3) &&
            (bool)canvasType.GetProperty("IsMove", flags)!.GetValue(canvas)!,
            $"The Left arrow did not return the automatically moved selection to its trimmed bounds; got {selected}.");
        var selectionMask = (Bitmap)canvasType.GetProperty("SelectionMask", flags)!.GetValue(canvas)!;
        Check(selectionMask.GetPixel(0, 0).A != 0 && selectionMask.GetPixel(1, 1).A != 0 &&
            selectionMask.GetPixel(2, 2).A != 0 && selectionMask.GetPixel(0, 1).A == 0,
            "The move selection did not preserve the exact shape of its nontransparent pixels.");
        using var selectionPath = (GraphicsPath)canvasType.GetMethod("CreateSelectionPath", flags)!
            .Invoke(canvas, [selected, canvasBounds, canvasBounds.Width / moveProject.Width])!;
        PointF opaqueCell = new(canvasBounds.Left + (selected.X + 0.5f) * canvasBounds.Width / moveProject.Width,
            canvasBounds.Top + (selected.Y + 0.5f) * canvasBounds.Width / moveProject.Width);
        PointF transparentCell = new(canvasBounds.Left + (selected.X + 2.5f) * canvasBounds.Width / moveProject.Width,
            canvasBounds.Top + (selected.Y + 0.5f) * canvasBounds.Width / moveProject.Width);
        Check(selectionPath.IsVisible(opaqueCell) && !selectionPath.IsVisible(transparentCell),
            "The moving selection still includes transparent gaps inside its bounds.");
        var selectionMarchTimer = (System.Windows.Forms.Timer)canvasType.GetField("selectionMarchTimer", flags)!
            .GetValue(canvas)!;
        using var selectionOutlineBefore = new Bitmap(canvas.Width, canvas.Height);
        canvas.DrawToBitmap(selectionOutlineBefore, new Rectangle(0, 0, canvas.Width, canvas.Height));
        System.Threading.Thread.Sleep(selectionMarchTimer.Interval + 30);
        Application.DoEvents();
        using var selectionOutlineAfter = new Bitmap(canvas.Width, canvas.Height);
        canvas.DrawToBitmap(selectionOutlineAfter, new Rectangle(0, 0, canvas.Width, canvas.Height));
        bool outlineMoved = Enumerable.Range(0, canvas.Width).Any(x =>
            Enumerable.Range(0, canvas.Height).Any(y =>
                selectionOutlineBefore.GetPixel(x, y).ToArgb() != selectionOutlineAfter.GetPixel(x, y).ToArgb()));
        Check(selectionMarchTimer.Enabled && outlineMoved,
            "The rectangular selection boundary did not animate like marching ants.");
        canvas.Focus();
        var selectionNudgeRight = new KeyEventArgs(Keys.Right);
        formKeyDown.Invoke(moveForm, [selectionNudgeRight]);
        Check(selectionNudgeRight.SuppressKeyPress &&
            canvasType.GetProperty("Selection", flags)!.GetValue(canvas) is Rectangle nudgedSelection &&
            nudgedSelection == new Rectangle(2, selectionRow, 3, 3) &&
            moveProject.Image.GetPixel(1, selectionRow).ToArgb() == Color.Red.ToArgb() &&
            moveProject.Image.GetPixel(2, selectionRow).A == 0 &&
            moveProject.Image.GetPixel(2, selectionRow + 1).ToArgb() == Color.Green.ToArgb() &&
            moveProject.Image.GetPixel(3, selectionRow + 2).ToArgb() == Color.Blue.ToArgb(),
            "Nudging a floating selection changed layer pixels before placement.");
        canvas.Focus();
        formKeyDown.Invoke(moveForm, [new KeyEventArgs(Keys.Left)]);
        Check(canvasType.GetProperty("Selection", flags)!.GetValue(canvas) is Rectangle restoredSelection &&
            restoredSelection == selected &&
            moveProject.Image.GetPixel(1, selectionRow).ToArgb() == Color.Red.ToArgb() &&
            moveProject.Image.GetPixel(2, selectionRow + 1).ToArgb() == Color.Green.ToArgb() &&
            moveProject.Image.GetPixel(3, selectionRow + 2).ToArgb() == Color.Blue.ToArgb(),
            "The Left arrow did not move selected pixels back one pixel.");
        canvas.Focus();
        formKeyDown.Invoke(moveForm, [new KeyEventArgs(Keys.Down)]);
        Check(canvasType.GetProperty("Selection", flags)!.GetValue(canvas) is Rectangle downSelection &&
            downSelection == new Rectangle(1, selectionRow + 1, 3, 3) &&
        moveProject.Image.GetPixel(1, selectionRow).ToArgb() == Color.Red.ToArgb(),
        "The Down arrow changed layer pixels before the floating selection was placed.");
        canvas.Focus();
        formKeyDown.Invoke(moveForm, [new KeyEventArgs(Keys.Up)]);
        Check(canvasType.GetProperty("Selection", flags)!.GetValue(canvas) is Rectangle upSelection &&
            upSelection == selected &&
            moveProject.Image.GetPixel(1, selectionRow).ToArgb() == Color.Red.ToArgb(),
        "The Up arrow did not restore the floating selection without changing layer pixels.");

        Point outsidePoint = ScreenPointForPixel(0, selectionRow + 1);
        mouseDown.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, selectionInterior.X, selectionInterior.Y, 0)]);
        mouseMove.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 0, outsidePoint.X, outsidePoint.Y, 0)]);
        using var movingCanvas = new Bitmap(canvas.Width, canvas.Height);
        canvas.DrawToBitmap(movingCanvas, new Rectangle(0, 0, movingCanvas.Width, movingCanvas.Height));
        bool HasGreenInPixel(int pixelX, int pixelY)
        {
            float scale = canvasBounds.Width / moveProject.Width;
            int left = (int)Math.Ceiling(canvasBounds.Left + pixelX * scale + 0.5f);
            int top = (int)Math.Ceiling(canvasBounds.Top + pixelY * scale + 0.5f);
            int right = (int)Math.Floor(canvasBounds.Left + (pixelX + 1) * scale - 0.5f);
            int bottom = (int)Math.Floor(canvasBounds.Top + (pixelY + 1) * scale - 0.5f);
            for (int y = Math.Max(0, top); y <= Math.Min(movingCanvas.Height - 1, bottom); y++)
                for (int x = Math.Max(0, left); x <= Math.Min(movingCanvas.Width - 1, right); x++)
                    if (movingCanvas.GetPixel(x, y).ToArgb() == Color.Green.ToArgb())
                        return true;
            return false;
        }
        Check(!HasGreenInPixel(2, selectionRow + 1) && HasGreenInPixel(0, selectionRow + 1),
            "The moving selection preview kept drawing its source pixels or failed to update at the destination.");
        mouseUp.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, outsidePoint.X, outsidePoint.Y, 0)]);
        selected = (Rectangle)canvasType.GetProperty("Selection", flags)!.GetValue(canvas)!;
        Check(selected == new Rectangle(-1, selectionRow, 3, 3) && !moveProject.HasOffCanvasPixels &&
            moveProject.Image.GetPixel(2, selectionRow + 1).ToArgb() == Color.Green.ToArgb(),
            "The floating selection modified layer pixels before it was placed.");

        Point offCanvasPixel = ScreenPointForPixel(-1, selectionRow + 1);
        Point returnPoint = ScreenPointForPixel(2, selectionRow + 1);
        mouseDown.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, offCanvasPixel.X, offCanvasPixel.Y, 0)]);
        mouseMove.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 0, returnPoint.X, returnPoint.Y, 0)]);
        mouseUp.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, returnPoint.X, returnPoint.Y, 0)]);
        Check(!moveProject.HasOffCanvasPixels &&
            moveProject.Image.GetPixel(1, selectionRow).ToArgb() == Color.Red.ToArgb() &&
            moveProject.Image.GetPixel(2, selectionRow + 1).ToArgb() == Color.Green.ToArgb() &&
            moveProject.Image.GetPixel(3, selectionRow + 2).ToArgb() == Color.Blue.ToArgb(),
            "Moving a floating selection changed source pixels before it was placed.");

        Point firstPixel = ScreenPointForPixel(2, selectionRow + 1);
        Point deselectOutsidePoint = ScreenPointForPixel(-1, selectionRow + 1);
        mouseDown.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, firstPixel.X, firstPixel.Y, 0)]);
        mouseMove.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 0, deselectOutsidePoint.X, deselectOutsidePoint.Y, 0)]);
        mouseUp.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, deselectOutsidePoint.X, deselectOutsidePoint.Y, 0)]);
        Check(!moveProject.HasOffCanvasPixels &&
            moveProject.Image.GetPixel(1, selectionRow).ToArgb() == Color.Red.ToArgb(),
            "Moving selected pixels modified the layer before deselection.");
        canvasType.GetMethod("ClearSelection", flags)!.Invoke(canvas, null);
        using Bitmap retainedPixels = moveProject.CopyRegionForMove(new Rectangle(-1, selectionRow, 3, 3));
        Check(moveProject.HasOffCanvasPixels &&
            retainedPixels.GetPixel(0, 0).ToArgb() == Color.Red.ToArgb() &&
            retainedPixels.GetPixel(1, 1).ToArgb() == Color.Green.ToArgb() &&
            retainedPixels.GetPixel(2, 2).ToArgb() == Color.Blue.ToArgb() &&
            canvasType.GetProperty("Selection", flags)!.GetValue(canvas) is null,
            "Deselecting the selection did not retain its off-canvas pixels on the layer for this session.");

        canvasType.GetMethod("ClearSelection", flags)!.Invoke(canvas, null);
        canvasType.GetProperty("IsMove", flags)!.SetValue(canvas, false);
        canvasType.GetProperty("IsSelect", flags)!.SetValue(canvas, true);
        Point insideStart = new((int)Math.Ceiling(canvasBounds.Left) + 10, selectionStart.Y);
        Point outsideEnd = new((int)Math.Ceiling(canvasBounds.Right) + 3, selectionStart.Y);
        mouseDown.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, insideStart.X, insideStart.Y, 0)]);
        mouseMove.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 0, outsideEnd.X, outsideEnd.Y, 0)]);
        mouseUp.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, outsideEnd.X, outsideEnd.Y, 0)]);
        selected = (Rectangle)canvasType.GetProperty("Selection", flags)!.GetValue(canvas)!;
        Check(selected.X > 0 && selected.Right == moveProject.Width,
            "Dragging a rectangular selection outside the canvas did not extend it to the edge.");
        canvasType.GetMethod("ClearSelection", flags)!.Invoke(canvas, null);
        moveProject.ActiveLayer.Image.SetPixel(7, 0, Color.Blue);
        int layerCountBeforeDelete = moveProject.Layers.Count;
        canvasType.GetMethod("SetSelection", flags)!.Invoke(canvas, [new Rectangle(5, 0, 1, 1)]);
        var deleteKey = new KeyEventArgs(Keys.Delete);
        typeof(Form1).GetMethod("OnKeyDown", flags)!.Invoke(moveForm, [deleteKey]);
        Check(moveProject.Layers.Count == layerCountBeforeDelete &&
            moveProject.ActiveLayer.Image.GetPixel(5, 0).A == 0 &&
            moveProject.ActiveLayer.Image.GetPixel(7, 0).ToArgb() == Color.Blue.ToArgb() &&
            deleteKey.SuppressKeyPress,
            "Pressing Delete with the Selection tool deleted a layer instead of only the selected pixels.");
        Control toolbarButton = ControlsWithin(moveForm).Single(control => control.AccessibleName == "New project");
        var toolbar = (ScrollableControl)toolbarButton.Parent!;
        var newCanvasButton = (Button)toolbarButton;
        Check(newCanvasButton.Image is Bitmap newIcon && newIcon.Width == 24 && newIcon.Height == 24 &&
            Enumerable.Range(0, newIcon.Width).SelectMany(x =>
                Enumerable.Range(0, newIcon.Height).Select(y => newIcon.GetPixel(x, y)))
                .Any(color => color.A > 0 && color.R > 240 && color.G > 240 && color.B > 240),
            "The supplied New Canvas icon was not displayed as a white toolbar image.");
        var openProjectButton = (Button)ControlsWithin(moveForm).Single(control =>
            control.AccessibleName == "Open project");
        Check(openProjectButton.Image is Bitmap openIcon && openIcon.Width == 24 && openIcon.Height == 24 &&
            Enumerable.Range(0, openIcon.Width).SelectMany(x =>
                Enumerable.Range(0, openIcon.Height).Select(y => openIcon.GetPixel(x, y)))
                .Any(color => color.A > 0 && color.R > 240 && color.G > 240 && color.B > 240),
            "The supplied Open Project icon was not displayed as a white toolbar image.");
        Rectangle openArtwork = OpaqueBounds(openProjectButton.Image!);
        Check(Math.Abs((double)openArtwork.Width / openArtwork.Height - 512.0 / 406) < 0.1,
            "The Open Project icon artwork was stretched instead of preserving its source aspect ratio.");
        var saveProjectButton = (Button)ControlsWithin(moveForm).Single(control =>
            control.AccessibleName == "Save project");
        var toolTips = (ToolTip)typeof(Form1).GetField("toolTip", flags)!.GetValue(moveForm)!;
        var pencilTool = (Button)ControlsWithin(moveForm).Single(control => control.AccessibleName == "Pencil");
        Check(toolTips.InitialDelay == 1000 &&
            toolTips.GetToolTip(newCanvasButton) == "Create project." &&
            toolTips.GetToolTip(pencilTool) == "Draw pixels.",
            "Icon-only buttons did not show their descriptions after the expected hover delay.");
        Check(saveProjectButton.Image is Bitmap saveIcon && saveIcon.Width == 24 && saveIcon.Height == 24 &&
            Enumerable.Range(0, saveIcon.Width).SelectMany(x =>
                Enumerable.Range(0, saveIcon.Height).Select(y => saveIcon.GetPixel(x, y)))
                .Any(color => color.A > 0 && color.R > 240 && color.G > 240 && color.B > 240),
            "The supplied Save Project icon was not displayed as a white toolbar image.");
        foreach (string commandName in new[] { "Undo", "Redo" })
        {
            var commandButton = (Button)ControlsWithin(moveForm).Single(control =>
                control.AccessibleName == commandName);
            Check(commandButton.Image is Bitmap commandIcon && commandIcon.Width == 24 &&
                commandIcon.Height == 24 &&
                Enumerable.Range(0, commandIcon.Width).SelectMany(x =>
                    Enumerable.Range(0, commandIcon.Height).Select(y => commandIcon.GetPixel(x, y)))
                    .Any(color => color.A > 0 && color.R > 240 && color.G > 240 && color.B > 240),
                $"The supplied {commandName} icon was not displayed as a white toolbar image.");
        }
        var moveTool = (Button)ControlsWithin(moveForm).Single(control => control.AccessibleName == "Move");
        Check(moveTool.Image is Bitmap moveIcon && moveIcon.Width == 24 && moveIcon.Height == 24 &&
            Enumerable.Range(0, moveIcon.Width).SelectMany(x =>
                Enumerable.Range(0, moveIcon.Height).Select(y => moveIcon.GetPixel(x, y)))
                .Any(color => color.A > 0 && color.R > 240 && color.G > 240 && color.B > 240),
            "The supplied Move icon was not displayed as a white toolbar image.");
        var selectionTool = (Button)ControlsWithin(moveForm).Single(control => control.AccessibleName == "Selection");
        Check(selectionTool.Image is Bitmap selectionIcon && selectionIcon.Width == 24 && selectionIcon.Height == 24 &&
            Enumerable.Range(0, selectionIcon.Width).SelectMany(x =>
                Enumerable.Range(0, selectionIcon.Height).Select(y => selectionIcon.GetPixel(x, y)))
                .Any(color => color.A > 0 && color.R > 240 && color.G > 240 && color.B > 240),
            "The supplied Selection icon was not displayed as a white toolbar image.");
        foreach (string toolName in new[]
            {
                "Pencil", "Eraser", "Fill bucket", "Eyedropper", "Zoom", "Rectangle",
                "Ellipse", "Line", "Hand / pan", "Crop/Extend Tool", "Smudge tool"
            })
        {
            var toolButton = (Button)ControlsWithin(moveForm).Single(control => control.AccessibleName == toolName);
            Check(toolButton.Image is Bitmap icon && icon.Width == 24 && icon.Height == 24,
                $"The supplied {toolName} icon was not displayed on its toolbar button.");
        }
        var ellipseToolButton = (Button)ControlsWithin(moveForm).Single(control =>
            control.AccessibleName == "Ellipse");
        ToolStripMenuItem[] ellipseModeItems = ellipseToolButton.ContextMenuStrip!.Items
            .OfType<ToolStripMenuItem>().ToArray();
        ToolStripMenuItem hollowEllipseItem = ellipseModeItems.Single(item => item.Text == "Hollow ellipse");
        ToolStripMenuItem filledEllipseItem = ellipseModeItems.Single(item => item.Text == "Filled ellipse");
        Check(!ControlsWithin(moveForm).OfType<CheckBox>().Any(checkBox => checkBox.Text == "Filled shape") &&
            filledEllipseItem.Image is Bitmap filledEllipseMenuIcon && filledEllipseMenuIcon.Width == 24 &&
            filledEllipseMenuIcon.Height == 24 &&
            Enumerable.Range(0, filledEllipseMenuIcon.Width)
                .SelectMany(x => Enumerable.Range(0, filledEllipseMenuIcon.Height)
                    .Select(y => filledEllipseMenuIcon.GetPixel(x, y)))
                .Any(color => color.A > 0 && color.R > 240 && color.G > 240 && color.B > 240),
            "The filled-shape checkbox was not replaced with the supplied filled ellipse option.");
        typeof(Control).GetMethod("OnMouseDown", flags)!.Invoke(ellipseToolButton,
            [new MouseEventArgs(MouseButtons.Left, 1, 10, 10, 0)]);
        DateTime holdUntil = DateTime.UtcNow.AddMilliseconds(700);
        while (DateTime.UtcNow < holdUntil)
        {
            Application.DoEvents();
            Thread.Sleep(10);
        }
        Check(ellipseToolButton.ContextMenuStrip.Visible,
            "Holding the Ellipse tool did not open its hollow/filled options.");
        ellipseToolButton.ContextMenuStrip.Close();
        typeof(Control).GetMethod("OnMouseUp", flags)!.Invoke(ellipseToolButton,
            [new MouseEventArgs(MouseButtons.Left, 1, 10, 10, 0)]);

        Control editorCanvas = ControlsWithin(moveForm).Single(control =>
            control.GetType().Name == "EditorCanvas");
        System.Reflection.PropertyInfo shapeFilledProperty =
            editorCanvas.GetType().GetProperty("ShapeFilled", flags)!;
        filledEllipseItem.PerformClick();
        Check((bool)shapeFilledProperty.GetValue(editorCanvas)! &&
            ellipseToolButton.Image is Bitmap activeFilledEllipseIcon &&
            activeFilledEllipseIcon.Width == 24,
            "Choosing Filled ellipse did not select the filled drawing mode and icon.");
        hollowEllipseItem.PerformClick();
        Check(!(bool)shapeFilledProperty.GetValue(editorCanvas)!,
            "Choosing Hollow ellipse did not restore the outline drawing mode.");
        var rectangleToolButton = (Button)ControlsWithin(moveForm).Single(control =>
            control.AccessibleName == "Rectangle");
        ToolStripMenuItem filledRectangleItem = rectangleToolButton.ContextMenuStrip!.Items
            .OfType<ToolStripMenuItem>().Single(item => item.Text == "Filled rectangle");
        Check(filledRectangleItem.Image is Bitmap filledRectangleMenuIcon &&
            filledRectangleMenuIcon.Width == 24 && filledRectangleMenuIcon.Height == 24 &&
            Enumerable.Range(0, filledRectangleMenuIcon.Width)
                .SelectMany(x => Enumerable.Range(0, filledRectangleMenuIcon.Height)
                    .Select(y => filledRectangleMenuIcon.GetPixel(x, y)))
                .Any(color => color.A > 0 && color.R > 240 && color.G > 240 && color.B > 240),
            "The supplied filled rectangle icon was not displayed in the Rectangle options.");
        filledRectangleItem.PerformClick();
        Check((bool)shapeFilledProperty.GetValue(editorCanvas)! &&
            rectangleToolButton.Image is Bitmap activeFilledRectangleIcon &&
            activeFilledRectangleIcon.Width == 24,
            "Choosing Filled rectangle did not enable filled drawing and show its icon.");
        ellipseToolButton.PerformClick();
        Check(!(bool)shapeFilledProperty.GetValue(editorCanvas)!,
            "Changing rectangle fill mode unexpectedly changed the ellipse fill mode.");
        foreach (Button expandableTool in new[] { ellipseToolButton, rectangleToolButton })
        {
            using var renderedTool = new Bitmap(expandableTool.Width, expandableTool.Height);
            expandableTool.DrawToBitmap(renderedTool, expandableTool.ClientRectangle);
            Check(renderedTool.GetPixel(expandableTool.Width - 4, expandableTool.Height - 4).ToArgb() ==
                expandableTool.ForeColor.ToArgb(),
                $"The {expandableTool.AccessibleName} tool did not render its expandable marker.");
        }
        foreach (string actionName in new[]
            {
                "Add layer", "Duplicate layer", "Rename layer", "Delete layer",
                "Layer up", "Layer down", "Merge layer"
            })
        {
            var layerActionButton = (Button)ControlsWithin(moveForm).Single(control =>
                control.AccessibleName == actionName);
            Check(layerActionButton.Size == new Size(27, 27) && layerActionButton.Text.Length == 0 &&
                layerActionButton.ImageAlign == ContentAlignment.MiddleCenter &&
                layerActionButton.Image is Bitmap layerActionIcon &&
                layerActionIcon.Size == new Size(20, 20) &&
                Enumerable.Range(0, layerActionIcon.Width)
                    .SelectMany(x => Enumerable.Range(0, layerActionIcon.Height)
                        .Select(y => layerActionIcon.GetPixel(x, y)))
                    .Any(color => color.A > 0),
                $"{actionName} did not have a square button with a centered icon.");
        }
        var loadToolbarImage = typeof(Form1).GetMethod("LoadToolbarImage",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        using Bitmap layerUpIcon = (Bitmap)loadToolbarImage.Invoke(null, ["layer-up"])!;
        using Bitmap layerDownIcon = (Bitmap)loadToolbarImage.Invoke(null, ["layer-down"])!;
        Check(layerUpIcon.Width == layerDownIcon.Width && layerUpIcon.Height == layerDownIcon.Height &&
            Enumerable.Range(0, layerUpIcon.Width).All(x =>
                Enumerable.Range(0, layerUpIcon.Height).All(y =>
                    layerUpIcon.GetPixel(x, y).ToArgb() ==
                    layerDownIcon.GetPixel(x, layerDownIcon.Height - 1 - y).ToArgb())),
            "The Layer Down icon was not a vertical flip of the Layer Up icon.");
        var cropExtendButton = (Button)ControlsWithin(moveForm).Single(control =>
            control.AccessibleName == "Crop/Extend Tool");
        Check(cropExtendButton.Parent?.Controls.Count == 13 &&
            cropExtendButton.Image is Bitmap cropExtendIcon &&
            Enumerable.Range(0, cropExtendIcon.Width).SelectMany(x =>
                Enumerable.Range(0, cropExtendIcon.Height).Select(y => cropExtendIcon.GetPixel(x, y)))
                .Any(color => color.A > 0 && color.R > 240 && color.G > 240 && color.B > 240),
            "The Crop/Extend Tool button was not added to the tool grid with its supplied icon.");
        cropExtendButton.PerformClick();
        Check((bool)canvasType.GetProperty("IsCropExtend", flags)!.GetValue(canvas)! &&
            cropExtendButton.BackColor == Color.FromArgb(45, 93, 160),
            "Selecting the Crop/Extend Tool did not activate its distinct canvas-resize mode.");
        var smudgeToolButton = (Button)ControlsWithin(moveForm).Single(control =>
            control.AccessibleName == "Smudge tool");
        ((ScrollableControl)smudgeToolButton.Parent!.Parent!).ScrollControlIntoView(smudgeToolButton);
        Application.DoEvents();
        smudgeToolButton.PerformClick();
        Check((bool)canvasType.GetProperty("IsSmudge", flags)!.GetValue(canvas)! &&
            smudgeToolButton.BackColor == Color.FromArgb(45, 93, 160),
            "Selecting the Smudge tool did not activate its brush mode.");
        canvasType.GetMethod("ClearSelection", flags)!.Invoke(canvas, null);
        Color originalSmudgeStart = moveProject.Image.GetPixel(12, 14);
        Color originalSmudgeEnd = moveProject.Image.GetPixel(13, 14);
        moveProject.Image.SetPixel(12, 14, Color.Red);
        moveProject.Image.SetPixel(13, 14, Color.Blue);
        RectangleF smudgeCanvasBounds = (RectangleF)canvasType.GetMethod("CanvasBounds", flags)!
            .Invoke(canvas, null)!;
        float smudgeScale = smudgeCanvasBounds.Width / moveProject.Width;
        Point smudgeStart = new(
            (int)Math.Floor(smudgeCanvasBounds.Left + 12.5f * smudgeScale),
            (int)Math.Floor(smudgeCanvasBounds.Top + 14.5f * smudgeScale));
        Point smudgeEnd = new(
            (int)Math.Floor(smudgeCanvasBounds.Left + 13.5f * smudgeScale),
            smudgeStart.Y);
        var smudgeMouseDown = canvasType.GetMethod("OnMouseDown", flags)!;
        var smudgeMouseMove = canvasType.GetMethod("OnMouseMove", flags)!;
        var smudgeMouseUp = canvasType.GetMethod("OnMouseUp", flags)!;
        smudgeMouseDown.Invoke(canvas,
            [new MouseEventArgs(MouseButtons.Left, 1, smudgeStart.X, smudgeStart.Y, 0)]);
        smudgeMouseMove.Invoke(canvas,
            [new MouseEventArgs(MouseButtons.Left, 1, smudgeEnd.X, smudgeEnd.Y, 0)]);
        smudgeMouseUp.Invoke(canvas,
            [new MouseEventArgs(MouseButtons.Left, 1, smudgeEnd.X, smudgeEnd.Y, 0)]);
        Check(moveProject.Image.GetPixel(13, 14).ToArgb() != Color.Blue.ToArgb(),
            "Dragging with the selected Smudge tool did not blend the canvas pixels.");
        moveProject.Undo();
        moveProject.Image.SetPixel(12, 14, originalSmudgeStart);
        moveProject.Image.SetPixel(13, 14, originalSmudgeEnd);
        cropExtendButton.PerformClick();
        RectangleF cropCanvasBounds = (RectangleF)canvasType.GetMethod("CanvasBounds", flags)!
            .Invoke(canvas, null)!;
        int originalCanvasWidth = moveProject.Width;
        int originalCanvasHeight = moveProject.Height;
        float canvasScale = cropCanvasBounds.Width / originalCanvasWidth;
        var cropResizeStart = new Point((int)Math.Round(cropCanvasBounds.Right),
            (int)Math.Round((cropCanvasBounds.Top + cropCanvasBounds.Bottom) / 2));
        var cropResizeEnd = new Point((int)Math.Ceiling(cropCanvasBounds.Right + canvasScale * 2.25f),
            cropResizeStart.Y);
        var cropMouseDown = canvasType.GetMethod("OnMouseDown", flags)!;
        var cropMouseMove = canvasType.GetMethod("OnMouseMove", flags)!;
        var cropMouseUp = canvasType.GetMethod("OnMouseUp", flags)!;
        cropMouseDown.Invoke(canvas,
            [new MouseEventArgs(MouseButtons.Left, 1, cropResizeStart.X, cropResizeStart.Y, 0)]);
        cropMouseMove.Invoke(canvas,
            [new MouseEventArgs(MouseButtons.Left, 1, cropResizeEnd.X, cropResizeEnd.Y, 0)]);
        Rectangle previewCanvasBounds = (Rectangle)canvasType.GetField(
            "canvasResizePreviewBounds", flags)!.GetValue(canvas)!;
        Check(previewCanvasBounds.Width == originalCanvasWidth + 2 &&
            previewCanvasBounds.Height == originalCanvasHeight,
            "Dragging the canvas edge did not preview the requested canvas extension.");
        cropMouseUp.Invoke(canvas,
            [new MouseEventArgs(MouseButtons.Left, 1, cropResizeEnd.X, cropResizeEnd.Y, 0)]);
        Check((bool)canvasType.GetProperty("IsResizingCanvas", flags)!.GetValue(canvas)! &&
            moveProject.Width == originalCanvasWidth &&
            moveProject.Height == originalCanvasHeight,
            "Releasing the mouse committed the resize instead of leaving it ready for Enter.");
        var acceptCanvasResize = new KeyEventArgs(Keys.Enter);
        typeof(Form1).GetMethod("OnKeyDown", flags)!.Invoke(moveForm, [acceptCanvasResize]);
        Check(acceptCanvasResize.SuppressKeyPress &&
            moveProject.Width == originalCanvasWidth + 2 &&
            moveProject.Height == originalCanvasHeight,
            "Pressing Enter did not accept and commit the canvas resize.");
        moveProject.Undo();
        Check(moveProject.Width == originalCanvasWidth && moveProject.Height == originalCanvasHeight,
            "Undo did not reverse the canvas resize.");
        RectangleF doubleClickCanvasBounds = (RectangleF)canvasType.GetMethod("CanvasBounds", flags)!
            .Invoke(canvas, null)!;
        float doubleClickScale = doubleClickCanvasBounds.Width / originalCanvasWidth;
        Point doubleClickResizeStart = new(
            (int)Math.Round(doubleClickCanvasBounds.Right),
            (int)Math.Round((doubleClickCanvasBounds.Top + doubleClickCanvasBounds.Bottom) / 2));
        Point doubleClickResizeEnd = new(
            (int)Math.Ceiling(doubleClickCanvasBounds.Right + doubleClickScale * 2.25f),
            doubleClickResizeStart.Y);
        cropMouseDown.Invoke(canvas,
            [new MouseEventArgs(MouseButtons.Left, 1, doubleClickResizeStart.X, doubleClickResizeStart.Y, 0)]);
        cropMouseMove.Invoke(canvas,
            [new MouseEventArgs(MouseButtons.Left, 1, doubleClickResizeEnd.X, doubleClickResizeEnd.Y, 0)]);
        cropMouseUp.Invoke(canvas,
            [new MouseEventArgs(MouseButtons.Left, 1, doubleClickResizeEnd.X, doubleClickResizeEnd.Y, 0)]);
        canvasType.GetMethod("OnMouseDoubleClick", flags)!.Invoke(canvas,
            [new MouseEventArgs(MouseButtons.Left, 2, canvas.ClientSize.Width / 2,
                canvas.ClientSize.Height / 2, 0)]);
        Check(moveProject.Width == originalCanvasWidth + 2 &&
            moveProject.Height == originalCanvasHeight,
            "Double-clicking did not accept the pending canvas resize.");
        moveProject.Undo();
        pencilCursorButton.PerformClick();
        var handTool = (Button)ControlsWithin(moveForm).Single(control => control.AccessibleName == "Hand / pan");
        Rectangle handArtwork = OpaqueBounds(handTool.Image!);
        Check(Math.Abs((double)handArtwork.Width / handArtwork.Height - 404.0 / 512) < 0.1,
            "The Hand icon artwork was stretched instead of preserving its source aspect ratio.");
        var zoomButton = (Button)ControlsWithin(moveForm).Single(control => control.AccessibleName == "Zoom");
        Image zoomInIcon = zoomButton.Image!;
        typeof(Form1).GetMethod("OnKeyDown", flags)!.Invoke(moveForm, [new KeyEventArgs(Keys.Menu)]);
        Check(zoomButton.Image is Bitmap zoomOutIcon && zoomOutIcon.Width == 24 && zoomButton.Image != zoomInIcon,
            "Holding Alt did not switch the Zoom tool to the supplied Zoom Out icon.");
        typeof(Form1).GetMethod("OnKeyUp", flags)!.Invoke(moveForm, [new KeyEventArgs(Keys.Menu)]);
        Check(zoomButton.Image == zoomInIcon,
            "Releasing Alt did not restore the supplied Zoom In icon.");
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

        Color paletteTestColor = Color.FromArgb(255, 13, 47, 211);
        var colorPicker = (ColorPickerControl)ControlsWithin(moveForm).Single(control =>
            control.AccessibleName == "Color picker");
        colorPicker.SelectedColor = paletteTestColor;
        var editorMenu = ControlsWithin(moveForm).OfType<MenuStrip>().Single();
        ToolStripMenuItem editMenu = editorMenu.Items.OfType<ToolStripMenuItem>()
            .Single(item => item.Text == "Edit");
        var adjustLayerColorsMenuItem = editMenu.DropDownItems.OfType<ToolStripMenuItem>()
            .Single(item => item.AccessibleName == "Adjust layer colors");
        Check(!ControlsWithin(moveForm).Any(control => control.AccessibleName == "Adjust layer colors"),
            "The layer adjustment command was still displayed in the color panel.");
        var adjustedForegroundButton = (Button)ControlsWithin(moveForm).Single(control =>
            control.AccessibleName == "Foreground color");
        var editorCanvasForAdjustment = (Control)ControlsWithin(moveForm).Single(control =>
            control.GetType().Name == "EditorCanvas");
        Color foregroundBeforeAdjustment = adjustedForegroundButton.BackColor;
        moveProject.ActiveLayer.Image.SetPixel(0, 0, Color.Red);
        editorCanvasForAdjustment.GetType().GetMethod("ClearSelection", flags)!.Invoke(
            editorCanvasForAdjustment, null);
        var adjustmentPreviewField = editorCanvasForAdjustment.GetType().GetField(
            "layerColorAdjustmentPreview", flags)!;

        void RunLayerAdjustmentDialog(Action<Form> configure)
        {
            bool configured = false;
            Exception? callbackFailure = null;
            using var timer = new System.Windows.Forms.Timer { Interval = 30 };
            timer.Tick += (_, _) =>
            {
                Form? dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(form =>
                    form.AccessibleName == "Layer color adjustment dialog");
                if (dialog is null) return;
                timer.Stop();
                configured = true;
                try
                {
                    configure(dialog);
                }
                catch (Exception exception)
                {
                    callbackFailure = exception;
                    dialog.DialogResult = DialogResult.Cancel;
                }
            };
            timer.Start();
            adjustLayerColorsMenuItem.PerformClick();
            timer.Stop();
            Check(configured, "Edit > Hue / Saturation did not open its adjustment dialog.");
            if (callbackFailure is not null)
                throw callbackFailure;
        }

        RunLayerAdjustmentDialog(dialog =>
        {
            var hueSlider = (TrackBar)ControlsWithin(dialog).Single(control =>
                control.AccessibleName == "Hue adjustment");
            hueSlider.Value = 120;
            Check(adjustmentPreviewField.GetValue(editorCanvasForAdjustment) is Bitmap previewedLayer &&
                previewedLayer.GetPixel(0, 0).ToArgb() == Color.Lime.ToArgb() &&
                moveProject.ActiveLayer.Image.GetPixel(0, 0).ToArgb() == Color.Red.ToArgb() &&
                adjustedForegroundButton.BackColor.ToArgb() == foregroundBeforeAdjustment.ToArgb() &&
                ControlsWithin(dialog).OfType<Label>().Single(label =>
                    label.AccessibleName == "Hue value").Text == "120°",
                "The popup did not live-preview hue changes on the layer independently of drawing colors.");
            ((Button)ControlsWithin(dialog).Single(control =>
                control.AccessibleName == "Cancel layer color adjustment")).PerformClick();
        });
        Check(adjustmentPreviewField.GetValue(editorCanvasForAdjustment) is null &&
            moveProject.ActiveLayer.Image.GetPixel(0, 0).ToArgb() == Color.Red.ToArgb(),
            "Cancel did not discard the popup adjustment preview.");

        RunLayerAdjustmentDialog(dialog =>
        {
            ((TrackBar)ControlsWithin(dialog).Single(control =>
                control.AccessibleName == "Saturation adjustment")).Value = 50;
            ((TrackBar)ControlsWithin(dialog).Single(control =>
                control.AccessibleName == "Brightness adjustment")).Value = 50;
            Check(adjustmentPreviewField.GetValue(editorCanvasForAdjustment) is Bitmap hsbPreview &&
                hsbPreview.GetPixel(0, 0).ToArgb() == Color.FromArgb(255, 128, 64, 64).ToArgb() &&
                moveProject.ActiveLayer.Image.GetPixel(0, 0).ToArgb() == Color.Red.ToArgb() &&
                adjustedForegroundButton.BackColor.ToArgb() == foregroundBeforeAdjustment.ToArgb(),
                "The popup saturation and brightness controls did not preview a layer-only adjustment.");
            ((Button)ControlsWithin(dialog).Single(control =>
                control.AccessibleName == "Cancel layer color adjustment")).PerformClick();
        });
        long revisionBeforeAdjustment = moveProject.Revision;
        RunLayerAdjustmentDialog(dialog =>
        {
            ((TrackBar)ControlsWithin(dialog).Single(control =>
                control.AccessibleName == "Hue adjustment")).Value = 120;
            ((Button)ControlsWithin(dialog).Single(control =>
                control.AccessibleName == "Apply layer color adjustment")).PerformClick();
        });
        Check(moveProject.ActiveLayer.Image.GetPixel(0, 0).ToArgb() == Color.Lime.ToArgb() &&
            moveProject.Revision > revisionBeforeAdjustment,
            "Applying the layer adjustment did not commit the preview as a single edit.");
        moveProject.Undo();
        Check(moveProject.ActiveLayer.Image.GetPixel(0, 0).ToArgb() == Color.Red.ToArgb(),
            "Undo did not restore pixels changed by the layer adjustment.");
        moveProject.Redo();
        Check(moveProject.ActiveLayer.Image.GetPixel(0, 0).ToArgb() == Color.Lime.ToArgb(),
            "Redo did not reapply pixels changed by the layer adjustment.");

        ToolStripMenuItem effectsMenu = editorMenu.Items.OfType<ToolStripMenuItem>()
            .Single(item => item.Text == "Effects");
        ToolStripMenuItem blurEffectMenuItem = effectsMenu.DropDownItems.OfType<ToolStripMenuItem>()
            .Single(item => item.AccessibleName == $"Layer effect: {LayerEffectKind.Blur}");
        var effectPreviewField = editorCanvasForAdjustment.GetType().GetField(
            "layerEffectPreview", flags)!;
        void RunLayerEffectDialog(Action<Form> configure)
        {
            bool configured = false;
            Exception? callbackFailure = null;
            using var timer = new System.Windows.Forms.Timer { Interval = 30 };
            timer.Tick += (_, _) =>
            {
                Form? dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(form =>
                    form.AccessibleName == "Layer effect dialog: Blur");
                if (dialog is null) return;
                timer.Stop();
                configured = true;
                try
                {
                    configure(dialog);
                }
                catch (Exception exception)
                {
                    callbackFailure = exception;
                    dialog.DialogResult = DialogResult.Cancel;
                }
            };
            timer.Start();
            blurEffectMenuItem.PerformClick();
            timer.Stop();
            Check(configured, "Effects > Blur did not open its layer effect dialog.");
            if (callbackFailure is not null)
                throw callbackFailure;
        }

        RunLayerEffectDialog(dialog =>
        {
            ((TrackBar)ControlsWithin(dialog).Single(control =>
                control.AccessibleName == "Effect radius")).Value = 5;
            Check(effectPreviewField.GetValue(editorCanvasForAdjustment) is Bitmap,
                "Changing an effect setting did not produce a live layer preview.");
            ((Button)ControlsWithin(dialog).Single(control =>
                control.AccessibleName == "Cancel layer effect")).PerformClick();
        });
        Check(effectPreviewField.GetValue(editorCanvasForAdjustment) is null &&
            moveProject.ActiveLayer.Effects.Count == 0,
            "Cancel did not discard the layer effect preview.");
        long revisionBeforeEffect = moveProject.Revision;
        int sourcePixelBeforeEffect = moveProject.ActiveLayer.Image.GetPixel(0, 0).ToArgb();
        RunLayerEffectDialog(dialog =>
        {
            ((TrackBar)ControlsWithin(dialog).Single(control =>
                control.AccessibleName == "Effect radius")).Value = 1;
            ((Button)ControlsWithin(dialog).Single(control =>
                control.AccessibleName == "Apply layer effect")).PerformClick();
        });
        Check(moveProject.ActiveLayer.Effects.Any(effect => effect.Kind == LayerEffectKind.Blur) &&
            moveProject.ActiveLayer.Image.GetPixel(0, 0).ToArgb() == sourcePixelBeforeEffect &&
            moveProject.Revision == revisionBeforeEffect + 1,
            "Applying a layer effect was destructive or did not create one undoable edit.");
        moveProject.Undo();
        Check(moveProject.ActiveLayer.Effects.Count == 0,
            "Undo did not remove the applied layer effect.");
        moveProject.Redo();
        moveProject.Undo();

        using (var animationOptionsProject = new PixelProject("Animation export options", 8, 8))
        {
            animationOptionsProject.AddFrame();
            bool configured = false;
            Exception? callbackFailure = null;
            using var timer = new System.Windows.Forms.Timer { Interval = 30 };
            timer.Tick += (_, _) =>
            {
                Form? dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(form =>
                    form.AccessibleName == "Animation export options dialog");
                if (dialog is null) return;
                timer.Stop();
                configured = true;
                try
                {
                    var formatSelector = (ComboBox)ControlsWithin(dialog).Single(control =>
                        control.AccessibleName == "Animation export format");
                    var columnsSelector = (NumericUpDown)ControlsWithin(dialog).Single(control =>
                        control.AccessibleName == "Sprite sheet columns");
                    var chooseFile = (Button)ControlsWithin(dialog).Single(control =>
                        control.AccessibleName == "Choose animation export file");
                    Check(formatSelector.Items.Count == 2 && formatSelector.SelectedIndex == 0 &&
                        !columnsSelector.Enabled && chooseFile.DialogResult == DialogResult.OK,
                        "The animation export dialog did not offer working GIF and sprite-sheet options.");
                    formatSelector.SelectedIndex = 1;
                    Check(columnsSelector.Enabled,
                        "Selecting sprite-sheet export did not enable the columns option.");
                    ((Button)ControlsWithin(dialog).Single(control =>
                        control.AccessibleName == "Cancel animation export options")).PerformClick();
                }
                catch (Exception exception)
                {
                    callbackFailure = exception;
                    dialog.DialogResult = DialogResult.Cancel;
                }
            };
            timer.Start();
            Task exportOptionsTask = (Task)typeof(Form1).GetMethod("ExportAnimationAsync", flags)!
                .Invoke(moveForm, [animationOptionsProject])!;
            exportOptionsTask.GetAwaiter().GetResult();
            timer.Stop();
            Check(configured, "The animation export options dialog did not open.");
            if (callbackFailure is not null)
                throw callbackFailure;
        }

        colorPicker.SelectedColor = paletteTestColor;
        var addCurrentColor = (Button)ControlsWithin(moveForm).Single(control =>
            control.AccessibleName == "Add current color to palette");
        addCurrentColor.PerformClick();
        Application.DoEvents();
        var savedPalette = new PaletteStore(Path.Combine(formStateDirectory, "palette.json")).Load();
        Check(savedPalette is not null &&
            savedPalette.Palettes.Single(palette =>
                palette.Name == savedPalette.ActivePaletteName).Colors.Any(color =>
                color.ToArgb() == paletteTestColor.ToArgb()) &&
            ControlsWithin(moveForm).Any(control =>
                control.AccessibleName == $"Palette color {ColorHex.Format(paletteTestColor)}"),
            "Adding the current color did not save it to the palette without a color dialog.");
        var swapColorsButton = (Button)ControlsWithin(moveForm).Single(control =>
            control.AccessibleName == "Swap foreground and background colors");
        var foregroundColorButton = (Button)ControlsWithin(moveForm).Single(control =>
            control.AccessibleName == "Foreground color");
        var backgroundColorButton = (Button)ControlsWithin(moveForm).Single(control =>
            control.AccessibleName == "Background color");
        Check(swapColorsButton.Image is Bitmap swapIcon && swapIcon.Size == new Size(24, 24),
            "The foreground/background swap button did not display its icon.");
        Color previousForeground = foregroundColorButton.BackColor;
        Color previousBackground = backgroundColorButton.BackColor;
        swapColorsButton.PerformClick();
        Application.DoEvents();
        Check(foregroundColorButton.BackColor == previousBackground &&
            backgroundColorButton.BackColor == previousForeground,
            "Swapping foreground and background colors did not exchange their displayed colors.");
        canvas.Focus();
        Application.DoEvents();
        var swapColorsShortcut = new KeyEventArgs(Keys.X);
        formKeyDown.Invoke(moveForm, [swapColorsShortcut]);
        Check(swapColorsShortcut.SuppressKeyPress &&
            foregroundColorButton.BackColor == previousForeground &&
            backgroundColorButton.BackColor == previousBackground,
            "The X shortcut did not swap the foreground and background colors.");
        WorkspacePreferences savedColors = new WorkspacePreferencesStore(
            Path.Combine(formStateDirectory, "workspace.json")).Load()
            ?? throw new Exception("The color preferences were not saved.");
        Check(savedColors.Colors == new WorkspaceColorPreferences(
                paletteTestColor.ToArgb(), Color.White.ToArgb()),
            "The foreground and background colors were not persisted after changing or swapping them.");
        typeof(Form1).GetMethod("SaveWorkspacePreferences",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(moveForm, [new WorkspacePreferences(3, savedColors.Panels), false]);
        WorkspacePreferences afterLayoutSave = new WorkspacePreferencesStore(
            Path.Combine(formStateDirectory, "workspace.json")).Load()
            ?? throw new Exception("Workspace preferences were not saved after a layout update.");
        Check(afterLayoutSave.Colors == savedColors.Colors,
            "Saving layout preferences discarded the foreground and background colors.");
        using Form1 restoredColorForm = CreateTestForm();
        var restoredForeground = (Color)typeof(Form1).GetField("foregroundColor",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(restoredColorForm)!;
        var restoredBackground = (Color)typeof(Form1).GetField("backgroundColor",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(restoredColorForm)!;
        Check(restoredForeground.ToArgb() == paletteTestColor.ToArgb() &&
            restoredBackground.ToArgb() == Color.White.ToArgb(),
            "A new application session did not restore the saved foreground and background colors.");
    }
    using (var overlapMoveProject = new PixelProject("Floating selection overlap", 4, 1))
    using (Form1 overlapMoveForm = CreateTestForm())
    {
        overlapMoveProject.Image.SetPixel(0, 0, Color.Red);
        overlapMoveProject.Image.SetPixel(1, 0, Color.Blue);
        overlapMoveProject.MarkSaved("floating-selection.zbit");
        overlapMoveForm.Show();
        typeof(Form1).GetMethod("ShowProject",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(overlapMoveForm, [overlapMoveProject]);
        Application.DoEvents();

        var canvasType = typeof(Form1).GetNestedType("EditorCanvas",
            System.Reflection.BindingFlags.NonPublic)!;
        var canvas = ControlsWithin(overlapMoveForm).Single(control => control.GetType() == canvasType);
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var moveTool = (Button)ControlsWithin(overlapMoveForm).Single(control =>
            control.AccessibleName == "Move");
        moveTool.PerformClick();
        canvasType.GetMethod("SetSelection", flags)!.Invoke(canvas, [new Rectangle(0, 0, 1, 1)]);
        RectangleF bounds = (RectangleF)canvasType.GetProperty("ViewBounds", flags)!.GetValue(canvas)!;
        float scale = bounds.Width / overlapMoveProject.Width;
        Point PixelCenter(int x) => new(
            (int)Math.Floor(bounds.Left + (x + 0.5f) * scale),
            (int)Math.Floor(bounds.Top + 0.5f * scale));
        Point sourcePoint = PixelCenter(0);
        Point destinationPoint = PixelCenter(1);
        var mouseDown = canvasType.GetMethod("OnMouseDown", flags)!;
        var mouseMove = canvasType.GetMethod("OnMouseMove", flags)!;
        var mouseUp = canvasType.GetMethod("OnMouseUp", flags)!;
        mouseDown.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, sourcePoint.X, sourcePoint.Y, 0)]);
        mouseMove.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 0, destinationPoint.X, destinationPoint.Y, 0)]);
        mouseUp.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, destinationPoint.X, destinationPoint.Y, 0)]);
        Check(overlapMoveProject.Image.GetPixel(0, 0).ToArgb() == Color.Red.ToArgb() &&
            overlapMoveProject.Image.GetPixel(1, 0).ToArgb() == Color.Blue.ToArgb() &&
            !overlapMoveProject.IsDirty,
            "Moving a floating selection overwrote destination pixels before deselection.");

        canvasType.GetMethod("ClearSelection", flags)!.Invoke(canvas, null);
        Check(overlapMoveProject.Image.GetPixel(0, 0).A == 0 &&
            overlapMoveProject.Image.GetPixel(1, 0).ToArgb() == Color.Red.ToArgb() &&
            overlapMoveProject.IsDirty,
            "Deselecting did not commit the floating selection over destination pixels.");
    }

    using (var selectionUndoProject = new PixelProject("Undo with selection", 8, 8))
    using (Form1 selectionUndoForm = CreateTestForm())
    {
        selectionUndoForm.Show();
        typeof(Form1).GetMethod("ShowProject",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(selectionUndoForm, [selectionUndoProject]);
        Application.DoEvents();
        var selectTool = (Button)ControlsWithin(selectionUndoForm).Single(control =>
            control.AccessibleName == "Selection");
        selectTool.PerformClick();
        var pencilTool = (Button)ControlsWithin(selectionUndoForm).Single(control =>
            control.AccessibleName == "Pencil");
        var canvasType = typeof(Form1).GetNestedType("EditorCanvas",
            System.Reflection.BindingFlags.NonPublic)!;
        var canvas = ControlsWithin(selectionUndoForm).Single(control => control.GetType() == canvasType);
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var selectedArea = new Rectangle(2, 2, 2, 2);
        canvasType.GetMethod("SetSelection", flags)!.Invoke(canvas, [selectedArea]);
        pencilTool.PerformClick();
        RectangleF canvasBounds = (RectangleF)canvasType.GetProperty("ViewBounds", flags)!.GetValue(canvas)!;
        Point CanvasPoint(int x, int y) => new(
            (int)Math.Floor(canvasBounds.Left + (x + 0.5f) * canvasBounds.Width / selectionUndoProject.Width),
            (int)Math.Floor(canvasBounds.Top + (y + 0.5f) * canvasBounds.Height / selectionUndoProject.Height));
        Point strokeStart = CanvasPoint(1, 3);
        Point strokeEnd = CanvasPoint(4, 3);
        var mouseDown = canvasType.GetMethod("OnMouseDown", flags)!;
        var mouseMove = canvasType.GetMethod("OnMouseMove", flags)!;
        var mouseUp = canvasType.GetMethod("OnMouseUp", flags)!;
        mouseDown.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, strokeStart.X, strokeStart.Y, 0)]);
        mouseMove.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 0, strokeEnd.X, strokeEnd.Y, 0)]);
        mouseUp.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, strokeEnd.X, strokeEnd.Y, 0)]);
        Check(selectionUndoProject.Image.GetPixel(1, 3).A == 0 &&
            selectionUndoProject.Image.GetPixel(2, 3).A > 0 &&
            selectionUndoProject.Image.GetPixel(3, 3).A > 0 &&
            selectionUndoProject.Image.GetPixel(4, 3).A == 0 &&
            canvasType.GetProperty("Selection", flags)!.GetValue(canvas) is Rectangle drawnSelection &&
            drawnSelection == selectedArea,
            "Pencil strokes were not clipped to the selected area.");
        var undoButton = (Button)ControlsWithin(selectionUndoForm).Single(control =>
            control.AccessibleName == "Undo");
        undoButton.PerformClick();
        Check(selectionUndoProject.Image.GetPixel(1, 3).A == 0 &&
            selectionUndoProject.Image.GetPixel(2, 3).A == 0 &&
            selectionUndoProject.Image.GetPixel(3, 3).A == 0 &&
            selectionUndoProject.Image.GetPixel(4, 3).A == 0 &&
            canvasType.GetProperty("Selection", flags)!.GetValue(canvas) is Rectangle currentSelection &&
            currentSelection == selectedArea,
            "Undo did not reverse only the pencil stroke while preserving the selection.");
        var redoButton = (Button)ControlsWithin(selectionUndoForm).Single(control =>
            control.AccessibleName == "Redo");
        redoButton.PerformClick();
        Check(selectionUndoProject.Image.GetPixel(2, 3).A > 0 &&
            selectionUndoProject.Image.GetPixel(3, 3).A > 0 &&
            selectionUndoProject.Image.GetPixel(1, 3).A == 0 &&
            selectionUndoProject.Image.GetPixel(4, 3).A == 0 &&
            canvasType.GetProperty("Selection", flags)!.GetValue(canvas) is Rectangle redoneSelection &&
            redoneSelection == selectedArea,
            "Redo did not restore the clipped pencil stroke while preserving the selection.");
        undoButton.PerformClick();
        selectionUndoProject.MarkSaved("selection-history.zbit");
        selectTool.PerformClick();
        var beginSelection = canvasType.GetMethod("BeginSelection", flags)!;
        beginSelection.Invoke(canvas, [new Point(4, 3), Keys.Shift]);
        Point addedAreaEnd = CanvasPoint(5, 4);
        mouseMove.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 0, addedAreaEnd.X, addedAreaEnd.Y, 0)]);
        mouseUp.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, addedAreaEnd.X, addedAreaEnd.Y, 0)]);
        var combinedArea = new Rectangle(2, 2, 4, 3);
        var combinedMask = (Bitmap)canvasType.GetProperty("SelectionMask", flags)!.GetValue(canvas)!;
        Check(canvasType.GetProperty("Selection", flags)!.GetValue(canvas) is Rectangle unionSelection &&
            unionSelection == combinedArea && combinedMask.GetPixel(0, 0).A > 0 &&
            combinedMask.GetPixel(3, 2).A > 0 && combinedMask.GetPixel(2, 0).A == 0,
            "Shift-select did not add the new area to the existing selection.");
        undoButton.PerformClick();
        Check(canvasType.GetProperty("Selection", flags)!.GetValue(canvas) is Rectangle undoneUnion &&
            undoneUnion == selectedArea &&
            canvasType.GetProperty("SelectionMask", flags)!.GetValue(canvas) is null,
            "Undo did not restore the selection from before Shift-add.");
        redoButton.PerformClick();
        combinedMask = (Bitmap)canvasType.GetProperty("SelectionMask", flags)!.GetValue(canvas)!;
        Check(canvasType.GetProperty("Selection", flags)!.GetValue(canvas) is Rectangle redoneUnion &&
            redoneUnion == combinedArea && combinedMask.GetPixel(3, 2).A > 0 &&
            !selectionUndoProject.IsDirty,
            "Redo did not restore Shift-add without marking the project dirty.");
        beginSelection.Invoke(canvas, [new Point(3, 3), Keys.Alt]);
        Point subtractedAreaEnd = CanvasPoint(4, 3);
        mouseMove.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 0, subtractedAreaEnd.X, subtractedAreaEnd.Y, 0)]);
        mouseUp.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, subtractedAreaEnd.X, subtractedAreaEnd.Y, 0)]);
        combinedMask = (Bitmap)canvasType.GetProperty("SelectionMask", flags)!.GetValue(canvas)!;
        Check(canvasType.GetProperty("Selection", flags)!.GetValue(canvas) is Rectangle subtractionSelection &&
            subtractionSelection == combinedArea && combinedMask.GetPixel(1, 1).A == 0 &&
            combinedMask.GetPixel(2, 1).A == 0 && combinedMask.GetPixel(3, 2).A > 0,
            "Alt-select did not subtract the new area from the existing selection.");
        undoButton.PerformClick();
        combinedMask = (Bitmap)canvasType.GetProperty("SelectionMask", flags)!.GetValue(canvas)!;
        Check(combinedMask.GetPixel(1, 1).A > 0 && combinedMask.GetPixel(2, 1).A > 0 &&
            !selectionUndoProject.IsDirty,
            "Undo did not restore the area removed by Alt-subtract.");
        redoButton.PerformClick();
        combinedMask = (Bitmap)canvasType.GetProperty("SelectionMask", flags)!.GetValue(canvas)!;
        Check(combinedMask.GetPixel(1, 1).A == 0 && combinedMask.GetPixel(2, 1).A == 0,
            "Redo did not reapply Alt-subtract.");
        pencilTool.PerformClick();
        strokeStart = CanvasPoint(1, 3);
        strokeEnd = CanvasPoint(6, 3);
        mouseDown.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, strokeStart.X, strokeStart.Y, 0)]);
        mouseMove.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 0, strokeEnd.X, strokeEnd.Y, 0)]);
        mouseUp.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, strokeEnd.X, strokeEnd.Y, 0)]);
        Check(selectionUndoProject.Image.GetPixel(1, 3).A == 0 &&
            selectionUndoProject.Image.GetPixel(2, 3).A > 0 &&
            selectionUndoProject.Image.GetPixel(3, 3).A == 0 &&
            selectionUndoProject.Image.GetPixel(4, 3).A == 0 &&
            selectionUndoProject.Image.GetPixel(5, 3).A > 0 &&
            selectionUndoProject.Image.GetPixel(6, 3).A == 0,
            "Pencil drawing did not respect the added and subtracted selection areas.");
        undoButton.PerformClick();
        Check(selectionUndoProject.Image.GetPixel(2, 3).A == 0 &&
            selectionUndoProject.Image.GetPixel(5, 3).A == 0 &&
            canvasType.GetProperty("Selection", flags)!.GetValue(canvas) is Rectangle selectionAfterUndo &&
            selectionAfterUndo == combinedArea &&
            ((Bitmap)canvasType.GetProperty("SelectionMask", flags)!.GetValue(canvas)!).GetPixel(1, 1).A == 0,
            "Undo did not reverse the clipped stroke while preserving the combined selection.");
        undoButton.PerformClick();
        combinedMask = (Bitmap)canvasType.GetProperty("SelectionMask", flags)!.GetValue(canvas)!;
        Check(combinedMask.GetPixel(1, 1).A > 0 &&
            selectionUndoProject.Image.GetPixel(2, 3).A == 0,
            "Undo after a drawing did not reach the earlier Alt-subtract selection change.");
        redoButton.PerformClick();
        combinedMask = (Bitmap)canvasType.GetProperty("SelectionMask", flags)!.GetValue(canvas)!;
        Check(combinedMask.GetPixel(1, 1).A == 0 &&
            selectionUndoProject.Image.GetPixel(2, 3).A == 0,
            "Redo did not restore the Alt-subtract before redoing the drawing.");
        redoButton.PerformClick();
        Check(selectionUndoProject.Image.GetPixel(2, 3).A > 0 &&
            selectionUndoProject.Image.GetPixel(5, 3).A > 0,
            "Redo did not restore the pixel stroke after redoing the selection change.");
    }
    using (var altMoveProject = new PixelProject("Alt-drag duplicate", 8, 8))
    using (Form1 altMoveForm = CreateTestForm())
    {
        altMoveProject.ActiveLayer.Image.SetPixel(2, 2, Color.Red);
        PixelLayer originalLayer = altMoveProject.ActiveLayer;
        altMoveForm.StartPosition = FormStartPosition.Manual;
        altMoveForm.Bounds = new Rectangle(100, 100, 900, 600);
        altMoveForm.Show();
        typeof(Form1).GetMethod("ShowProject",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(altMoveForm, [altMoveProject]);
        Application.DoEvents();

        Control canvas = ControlsWithin(altMoveForm).Single(control =>
            control.GetType().Name == "EditorCanvas");
        Type canvasType = canvas.GetType();
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        canvasType.GetMethod("SetActualSize", flags)!.Invoke(canvas, null);
        ((Button)ControlsWithin(altMoveForm).Single(control =>
            control.AccessibleName == "Move")).PerformClick();
        RectangleF bounds = (RectangleF)canvasType.GetProperty("ViewBounds", flags)!.GetValue(canvas)!;
        Point ScreenPointForPixel(int x, int y) => new(
            (int)Math.Floor(bounds.Left + (x + 0.5f) * bounds.Width / altMoveProject.Width),
            (int)Math.Floor(bounds.Top + (y + 0.5f) * bounds.Height / altMoveProject.Height));
        Point originalPixel = ScreenPointForPixel(2, 2);
        var beginMove = canvasType.GetMethod("BeginMove", flags)!;
        var mouseMove = canvasType.GetMethod("OnMouseMove", flags)!;
        var mouseUp = canvasType.GetMethod("OnMouseUp", flags)!;

        beginMove.Invoke(canvas, [new Point(2, 2), true]);
        mouseUp.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, originalPixel.X, originalPixel.Y, 0)]);
        Check(altMoveProject.Layers.Count == 1,
            "Alt-clicking without dragging duplicated the layer.");

        beginMove.Invoke(canvas, [new Point(2, 2), true]);
        Point destinationPixel = ScreenPointForPixel(4, 2);
        mouseMove.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 0, destinationPixel.X, destinationPixel.Y, 0)]);
        Check(altMoveProject.Layers.Count == 2 && altMoveProject.ActiveLayer != originalLayer,
            "Alt-dragging did not create and activate a duplicate layer.");
        mouseUp.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, destinationPixel.X, destinationPixel.Y, 0)]);
        PixelLayer duplicateLayer = altMoveProject.ActiveLayer;
        Check(originalLayer.Image.GetPixel(2, 2).ToArgb() == Color.Red.ToArgb() &&
            duplicateLayer.Name == "Layer 1 copy" &&
            duplicateLayer.Image.GetPixel(2, 2).A == 0 &&
            duplicateLayer.Image.GetPixel(4, 2).ToArgb() == Color.Red.ToArgb(),
            "Alt-dragging did not preserve the original and move the duplicate.");
        altMoveProject.Undo();
        Check(altMoveProject.Layers.Count == 1 && altMoveProject.ActiveLayer == originalLayer &&
            originalLayer.Image.GetPixel(2, 2).ToArgb() == Color.Red.ToArgb(),
            "Undo did not reverse the Alt-drag move and remove its duplicated layer.");
        altMoveProject.Redo();
        Check(altMoveProject.Layers.Count == 2 && altMoveProject.ActiveLayer == duplicateLayer &&
            duplicateLayer.Image.GetPixel(2, 2).A == 0 &&
            duplicateLayer.Image.GetPixel(4, 2).ToArgb() == Color.Red.ToArgb(),
            "Redo did not restore the Alt-drag duplicate and its movement.");
    }
    using (var altSelectionProject = new PixelProject("Alt-drag selection copy", 10, 4))
    using (Form1 altSelectionForm = CreateTestForm())
    {
        altSelectionProject.Image.SetPixel(2, 1, Color.Red);
        altSelectionProject.Image.SetPixel(4, 1, Color.Blue);
        altSelectionProject.Image.SetPixel(6, 1, Color.Yellow);
        altSelectionProject.Image.SetPixel(7, 1, Color.Green);
        altSelectionForm.StartPosition = FormStartPosition.Manual;
        altSelectionForm.Bounds = new Rectangle(100, 100, 900, 600);
        altSelectionForm.Show();
        typeof(Form1).GetMethod("ShowProject",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(altSelectionForm, [altSelectionProject]);
        Application.DoEvents();

        Control canvas = ControlsWithin(altSelectionForm).Single(control =>
            control.GetType().Name == "EditorCanvas");
        Type canvasType = canvas.GetType();
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        canvasType.GetMethod("SetActualSize", flags)!.Invoke(canvas, null);
        ((Button)ControlsWithin(altSelectionForm).Single(control =>
            control.AccessibleName == "Move")).PerformClick();
        canvasType.GetMethod("SetSelection", flags)!.Invoke(canvas, [new Rectangle(2, 1, 3, 1)]);
        RectangleF bounds = (RectangleF)canvasType.GetProperty("ViewBounds", flags)!.GetValue(canvas)!;
        Point ScreenPointForPixel(int x, int y) => new(
            (int)Math.Floor(bounds.Left + (x + 0.5f) * bounds.Width / altSelectionProject.Width),
            (int)Math.Floor(bounds.Top + (y + 0.5f) * bounds.Height / altSelectionProject.Height));
        Point destinationPixel = ScreenPointForPixel(6, 1);
        canvasType.GetMethod("BeginMove", flags)!.Invoke(canvas, [new Point(2, 1), true]);
        canvasType.GetMethod("OnMouseMove", flags)!.Invoke(canvas,
            [new MouseEventArgs(MouseButtons.Left, 0, destinationPixel.X, destinationPixel.Y, 0)]);
        canvasType.GetMethod("OnMouseUp", flags)!.Invoke(canvas,
            [new MouseEventArgs(MouseButtons.Left, 1, destinationPixel.X, destinationPixel.Y, 0)]);
        Check(altSelectionProject.Layers.Count == 1 &&
            altSelectionProject.Image.GetPixel(2, 1).ToArgb() == Color.Red.ToArgb() &&
            altSelectionProject.Image.GetPixel(4, 1).ToArgb() == Color.Blue.ToArgb() &&
            altSelectionProject.Image.GetPixel(6, 1).ToArgb() == Color.Red.ToArgb() &&
            altSelectionProject.Image.GetPixel(7, 1).ToArgb() == Color.Green.ToArgb() &&
            altSelectionProject.Image.GetPixel(8, 1).ToArgb() == Color.Blue.ToArgb(),
            "Alt-dragging a selection did not duplicate its pixels on the same layer.");
        altSelectionProject.Undo();
        Check(altSelectionProject.Image.GetPixel(2, 1).ToArgb() == Color.Red.ToArgb() &&
            altSelectionProject.Image.GetPixel(4, 1).ToArgb() == Color.Blue.ToArgb() &&
            altSelectionProject.Image.GetPixel(6, 1).ToArgb() == Color.Yellow.ToArgb() &&
            altSelectionProject.Image.GetPixel(7, 1).ToArgb() == Color.Green.ToArgb() &&
            altSelectionProject.Image.GetPixel(8, 1).A == 0,
            "Undo did not reverse the Alt-drag selection copy.");
    }
    var paletteSetStore = new PaletteStore(Path.Combine(formStateDirectory, "palette.json"));
    paletteSetStore.Save(
    [
        new UserPalette("Warm", [Color.Red]),
        new UserPalette("Cool", [Color.Blue])
    ], "Warm");
    using (var paletteProject = new PixelProject("Palette switching", 8, 8))
    using (Form1 paletteForm = CreateTestForm())
    {
        paletteForm.StartPosition = FormStartPosition.Manual;
        paletteForm.Bounds = new Rectangle(100, 100, 900, 600);
        paletteForm.Show();
        typeof(Form1).GetMethod("ShowProject",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(paletteForm, [paletteProject]);
        Application.DoEvents();

        var paletteSelector = (ComboBox)ControlsWithin(paletteForm).Single(control =>
            control.AccessibleName == "Select color palette");
        Check(paletteSelector.Items.Cast<string>().SequenceEqual(
                ["Default", "PICO-8", "DawnBringer 16", "Sweetie 16", "Game Boy", "Warm", "Cool"]) &&
            ControlsWithin(paletteForm).Any(control =>
                control.AccessibleName == $"Palette color {ColorHex.Format(Color.Red)}"),
            "The built-in palettes were not available before saved palettes or the active palette did not show its own swatches.");
        paletteSelector.SelectedItem = "PICO-8";
        Application.DoEvents();
        Check(ControlsWithin(paletteForm).Any(control =>
                control.AccessibleName == "Palette color #1D2B53") &&
            !((Button)ControlsWithin(paletteForm).Single(control =>
                control.AccessibleName == "Delete palette")).Enabled,
            "The built-in PICO-8 palette did not load its swatches or was available for deletion.");
        paletteSelector.SelectedItem = "Cool";
        Application.DoEvents();
        Check(ControlsWithin(paletteForm).Any(control =>
                control.AccessibleName == $"Palette color {ColorHex.Format(Color.Blue)}") &&
            paletteSetStore.Load()?.ActivePaletteName == "Cool",
            "Selecting a named palette did not switch and persist its swatches.");

        var createPaletteButton = (Button)ControlsWithin(paletteForm).Single(control =>
            control.AccessibleName == "Create palette");
        Check(createPaletteButton.Text == "" &&
            createPaletteButton.Image is Bitmap plusIcon && plusIcon.Size == new Size(24, 24),
            "The create-palette button did not display its plus icon.");
        string? suggestedPaletteName = null;
        using (var promptTimer = new System.Windows.Forms.Timer { Interval = 25 })
        {
            promptTimer.Tick += (_, _) =>
            {
                Form? prompt = Application.OpenForms.Cast<Form>()
                    .FirstOrDefault(form => form.Text == "Create Palette");
                if (prompt is null)
                    return;
                var nameBox = (TextBox)ControlsWithin(prompt).Single(control => control is TextBox);
                suggestedPaletteName = nameBox.Text;
                nameBox.Text = "Accent";
                ((Button)ControlsWithin(prompt).Single(control =>
                    control is Button button && button.Text == "Create")).PerformClick();
                promptTimer.Stop();
            };
            promptTimer.Start();
            createPaletteButton.PerformClick();
        }
        Check(suggestedPaletteName == "Custom 1" &&
            paletteSelector.SelectedItem?.ToString() == "Accent" &&
            paletteSetStore.Load()?.ActivePaletteName == "Accent",
            "The suggested palette name or custom palette persistence was incorrect.");
        var deletePaletteButton = (Button)ControlsWithin(paletteForm).Single(control =>
            control.AccessibleName == "Delete palette");
        Bitmap deletePaletteIcon = deletePaletteButton.Image as Bitmap
            ?? throw new Exception("The custom palette Delete icon was not a bitmap.");
        Rectangle deletePaletteArtwork = OpaqueBounds(deletePaletteIcon);
        Check(deletePaletteButton.Enabled && deletePaletteButton.Size == new Size(25, 25) &&
            deletePaletteButton.Text == "" && deletePaletteButton.ImageAlign == ContentAlignment.MiddleCenter &&
            deletePaletteIcon.Width == deletePaletteIcon.Height &&
            Math.Abs((deletePaletteArtwork.Left + deletePaletteArtwork.Right - 1) / 2d -
                (deletePaletteIcon.Width - 1) / 2d) <= 0.5 &&
            Math.Abs((deletePaletteArtwork.Top + deletePaletteArtwork.Bottom - 1) / 2d -
                (deletePaletteIcon.Height - 1) / 2d) <= 0.5 &&
            Enumerable.Range(0, deletePaletteIcon.Width).SelectMany(x =>
                Enumerable.Range(0, deletePaletteIcon.Height).Select(y => deletePaletteIcon.GetPixel(x, y)))
                .Any(color => color.A > 0 && color.R > 240 && color.G > 240 && color.B > 240),
            "The custom palette Delete button does not show a centered, square white trash icon.");

        Color accentColor = Color.FromArgb(255, 18, 220, 95);
        ((ColorPickerControl)ControlsWithin(paletteForm).Single(control =>
            control.AccessibleName == "Color picker")).SelectedColor = accentColor;
        ((Button)ControlsWithin(paletteForm).Single(control =>
            control.AccessibleName == "Add current color to palette")).PerformClick();
        Button accentSwatch = (Button)ControlsWithin(paletteForm).Single(control =>
            control.AccessibleName == $"Palette color {ColorHex.Format(accentColor)}");
        typeof(Control).GetMethod("OnMouseDown",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(accentSwatch, [new MouseEventArgs(MouseButtons.Right, 1, 2, 2, 0)]);
        accentSwatch.ContextMenuStrip!.Items.OfType<ToolStripMenuItem>().Single().PerformClick();
        Check(paletteSetStore.Load()?.Palettes.Single(palette => palette.Name == "Accent").Colors.Count == 0 &&
            !ControlsWithin(paletteForm).Any(control =>
                control.AccessibleName == $"Palette color {ColorHex.Format(accentColor)}"),
            "Removing a custom swatch did not update and persist the active palette.");

        using (var confirmationTimer = new System.Windows.Forms.Timer { Interval = 25 })
        {
            confirmationTimer.Tick += (_, _) =>
            {
                IntPtr confirmation = FindWindow("#32770", "Delete Palette");
                if (confirmation == IntPtr.Zero)
                    return;
                if (!PostMessage(confirmation, 0x0111, new IntPtr(6), IntPtr.Zero))
                    throw new InvalidOperationException("Could not confirm palette deletion.");
                confirmationTimer.Stop();
            };
            confirmationTimer.Start();
            deletePaletteButton.PerformClick();
        }
        PaletteState afterDelete = paletteSetStore.Load()
            ?? throw new Exception("The palette collection was not saved after deletion.");
        Check(afterDelete.Palettes.All(palette => palette.Name != "Accent") &&
            afterDelete.ActivePaletteName == "Default" &&
            paletteSelector.SelectedItem?.ToString() == "Default",
            "Deleting a custom palette did not persist and select the remaining palette.");
        Check(!deletePaletteButton.Enabled,
            "The built-in Default palette can be selected for deletion.");
        deletePaletteButton.PerformClick();
        PaletteState afterProtectedDelete = paletteSetStore.Load()
            ?? throw new Exception("The palette collection was not saved after protecting Default.");
        Check(afterProtectedDelete.Palettes.Any(palette => palette.Name == "Default") &&
            afterProtectedDelete.ActivePaletteName == "Default",
            "The built-in Default palette was deleted.");
    }
    using (var eyedropperProject = new PixelProject("Transparent Eyedropper", 8, 8))
    using (Form1 eyedropperForm = CreateTestForm())
    {
        Color translucentColor = Color.FromArgb(128, 40, 90, 180);
        eyedropperProject.ActiveLayer.Image.SetPixel(2, 2, translucentColor);
        eyedropperForm.StartPosition = FormStartPosition.Manual;
        eyedropperForm.Bounds = new Rectangle(100, 100, 900, 600);
        eyedropperForm.Show();
        typeof(Form1).GetMethod("ShowProject",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(eyedropperForm, [eyedropperProject]);
        Application.DoEvents();

        Control canvas = ControlsWithin(eyedropperForm).Single(control => control.GetType().Name == "EditorCanvas");
        Type canvasType = canvas.GetType();
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        canvasType.GetMethod("SetActualSize", flags)!.Invoke(canvas, null);
        canvasType.GetProperty("IsEyedropper", flags)!.SetValue(canvas, true);
        RectangleF bounds = (RectangleF)canvasType.GetProperty("ViewBounds", flags)!.GetValue(canvas)!;
        Point ScreenPointForPixel(int x, int y) => new(
            (int)Math.Floor(bounds.Left + (x + 0.5f) * bounds.Width / eyedropperProject.Width),
            (int)Math.Floor(bounds.Top + (y + 0.5f) * bounds.Height / eyedropperProject.Height));
        var sampledColors = new List<Color>();
        Action<Color> sampledColorHandler = sampledColors.Add;
        canvasType.GetEvent("ColorSampled", flags)!.GetAddMethod(true)!.Invoke(canvas, [sampledColorHandler]);
        var mouseDown = canvasType.GetMethod("OnMouseDown", flags)!;
        Point transparentPixel = ScreenPointForPixel(1, 1);
        mouseDown.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, transparentPixel.X, transparentPixel.Y, 0)]);
        Check(sampledColors.Count == 0 &&
            (bool)canvasType.GetProperty("IsEyedropper", flags)!.GetValue(canvas)!,
            "Sampling a fully transparent pixel changed color or exited the Eyedropper tool.");

        Point translucentPixel = ScreenPointForPixel(2, 2);
        mouseDown.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, translucentPixel.X, translucentPixel.Y, 0)]);
        Check(sampledColors.Count == 1 && sampledColors[0].ToArgb() == translucentColor.ToArgb(),
            "The Eyedropper did not preserve the color and alpha of a nontransparent pixel.");
    }
    using (var pencilProject = new PixelProject("Shift Pencil", 12, 12))
    using (Form1 pencilForm = CreateTestForm())
    {
        pencilForm.StartPosition = FormStartPosition.Manual;
        pencilForm.Bounds = new Rectangle(100, 100, 900, 600);
        pencilForm.Show();
        typeof(Form1).GetMethod("ShowProject",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(pencilForm, [pencilProject]);
        Application.DoEvents();
        Control canvas = ControlsWithin(pencilForm).Single(control => control.GetType().Name == "EditorCanvas");
        Type canvasType = canvas.GetType();
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var staticFlags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
        canvasType.GetMethod("SetActualSize", flags)!.Invoke(canvas, null);
        canvasType.GetProperty("IsPencil", flags)!.SetValue(canvas, true);
        canvasType.GetProperty("IsMove", flags)!.SetValue(canvas, false);
        canvasType.GetProperty("IsSelect", flags)!.SetValue(canvas, false);
        canvasType.GetProperty("IsLine", flags)!.SetValue(canvas, false);
        canvasType.GetProperty("IsFill", flags)!.SetValue(canvas, false);
        canvasType.GetProperty("IsRectangle", flags)!.SetValue(canvas, false);
        canvasType.GetProperty("IsEllipse", flags)!.SetValue(canvas, false);
        canvasType.GetProperty("DrawingColor", flags)!.SetValue(canvas, Color.Red);
        RectangleF bounds = (RectangleF)canvasType.GetProperty("ViewBounds", flags)!.GetValue(canvas)!;
        Point ScreenPointForPixel(int x, int y) => new(
            (int)Math.Floor(bounds.Left + (x + 0.5f) * bounds.Width / pencilProject.Width),
            (int)Math.Floor(bounds.Top + (y + 0.5f) * bounds.Height / pencilProject.Height));
        Point start = ScreenPointForPixel(2, 2);
        var mouseDown = canvasType.GetMethod("OnMouseDown", flags)!;
        var mouseUp = canvasType.GetMethod("OnMouseUp", flags)!;
        mouseDown.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, start.X, start.Y, 0)]);
        mouseUp.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, start.X, start.Y, 0)]);

        var shiftLine = canvasType.GetMethod("TryDrawShiftLine", flags)!;
        Point endpoint = new(6, 4);
        Check(!(bool)shiftLine.Invoke(canvas, [endpoint, Keys.None])! &&
            pencilProject.Image.GetPixel(endpoint.X, endpoint.Y).A == 0,
            "A pencil line was drawn without Shift.");
        bool shiftDrawn = (bool)shiftLine.Invoke(canvas, [endpoint, Keys.Shift])!;
        Check(shiftDrawn,
            "Shift-click did not recognize the pencil anchor.");
        Check(
            pencilProject.Image.GetPixel(3, 2).ToArgb() == Color.Red.ToArgb() &&
            pencilProject.Image.GetPixel(4, 3).ToArgb() == Color.Red.ToArgb() &&
            pencilProject.Image.GetPixel(5, 3).ToArgb() == Color.Red.ToArgb() &&
            pencilProject.Image.GetPixel(6, 4).ToArgb() == Color.Red.ToArgb(),
            $"Shift-click did not draw the expected pixel line from the prior pencil point (start pixel: {pencilProject.Image.GetPixel(2, 2).A}, endpoint: {pencilProject.Image.GetPixel(6, 4).A}).");
        pencilProject.Undo();
        Check(pencilProject.Image.GetPixel(2, 2).ToArgb() == Color.Red.ToArgb() &&
            pencilProject.Image.GetPixel(6, 4).A == 0,
            "Undo did not remove the Shift-click line as one edit.");
        pencilProject.Redo();
        Check(pencilProject.Image.GetPixel(6, 4).ToArgb() == Color.Red.ToArgb(),
            "Redo did not restore the Shift-click line.");
        Check((bool)shiftLine.Invoke(canvas, [new Point(8, 4), Keys.Shift])! &&
            pencilProject.Image.GetPixel(7, 4).ToArgb() == Color.Red.ToArgb(),
            "A subsequent Shift-click did not continue from the previous endpoint.");

        Point horizontal = (Point)canvasType.GetMethod("ConstrainPencilPoint", staticFlags)!
            .Invoke(null, [new Point(2, 2), new Point(7, 4)])!;
        Point vertical = (Point)canvasType.GetMethod("ConstrainPencilPoint", staticFlags)!
            .Invoke(null, [new Point(2, 2), new Point(3, 7)])!;
        Check(horizontal == new Point(7, 2) && vertical == new Point(2, 7),
            "Shift-drag did not constrain pencil strokes to parallel horizontal or vertical lines.");
    }
    using (var lockedFillProject = new PixelProject("Fill locked layer UI", 4, 4))
    using (Form1 lockedFillForm = CreateTestForm())
    {
        lockedFillProject.SetLayerLocked(true);
        lockedFillForm.StartPosition = FormStartPosition.Manual;
        lockedFillForm.Bounds = new Rectangle(100, 100, 900, 600);
        lockedFillForm.Show();
        typeof(Form1).GetMethod("ShowProject",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(lockedFillForm, [lockedFillProject]);
        Application.DoEvents();

        ((Button)ControlsWithin(lockedFillForm).Single(control =>
            control.AccessibleName == "Fill bucket")).PerformClick();
        Control canvas = ControlsWithin(lockedFillForm).Single(control =>
            control.GetType().Name == "EditorCanvas");
        Type canvasType = canvas.GetType();
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        canvasType.GetMethod("SetActualSize", flags)!.Invoke(canvas, null);
        canvasType.GetProperty("DrawingColor", flags)!.SetValue(canvas, Color.Red);
        RectangleF bounds = (RectangleF)canvasType.GetProperty("ViewBounds", flags)!.GetValue(canvas)!;
        Point fillPoint = new(
            (int)Math.Floor(bounds.Left + bounds.Width / (2 * lockedFillProject.Width)),
            (int)Math.Floor(bounds.Top + bounds.Height / (2 * lockedFillProject.Height)));
        var mouseDown = canvasType.GetMethod("OnMouseDown", flags)!;
        using (var dismissLockedPrompt = new System.Windows.Forms.Timer { Interval = 25 })
        {
            dismissLockedPrompt.Tick += (_, _) =>
            {
                IntPtr dialog = FindWindow(null, "Layer Locked");
                if (dialog == IntPtr.Zero) return;
                PostMessage(dialog, 0x0010, IntPtr.Zero, IntPtr.Zero);
                dismissLockedPrompt.Stop();
            };
            dismissLockedPrompt.Start();
            mouseDown.Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, fillPoint.X, fillPoint.Y, 0)]);
            dismissLockedPrompt.Stop();
        }
        Check(lockedFillProject.ActiveLayer.Locked &&
            lockedFillProject.Image.GetPixel(0, 0).ToArgb() == Color.Red.ToArgb() &&
            lockedFillProject.Image.GetPixel(3, 3).ToArgb() == Color.Red.ToArgb(),
            "The Fill bucket did not fill a locked layer through the editor.");
    }
    using (var layerUiProject = new PixelProject("Layer Controls", 8, 8))
    using (Form1 layerUiForm = CreateTestForm())
    {
        PixelLayer baseLayer = layerUiProject.ActiveLayer;
        layerUiProject.AddLayer();
        PixelLayer activeLayer = layerUiProject.ActiveLayer;
        layerUiForm.StartPosition = FormStartPosition.Manual;
        layerUiForm.Bounds = new Rectangle(100, 100, 900, 600);
        layerUiForm.Show();
        typeof(Form1).GetMethod("ShowProject",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(layerUiForm, [layerUiProject]);
        Application.DoEvents();
        Control[] controls = ControlsWithin(layerUiForm).ToArray();
        Button alignHorizontalButton = controls.OfType<Button>().Single(button =>
            button.AccessibleName == "Align selected layers horizontally");
        Button alignVerticalButton = controls.OfType<Button>().Single(button =>
            button.AccessibleName == "Align selected layers vertically");
        Check(alignHorizontalButton.Size == new Size(27, 27) &&
            alignVerticalButton.Size == alignHorizontalButton.Size &&
            alignHorizontalButton.Text.Length == 0 &&
            alignHorizontalButton.Image is Bitmap alignHorizontalIcon &&
            alignHorizontalIcon.Size == new Size(20, 20) &&
            Enumerable.Range(0, alignHorizontalIcon.Width)
                .SelectMany(x => Enumerable.Range(0, alignHorizontalIcon.Height)
                    .Select(y => alignHorizontalIcon.GetPixel(x, y)))
                .Any(color => color.A > 0) &&
            alignVerticalButton.Text.Length == 0 &&
            alignVerticalButton.Image is Bitmap alignVerticalIcon &&
            alignVerticalIcon.Size == new Size(20, 20) &&
            Enumerable.Range(0, alignVerticalIcon.Width)
                .SelectMany(x => Enumerable.Range(0, alignVerticalIcon.Height)
                    .Select(y => alignVerticalIcon.GetPixel(x, y)))
                .Any(color => color.A > 0) &&
            !alignHorizontalButton.Enabled && !alignVerticalButton.Enabled,
            "The top toolbar alignment controls are missing or enabled without multiple selected layers.");
        alignHorizontalButton.Enabled = true;
        alignVerticalButton.Enabled = true;
        var loadAlignmentIcon = typeof(Form1).GetMethod("LoadToolbarImage",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        using Bitmap expectedHorizontalButtonIcon =
            (Bitmap)loadAlignmentIcon.Invoke(null, ["align-vertical"])!;
        using Bitmap expectedVerticalButtonIcon =
            (Bitmap)loadAlignmentIcon.Invoke(null, ["align-horizontal"])!;
        bool MatchesIcon(Image? actual, Bitmap expected) =>
            actual is Bitmap bitmap && bitmap.Size == expected.Size &&
            Enumerable.Range(0, bitmap.Width).All(x =>
                Enumerable.Range(0, bitmap.Height).All(y =>
                    bitmap.GetPixel(x, y).ToArgb() == expected.GetPixel(x, y).ToArgb()));
        bool alignmentIconsSwapped = MatchesIcon(alignHorizontalButton.Image, expectedHorizontalButtonIcon) &&
            MatchesIcon(alignVerticalButton.Image, expectedVerticalButtonIcon);
        alignHorizontalButton.Enabled = false;
        alignVerticalButton.Enabled = false;
        Check(alignmentIconsSwapped,
            "The Align Horizontal and Align Vertical icons were not swapped.");
        var previewPanel = (FlowLayoutPanel)controls.Single(control =>
            control.AccessibleName == "Preview panel");
        var layersPanel = (TableLayoutPanel)controls.Single(control =>
            control.AccessibleName == "Layers panel");
        var layersContent = (FlowLayoutPanel)controls.Single(control =>
            control.AccessibleName == "Layers panel contents");
        var workspaceLayout = controls.OfType<TableLayoutPanel>()
            .Single(control => control.ColumnCount == 4 && control.RowCount == 2);
        Control layersDock = workspaceLayout.GetControlFromPosition(2, 0)!;
        Control previewDock = workspaceLayout.GetControlFromPosition(3, 0)!;
        Check(layersPanel.Parent?.Parent?.Parent == layersDock &&
            previewPanel.Parent?.Parent?.Parent == previewDock &&
            workspaceLayout.GetColumnSpan(workspaceLayout.GetControlFromPosition(1, 1)!) == 3,
            "The Layers panel is not docked immediately left of the Preview panel.");
        Control layerRows = controls.Single(control => control.AccessibleName == "Layers, top to bottom");
        var layerRowsViewport = (Panel)controls.Single(control => control.AccessibleName == "Layer rows viewport");
        Check(previewPanel.Controls.Count == 2 && layersContent.Controls.Contains(layerRowsViewport) &&
            !previewPanel.HorizontalScroll.Visible && !layersContent.HorizontalScroll.Visible &&
            !layerRowsViewport.HorizontalScroll.Visible,
            "The Preview zoom controls and Layers panel were not laid out without horizontal scrolling.");
        Control artworkPreview = controls.Single(control => control.AccessibleName == "Artwork preview");
        Button previewZoomOutButton = (Button)controls.Single(control =>
            control.AccessibleName == "Zoom out preview");
        Button previewZoomInButton = (Button)controls.Single(control =>
            control.AccessibleName == "Zoom in preview");
        using Bitmap expectedPreviewZoomOutSource =
            (Bitmap)loadAlignmentIcon.Invoke(null, ["zoom-out"])!;
        using Bitmap expectedPreviewZoomInSource =
            (Bitmap)loadAlignmentIcon.Invoke(null, ["zoom-in"])!;
        Bitmap ResizePreviewIcon(Bitmap source)
        {
            var resized = new Bitmap(20, 20, PixelFormat.Format32bppArgb);
            using Graphics graphics = Graphics.FromImage(resized);
            graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            graphics.DrawImage(source, new Rectangle(0, 0, 20, 20),
                new Rectangle(0, 0, source.Width, source.Height), GraphicsUnit.Pixel);
            return resized;
        }
        using Bitmap expectedPreviewZoomOutIcon = ResizePreviewIcon(expectedPreviewZoomOutSource);
        using Bitmap expectedPreviewZoomInIcon = ResizePreviewIcon(expectedPreviewZoomInSource);
        Check(previewZoomOutButton.Text.Length == 0 &&
            MatchesIcon(previewZoomOutButton.Image, expectedPreviewZoomOutIcon) &&
            previewZoomInButton.Text.Length == 0 &&
            MatchesIcon(previewZoomInButton.Image, expectedPreviewZoomInIcon),
            "The Preview zoom buttons do not display the matching zoom-in and zoom-out icons.");
        var previewFlags = System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic;
        var previewBoundsMethod = artworkPreview.GetType().GetMethod("CanvasBounds", previewFlags)!;
        RectangleF PreviewBounds() => (RectangleF)previewBoundsMethod.Invoke(artworkPreview, null)!;
        RectangleF fittedPreviewBounds = PreviewBounds();
        previewZoomInButton.PerformClick();
        RectangleF enlargedPreviewBounds = PreviewBounds();
        Check(enlargedPreviewBounds.Width > fittedPreviewBounds.Width &&
            controls.Single(control => control.AccessibleName == "Preview zoom percentage").Text == "125%",
            "The Preview zoom-in control did not enlarge the artwork or update its zoom percentage.");
        previewZoomOutButton.PerformClick();
        RectangleF reducedPreviewBounds = PreviewBounds();
        Check(Math.Abs(reducedPreviewBounds.Width - fittedPreviewBounds.Width) < 0.1f &&
            Math.Abs(reducedPreviewBounds.Height - fittedPreviewBounds.Height) < 0.1f,
            "The Preview zoom-out control did not restore the previous zoom.");
        previewZoomInButton.PerformClick();
        ((Button)controls.Single(control => control.AccessibleName == "Fit preview")).PerformClick();
        RectangleF resetPreviewBounds = PreviewBounds();
        Check(Math.Abs(resetPreviewBounds.Width - fittedPreviewBounds.Width) < 0.1f &&
            controls.Single(control => control.AccessibleName == "Preview zoom percentage").Text == "100%",
            "Fit Preview did not reset the zoom.");
        Check(layerRows.Width >= 180 && layerRows.Right <= layersContent.DisplayRectangle.Right,
            "The layer holding area is too narrow or extends beyond the Layers panel.");
        Control layersHeader = controls.OfType<Panel>().Single(panel =>
            panel.Controls.OfType<Label>().Any(label => label.Text == "Layers"));
        Check(layersHeader.Width == layerRows.Width && layersHeader.Right <= layersContent.DisplayRectangle.Right,
            "The Layers heading does not fit the Layers panel width.");
        Check(layerRowsViewport.Height is >= 80 and <= 100,
            "The layer list did not fit its rows closely in the separate panel.");
        var layerButtons = (FlowLayoutPanel)controls.Single(control =>
            control.AccessibleName == "Layer actions");
        Check(layerButtons.Height <= 100,
            "The layer list or action buttons reserve excessive blank vertical space.");
        var opacityLabel = controls.OfType<Label>().Single(label => label.Text == "Opacity: 100%");
        var opacitySlider = (TrackBar)controls.Single(control =>
            control.AccessibleName == "Layer opacity from 0 to 100 percent");
        Check(opacitySlider.Width == layersHeader.Width,
            "The opacity slider does not match the Layers section width.");
        Check(layerButtons.Parent == layersPanel &&
            layerButtons.Bottom == layersPanel.ClientSize.Height &&
            layersContent.Controls.Contains(opacityLabel) &&
            layersContent.Controls.Contains(opacitySlider) &&
            layersContent.AutoScroll &&
            opacityLabel.Top < opacitySlider.Top &&
            opacitySlider.Top - opacityLabel.Bottom >= 4 &&
            layersHeader.Top - opacitySlider.Bottom >= 0 &&
            layersHeader.Top < layerRowsViewport.Top,
            "The opacity controls are not positioned above the Layers section.");
        var visibility = (Button)controls.Single(control => control.AccessibleName == $"Toggle visibility: {baseLayer.Name}");
        var locked = (Button)controls.Single(control => control.AccessibleName == $"Toggle lock: {baseLayer.Name}");
        Control layerName = controls.Single(control => control.AccessibleName == $"Select layer: {baseLayer.Name}");
        Check(visibility.Left < locked.Left && locked.Left < layerName.Left &&
            visibility.Width >= 30 && locked.Width >= 30,
            "Layer visibility and lock buttons are not larger and positioned before the layer name.");
        Image visibleLayerIcon = visibility.Image!;
        Check(visibleLayerIcon.Width == 16 && visibleLayerIcon.Height == 16,
            "The layer visibility icon is not a reduced 1:1 square.");
        Image unlockedLayerIcon = locked.Image!;
        Check(unlockedLayerIcon is Bitmap unlockedBitmap &&
            unlockedBitmap.Width == 16 && unlockedBitmap.Height == 16 &&
            Enumerable.Range(0, unlockedBitmap.Width).SelectMany(x =>
                Enumerable.Range(0, unlockedBitmap.Height).Select(y => unlockedBitmap.GetPixel(x, y)))
                .Count(color => color.A != 0) > 20,
            "The layer lock icon is not a reduced 1:1 square.");
        using (var withLockIcon = new Bitmap(locked.Width, locked.Height))
        using (var withoutLockIcon = new Bitmap(locked.Width, locked.Height))
        {
            locked.DrawToBitmap(withLockIcon, new Rectangle(Point.Empty, withLockIcon.Size));
            locked.Image = null;
            locked.DrawToBitmap(withoutLockIcon, new Rectangle(Point.Empty, withoutLockIcon.Size));
            locked.Image = unlockedLayerIcon;
            Check(Enumerable.Range(0, withLockIcon.Width).SelectMany(x =>
                Enumerable.Range(0, withLockIcon.Height).Select(y =>
                    withLockIcon.GetPixel(x, y).ToArgb() != withoutLockIcon.GetPixel(x, y).ToArgb()))
                .Count(changed => changed) > 10,
                "The unlocked icon was not painted on its layer button.");
        }
        visibility.PerformClick();
        Check(!baseLayer.Visible && layerUiProject.ActiveLayer == activeLayer &&
            visibility.Image != visibleLayerIcon && visibility.Image!.Width == 16 &&
            visibility.Image.Height == 16,
            "Toggling another layer's visibility changed the active layer.");
        visibility.PerformClick();
        Check(baseLayer.Visible && visibility.Image == visibleLayerIcon,
            "The layer visibility button did not restore the eye icon when shown.");
        locked.PerformClick();
        Check(baseLayer.Locked && layerUiProject.ActiveLayer == activeLayer &&
            locked.Image is Image lockedLayerIcon && lockedLayerIcon != unlockedLayerIcon &&
            lockedLayerIcon.Width == 16 && lockedLayerIcon.Height == 16 &&
            lockedLayerIcon is Bitmap lockedBitmap &&
            Enumerable.Range(0, lockedBitmap.Width).SelectMany(x =>
                Enumerable.Range(0, lockedBitmap.Height).Select(y => lockedBitmap.GetPixel(x, y)))
                .Count(color => color.A != 0) > 20,
            "Toggling another layer's lock changed the active layer.");
        var opacity = opacitySlider;
        Check(opacity.Minimum == 0 && opacity.Maximum == 100 && opacity.Width > 100,
            "Layer opacity is not presented as a full-width 0-100 percent slider.");
        opacity.Value = 50;
        Check(activeLayer.Opacity == 128 &&
            controls.OfType<Label>().Any(label => label.Text == "Opacity: 50%"),
            "Changing the layer opacity slider did not update the active layer and displayed value.");

        layerRows = ControlsWithin(layerUiForm).Single(control =>
            control.AccessibleName == "Layers, top to bottom");
        Control firstLayerRow = layerRows.Controls[0];
        var dragData = new DataObject();
        dragData.SetData(typeof(PixelLayer), baseLayer);
        var dropArgs = new DragEventArgs(dragData, 0, 5, firstLayerRow.Top + 1,
            DragDropEffects.Move, DragDropEffects.Move);
        layerRows.GetType().GetMethod("OnDragDrop",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(layerRows, [dropArgs]);
        Check(layerUiProject.Layers[^1] == baseLayer && layerUiProject.ActiveLayer == activeLayer,
            "Dragging a layer to the top did not reorder it or changed the active layer.");
        layerUiProject.Undo();
        Check(layerUiProject.Layers[0] == baseLayer,
            "Undo did not restore the layer's previous position after drag sorting.");
        layerUiProject.Redo();
        Check(layerUiProject.Layers[^1] == baseLayer,
            "Redo did not restore the dragged layer order.");
        layerRows = ControlsWithin(layerUiForm).Single(control =>
            control.AccessibleName == "Layers, top to bottom");
        Control lastLayerRow = layerRows.Controls[^1];
        dropArgs = new DragEventArgs(dragData, 0, 5, lastLayerRow.Height / 2,
            DragDropEffects.Move, DragDropEffects.Move);
        lastLayerRow.GetType().GetMethod("OnDragDrop",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(lastLayerRow, [dropArgs]);
        Check(layerUiProject.Layers[0] == baseLayer && layerUiProject.ActiveLayer == activeLayer,
            "Dragging a layer from the top to the bottom did not reorder it or changed the active layer.");
        layerUiProject.Undo();
        Check(layerUiProject.Layers[^1] == baseLayer,
            "Undo did not restore the layer's previous position after downward drag sorting.");
        layerUiProject.Redo();
        Check(layerUiProject.Layers[0] == baseLayer,
            "Redo did not restore the downward-dragged layer order.");
    }
    using (var mergeUiProject = new PixelProject("Merge selected layers UI", 4, 1))
    using (Form1 mergeUiForm = CreateTestForm())
    {
        PixelLayer bottom = mergeUiProject.ActiveLayer;
        bottom.Image.SetPixel(0, 0, Color.Red);
        mergeUiProject.AddLayer();
        PixelLayer middle = mergeUiProject.ActiveLayer;
        middle.Image.SetPixel(1, 0, Color.Blue);
        mergeUiProject.AddLayer();
        PixelLayer selectedMiddle = mergeUiProject.ActiveLayer;
        selectedMiddle.Image.SetPixel(2, 0, Color.Yellow);
        mergeUiProject.AddLayer();
        PixelLayer top = mergeUiProject.ActiveLayer;
        top.Image.SetPixel(3, 0, Color.Green);

        mergeUiForm.StartPosition = FormStartPosition.Manual;
        mergeUiForm.Bounds = new Rectangle(100, 100, 900, 600);
        mergeUiForm.Show();
        typeof(Form1).GetMethod("ShowProject",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(mergeUiForm, [mergeUiProject]);
        Application.DoEvents();

        Control canvas = ControlsWithin(mergeUiForm).Single(control =>
            control.GetType().Name == "EditorCanvas");
        Type canvasType = canvas.GetType();
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        canvasType.GetProperty("IsMove", flags)!.SetValue(canvas, true);
        canvasType.GetMethod("AutoSelectLayerAt", flags)!.Invoke(canvas,
            [new Point(0, 0), Keys.Control | Keys.Shift]);
        canvasType.GetMethod("AutoSelectLayerAt", flags)!.Invoke(canvas,
            [new Point(2, 0), Keys.Control | Keys.Shift]);
        PixelLayer[] selectedLayers = (PixelLayer[])canvasType.GetProperty("SelectedLayers", flags)!
            .GetValue(canvas)!;
        Button mergeButton = ControlsWithin(mergeUiForm).OfType<Button>()
            .Single(button => button.AccessibleName == "Merge layer");
        Check(selectedLayers.Length == 3 && selectedLayers.Contains(bottom) &&
            selectedLayers.Contains(selectedMiddle) && selectedLayers.Contains(top) &&
            mergeButton.Enabled,
            "The Merge button was not enabled for more than two non-contiguous selected layers.");
        mergeButton.PerformClick();
        Check(mergeUiProject.Layers.Count == 2 &&
            mergeUiProject.Layers[0].Name == bottom.Name &&
            mergeUiProject.Layers[1] == middle &&
            mergeUiProject.ActiveLayer == mergeUiProject.Layers[0] &&
            mergeUiProject.ActiveLayer.Image.GetPixel(0, 0).ToArgb() == Color.Red.ToArgb() &&
            mergeUiProject.ActiveLayer.Image.GetPixel(2, 0).ToArgb() == Color.Yellow.ToArgb() &&
            mergeUiProject.ActiveLayer.Image.GetPixel(3, 0).ToArgb() == Color.Green.ToArgb(),
            "The Merge button did not combine selected layers while retaining the unselected layer.");
    }

    using (var deleteProject = new PixelProject("Delete Layer Shortcut", 4, 4))
    using (Form1 deleteForm = CreateTestForm())
    {
        PixelLayer firstLayer = deleteProject.ActiveLayer;
        firstLayer.Image.SetPixel(0, 0, Color.Red);
        deleteProject.AddLayer();
        PixelLayer topLayer = deleteProject.ActiveLayer;
        topLayer.Image.SetPixel(0, 0, Color.Blue);
        deleteProject.RenameLayer("Top");
        deleteForm.StartPosition = FormStartPosition.Manual;
        deleteForm.Bounds = new Rectangle(100, 100, 900, 600);
        deleteForm.Show();
        typeof(Form1).GetMethod("ShowProject",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(deleteForm, [deleteProject]);
        Application.DoEvents();
        Control canvas = ControlsWithin(deleteForm).Single(control => control.GetType().Name == "EditorCanvas");
        Type canvasType = canvas.GetType();
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        canvasType.GetProperty("IsSelect", flags)!.SetValue(canvas, true);
        var deleteKeyDown = typeof(Form1).GetMethod("OnKeyDown", flags)!;
        var deleteWithoutSelectionKey = new KeyEventArgs(Keys.Delete);
        deleteKeyDown.Invoke(deleteForm, [deleteWithoutSelectionKey]);
        Check(!deleteWithoutSelectionKey.SuppressKeyPress && deleteProject.Layers.Count == 2 &&
            deleteProject.ActiveLayer == topLayer,
            "Delete with the Selection tool removed a layer when no pixel region was selected.");
        canvasType.GetMethod("SetSelection", flags)!.Invoke(canvas, [new Rectangle(0, 0, 1, 1)]);
        var deleteKey = new KeyEventArgs(Keys.Delete);
        deleteKeyDown.Invoke(deleteForm, [deleteKey]);
        Check(deleteKey.SuppressKeyPress && deleteProject.Layers.Count == 2 &&
            deleteProject.ActiveLayer == topLayer && topLayer.Image.GetPixel(0, 0).A == 0 &&
            canvasType.GetProperty("Selection", flags)!.GetValue(canvas) is Rectangle deletedArea &&
            deletedArea == new Rectangle(0, 0, 1, 1),
            "Delete with the Selection tool did not remove only the selected pixels.");
        canvasType.GetProperty("IsSelect", flags)!.SetValue(canvas, false);
        canvasType.GetProperty("IsMove", flags)!.SetValue(canvas, true);
        var deleteLayerKey = new KeyEventArgs(Keys.Delete);
        deleteKeyDown.Invoke(deleteForm, [deleteLayerKey]);
        Check(deleteLayerKey.SuppressKeyPress && deleteProject.Layers.Count == 1 &&
            deleteProject.ActiveLayer == firstLayer && !deleteProject.Layers.Contains(topLayer),
            "Delete with the Move tool did not remove the selected layer despite an active pixel selection.");
        canvasType.GetProperty("IsMove", flags)!.SetValue(canvas, false);
        canvasType.GetProperty("IsPencil", flags)!.SetValue(canvas, true);
        var deleteLastLayerKey = new KeyEventArgs(Keys.Delete);
        deleteKeyDown.Invoke(deleteForm, [deleteLastLayerKey]);
        Check(deleteLastLayerKey.SuppressKeyPress && deleteProject.Layers.Count == 1 &&
            deleteProject.ActiveLayer != firstLayer && deleteProject.ActiveLayer.Name == "Layer 1" &&
            deleteProject.Image.GetPixel(0, 0).A == 0,
            "Delete on the final layer did not immediately create a blank Layer 1.");
        deleteProject.Undo();
        Check(deleteProject.ActiveLayer == firstLayer && deleteProject.Image.GetPixel(0, 0).ToArgb() == Color.Red.ToArgb(),
            "Undo did not restore the layer deleted by the keyboard shortcut.");
        deleteProject.Redo();
        Check(deleteProject.ActiveLayer.Name == "Layer 1",
            "Redo did not restore the replacement Layer 1 from the keyboard shortcut.");
    }

    using (var multiDeleteProject = new PixelProject("Delete Multiple Layers", 4, 4))
    using (Form1 multiDeleteForm = CreateTestForm())
    {
        PixelLayer firstLayer = multiDeleteProject.ActiveLayer;
        firstLayer.Image.SetPixel(0, 0, Color.Red);
        multiDeleteProject.AddLayer();
        PixelLayer remainingLayer = multiDeleteProject.ActiveLayer;
        remainingLayer.Image.SetPixel(1, 0, Color.Green);
        multiDeleteProject.AddLayer();
        PixelLayer topLayer = multiDeleteProject.ActiveLayer;
        topLayer.Image.SetPixel(2, 0, Color.Blue);
        multiDeleteForm.StartPosition = FormStartPosition.Manual;
        multiDeleteForm.Bounds = new Rectangle(100, 100, 900, 600);
        multiDeleteForm.Show();
        typeof(Form1).GetMethod("ShowProject",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(multiDeleteForm, [multiDeleteProject]);
        Application.DoEvents();
        Control canvas = ControlsWithin(multiDeleteForm).Single(control =>
            control.GetType().Name == "EditorCanvas");
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        canvas.GetType().GetMethod("SetSelectedLayers", flags)!
            .Invoke(canvas, [new[] { firstLayer, topLayer }]);
        Button deleteSelected = ControlsWithin(multiDeleteForm).OfType<Button>()
            .Single(button => button.AccessibleName == "Delete layer");
        using (var confirmDelete = new System.Windows.Forms.Timer { Interval = 25 })
        {
            confirmDelete.Tick += (_, _) =>
            {
                IntPtr dialog = FindWindow(null, "Delete Layer");
                if (dialog == IntPtr.Zero) return;
                PostMessage(dialog, 0x0111, (IntPtr)6, IntPtr.Zero);
                confirmDelete.Stop();
            };
            confirmDelete.Start();
            deleteSelected.PerformClick();
            confirmDelete.Stop();
        }
        Check(multiDeleteProject.Layers.SequenceEqual([remainingLayer]) &&
            multiDeleteProject.ActiveLayer == remainingLayer &&
            remainingLayer.Image.GetPixel(1, 0).ToArgb() == Color.Green.ToArgb(),
            "The Layers panel Delete button did not delete all selected layers.");
    }

    using (Form1 tabForm = CreateTestForm())
    {
        var tabFormFlags = System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic;
        var openProjects = (List<PixelProject>)typeof(Form1).GetField("projects", tabFormFlags)!
            .GetValue(tabForm)!;
        var firstProject = new PixelProject("First canvas", 4, 4);
        var secondProject = new PixelProject("Second canvas", 4, 4);
        firstProject.ActiveLayer.Image.SetPixel(0, 0, Color.Red);
        secondProject.ActiveLayer.Image.SetPixel(1, 0, Color.Blue);
        openProjects.AddRange([firstProject, secondProject]);
        tabForm.Show();
        typeof(Form1).GetMethod("ShowProject", tabFormFlags)!.Invoke(tabForm, [firstProject]);
        Application.DoEvents();

        var tabs = (FlowLayoutPanel)ControlsWithin(tabForm).Single(control =>
            control.AccessibleName == "Open project tabs");
        Button FindProjectTabButton(string accessibleName) =>
            ControlsWithin(tabForm).OfType<Button>().Single(button =>
                button.AccessibleName == accessibleName);
        void CancelUnsavedClose(string closeButtonName)
        {
            using var cancelPrompt = new System.Windows.Forms.Timer { Interval = 25 };
            cancelPrompt.Tick += (_, _) =>
            {
                IntPtr unsavedPrompt = FindWindow(null, "Unsaved Project");
                if (unsavedPrompt != IntPtr.Zero)
                    PostMessage(unsavedPrompt, 0x0111, (IntPtr)2, IntPtr.Zero);
            };
            cancelPrompt.Start();
            FindProjectTabButton(closeButtonName).PerformClick();
            cancelPrompt.Stop();
        }
        Check(ControlsWithin(tabs).OfType<Button>().Count() == 4 &&
            ControlsWithin(tabs).OfType<Button>().Any(button =>
                button.AccessibleName == "Project tab: First canvas" &&
                button.AccessibleDescription == "Active project tab") &&
            ControlsWithin(tabs).OfType<Button>().Any(button =>
                button.AccessibleName == "Project tab: Second canvas") &&
            ControlsWithin(tabs).OfType<Button>().Any(button =>
                button.AccessibleName == "Close project tab: First canvas") &&
            ControlsWithin(tabs).OfType<Button>().Any(button =>
                button.AccessibleName == "Close project tab: Second canvas"),
            "The editor did not show a project tab and close button for every open project.");
        Button firstCloseButton = FindProjectTabButton("Close project tab: First canvas");
        Check(firstCloseButton.Image is Bitmap closeIcon &&
            closeIcon.Size == new Size(20, 20) &&
            closeIcon.GetPixel(10, 10).A > 0 &&
            closeIcon.GetPixel(10, 10).R > 200 &&
            firstCloseButton.Parent is Panel closeButtonTab &&
            closeButtonTab.ClientRectangle.Contains(firstCloseButton.Bounds) &&
            firstCloseButton.BackColor == closeButtonTab.BackColor &&
            firstCloseButton.FlatAppearance.BorderSize == 0,
            "The project-tab close icon was not shown as a 20x20 icon inside the tab.");
        FindProjectTabButton("Project tab: Second canvas").PerformClick();
        Application.DoEvents();
        Control activeCanvas = ControlsWithin(tabForm).Single(control =>
            control.GetType().Name == "EditorCanvas");
        Check(activeCanvas.GetType().GetField("Project", tabFormFlags)!.GetValue(activeCanvas) ==
            secondProject && secondProject.ActiveLayer.Image.GetPixel(1, 0).ToArgb() == Color.Blue.ToArgb(),
            "Selecting a project tab did not switch to that project's canvas.");
        FindProjectTabButton("Project tab: First canvas").PerformClick();
        Application.DoEvents();
        activeCanvas = ControlsWithin(tabForm).Single(control =>
            control.GetType().Name == "EditorCanvas");
        Check(activeCanvas.GetType().GetField("Project", tabFormFlags)!.GetValue(activeCanvas) ==
            firstProject && firstProject.ActiveLayer.Image.GetPixel(0, 0).ToArgb() == Color.Red.ToArgb(),
            "Switching back to a project tab did not preserve its canvas contents.");
        firstProject.RenameLayer("Transferred layer");
        firstProject.SetLayerOpacity(128);
        firstProject.SetLayerLocked(true);
        firstProject.MarkSaved("first-tab.zbit");
        var copyLayerShortcut = new KeyEventArgs(Keys.Control | Keys.C);
        typeof(Form1).GetMethod("OnKeyDown", tabFormFlags)!.Invoke(tabForm, [copyLayerShortcut]);
        Check(copyLayerShortcut.SuppressKeyPress, "Ctrl+C did not copy the active layer.");
        FindProjectTabButton("Project tab: Second canvas").PerformClick();
        Application.DoEvents();
        var pasteLayerShortcut = new KeyEventArgs(Keys.Control | Keys.V);
        typeof(Form1).GetMethod("OnKeyDown", tabFormFlags)!.Invoke(tabForm, [pasteLayerShortcut]);
        Check(pasteLayerShortcut.SuppressKeyPress && secondProject.Layers.Count == 2 &&
            secondProject.ActiveLayer.Name == "Transferred layer" &&
            secondProject.ActiveLayer.Image.GetPixel(0, 0).ToArgb() == Color.Red.ToArgb() &&
            secondProject.ActiveLayer.Opacity == 128 && secondProject.ActiveLayer.Locked,
            "Ctrl+V did not paste the copied layer and its properties into the active project.");

        FindProjectTabButton("Close project tab: First canvas").PerformClick();
        Application.DoEvents();
        Check(!openProjects.Contains(firstProject) && openProjects.Contains(secondProject) &&
            ControlsWithin(tabForm).OfType<Button>().Any(button =>
                button.AccessibleName == "Close project tab: Second canvas"),
            "The close button did not close the selected project tab.");
        CancelUnsavedClose("Close project tab: Second canvas");
        Check(openProjects.Contains(secondProject),
            "Cancelling the unsaved-project prompt closed the project tab.");
        secondProject.MarkSaved("second-tab.zbit");
        FindProjectTabButton("Close project tab: Second canvas").PerformClick();
        Application.DoEvents();
        Check(openProjects.Count == 0 &&
            !ControlsWithin(tabForm).Any(control => control.AccessibleName == "Open project tabs"),
            "Closing the final project tab did not return to the project menu.");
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
            var pixelGridToggle = (CheckBox)ControlsWithin(editor).Single(control =>
                control.AccessibleName == "Pixel grid overlay");
            Check(pixelGridToggle.Checked,
                "The pixel grid checkbox was not enabled by default on the top toolbar.");
            var editorCanvas = ControlsWithin(editor).Single(control =>
                control.GetType().Name == "EditorCanvas");
            var editorCanvasType = editorCanvas.GetType();
            var pixelGridShortcut = new KeyEventArgs(Keys.Control | Keys.H);
            typeof(Form1).GetMethod("OnKeyDown",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(editor, [pixelGridShortcut]);
            Check(pixelGridShortcut.SuppressKeyPress && !pixelGridToggle.Checked &&
                !(bool)editorCanvasType.GetProperty("ShowPixelGrid",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .GetValue(editorCanvas)!,
                "Ctrl+H did not turn the pixel grid off.");
            typeof(Form1).GetMethod("OnKeyDown",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(editor, [new KeyEventArgs(Keys.Control | Keys.H)]);
            Check(pixelGridToggle.Checked &&
                (bool)editorCanvasType.GetProperty("ShowPixelGrid",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .GetValue(editorCanvas)!,
                "Ctrl+H did not turn the pixel grid back on.");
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
            var frameCard = (Button)frameStrip.Controls[0];
            Check(toolbarButton.Bottom <= toolbar.ClientSize.Height && frameCard.Bottom <= frameStrip.ClientSize.Height,
                "The minimum-size window clips the toolbar or animation frames.");
            Check(frameCard.Image is Image frameThumbnail &&
                frameThumbnail.Height + frameCard.Padding.Vertical + frameCard.FlatAppearance.BorderSize * 2 <=
                frameCard.Height - 2,
                "The frame thumbnail extends beyond its card's inner rectangle.");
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
    using (var onionProject = new PixelProject("Onion skin opaque canvas", 4, 4))
    using (Form1 onionForm = CreateTestForm())
    {
        using (Graphics graphics = Graphics.FromImage(onionProject.ActiveLayer.Image))
            graphics.Clear(Color.White);
        onionProject.AddFrame();
        onionProject.Frames[0].ActiveLayer.Image.SetPixel(2, 2, Color.Red);
        onionProject.SelectFrame(1);
        onionForm.StartPosition = FormStartPosition.Manual;
        onionForm.Bounds = new Rectangle(100, 100, 900, 600);
        onionForm.Show();
        typeof(Form1).GetMethod("ShowProject",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(onionForm, [onionProject]);
        Application.DoEvents();

        CheckBox onionToggle = (CheckBox)ControlsWithin(onionForm).Single(control =>
            control.AccessibleName == "Enable onion skin");
        var onionOpacityControl = (Button)ControlsWithin(onionForm).Single(control =>
            control.AccessibleName == "Onion skin opacity control");
        Check(onionOpacityControl.Text == "Opacity: 38%" &&
            onionOpacityControl.Cursor == Cursors.SizeWE,
            "The opacity control did not show its current percentage with a horizontal-adjustment cursor.");
        onionToggle.Checked = true;
        onionOpacityControl.PerformClick();
        Application.DoEvents();
        Form onionOpacityPopup = Application.OpenForms.Cast<Form>().Single(form =>
            form.AccessibleName == "Onion skin opacity slider popup");
        var onionOpacity = (TrackBar)ControlsWithin(onionOpacityPopup).Single(control =>
            control.AccessibleName == "Onion skin opacity percentage");
        Check(onionOpacity.Orientation == Orientation.Vertical && onionOpacity.Minimum == 0 &&
            onionOpacity.Maximum == 100 && onionOpacity.Value == 38,
            "Opening the opacity control did not show the vertical percentage slider.");
        onionOpacity.Value = 50;
        Check(onionOpacityControl.Text == "Opacity: 50%",
            "Changing the onion opacity slider did not update the toolbar percentage.");
        Application.DoEvents();

        Control onionCanvas = ControlsWithin(onionForm).Single(control =>
            control.GetType().Name == "EditorCanvas");
        Check((byte)onionCanvas.GetType().GetProperty("OnionSkinOpacity",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .GetValue(onionCanvas)! == 128,
            "The percentage slider did not set the expected onion opacity.");
        var opacityMouseDown = typeof(Control).GetMethod("OnMouseDown",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var opacityMouseMove = typeof(Control).GetMethod("OnMouseMove",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var opacityMouseUp = typeof(Control).GetMethod("OnMouseUp",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        opacityMouseDown.Invoke(onionOpacityControl,
            [new MouseEventArgs(MouseButtons.Left, 1, 10, 10, 0)]);
        opacityMouseMove.Invoke(onionOpacityControl,
            [new MouseEventArgs(MouseButtons.Left, 0, 22, 10, 0)]);
        opacityMouseUp.Invoke(onionOpacityControl,
            [new MouseEventArgs(MouseButtons.Left, 1, 22, 10, 0)]);
        Check(onionOpacity.Value == 62 && onionOpacityControl.Text == "Opacity: 62%",
            "Dragging horizontally on the opacity text did not adjust the percentage.");
        onionOpacityPopup.Hide();
        onionCanvas.Invalidate();
        Application.DoEvents();
        using var renderedCanvas = new Bitmap(onionCanvas.Width, onionCanvas.Height);
        onionCanvas.DrawToBitmap(renderedCanvas,
            new Rectangle(Point.Empty, renderedCanvas.Size));
        RectangleF canvasBounds = (RectangleF)onionCanvas.GetType().GetMethod("CanvasBounds",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(onionCanvas, null)!;
        int sampleX = (int)(canvasBounds.Left + 2.5f * canvasBounds.Width / onionProject.Width);
        int sampleY = (int)(canvasBounds.Top + 2.5f * canvasBounds.Height / onionProject.Height);
        Color onionPixel = renderedCanvas.GetPixel(sampleX, sampleY);
        Check(onionPixel.R > onionPixel.G && onionPixel.R > onionPixel.B,
            "The previous-frame onion skin is hidden by the opaque active canvas.");
    }
    using (var durationProject = new PixelProject("Per-frame duration", 8, 8))
    using (Form1 durationForm = CreateTestForm())
    {
        Color thumbnailColor = Color.FromArgb(255, 20, 90, 160);
        using (Graphics graphics = Graphics.FromImage(durationProject.ActiveLayer.Image))
            graphics.Clear(thumbnailColor);
        durationProject.AddFrame();
        PixelFrame secondFrame = durationProject.ActiveFrame;
        durationProject.SelectFrame(0);
        durationForm.StartPosition = FormStartPosition.Manual;
        durationForm.Bounds = new Rectangle(100, 100, 900, 600);
        durationForm.Show();
        typeof(Form1).GetMethod("ShowProject",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(durationForm, [durationProject]);
        Application.DoEvents();

        var frameDuration = (NumericUpDown)ControlsWithin(durationForm).Single(control =>
            control.AccessibleName == "Frame duration in milliseconds");
        var frameStrip = (FlowLayoutPanel)ControlsWithin(durationForm).Single(control =>
            control.AccessibleName == "Animation frames");
        Bitmap firstFrameThumbnail = (Bitmap)frameStrip.Controls.OfType<Button>().Single(button =>
            ReferenceEquals(button.Tag, durationProject.Frames[0])).Image!;
        Check(firstFrameThumbnail.GetPixel(0, 0).ToArgb() == thumbnailColor.ToArgb() &&
            firstFrameThumbnail.GetPixel(firstFrameThumbnail.Width - 1, firstFrameThumbnail.Height - 1)
                .ToArgb() == thumbnailColor.ToArgb(),
            "The animation thumbnail left a transparent border around the frame.");
        Check(ControlsWithin(durationForm).OfType<Label>().Any(label => label.Text == "Frame duration (ms)"),
            "The animation duration control is not identified as a per-frame setting.");
        bool AreHorizontalMirrors(Bitmap image, Bitmap mirror)
        {
            if (image.Size != mirror.Size)
                return false;
            for (int y = 0; y < image.Height; y++)
            {
                for (int x = 0; x < image.Width; x++)
                {
                    if (mirror.GetPixel(x, y).A != image.GetPixel(image.Width - 1 - x, y).A)
                        return false;
                }
            }
            return true;
        }
        var earlierFrameButton = (Button)ControlsWithin(durationForm).Single(control =>
            control.AccessibleName == "Move frame earlier");
        var laterFrameButton = (Button)ControlsWithin(durationForm).Single(control =>
            control.AccessibleName == "Move frame later");
        Bitmap earlierFrameImage = earlierFrameButton.Image as Bitmap
            ?? throw new Exception("The timeline Earlier frame icon was not a bitmap.");
        Bitmap laterFrameImage = laterFrameButton.Image as Bitmap
            ?? throw new Exception("The timeline Later frame icon was not a bitmap.");
        Check(earlierFrameButton.Size == new Size(28, 28) && laterFrameButton.Size == new Size(28, 28) &&
            earlierFrameButton.Text == "" && laterFrameButton.Text == "" &&
            earlierFrameImage.Size == new Size(20, 20) && laterFrameImage.Size == earlierFrameImage.Size &&
            AreHorizontalMirrors(earlierFrameImage, laterFrameImage),
            "The Earlier/Later frame buttons do not use matching 20x20 mirrored icons on square buttons.");
        laterFrameButton.PerformClick();
        Check(durationProject.ActiveFrameIndex == 1 && durationProject.ActiveFrame != secondFrame,
            "The Later frame button did not move the selected frame later.");
        earlierFrameButton.PerformClick();
        Check(durationProject.ActiveFrameIndex == 0 && durationProject.ActiveFrame != secondFrame,
            "The Earlier frame button did not move the selected frame earlier.");
        var previousFrameButton = (Button)ControlsWithin(durationForm).Single(control =>
            control.AccessibleName == "Previous frame");
        var nextFrameButton = (Button)ControlsWithin(durationForm).Single(control =>
            control.AccessibleName == "Next frame");
        var addFrameButton = (Button)ControlsWithin(durationForm).Single(control =>
            control.AccessibleName == "Add frame");
        Bitmap addFrameImage = addFrameButton.Image as Bitmap
            ?? throw new Exception("The timeline Add frame icon was not a bitmap.");
        var duplicateFrameButton = (Button)ControlsWithin(durationForm).Single(control =>
            control.AccessibleName == "Duplicate frame");
        var copyFrameButton = (Button)ControlsWithin(durationForm).Single(control =>
            control.AccessibleName == "Copy frame contents");
        var pasteFrameButton = (Button)ControlsWithin(durationForm).Single(control =>
            control.AccessibleName == "Paste frame contents");
        var deleteFrameButton = (Button)ControlsWithin(durationForm).Single(control =>
            control.AccessibleName == "Delete frame");
        var renameFrameButton = (Button)ControlsWithin(durationForm).Single(control =>
            control.AccessibleName == "Rename frame");
        var transportControls = (ScrollableControl)ControlsWithin(durationForm).Single(control =>
            control.AccessibleName == "Animation controls");
        var playbackButton = (Button)ControlsWithin(durationForm).Single(control =>
            control.AccessibleName == "Play animation");
        var timelineIconButtons = new[] { addFrameButton, duplicateFrameButton, copyFrameButton,
            pasteFrameButton, deleteFrameButton, renameFrameButton, earlierFrameButton, laterFrameButton,
            previousFrameButton, playbackButton, nextFrameButton };
        int MaxVisibleIconChannel(Image image)
        {
            var bitmap = (Bitmap)image;
            int maximum = 0;
            for (int y = 0; y < bitmap.Height; y++)
                for (int x = 0; x < bitmap.Width; x++)
                {
                    Color color = bitmap.GetPixel(x, y);
                    if (color.A > 0)
                        maximum = Math.Max(maximum, Math.Max(color.R, Math.Max(color.G, color.B)));
                }
            return maximum;
        }
        using Stream pasteIconStream = typeof(Form1).Assembly.GetManifestResourceStream(
            "Zainypix.Assets.Toolbar.delete-frame.png")
            ?? throw new Exception("The timeline Paste icon resource is missing.");
        using Image originalPasteIcon = Image.FromStream(pasteIconStream);
        Check(!pasteFrameButton.Enabled &&
            MaxVisibleIconChannel(pasteFrameButton.Image!) < MaxVisibleIconChannel(originalPasteIcon),
            "The unavailable Paste button icon was not dimmed.");
        copyFrameButton.PerformClick();
        Check(pasteFrameButton.Enabled &&
            MaxVisibleIconChannel(pasteFrameButton.Image!) == MaxVisibleIconChannel(originalPasteIcon),
            "Enabling the Paste button did not restore its normal icon.");
        Check(timelineIconButtons.All(button => button.Size == new Size(28, 28) &&
                button.Text == "" && button.Image is Bitmap image && image.Size == new Size(20, 20) &&
                button.ImageAlign == ContentAlignment.MiddleCenter && button.Padding == Padding.Empty),
            "Timeline icons are not centered within their buttons.");
        Check(timelineIconButtons.All(button =>
            {
                var image = (Bitmap)button.Image!;
                int minX = image.Width;
                int minY = image.Height;
                int maxX = -1;
                int maxY = -1;
                for (int y = 0; y < image.Height; y++)
                {
                    for (int x = 0; x < image.Width; x++)
                    {
                        if (image.GetPixel(x, y).A <= 16) continue;
                        minX = Math.Min(minX, x);
                        minY = Math.Min(minY, y);
                        maxX = Math.Max(maxX, x);
                        maxY = Math.Max(maxY, y);
                    }
                }
                return maxX >= minX && maxY >= minY &&
                    Math.Abs((minX + maxX) / 2d - (image.Width - 1) / 2d) <= 0.5 &&
                    Math.Abs((minY + maxY) / 2d - (image.Height - 1) / 2d) <= 0.5;
            }),
            "At least one timeline glyph is not visually centered inside its icon canvas.");
        Check(transportControls.Controls.IndexOf(previousFrameButton) <
            transportControls.Controls.IndexOf(playbackButton) &&
            transportControls.Controls.IndexOf(playbackButton) < transportControls.Controls.IndexOf(nextFrameButton),
            "The Play/Pause button is not between the Previous and Next frame buttons.");
        Bitmap previousFrameImage = previousFrameButton.Image as Bitmap
            ?? throw new Exception("The timeline Previous frame icon was not a bitmap.");
        Bitmap nextFrameImage = nextFrameButton.Image as Bitmap
            ?? throw new Exception("The timeline Next frame icon was not a bitmap.");
        Check(previousFrameButton.Size == new Size(28, 28) && nextFrameButton.Size == new Size(28, 28) &&
            previousFrameButton.Text == "" && nextFrameButton.Text == "" &&
            previousFrameImage.Size == new Size(20, 20) && nextFrameImage.Size == previousFrameImage.Size,
            "The timeline frame navigation buttons do not use matching square icon sizes.");
        Check(AreHorizontalMirrors(nextFrameImage, previousFrameImage) &&
            nextFrameImage.GetPixel(10, 10).A > 0,
            "The Previous frame icon is not a horizontal flip of the Next frame icon.");
        nextFrameButton.PerformClick();
        Check(durationProject.ActiveFrame == secondFrame,
            "The Next frame button did not select the next frame.");
        previousFrameButton.PerformClick();
        Check(durationProject.ActiveFrame == durationProject.Frames[0],
            "The Previous frame button did not select the previous frame.");
        Bitmap playButtonImage = playbackButton.Image as Bitmap
            ?? throw new Exception("The timeline Play button icon was not a bitmap.");
        Check(playbackButton.Text == "" && playbackButton.Width == playbackButton.Height &&
            playbackButton.Size == new Size(28, 28) && playButtonImage.Size == new Size(20, 20),
            "The timeline Play button does not match the other transport icon sizes.");
        playbackButton.PerformClick();
        Image pauseButtonImage = playbackButton.Image!;
        Check(playbackButton.AccessibleName == "Pause animation" &&
            pauseButtonImage is Bitmap pauseIconImage && pauseIconImage.Size == new Size(20, 20) &&
            !ReferenceEquals(playButtonImage, pauseButtonImage),
            "Starting playback did not display a Pause icon matching the other transport icons.");
        Button[] otherAnimationButtons = transportControls.Controls.OfType<Button>()
            .Concat(frameStrip.Controls.OfType<Button>())
            .Where(button => !ReferenceEquals(button, playbackButton))
            .ToArray();
        Check(playbackButton.Enabled && otherAnimationButtons.Length > 0 &&
            otherAnimationButtons.All(button => !button.Enabled),
            "Animation panel buttons remained interactive during playback.");
        int playbackFrameChanges = 0;
        EventHandler playbackFrameChanged = (_, _) => playbackFrameChanges++;
        durationProject.Changed += playbackFrameChanged;
        var playbackDuration = System.Diagnostics.Stopwatch.StartNew();
        while (playbackDuration.ElapsedMilliseconds < 350)
        {
            Application.DoEvents();
            Thread.Sleep(10);
        }
        durationProject.Changed -= playbackFrameChanged;
        playbackButton.PerformClick();
        Check(playbackFrameChanges >= 2,
            "Timeline playback did not advance through frames while playing.");
        Check(playbackButton.AccessibleName == "Play animation" &&
            ReferenceEquals(playButtonImage, playbackButton.Image),
            "Pausing playback did not restore the supplied Play icon.");
        Check(playbackButton.Enabled && copyFrameButton.Enabled && pasteFrameButton.Enabled &&
            renameFrameButton.Enabled && frameStrip.Controls.OfType<Button>().All(button => button.Enabled),
            "Pausing playback did not restore the animation panel buttons.");
        Button firstFrameCard = frameStrip.Controls.OfType<Button>().Single(button =>
            ReferenceEquals(button.Tag, durationProject.Frames[0]));
        firstFrameCard.PerformClick();
        frameDuration.Value = 175;
        Check(durationProject.Frames[0].DurationMilliseconds == 175 &&
            secondFrame.DurationMilliseconds == 100,
            "Changing the duration modified more than the active frame.");

        Button secondFrameCard = frameStrip.Controls.OfType<Button>().Single(button =>
            ReferenceEquals(button.Tag, secondFrame));
        secondFrameCard.PerformClick();
        Check(durationProject.ActiveFrame == secondFrame && frameDuration.Value == 100,
            "Selecting another frame did not load that frame's duration.");
        frameDuration.Value = 250;
        Check(durationProject.Frames[0].DurationMilliseconds == 175 &&
            secondFrame.DurationMilliseconds == 250,
            "Setting the second frame duration changed the first frame's duration.");

        firstFrameCard.PerformClick();
        Check(frameDuration.Value == 175 &&
            frameStrip.Controls.OfType<Button>().Single(button =>
                ReferenceEquals(button.Tag, durationProject.Frames[0])).Text.Contains("175 ms") &&
            secondFrameCard.Text.Contains("250 ms"),
            "Frame selection did not restore and display each frame's independent duration.");
        int frameCountBeforeAdd = durationProject.Frames.Count;
        int activeFrameIndexBeforeAdd = durationProject.ActiveFrameIndex;
        addFrameButton.PerformClick();
        Check(durationProject.Frames.Count == frameCountBeforeAdd + 1 &&
            durationProject.ActiveFrameIndex == activeFrameIndexBeforeAdd + 1,
            "The Add frame icon button did not create and select the new frame after the active frame.");
        durationProject.ActiveLayer.Image.SetPixel(0, 0, thumbnailColor);
        PixelFrame sourceFrame = durationProject.ActiveFrame;
        int frameCountBeforeDuplicate = durationProject.Frames.Count;
        int activeFrameIndexBeforeDuplicate = durationProject.ActiveFrameIndex;
        duplicateFrameButton.PerformClick();
        Check(durationProject.Frames.Count == frameCountBeforeDuplicate + 1 &&
            durationProject.ActiveFrameIndex == activeFrameIndexBeforeDuplicate + 1 &&
            durationProject.ActiveFrame != sourceFrame &&
            durationProject.ActiveLayer.Image.GetPixel(0, 0).ToArgb() == thumbnailColor.ToArgb(),
            "The Duplicate frame icon button did not create and select a copy of the active frame.");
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
    if (File.Exists(legacyPalettePath)) File.Delete(legacyPalettePath);
    if (File.Exists(workspacePath)) File.Delete(workspacePath);
    if (File.Exists(keyboardShortcutsPath)) File.Delete(keyboardShortcutsPath);
    if (File.Exists(keyboardShortcutBackupPath)) File.Delete(keyboardShortcutBackupPath);
    if (File.Exists(legacyPath)) File.Delete(legacyPath);
    if (File.Exists(version2Path)) File.Delete(version2Path);
    if (File.Exists(version3Path)) File.Delete(version3Path);
    if (File.Exists(version4Path)) File.Delete(version4Path);
    if (File.Exists(effectsPath)) File.Delete(effectsPath);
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
