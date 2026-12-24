using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace maas.Service;

// The panel the tray icon opens, laid out as OneDrive's: one row of eve, her build and when it was installed, and the wheel that checks for
// a newer one; tabs for What's New and Errors; and Open, Settings and Quit. It hides when focus leaves it. decision-the-tray-opens-a-panel-laid-out-as-onedrives
public sealed class TrayPanel : Form
{
    public sealed record Actions(Action Open, Action OpenSettings, Action CheckForUpdates, Func<bool> CopyError, Action SignIn, Action Quit);

    private const int Side = 16;
    private const int Tallest = 640;
    private const int TabHeight = 36;
    private const int NameHeight = 38;
    private static readonly TimeSpan ReleasesKept = TimeSpan.FromMinutes(10);

    private readonly Actions _actions;
    private readonly string? _repository;
    private readonly Label _build = Line(string.Empty, PanelStyle.Caption, PanelStyle.Muted);
    private readonly Label _lastUpdated = Line(string.Empty, PanelStyle.Caption, PanelStyle.Muted);
    private readonly PanelButton _check;
    private readonly PanelButton _copyError;
    private readonly PanelButton _signIn;
    private readonly Label _next = Line(string.Empty, PanelStyle.Caption, PanelStyle.Muted);
    private readonly PanelButton _releasesTab;
    private readonly PanelButton _errorsTab;
    private readonly Panel _errors = new() { Dock = DockStyle.Fill, Visible = false, Padding = new Padding(0, 12, 0, 0) };
    private readonly FlowLayoutPanel _errorRows = Rows();
    private readonly FlowLayoutPanel _releases = Rows(12);
    private readonly System.Windows.Forms.Timer _refresh = new() { Interval = 1000 };
    private readonly System.Windows.Forms.Timer _turn = new() { Interval = 30 };
    private readonly ToolTip _hover = new();
    private IReadOnlyList<PanelRelease> _releasesShown = [];
    private (string Title, string Detail, bool Failed)? _newerShown;
    private IReadOnlyList<PanelError> _errorsShown = [];
    private DateTimeOffset _releasesRead = DateTimeOffset.MinValue;
    private DateTimeOffset? _checkPressed;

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
        AutoScaleMode = AutoScaleMode.None;
        Size = new Size(360, Tallest);
        BackColor = PanelStyle.Background;
        ForeColor = PanelStyle.Foreground;
        Font = PanelStyle.Body;

