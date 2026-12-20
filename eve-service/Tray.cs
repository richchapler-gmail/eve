using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace maas.Service;

// The eve icon in the notification area while the service runs: pressed, it opens the desktop app; right-pressed, a menu to open the desktop
// app or the web app, check for a newer build now, sign in, or stop the service.
public sealed class Tray : ApplicationContext
{
    private readonly NotifyIcon _icon;
    private readonly string? _webInterface;
    private readonly string? _desktopApp;
    private readonly Action _stop;
    private readonly SignIn? _signIn;

    public Tray(string? webInterface, string? desktopApp, SignIn? signIn, Action stop)
    {
        _webInterface = webInterface;
        _desktopApp = desktopApp;
        _signIn = signIn;
        _stop = stop;
        var menu = new ContextMenuStrip();
        if (!string.IsNullOrWhiteSpace(desktopApp))
            menu.Items.Add("Open Desktop App", null, (_, _) => OpenDesktopApp());
        if (!string.IsNullOrWhiteSpace(webInterface))
            menu.Items.Add("Open Web App", null, (_, _) => OpenWebInterface());
        menu.Items.Add("Check for Updates", null, (_, _) => CheckForUpdates());
        var copyError = new ToolStripMenuItem("Copy Error", null, (_, _) => CopyError());
        menu.Items.Add(copyError);
        var signInItem = new ToolStripMenuItem(SignIn.MenuText(needed: false), null, async (_, _) => await SignInAsync()) { Visible = signIn is not null };
        menu.Items.Add(signInItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => Exit());
        // Copy Error shows only when a job has failed, and copies each failure whole, since the hover is cut at 127 characters.
        // Sign In reads Sign In needed while a job failed for want of one.
        menu.Opening += (_, _) =>
        {
            var jobs = ServiceState.Jobs();
            copyError.Visible = jobs.Any(job => !job.Succeeded);
            signInItem.Text = SignIn.MenuText(SignIn.IsNeeded(jobs));
        };
        _icon = new NotifyIcon { Icon = LoadIcon(), Text = "eve", ContextMenuStrip = menu, Visible = true };
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) OpenDesktopApp(); };
        // Hovered, the icon says the build and anything that failed, read as the pointer arrives rather than on a timer.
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

    private void Exit()
    {
        _icon.Visible = false;
        _stop();
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _icon.Dispose();
        base.Dispose(disposing);
    }
}
