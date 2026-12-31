using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using maas.Data;

namespace maas.Service;

// The panel the tray icon opens, laid out as OneDrive's: one row of eve, her build and when it was installed; tabs for
// What's New, Approvals and Errors; and Open, Check for Updates and Quit. It hides when focus leaves it. decision-the-tray-opens-a-panel-laid-out-as-onedrives
public sealed class TrayPanel : Form
{
    public sealed record Actions(Action Open, Action CheckForUpdates, Func<bool> CopyError, Action SignIn, Action Quit, Func<Task> ReadApprovals, Func<Approval, bool, Task<string?>> AnswerApproval, Func<Approval, Task<string?>> SendYes);

    private const int Side = 16;
    private const int Tallest = 640;
    private const int TabHeight = 32;
    private const int Gap = 8;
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
    private readonly PanelButton _approvalsTab;
    private readonly PanelButton _errorsTab;
    private readonly Panel _approvals = new() { Dock = DockStyle.Fill, Visible = false, Padding = new Padding(0, Gap, 0, 0) };
    private readonly FlowLayoutPanel _approvalRows = Rows();
    private readonly PanelButton _approveAll;
    // Wide enough for Approve 12 of 14.
    private const int ApproveAllWidth = 116;
    private readonly Label _beneathQuestions;
    // How far Approve All is, while it runs; null otherwise.
    private string? _approvingAll;
    private readonly Panel _errors = new() { Dock = DockStyle.Fill, Visible = false, Padding = new Padding(0, Gap, 0, 0) };
    private readonly FlowLayoutPanel _errorRows = Rows();
    private readonly FlowLayoutPanel _releases = Rows(Gap);
    private readonly System.Windows.Forms.Timer _refresh = new() { Interval = 1000 };
    private readonly System.Windows.Forms.Timer _turn = new() { Interval = 30 };
    private readonly ToolTip _hover = new();
    private IReadOnlyList<PanelRelease> _releasesShown = [];
    private (string Title, string Detail, bool Failed)? _newerShown;
    private IReadOnlyList<PanelError> _errorsShown = [];
    private IReadOnlyList<Approval> _approvalsShown = [];
    // What stands beside a question's buttons, by its item: his answer on its way, or why it was not saved.
    private readonly Dictionary<string, (string Words, bool Waiting)> _answers = new(StringComparer.Ordinal);
    private DateTimeOffset _approvalsDrawn = DateTimeOffset.MinValue;
    private PanelTab _open = PanelTab.WhatsNew;
    private bool _tabPressed;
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

