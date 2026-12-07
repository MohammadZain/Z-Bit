using System.Drawing.Drawing2D;

namespace Zainypix;

internal sealed class StartupSplashForm : Form
{
    private static readonly string[] StartupTips =
    [
        "Tip: Hold Space and drag, or use the Hand tool, to pan the canvas.",
        "Tip: Use Ctrl+Z to undo and Ctrl+Y to redo.",
        "Tip: Hover over a toolbar button to see its keyboard shortcut.",
        "Tip: Save your work with Ctrl+S."
    ];

    private readonly Bitmap bannerImage;
    private readonly Icon applicationIcon;
    private readonly Font statusFont = new("Segoe UI", 10, FontStyle.Bold);
    private readonly Font tipFont = new("Segoe UI", 8.5f);
    private readonly System.Windows.Forms.Timer startupTimer = new() { Interval = 2600 };
    private readonly System.Windows.Forms.Timer tipTimer = new() { Interval = 1300 };
    private readonly Label statusLabel;
    private readonly Label tipLabel;
    private readonly ThemedProgressBar progressBar;
    private readonly bool isStartupSplash;
    private int tipIndex;

    internal bool StartupCompleted { get; private set; }

    internal StartupSplashForm() : this(true, "Starting ZainyPix...")
    {
    }

    internal StartupSplashForm(string updateStatus) : this(false, updateStatus)
    {
    }

    private StartupSplashForm(bool isStartupSplash, string initialStatus)
    {
        this.isStartupSplash = isStartupSplash;
        using Stream imageStream = typeof(StartupSplashForm).Assembly.GetManifestResourceStream(
            "Zainypix.Assets.ZainyPixSplash.png")
            ?? throw new InvalidOperationException("The ZainyPix startup banner resource could not be loaded.");
        using Image sourceImage = Image.FromStream(imageStream);
        bannerImage = new Bitmap(sourceImage);
        using Stream iconStream = typeof(StartupSplashForm).Assembly.GetManifestResourceStream(
            "Zainypix.Assets.Zainypix.ico")
            ?? throw new InvalidOperationException("The ZainyPix application icon resource could not be loaded.");
        using var sourceIcon = new Icon(iconStream);
        applicationIcon = (Icon)sourceIcon.Clone();

        Text = isStartupSplash ? "ZainyPix" : "Installing Update";
        Icon = applicationIcon;
        ShowIcon = true;
        BackColor = Color.FromArgb(7, 5, 39);
        BackgroundImage = bannerImage;
        BackgroundImageLayout = ImageLayout.Zoom;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        StartPosition = isStartupSplash ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent;
        ClientSize = new Size(960, 480);
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ControlBox = isStartupSplash;

        var statusPanel = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 86,
            BackColor = Color.FromArgb(9, 7, 43)
        };
        statusPanel.Paint += (_, e) =>
        {
            using var accent = new Pen(Color.FromArgb(185, 71, 255), 2);
            e.Graphics.DrawLine(accent, 0, 0, statusPanel.ClientSize.Width, 0);
        };

        statusLabel = new Label
        {
            AccessibleName = "Startup status",
            AutoEllipsis = true,
            Dock = DockStyle.Top,
            ForeColor = Color.White,
            Font = statusFont,
            Height = 24,
            Margin = Padding.Empty,
            Padding = new Padding(24, 0, 24, 0),
            Text = initialStatus,
            TextAlign = ContentAlignment.MiddleLeft
        };
        progressBar = new ThemedProgressBar
        {
            AccessibleName = "Update installation progress",
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Location = new Point(24, 35),
            Size = new Size(ClientSize.Width - 48, 12),
            Visible = !isStartupSplash
        };
        tipLabel = new Label
        {
            AccessibleName = "Startup tip",
            AutoEllipsis = true,
            Dock = DockStyle.Bottom,
            ForeColor = Color.FromArgb(193, 184, 255),
            Font = tipFont,
            Height = 22,
            Margin = Padding.Empty,
            Padding = new Padding(24, 0, 24, 0),
            Text = isStartupSplash ? StartupTips[0] : "ZainyPix will restart when the update is ready.",
            TextAlign = ContentAlignment.MiddleLeft
        };
        statusPanel.SizeChanged += (_, _) =>
            progressBar.Width = Math.Max(0, statusPanel.ClientSize.Width - 48);
        statusPanel.Controls.Add(tipLabel);
        statusPanel.Controls.Add(progressBar);
        statusPanel.Controls.Add(statusLabel);
        Controls.Add(statusPanel);

        startupTimer.Tick += (_, _) =>
        {
            startupTimer.Stop();
            tipTimer.Stop();
            StartupCompleted = true;
            Close();
        };
        tipTimer.Tick += (_, _) =>
        {
            tipIndex = (tipIndex + 1) % StartupTips.Length;
            tipLabel.Text = StartupTips[tipIndex];
        };
        Shown += (_, _) =>
        {
            if (!this.isStartupSplash) return;
            startupTimer.Start();
            tipTimer.Start();
        };
        FormClosed += (_, _) =>
        {
            startupTimer.Stop();
            tipTimer.Stop();
        };
    }

    internal void SetDownloadProgress(int percentage) => progressBar.SetProgress(percentage);

    internal void SetInstallingStatus(string status)
    {
        statusLabel.Text = status;
        progressBar.StartMarquee();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            startupTimer.Dispose();
            tipTimer.Dispose();
        }
        base.Dispose(disposing);
        if (disposing)
        {
            statusFont.Dispose();
            tipFont.Dispose();
            bannerImage.Dispose();
            applicationIcon.Dispose();
        }
    }

    private sealed class ThemedProgressBar : Control
    {
        private readonly System.Windows.Forms.Timer marqueeTimer = new() { Interval = 30 };
        private int progress;
        private int marqueeOffset;
        private bool marquee;

        internal ThemedProgressBar()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer, true);
            AccessibleRole = AccessibleRole.ProgressBar;
            BackColor = Color.FromArgb(9, 7, 43);
            marqueeTimer.Tick += (_, _) =>
            {
                marqueeOffset += 7;
                if (marqueeOffset > ClientSize.Width)
                    marqueeOffset = -Math.Max(24, ClientSize.Width / 4);
                Invalidate();
            };
        }

        internal void SetProgress(int value)
        {
            marquee = false;
            marqueeTimer.Stop();
            progress = Math.Clamp(value, 0, 100);
            Invalidate();
        }

        internal void StartMarquee()
        {
            marquee = true;
            marqueeOffset = 0;
            marqueeTimer.Start();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Rectangle bounds = ClientRectangle;
            if (bounds.Width < 4 || bounds.Height < 4) return;
            using var trackBrush = new SolidBrush(Color.FromArgb(39, 27, 88));
            e.Graphics.FillRectangle(trackBrush, bounds);

            Rectangle inner = Rectangle.Inflate(bounds, -2, -2);
            int fillWidth = marquee
                ? Math.Max(24, inner.Width / 4)
                : (int)Math.Round(inner.Width * progress / 100d);
            Rectangle fill = marquee
                ? new Rectangle(inner.Left + marqueeOffset, inner.Top, fillWidth, inner.Height)
                : new Rectangle(inner.Left, inner.Top, fillWidth, inner.Height);
            fill = Rectangle.Intersect(fill, inner);
            if (fill.Width > 0)
            {
                using var gradient = new LinearGradientBrush(fill,
                    Color.FromArgb(255, 74, 222), Color.FromArgb(57, 191, 255), 0f);
                e.Graphics.FillRectangle(gradient, fill);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) marqueeTimer.Dispose();
            base.Dispose(disposing);
        }
    }
}
