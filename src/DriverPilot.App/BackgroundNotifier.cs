using System.Diagnostics;
using System.Drawing;
using System.Windows;
using DriverPilot.Core.Scheduling;
using DriverPilot.Core.Util;
using Forms = System.Windows.Forms;

namespace DriverPilot.App;

/// <summary>
/// Runs the weekly background check without a main window and, if needed, shows a tray balloon.
/// Clicking the balloon (or the tray icon) opens DriverPilot on the relevant page.
/// </summary>
public static class BackgroundNotifier
{
    public static async Task RunAsync(Application app)
    {
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        BackgroundCheckResult result;
        try
        {
            result = await BackgroundCheck.RunAsync();
        }
        catch (Exception ex)
        {
            Log.Error("Arka plan kontrolü başarısız", ex);
            app.Shutdown();
            return;
        }

        if (!result.ShouldNotify)
        {
            app.Shutdown();
            return;
        }

        var page = result.ImportantUpdates > 0 ? "drivers" : "cleanup";
        var icon = new Forms.NotifyIcon
        {
            Icon = LoadIcon(),
            Text = "DriverPilot",
            Visible = true,
        };
        void Open()
        {
            try
            {
                if (Environment.ProcessPath is { } exe)
                    Process.Start(new ProcessStartInfo(exe, $"--page {page}") { UseShellExecute = true });
            }
            finally { Close(); }
        }
        var closed = false;
        void Close()
        {
            if (closed) return;
            closed = true;
            icon.Visible = false;
            icon.Dispose();
            app.Shutdown();
        }
        icon.BalloonTipClicked += (_, _) => Open();
        icon.Click += (_, _) => Open();
        icon.BalloonTipClosed += (_, _) => Close();
        icon.ShowBalloonTip(15000, "DriverPilot", result.Message + " Görmek için tıklayın.",
            result.CriticalUpdates > 0 ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);

        // Safety net: never linger in the tray for more than two minutes.
        await Task.Delay(TimeSpan.FromMinutes(2));
        Close();
    }

    private static Icon LoadIcon()
    {
        try
        {
            var stream = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"))?.Stream;
            if (stream is not null) return new Icon(stream);
        }
        catch { /* fall back */ }
        return SystemIcons.Information;
    }
}