        // One row no taller than eve's name: the build and when it was installed share the name's height, and the wheel ends it.
        _check = new PanelButton(string.Empty, CheckForUpdates, PanelStyle.RefreshIcon) { Dock = DockStyle.Right, Width = NameHeight, AccessibleName = "Check for Updates" };
        var name = new Panel { Dock = DockStyle.Top, Height = NameHeight + 16, Padding = new Padding(Side, 8, Side - 8, 8) };
        var installed = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 0, 0, 0) };
        installed.Controls.Add(AtTop(_lastUpdated, NameHeight / 2));
        installed.Controls.Add(AtTop(_build, NameHeight / 2));
        name.Controls.Add(installed);
        name.Controls.Add(new Label { Text = "eve", Font = PanelStyle.Name, ForeColor = PanelStyle.Foreground, Dock = DockStyle.Left, Width = TextRenderer.MeasureText("eve", PanelStyle.Name).Width, TextAlign = ContentAlignment.MiddleLeft });
        name.Controls.Add(_check);

        _copyError = new PanelButton("Copy Error", () => { if (_actions.CopyError()) _copyError!.Text = "Copied"; }, outlined: true) { Dock = DockStyle.Right, Width = 88 };
        _signIn = new PanelButton("Sign In", () => Run(_actions.SignIn), outlined: true) { Dock = DockStyle.Right, Width = 72 };
        var act = new Panel { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(Side, 6, Side, 6) };
        act.Controls.Add(_next);
        act.Controls.Add(_signIn);
        act.Controls.Add(new Panel { Dock = DockStyle.Right, Width = 8 });
        act.Controls.Add(_copyError);
        _errors.Controls.Add(_errorRows);
        _errors.Controls.Add(act);

        _releasesTab = new PanelButton("What's New", () => ShowTab(errors: false)) { Dock = DockStyle.Left, Width = 92, Font = PanelStyle.Tab, Chosen = true };
        _errorsTab = new PanelButton("Errors", () => ShowTab(errors: true)) { Dock = DockStyle.Left, Width = 92, Font = PanelStyle.Tab, Chosen = false, Visible = false };
        var tabs = new Panel { Dock = DockStyle.Top, Height = TabHeight, Padding = new Padding(Side - 8, 0, Side, 0) };
        tabs.Controls.Add(_errorsTab);
        tabs.Controls.Add(_releasesTab);

        var footer = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 60, ColumnCount = 3, Margin = Padding.Empty };
        for (int column = 0; column < 3; column++)
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 3));
        footer.Controls.Add(Footer("Open", "\uE8A7", _actions.Open), 0, 0);
        footer.Controls.Add(Footer("Settings", "\uE713", _actions.OpenSettings), 1, 0);
        footer.Controls.Add(Footer("Quit", "\uE7E8", _actions.Quit), 2, 0);

        // Docked last to first, so the open tab fills what the rest leaves and scrolls on its own.
        Controls.Add(_releases);
        Controls.Add(_errors);
        Controls.Add(Rule(DockStyle.Top));
        Controls.Add(tabs);
        Controls.Add(Rule(DockStyle.Top));
        Controls.Add(name);
        Controls.Add(Rule(DockStyle.Bottom));
        Controls.Add(footer);

        PanelStyle.DarkScrollBar(_errorRows);
        PanelStyle.DarkScrollBar(_releases);
        _refresh.Tick += (_, _) => ShowState();
        VisibleChanged += (_, _) => { _refresh.Enabled = Visible; _turn.Enabled = Visible && _checkPressed is not null; };
        _turn.Tick += (_, _) => _check.Turned = (_check.Turned + 11) % 360;
        Deactivate += (_, _) => { Hide(); Hidden = DateTimeOffset.Now; };
    }

    // Shown fresh each time, and kept fresh while it is open; What's New is read again when ten minutes old.
    public async void ShowBesideTray()
    {
        _copyError.Text = "Copy Error";
        ShowState();
        ShowTab(errors: _errorsShown.Count > 0);
        Fit();
        Show();
        Activate();
        if (_repository is null || DateTimeOffset.Now - _releasesRead < ReleasesKept)
            return;
        var releases = PanelContent.Releases(await GitHubMain.RecentCommitsAsync(_repository, CancellationToken.None));
        if (releases.Count == 0)
            return;
        _releasesRead = DateTimeOffset.Now;
        ShowReleases(releases);
    }

    // The build, the status and the errors as the jobs last left them; the error rows are drawn again only when they changed, so nothing flickers.
    public void ShowState()
    {
        if (_checkPressed is { } pressed && ServiceState.Checked > pressed)
            _checkPressed = null;
        _build.Text = PanelContent.Build(ServiceState.Installed);
        _lastUpdated.Text = PanelContent.LastUpdated(ServiceState.InstalledAt, DateTimeOffset.Now);
        _turn.Enabled = Visible && _checkPressed is not null;
        if (_checkPressed is null)
            _check.Turned = 0;
        // Set only when it changes, since setting it closes a hover that is open.
        string hover = PanelContent.CheckHover(_checkPressed is not null, ServiceState.Available, ServiceState.Checked);
        if (_hover.GetToolTip(_check) != hover)
            _hover.SetToolTip(_check, hover);
        if (PanelContent.Newer(ServiceState.Available) != _newerShown)
            ShowReleases(_releasesShown);

        var jobs = ServiceState.Jobs();
        var errors = PanelContent.Errors(jobs);
        _signIn.Visible = SignIn.IsNeeded(jobs);
        _next.Text = PanelContent.Next(_signIn.Visible, RunJobs.PassInterval);
        if (errors.SequenceEqual(_errorsShown))
            return;
        _errorsShown = errors;
        Fill(_errorRows, errors.Select(error => (error.Name, error.Reason, PanelStyle.Failing)));
        _errorsTab.Text = PanelContent.Tab("Errors", errors.Count);
        _errorsTab.ForeColor = PanelStyle.Failing;
        _errorsTab.Visible = errors.Count > 0;
        if (errors.Count == 0)
            ShowTab(errors: false);
    }

    // One tab at a time. The panel opens on Errors when there is one, and with none there is no Errors tab.
    public void ShowTab(bool errors)
    {
        _errorsTab.Chosen = errors;
        _releasesTab.Chosen = !errors;
        _errors.Visible = errors;
        _releases.Visible = !errors;
    }

    public void ShowReleases(IReadOnlyList<PanelRelease> releases)
    {
        _releasesShown = releases;
        _newerShown = PanelContent.Newer(ServiceState.Available);
        var lines = releases.Select(release => (release.Title, $"{PanelContent.When(release.When.ToLocalTime(), DateTimeOffset.Now)} | {release.Build}", PanelStyle.Foreground));
        Fill(_releases, _newerShown is { } newer ? lines.Prepend((newer.Title, newer.Detail, newer.Failed ? PanelStyle.Failing : PanelStyle.Current)) : lines);
        Fit();
    }

    // As tall as the screen and the panel's limit allow, less what would cut a line of What's New in half at the bottom; the height is the same on
    // either tab, so the tabs never move from under the pointer.
    private void Fit()
    {
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
        int tallest = Math.Min(Tallest, area.Height - 24);
        int others = Controls.Cast<Control>().Where(control => control != _releases && control != _errors).Sum(control => control.Height) + _releases.Padding.Vertical;
        int whole = 0;
        foreach (int height in Heights(_releases))
        {
            if (others + whole + height > tallest)
                break;
            whole += height;
        }
        Height = whole == 0 ? tallest : others + whole;
        Location = new Point(area.Right - Width - 12, area.Bottom - Height - 12);
    }

    // Each entry's height, its line of words and the muted line beneath it together.
    private static IEnumerable<int> Heights(FlowLayoutPanel rows)
        => rows.Controls.Cast<Control>().Select(line => line.GetPreferredSize(line.MaximumSize).Height + line.Margin.Vertical).Chunk(2).Select(entry => entry.Sum());

    // Escape closes it, as it does any flyout.
    protected override bool ProcessCmdKey(ref Message message, Keys key)
    {
        if (key != Keys.Escape)
            return base.ProcessCmdKey(ref message, key);
        Hide();
        return true;
    }

    private void CheckForUpdates()
    {
        // A look already under way is not asked for twice; the wheel stays pressable, since a disabled button shows no hover.
        if (_checkPressed is not null)
            return;
        _checkPressed = DateTimeOffset.Now;
        ShowState();
        _actions.CheckForUpdates();
    }

    // Every list in the panel is drawn here: a line of words and a muted line beneath it, each as tall as its own words.
    private void Fill(FlowLayoutPanel rows, IEnumerable<(string Title, string Detail, Color Colour)> lines)
    {
        rows.SuspendLayout();
        while (rows.Controls.Count > 0)
            rows.Controls[0].Dispose();
        int width = Width - 2 * Side - SystemInformation.VerticalScrollBarWidth;
        foreach (var (title, detail, colour) in lines)
        {
            rows.Controls.Add(Wrapped(title, PanelStyle.Body, colour, width, new Padding(0, 0, 0, 2)));
            rows.Controls.Add(Wrapped(detail, PanelStyle.Caption, PanelStyle.Muted, width, new Padding(0, 0, 0, 12)));
        }
        rows.ResumeLayout();
    }

    private static Label Wrapped(string text, Font font, Color colour, int width, Padding margin)
        => new() { Text = text, Font = font, ForeColor = colour, AutoSize = true, MaximumSize = new Size(width, 0), Margin = margin, UseMnemonic = false };

    private static Label Line(string text, Font font, Color colour)
        => new() { Text = text, Font = font, ForeColor = colour, AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false, Padding = Padding.Empty };

    private static Label AtTop(Label line, int height)
    {
        line.Dock = DockStyle.Top;
        line.Height = height;
        return line;
    }

    private static FlowLayoutPanel Rows(int above = 0)
        => new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(Side, above, 0, 0) };

    private static Panel Rule(DockStyle side) => new() { Dock = side, Height = 1, BackColor = PanelStyle.Rule };

    private PanelButton Footer(string text, string icon, Action action)
        => new(text, () => Run(action), icon) { Dock = DockStyle.Fill, Margin = Padding.Empty };

    // An action that opens something closes the panel first, as OneDrive's does, so what it opens is in front.
    private void Run(Action action)
    {
        Hide();
        action();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _refresh.Dispose();
            _turn.Dispose();
            _hover.Dispose();
        }
        base.Dispose(disposing);
    }
}
