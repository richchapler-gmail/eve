using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace maas.Service;

// The eve icon in the notification area while the service runs: pressed, it opens a small window of what the service is doing; right-pressed, a
// menu to open that window or the web interface, check for a newer build now, or stop the service.
public sealed class Tray : ApplicationContext
{
    private readonly NotifyIcon _icon;
    private readonly string? _webInterface;
    private readonly Action _stop;
    private StatusWindow? _window;

    public Tray(string? webInterface, Action stop)
    {
        _webInterface = webInterface;
        _stop = stop;
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open eve", null, (_, _) => ShowWindow());
        if (!string.IsNullOrWhiteSpace(webInterface))
            menu.Items.Add("Open Web Interface", null, (_, _) => OpenWebInterface());
        menu.Items.Add("Check for Updates", null, (_, _) => RunJobs.RunNow());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => Exit());
        _icon = new NotifyIcon { Icon = LoadIcon(), Text = "eve", ContextMenuStrip = menu, Visible = true };
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowWindow(); };
    }

    private static Icon LoadIcon()
    {
        using var stream = typeof(Tray).Assembly.GetManifestResourceStream("eve.ico");
        return stream is null ? SystemIcons.Application : new Icon(stream, SystemInformation.SmallIconSize);
    }

    private void ShowWindow()
    {
        if (_window is { IsDisposed: false })
        {
            _window.Activate();
            return;
        }
        _window = new StatusWindow(_webInterface is { Length: > 0 } ? OpenWebInterface : null);
        _window.Show();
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

// What the service is doing, read every two seconds while open: the build installed, what main offers, and how each job last went.
public sealed class StatusWindow : Form
{
    private readonly Label _builds = new() { AutoSize = true, Font = new Font("Segoe UI", 10f) };
    private readonly Label _jobs = new() { AutoSize = true, Font = new Font("Segoe UI", 9.5f) };
    private readonly System.Windows.Forms.Timer _refresh = new() { Interval = 2000 };

    public StatusWindow(Action? openWebInterface)
    {
        Text = "eve";
        Width = 460;
        Height = 300;
        StartPosition = FormStartPosition.Manual;
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
        Location = new Point(area.Right - Width - 12, area.Bottom - Height - 12);
        FormBorderStyle = FormBorderStyle.FixedToolWindow;
        BackColor = Color.White;
        using (var stream = typeof(Tray).Assembly.GetManifestResourceStream("eve.ico"))
            if (stream is not null)
                Icon = new Icon(stream);

        var layout = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, Padding = new Padding(14), WrapContents = false, AutoScroll = true };
        layout.Controls.Add(new Label { Text = "eve", AutoSize = true, Font = new Font("Segoe Script", 16f) });
        layout.Controls.Add(_builds);
        layout.Controls.Add(_jobs);
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, Margin = new Padding(0, 10, 0, 0) };
        if (openWebInterface is not null)
            buttons.Controls.Add(MakeButton("Open Web Interface", openWebInterface));
        buttons.Controls.Add(MakeButton("Check for Updates", RunJobs.RunNow));
        layout.Controls.Add(buttons);
        Controls.Add(layout);

        _refresh.Tick += (_, _) => Draw();
        _refresh.Start();
        Draw();
    }

    private static Button MakeButton(string text, Action press)
    {
        var button = new Button { Text = text, AutoSize = true, FlatStyle = FlatStyle.System };
        button.Click += (_, _) => press();
        return button;
    }

    private void Draw()
    {
        _builds.Text = $"Installed: Build {ServiceState.Installed}\nAvailable: {ServiceState.Available}";
        var jobs = ServiceState.Jobs();
        _jobs.Text = (ServiceState.LastPass is { } last ? $"Last pass {last:h:mm tt}\n" : "No pass yet\n")
            + string.Join("\n", jobs.Select(job => job.Succeeded ? $"{job.Name}: done" : $"{job.Name}: failed, {job.Detail}"));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _refresh.Stop();
            _refresh.Dispose();
        }
        base.Dispose(disposing);
    }
}
