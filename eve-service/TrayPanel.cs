using System.Drawing;
using System.Windows.Forms;

namespace maas.Service;

// The panel the tray icon opens, laid out as OneDrive's: eve and the gear, the status, what eve needs, What's New, and three ways out.
// It sits above the notification area and hides when focus leaves it. eve-documentation/DECISIONS.md#decision-the-tray-opens-a-panel-laid-out-as-onedrives
public sealed class TrayPanel : Form
{
    public sealed record Actions(Action OpenDesktopApp, Action OpenWebApp, Action OpenLogs, Action CheckForUpdates, Action CopyError, Action SignIn, Action Quit);

    private static readonly Color Background = Color.FromArgb(32, 32, 32);
    private static readonly Color Surface = Color.FromArgb(44, 44, 44);
    private static readonly Color Foreground = Color.FromArgb(240, 240, 240);
    private static readonly Color Muted = Color.FromArgb(170, 170, 170);
    private static readonly Color Current = Color.FromArgb(108, 203, 95);
    private static readonly Color Failing = Color.FromArgb(255, 153, 164);
    private static readonly TimeSpan ReleasesKept = TimeSpan.FromMinutes(10);

    private readonly Actions _actions;
    private readonly string? _repository;
    private readonly Label _status = new() { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Panel _need = new() { Dock = DockStyle.Top, Height = 44, BackColor = Surface, Padding = new Padding(12, 6, 12, 6), Visible = false };
    private readonly Label _needText = new() { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Button _needButton = new() { Dock = DockStyle.Right, Width = 96 };
    private readonly FlowLayoutPanel _releases = new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(12, 6, 0, 6) };
    private readonly ContextMenuStrip _gear = new();
    private readonly ToolStripMenuItem _copyError;
    private readonly ToolStripMenuItem _signIn;
    private static readonly Font Small = new("Segoe UI", 8.5f);
    private DateTimeOffset _releasesRead = DateTimeOffset.MinValue;
    private bool _gearOpen;

    // When focus last left the panel, so the press on the tray icon that took the focus closes it rather than opening it again.
    public DateTimeOffset Hidden { get; private set; } = DateTimeOffset.MinValue;

    public TrayPanel(Actions actions, string? repository)
    {
        _actions = actions;
        _repository = repository;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        Size = new Size(360, 540);
        BackColor = Background;
        ForeColor = Foreground;
        Font = new Font("Segoe UI", 10f);

        _gear.Items.Add("Settings", null, (_, _) => Run(_actions.OpenDesktopApp));
        _gear.Items.Add("Check for Updates", null, (_, _) => Run(_actions.CheckForUpdates));
        _copyError = new ToolStripMenuItem(PanelContent.CopyErrorButton, null, (_, _) => Run(_actions.CopyError));
        _signIn = new ToolStripMenuItem(PanelContent.SignInButton, null, (_, _) => Run(_actions.SignIn));
        _gear.Items.Add(_copyError);
        _gear.Items.Add(_signIn);
        _gear.Items.Add(new ToolStripSeparator());
        _gear.Items.Add("Quit eve", null, (_, _) => Run(_actions.Quit));

        var header = new Panel { Dock = DockStyle.Top, Height = 48, Padding = new Padding(12, 6, 6, 0) };
        header.Controls.Add(new Label { Text = "eve", Font = new Font("Segoe Script", 16f), AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft });
        var gear = FlatButton("\u2699", (_, _) => { });
        gear.Dock = DockStyle.Right;
        gear.Width = 40;
        gear.Font = new Font("Segoe UI Symbol", 14f);
        // The gear's menu is a window of its own, so opening it must not count as focus leaving the panel.
        gear.Click += (_, _) => { _gearOpen = true; _gear.Show(gear, new Point(gear.Width - _gear.PreferredSize.Width, gear.Height)); };
        _gear.Closed += (_, _) => _gearOpen = false;
        header.Controls.Add(gear);

        var statusRow = new Panel { Dock = DockStyle.Top, Height = 28, Padding = new Padding(12, 0, 12, 0) };
        statusRow.Controls.Add(_status);

        _needButton.FlatStyle = FlatStyle.Flat;
        _needButton.Click += (_, _) => Run(_needButton.Text == PanelContent.SignInButton ? _actions.SignIn : _actions.CopyError);
        _need.Controls.Add(_needText);
        _need.Controls.Add(_needButton);

        var footer = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 64, ColumnCount = 3, BackColor = Surface };
        for (int column = 0; column < 3; column++)
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 3));
        footer.Controls.Add(Footer("Open Desktop App", _actions.OpenDesktopApp), 0, 0);
        footer.Controls.Add(Footer("Open Web App", _actions.OpenWebApp), 1, 0);
        footer.Controls.Add(Footer("Logs", _actions.OpenLogs), 2, 0);

        // Docked last to first, so the list fills what the header, status, need and footer leave.
        Controls.Add(_releases);
        Controls.Add(_need);
        Controls.Add(statusRow);
        Controls.Add(header);
        Controls.Add(footer);
        Deactivate += (_, _) => { if (!_gearOpen) { Hide(); Hidden = DateTimeOffset.Now; } };
    }

    // Shown fresh each time: the status and the need as the jobs left them, What's New read again when ten minutes old.
    public async void ShowBesideTray()
    {
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
        Location = new Point(area.Right - Width - 12, area.Bottom - Height - 12);
        var jobs = ServiceState.Jobs();
        bool failing = jobs.Any(job => !job.Succeeded);
        _status.Text = (failing ? "\u25CF " : "\u2714 ") + PanelContent.StatusLine(ServiceState.Installed, ServiceState.Available, ServiceState.Checked);
        _status.ForeColor = failing ? Failing : Current;
        var need = PanelContent.Need(jobs);
        _need.Visible = need is not null;
        _needText.Text = need?.Text ?? string.Empty;
        _needButton.Text = need?.Button ?? string.Empty;
        _copyError.Visible = failing;
        _signIn.Visible = SignIn.IsNeeded(jobs);
        Show();
        Activate();
        if (_repository is null || DateTimeOffset.Now - _releasesRead < ReleasesKept)
            return;
        var releases = PanelContent.Releases(await GitHubMain.RecentCommitsAsync(_repository, CancellationToken.None));
        if (releases.Count == 0)
            return;
        _releasesRead = DateTimeOffset.Now;
        DrawReleases(releases);
    }

    private void DrawReleases(IReadOnlyList<PanelRelease> releases)
    {
        _releases.SuspendLayout();
        _releases.Controls.Clear();
        int width = _releases.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 12;
        foreach (var release in releases)
        {
            _releases.Controls.Add(new Label { Text = release.Title, AutoSize = false, Width = width, Height = 40, AutoEllipsis = true, Margin = new Padding(0, 6, 0, 0) });
            _releases.Controls.Add(new Label
            {
                Text = $"Build {release.Build} · {release.When.ToLocalTime().ToString("MMMM d, h:mm tt", System.Globalization.CultureInfo.InvariantCulture)}",
                ForeColor = Muted, Font = Small, AutoSize = false, Width = width, Height = 20, Margin = new Padding(0, 0, 0, 6),
            });
        }
        _releases.ResumeLayout();
    }

    private Button Footer(string text, Action action)
    {
        var button = FlatButton(text, (_, _) => Run(action));
        button.Dock = DockStyle.Fill;
        return button;
    }

    private static Button FlatButton(string text, EventHandler click)
    {
        var button = new Button { Text = text, FlatStyle = FlatStyle.Flat, ForeColor = Foreground, BackColor = Color.Transparent };
        button.FlatAppearance.BorderSize = 0;
        button.Click += click;
        return button;
    }

    // Every action closes the panel first, as OneDrive's does, so what it opens is in front.
    private void Run(Action action)
    {
        Hide();
        action();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _gear.Dispose();
        base.Dispose(disposing);
    }
}
