using Velopack;

namespace Zainypix;

static class Program
{
    /// <summary>
    ///  The main entry point for the application.
    /// </summary>
    [STAThread]
    static void Main()
    {
        VelopackApp.Build().Run();
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.SetColorMode(SystemColorMode.Dark);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        using (var splash = new StartupSplashForm())
        {
            splash.ShowDialog();
            if (!splash.StartupCompleted)
                return;
        }

        Application.Run(new Form1());
    }    
}