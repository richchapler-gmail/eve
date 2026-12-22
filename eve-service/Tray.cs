using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace maas.Service;

// The eve icon in the notification area while the service runs: pressed with either button, it opens the panel, laid out as OneDrive's, that holds
// everything the right-click menu once did. eve-documentation/DECISIONS.md#decision-the-tray-opens-a-panel-laid-out-as-onedrives
public sealed class Tray : ApplicationContext
{
    private readonly NotifyIcon _icon;
    private readonly string? _webInterface;
    private readonly string? _desktopApp;
    private readonly Action _stop;
    private readonly SignIn? _signIn;
    private readonly TrayPanel _panel;

    public Tray(string? webInterface, string? desktopApp, string? repository, SignIn? signIn, Action stop)
    {
        _webInterface = webInterface;
        _desktopApp = desktopApp;
        _signIn = signIn;
        _stop = stop;
        _panel = new TrayPanel(new TrayPanel.Actions(OpenDesktopApp, OpenWebInterface, OpenLogs, CheckForUpdates, CopyError, async () => await SignInAsync(), Exit), repository);
        _icon = new NotifyIcon { Icon = LoadIcon(), Text = "eve", Visible = true };
        _icon.MouseClick += (_, _) => { if (_panel.Visible) _panel.Hide(); else if (DateTimeOffset.Now - _panel.Hidden > TimeSpan.FromMilliseconds(400)) _panel.ShowBesideTray(); };
        // Hovered, the icon says the build and whether it is current, read as the pointer arrives rather than on a timer.
        _icon.MouseMove += (_, _) => _icon.Text = HoverText();
    }

    public static string HoverText() => ServiceState.Status(ServiceState.Installed, ServiceState.Available);

    private static void CopyError()
    {
        string errors = string.Join(Environment.NewLine, ServiceState.Jobs().Where(job => !job.Succeeded).Select(job => $"{job.Name} failed: {job.Detail}"));
        if (errors.Length > 0)
            Clipboard.SetText(errors);
    }

    // Signed in, a pass runs at once; a sign-in that fails says why in a balloon, since nothing else on screen would.
    private async Task SignInAsync()
    {
        if (_signIn is null)
            return;
        string? failure = await _signIn.RunAsync(CancellationToken.None);
        if (failure is null)
            RunJobs.RunNow();
        else
            _icon.ShowBalloonTip(10_000, "Sign In failed", failure.Length <= 255 ? failure : failure[..255], ToolTipIcon.Error);
    }

    private static Icon LoadIcon()
    {
        using var stream = typeof(Tray).Assembly.GetManifestResourceStream("eve.ico");
        return stream is null ? SystemIcons.Application : new Icon(stream, SystemInformation.SmallIconSize);
    }

    // The desktop app shows the look as it runs and what it found, so Check for Updates opens it; the service looks for its own update beside it.
    private void CheckForUpdates()
    {
        OpenDesktopApp();
        RunJobs.RunNow();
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

    private void OpenLogs()
    {
        if (!string.IsNullOrWhiteSpace(_webInterface))
            Process.Start(new ProcessStartInfo(_webInterface.TrimEnd('/') + "/#logs") { UseShellExecute = true });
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
            _icon.Dispose();
            _panel.Dispose();
        }
        base.Dispose(disposing);
    }
}