        // One row no taller than eve's name: the build and when it was installed share the name's height, against the right edge.
        var name = new Panel { Dock = DockStyle.Top, Height = NameHeight + 8, Padding = new Padding(Side, 4, Side, 4) };
        var installed = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 0, 0, 0) };
        _build.TextAlign = _lastUpdated.TextAlign = ContentAlignment.MiddleRight;
        installed.Controls.Add(AtTop(_lastUpdated, NameHeight / 2));
        installed.Controls.Add(AtTop(_build, NameHeight / 2));
        name.Controls.Add(installed);
        name.Controls.Add(new Label { Text = "eve", Font = PanelStyle.Name, ForeColor = PanelStyle.Foreground, Dock = DockStyle.Left, Width = TextRenderer.MeasureText("eve", PanelStyle.Name).Width, TextAlign = ContentAlignment.MiddleLeft });

        _copyError = new PanelButton("Copy Error", () => { if (_actions.CopyError()) _copyError!.Text = "Copied"; }, outlined: true) { Dock = DockStyle.Right, Width = 88 };
        _signIn = new PanelButton("Sign In", () => Run(_actions.SignIn), outlined: true) { Dock = DockStyle.Right, Width = 72 };
        var act = new Panel { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(Side, 6, Side, 6) };
        act.Controls.Add(_next);
        act.Controls.Add(_signIn);
        act.Controls.Add(new Panel { Dock = DockStyle.Right, Width = 8 });
        act.Controls.Add(_copyError);
        _errors.Controls.Add(_errorRows);
        _errors.Controls.Add(act);

        var answer = new Panel { Dock = DockStyle.Bottom, Height = 32, Padding = new Padding(Side, 0, Side, 0) };
        _beneathQuestions = Line(PanelContent.HowToAnswer, PanelStyle.Caption, PanelStyle.Muted);
        answer.Controls.Add(_beneathQuestions);
        _approveAll = new PanelButton(string.Empty, ApproveAllAsync, outlined: true) { Dock = DockStyle.Right, Width = ApproveAllWidth, Visible = false };
        var heading = new Panel { Dock = DockStyle.Top, Height = 32, Padding = new Padding(Side, 0, Side, 6) };
        heading.Controls.Add(Line(PanelContent.ApprovalsHeading, PanelStyle.Tab, PanelStyle.Foreground));
        heading.Controls.Add(_approveAll);
        _approvals.Controls.Add(_approvalRows);
        _approvals.Controls.Add(heading);
        _approvals.Controls.Add(answer);

        _releasesTab = Tab("What's New", PanelTab.WhatsNew, 92);
        _approvalsTab = Tab("Approvals", PanelTab.Approvals, 108);
        _errorsTab = Tab("Errors", PanelTab.Errors, 92);
        var tabs = new Panel { Dock = DockStyle.Top, Height = TabHeight, Padding = new Padding(Side - 8, 0, Side, 0) };
        tabs.Controls.Add(_errorsTab);
        tabs.Controls.Add(_approvalsTab);
        tabs.Controls.Add(_releasesTab);

        var footer = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 60, ColumnCount = 3, Margin = Padding.Empty };
        // The middle one is wider, so Check for Updates stands whole.
        foreach (float share in (float[])[30, 40, 30])
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, share));
        // The one button here that leaves the panel open, since what it finds shows on it.
        _check = new PanelButton("Check for Updates", CheckForUpdates, PanelStyle.RefreshIcon) { Dock = DockStyle.Fill, Margin = Padding.Empty };
        footer.Controls.Add(Footer("Open", "\uE8A7", _actions.Open), 0, 0);
        footer.Controls.Add(_check, 1, 0);
        footer.Controls.Add(Footer("Quit", "\uE7E8", _actions.Quit), 2, 0);

        // Docked last to first, so the open tab fills what the rest leaves and scrolls on its own.
        Controls.Add(_releases);
        Controls.Add(_approvals);
        Controls.Add(_errors);
        Controls.Add(Rule(DockStyle.Top));
        Controls.Add(tabs);
        Controls.Add(Rule(DockStyle.Top));
        Controls.Add(name);
        Controls.Add(Rule(DockStyle.Bottom));
        Controls.Add(footer);

        PanelStyle.DarkScrollBar(_approvalRows);
        PanelStyle.DarkScrollBar(_errorRows);
        PanelStyle.DarkScrollBar(_releases);
        _refresh.Tick += (_, _) => ShowState();
        VisibleChanged += (_, _) => { _refresh.Enabled = Visible; _turn.Enabled = Visible && _checkPressed is not null; };
        _turn.Tick += (_, _) => _check.Turned = (_check.Turned + 11) % 360;
        Deactivate += (_, _) => { Hide(); Hidden = DateTimeOffset.Now; };
    }

    // Shown fresh each time, and kept fresh while it is open; What's New is read again when ten minutes old, and the questions each time.
    public async void ShowBesideTray()
    {
        _copyError.Text = "Copy Error";
        ShowState();
        _tabPressed = false;
        foreach (string said in _answers.Where(answer => !answer.Value.Waiting).Select(answer => answer.Key).ToList())
            _answers.Remove(said);
        DrawApprovals();
        ShowTab(PanelContent.Opening(_errorsShown.Count, _approvalsShown.Count));
        Fit();
        Show();
        Activate();
        // Begun off this thread, which alone draws: starting eve-deploy just after an update holds whoever starts it for seconds, and the panel stood
        // half drawn meanwhile. incident-the-panel-stood-half-drawn-while-its-thread-started-a-program
        _ = Task.Run(_actions.ReadApprovals);
        if (_repository is not { } repository || DateTimeOffset.Now - _releasesRead < ReleasesKept)
            return;
        var releases = PanelContent.Releases(await Task.Run(() => GitHubMain.RecentCommitsAsync(repository, CancellationToken.None)));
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

        ShowApprovals(ServiceState.Approvals);
        var jobs = ServiceState.Jobs();
        var errors = PanelContent.Errors(jobs);
        _signIn.Visible = SignIn.IsNeeded(jobs);
        _next.Text = PanelContent.Next(_signIn.Visible, RunJobs.PassInterval);
        if (errors.SequenceEqual(_errorsShown))
            return;
        _errorsShown = errors;
        Fill(_errorRows, errors.Select(error => new Entry(error.Name, error.Reason, PanelStyle.Failing)), PanelStyle.Caption);
        _errorsTab.Text = PanelContent.Tab("Errors", errors.Count);
        _errorsTab.ForeColor = PanelStyle.Failing;
        _errorsTab.Visible = errors.Count > 0;
        KeepTabOrder();
        ShowOpening(PanelTab.Errors, errors.Count);
    }

    // A question is its words, what yes does and costs beneath; drawn again only when they changed, so nothing flickers.
    private void ShowApprovals(IReadOnlyList<Approval> approvals)
    {
        if (approvals.SequenceEqual(_approvalsShown))
            return;
        _approvalsShown = approvals;
        DrawApprovals();
        ShowApprovalsTab();
    }

    private void ShowApprovalsTab()
    {
        _approvalsTab.Text = PanelContent.Tab("Approvals", _approvalsShown.Count);
        _approvalsTab.Visible = _approvalsShown.Count > 0;
        KeepTabOrder();
        ShowOpening(PanelTab.Approvals, _approvalsShown.Count);
    }

    // Each question with its Yes and No beneath, and beside them how his press went.
    private void DrawApprovals()
    {
        var at = _approvalRows.AutoScrollPosition;
        var all = PanelContent.ApproveAll(_approvalsShown);
        _approveAll.Text = _approvingAll ?? all?.Words ?? string.Empty;
        _approveAll.Visible = _approvingAll is not null || all is not null;
        _approveAll.Enabled = !Answering && all is { Enabled: true };
        _beneathQuestions.Text = PanelContent.BeneathQuestions(_approvalsShown);
        Fill(_approvalRows, _approvalsShown.Select(approval => new Entry(approval.Question, approval.Words, PanelStyle.Foreground, Asks: approval)), PanelStyle.Caption);
        // Kept where he had scrolled to; read as a negative and set as a positive.
        _approvalRows.AutoScrollPosition = new Point(-at.X, -at.Y);
        _approvalsDrawn = DateTimeOffset.Now;
    }

    private Panel AnswerRow(Approval asked, int width)
    {
        var (said, waiting) = _answers.TryGetValue(asked.ItemId, out var answer) ? answer : (string.Empty, false);
        var row = new Panel { Width = width };
        var yes = new PanelButton("Yes", () => AnswerAsync(asked, true), outlined: true) { Size = new Size(56, 26), Location = new Point(0, 6), Enabled = !waiting && _approvingAll is null, AccessibleName = "Yes: " + asked.Question };
        var no = new PanelButton("No", () => AnswerAsync(asked, false), outlined: true) { Size = new Size(56, 26), Location = new Point(64, 6), Enabled = !waiting && _approvingAll is null, AccessibleName = "No: " + asked.Question };
        var words = Wrapped(said, PanelStyle.Caption, waiting ? PanelStyle.Muted : PanelStyle.Failing, 132, 11, width - 132);
        row.Controls.AddRange([yes, no, words]);
        row.Height = Math.Max(yes.Bottom, words.Bottom) + Gap;
        return row;
    }

    // Begun off this thread, which alone draws, since starting a program can hold whoever starts it for seconds.
    private async void AnswerAsync(Approval asked, bool yes)
    {
        if (!PanelContent.TakesPress(_approvalsDrawn, DateTimeOffset.Now) || _approvingAll is not null || (_answers.TryGetValue(asked.ItemId, out var standing) && standing.Waiting))
            return;
        _tabPressed = true;
        _answers[asked.ItemId] = (PanelContent.Saving(yes), true);
        // The press is let finish first, since drawing the list lets go of the very button pressed.
        await Task.Yield();
        DrawApprovals();
        string? failure = await Task.Run(() => _actions.AnswerApproval(asked, yes));
        if (IsDisposed)
            return;
        if (failure is null)
            _answers.Remove(asked.ItemId);
        else
            _answers[asked.ItemId] = (failure, false);
        _approvalsShown = ServiceState.Approvals;
        DrawApprovals();
        ShowApprovalsTab();
    }

    // An answer is on its way, so Approve All is held rather than sending it twice.
    private bool Answering => _approvingAll is not null || _answers.Values.Any(answer => answer.Waiting);

    // This button's press is the one way in. It answers the questions drawn when it was pressed and reads the list once, after the last.
    private async void ApproveAllAsync()
    {
        if (!PanelContent.TakesPress(_approvalsDrawn, DateTimeOffset.Now) || Answering)
            return;
        _tabPressed = true;
        var shown = _approvalsShown;
        _approvingAll = PanelContent.Progress(1, PanelContent.ForApproveAll(shown).Count);
        // The press is let finish first, as a question's own is.
        await Task.Yield();
        await PanelContent.ApproveAllAsync(shown, asked => Task.Run(() => _actions.SendYes(asked)),
            (asked, progress) =>
            {
                _approvingAll = progress;
                _answers[asked.ItemId] = (PanelContent.Saving(true), true);
                if (!IsDisposed)
                    DrawApprovals();
            },
            (asked, failure) =>
            {
                if (failure is null)
                    _answers.Remove(asked.ItemId);
                else
                    _answers[asked.ItemId] = (failure, false);
            });
        await Task.Run(_actions.ReadApprovals);
        if (IsDisposed)
            return;
        _approvingAll = null;
        _approvalsShown = ServiceState.Approvals;
        DrawApprovals();
        ShowApprovalsTab();
    }

    // What just arrived opens its tab until the owner has pressed one, and a tab left with nothing in it gives way to the next.
    private void ShowOpening(PanelTab changed, int count)
    {
        if (!_tabPressed || (_open == changed && count == 0))
            ShowTab(PanelContent.Opening(_errorsShown.Count, _approvalsShown.Count));
    }

    // One tab at a time; Approvals and Errors are there only when they hold something.
    public void ShowTab(PanelTab tab)
    {
        _open = tab;
        _releasesTab.Chosen = tab == PanelTab.WhatsNew;
        _approvalsTab.Chosen = tab == PanelTab.Approvals;
        _errorsTab.Chosen = tab == PanelTab.Errors;
        _releases.Visible = tab == PanelTab.WhatsNew;
        _approvals.Visible = tab == PanelTab.Approvals;
        _errors.Visible = tab == PanelTab.Errors;
    }

    // Windows puts a tab shown for the first time ahead of the ones beside it, so their order is set again; the last is laid out first.
    private void KeepTabOrder()
    {
        PanelButton[] lastToFirst = [_errorsTab, _approvalsTab, _releasesTab];
        for (int place = 0; place < lastToFirst.Length; place++)
            lastToFirst[place].Parent?.Controls.SetChildIndex(lastToFirst[place], place);
    }

    private PanelButton Tab(string name, PanelTab tab, int width)
        => new(name, () => { _tabPressed = true; ShowTab(tab); }) { Dock = DockStyle.Left, Width = width, Font = PanelStyle.Tab, Chosen = tab == PanelTab.WhatsNew, Visible = tab == PanelTab.WhatsNew };

    public void ShowReleases(IReadOnlyList<PanelRelease> releases)
    {
        _releasesShown = releases;
        _newerShown = PanelContent.Newer(ServiceState.Available);
        var entries = releases.Select(release => new Entry(release.Note.Title, release.Note.Detail(PanelContent.When(release.When.ToLocalTime(), DateTimeOffset.Now), release.Build), PanelStyle.Foreground, release.Note.About) { Category = release.Note.About, Sentence = release.Note.Sentence });
        Fill(_releases, _newerShown is { } newer ? entries.Prepend(new Entry(newer.Title, newer.Detail, newer.Failed ? PanelStyle.Failing : PanelStyle.Current, "Deploy")) : entries, PanelStyle.FinePrint);
        Fit();
    }

    // As tall as the screen and the panel's limit allow, less what would cut a line of What's New in half at the bottom; the height is the same on
    // either tab, so the tabs never move from under the pointer.
    private void Fit()
    {
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
        int tallest = Math.Min(Tallest, area.Height - 24);
        int others = Controls.Cast<Control>().Where(control => control != _releases && control != _approvals && control != _errors).Sum(control => control.Height) + _releases.Padding.Vertical;
        int whole = 0;
        foreach (int height in _releases.Controls.Cast<Control>().Select(entry => entry.Height + entry.Margin.Vertical))
        {
            if (others + whole + height > tallest)
                break;
            whole += height;
        }
        Height = whole == 0 ? tallest : others + whole;
        Location = new Point(area.Right - Width - 12, area.Bottom - Height - 12);
    }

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
        // A look already under way is not asked for twice; the button stays pressable, since a disabled button shows no hover.
        if (_checkPressed is not null)
            return;
        _checkPressed = DateTimeOffset.Now;
        ShowState();
        _actions.CheckForUpdates();
    }

    // One entry of a list: its words, the muted line beneath them, and in What's New what it is about, null where a list has no icons; in Approvals the question it asks.
    private sealed record Entry(string Title, string Detail, Color Colour, string? About = null, Approval? Asks = null)
    {
        // The bold word that leads a change's title, and what the change does for the person, one line whole on hover; empty where there is none.
        public string Category { get; init; } = string.Empty;
        public string Sentence { get; init; } = string.Empty;
    }

    // Every list in the panel is drawn here: a line of words and a muted line beneath it, each as tall as its own words, an icon at their left.
    private void Fill(FlowLayoutPanel rows, IEnumerable<Entry> entries, Font detailFont)
    {
        rows.SuspendLayout();
        while (rows.Controls.Count > 0)
        {
            // Let go of by name, since a hover holds each control it was given after the control is gone.
            foreach (Control part in rows.Controls[0].Controls)
                _hover.SetToolTip(part, null);
            rows.Controls[0].Dispose();
        }
        int width = Width - 2 * Side - SystemInformation.VerticalScrollBarWidth;
        foreach (var entry in entries)
            rows.Controls.Add(Drawn(entry, detailFont, width));
        rows.ResumeLayout();
    }

    private Panel Drawn(Entry entry, Font detailFont, int width)
    {
        int left = entry.About is null ? 0 : SubjectPicture.Side + 8;
        var drawn = new Panel { Width = width, Margin = new Padding(0, 0, 0, Gap) };
        int titleLeft = left;
        if (entry.Category.Length > 0)
        {
            var category = Wrapped(entry.Category + ":", PanelStyle.Category, entry.Colour, left, 0, width - left);
            drawn.Controls.Add(category);
            titleLeft = category.Right;
        }
        var title = Wrapped(entry.Title, PanelStyle.Body, entry.Colour, titleLeft, 0, width - titleLeft);
        drawn.Controls.Add(title);
        int below = title.Bottom + 1;
        if (entry.Sentence.Length > 0)
        {
            var sentence = new Label { Text = entry.Sentence, Font = PanelStyle.Caption, ForeColor = PanelStyle.Muted, AutoEllipsis = true, Location = new Point(left, below), Size = new Size(width - left, PanelStyle.Caption.Height + 1), UseMnemonic = false, Padding = Padding.Empty, Margin = Padding.Empty };
            _hover.SetToolTip(sentence, entry.Sentence);
            drawn.Controls.Add(sentence);
            below = sentence.Bottom;
        }
        var detail = Wrapped(entry.Detail, detailFont, PanelStyle.Muted, left, below, width - left);
        drawn.Controls.Add(detail);
        drawn.Height = detail.Bottom;
        if (entry.Asks is { } asked)
        {
            var row = AnswerRow(asked, width);
            row.Top = detail.Bottom;
            drawn.Controls.Add(row);
            drawn.Height = row.Bottom;
        }
        if (entry.About is not { } about)
            return drawn;
        // Its middle on the middle of the title's first line, however many lines stand beneath.
        var icon = new PictureBox { Image = SubjectPicture.Of(about), Size = new Size(SubjectPicture.Side, SubjectPicture.Side), Location = new Point(0, Math.Max(0, (PanelStyle.Body.Height - SubjectPicture.Side) / 2)), AccessibleName = about };
        if (about.Length > 0)
            _hover.SetToolTip(icon, about);
        drawn.Controls.Add(icon);
        return drawn;
    }

    // Sized here rather than when it is laid out, since the line beneath stands on its height.
    private static Label Wrapped(string text, Font font, Color colour, int left, int top, int width)
    {
        var words = new Label { Text = text, Font = font, ForeColor = colour, MaximumSize = new Size(width, 0), Location = new Point(left, top), UseMnemonic = false, Padding = Padding.Empty, Margin = Padding.Empty };
        words.Size = words.GetPreferredSize(new Size(width, 0));
        return words;
    }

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
