using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace maas.Service;

// The eve icon in the notification area while the service runs: pressed, it opens the desktop app; right-pressed, a menu to open the desktop
// app or the web app, check for a newer build now, or stop the service.
public sealed class Tray : ApplicationContext
{
    private readonly NotifyIcon _icon;
    private readonly string? _webInterface;
    private readonly string? _desktopApp;
    private readonly Action _stop;
    private readonly SynchronizationContext _ui;
    private bool _checking;

    public Tray(string? webInterface, string? desktopApp, Action stop)
    {
        _webInterface = webInterface;
        _desktopApp = desktopApp;
        _stop = stop;
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        ServiceState.BuildsSet += OnBuildsSet;
        ServiceState.PassFinished += OnPassFinished;
        var menu = new ContextMenuStrip();
        if (!string.IsNullOrWhiteSpace(desktopApp))
            menu.Items.Add("Open Desktop App", null, (_, _) => OpenDesktopApp());
        if (!string.IsNullOrWhiteSpace(webInterface))
            menu.Items.Add("Open Web App", null, (_, _) => OpenWebInterface());
        menu.Items.Add("Check for Updates", null, (_, _) => CheckForUpdates());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => Exit());
        _icon = new NotifyIcon { Icon = LoadIcon(), Text = "eve", ContextMenuStrip = menu, Visible = true };
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) OpenDesktopApp(); };
        // Hovered, the icon says the build and anything that failed, read as the pointer arrives rather than on a timer.
        _icon.MouseMove += (_, _) => _icon.Text = HoverText();
    }

    // A notification icon's text is cut at 127 characters by Windows, so it is cut here first.
    public static string HoverText()
    {
        string failed = string.Join(", ", ServiceState.Jobs().Where(job => !job.Succeeded).Select(job => job.Name + " failed"));
        string text = $"eve {ServiceState.Installed} | Available: {ServiceState.Available}" + (failed.Length > 0 ? " | " + failed : "");
        return text.Length <= 127 ? text : text[..127];
    }

    private static Icon LoadIcon()
    {
        using var stream = typeof(Tray).Assembly.GetManifestResourceStream("eve.ico");
        return stream is null ? SystemIcons.Application : new Icon(stream, SystemInformation.SmallIconSize);
    }

    // Said in a notification rather than a window: that it is looking, then what it found, once Update has looked or the pass has ended.
    private void CheckForUpdates()
    {
        _checking = true;
        _icon.ShowBalloonTip(3000, "eve", "Checking for updates", ToolTipIcon.None);
        RunJobs.RunNow();
    }

    private void OnBuildsSet()
    {
        if (ServiceState.Available.EndsWith(ServiceState.Installing, StringComparison.Ordinal))
            Answer();
    }

    private void OnPassFinished() => Answer();

    private void Answer()
    {
        if (!_checking)
            return;
        _checking = false;
        string answer = ServiceState.CheckAnswer(ServiceState.Installed, ServiceState.Available, ServiceState.Jobs());
        _ui.Post(_ => _icon.ShowBalloonTip(6000, "eve", answer, ToolTipIcon.Info), null);
    }

    // The desktop app is a packaged app, started by its application id through the shell, which the desktop wrote here when it installed the service.
    private void OpenDesktopApp()
    {
        if (!string.IsNullOrWhiteSpace(_desktopApp))
            Process.Start(new ProcessStartInfo("explorer.exe", @"shell:AppsFolder\" + _desktopApp) { UseShellExecute = true });
    }

    private void OpenWebInterface()
    {
        if (!string.IsNullOrWhiteSpace(_webInterface))
            Process.Start(new ProcessStartInfo(_webInterface) { UseShellExecute = true });
    }

    private void Exit()
    {
        _icon.Visible = false;
        _stop();
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ServiceState.BuildsSet -= OnBuildsSet;
            ServiceState.PassFinished -= OnPassFinished;
            _icon.Dispose();
        }
        base.Dispose(disposing);
    }
}
