using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace maas.Service;

// The eve icon in the notification area while the service runs: pressed with either button, it opens the panel, laid out as OneDrive's, that holds
// everything the right-click menu once did. decision-the-tray-opens-a-panel-laid-out-as-onedrives
public sealed class Tray : ApplicationContext
{
    private const string NoSignIn = "Not saved: eve's sign-in is not set on this device";
    private readonly NotifyIcon _icon;
    private readonly string? _webInterface;
    private readonly Action _stop;
    private readonly SignIn? _signIn;
    private readonly TrayPanel _panel;

    public Tray(string? webInterface, string? repository, SignIn? signIn, ReadApprovals? approvals, Action stop)
    {
        _webInterface = webInterface;
        _signIn = signIn;
        _stop = stop;
        _panel = new TrayPanel(new TrayPanel.Actions(OpenWebInterface, RunJobs.RunNow, CopyError, async () => await SignInAsync(), Exit,
            () => approvals?.RunAsync(CancellationToken.None) ?? Task.CompletedTask,
            (shown, yes) => approvals?.AnswerAsync(shown, yes, CancellationToken.None) ?? Task.FromResult<string?>(NoSignIn),
            shown => approvals?.SendAsync(shown, true, CancellationToken.None) ?? Task.FromResult<string?>(NoSignIn)), repository);
        _icon = new NotifyIcon { Icon = LoadIcon(), Text = "eve", Visible = true };
        _icon.MouseClick += (_, _) => { if (_panel.Visible) _panel.Hide(); else if (DateTimeOffset.Now - _panel.Hidden > TimeSpan.FromMilliseconds(400)) _panel.ShowBesideTray(); };
        // Hovered, the icon says the build and whether it is current, read as the pointer arrives rather than on a timer.
        _icon.MouseMove += (_, _) => _icon.Text = HoverText();
    }

    public static string HoverText() => ServiceState.Status(ServiceState.Installed, ServiceState.Available);

    // True once the errors are on the clipboard, so the button says so.
    private static bool CopyError()
    {
        string errors = string.Join(Environment.NewLine, ServiceState.Jobs().Where(job => !job.Succeeded).Select(job => $"{job.Name} failed: {job.Detail}"));
        if (errors.Length > 0)
            Clipboard.SetText(errors);
        return errors.Length > 0;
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

    // eve's application is the web interface; this panel is all of her that lives on the device.
    private void OpenWebInterface()
    {
        if (!string.IsNullOrWhiteSpace(_webInterface))
            Process.Start(new ProcessStartInfo(_webInterface.TrimEnd('/') + "/") { UseShellExecute = true });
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
