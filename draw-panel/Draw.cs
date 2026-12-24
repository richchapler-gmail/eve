using System.Drawing;
using System.Windows.Forms;
using maas;
using maas.Data;
using maas.Service;
static class Draw
{
    [STAThread]
    static void Main()
    {
        // Inside a message loop as the tray is, or an await comes back on another thread.
        Application.EnableVisualStyles();
        var start = new System.Windows.Forms.Timer { Interval = 100 };
        start.Tick += async (_, _) => { start.Stop(); try { await Go(); } catch (Exception e) { Console.WriteLine("FAILED " + e); } Application.ExitThread(); };
        start.Start();
        Application.Run();
    }
    static async Task Go()
    {
        ServiceState.SetInstalledAt(DateTimeOffset.Now.AddHours(-1)); ServiceState.SetBuilds("1.2026.1224.1252", ServiceState.NothingNewer);
        Approval Q(string id, string q, string w) => new(id, "2026-12-24T15:00:00Z", q, w);
        ServiceState.SetApprovals([Q("a", "May I clear out the old leftovers now that Silver holds them?", "If you say yes: about 400 old lines are erased and nothing you see changes.\nCost: nothing.\nCan it be undone: no."),
            Q("b", "May I ask the same five questions twice?", "If you say yes: you learn whether my score holds still.\nCost: about 66 cents.\nCan it be undone: nothing to undo.\nHolding up: the evaluation work."),
            Q("c", "May a second copy of me run beside the first?", "If you say yes: changes reach you sooner.\nCost: about $4 a month.\nCan it be undone: yes, any time.")]);
        var waiting = new TaskCompletionSource<string?>();
        int asked = 0;
        var panel = new TrayPanel(new TrayPanel.Actions(() => { }, () => { }, () => { }, () => true, () => { }, () => { }, () => Task.CompletedTask,
            (shown, yes) => { asked++; Console.WriteLine($"ASKED {shown.ItemId} {yes}"); return shown.ItemId == "b" ? Task.FromResult<string?>(QueueTableWords) : waiting.Task; }), null);
        panel.ShowBesideTray(); await Turn(1.5); await Save(panel, "questions");
        Press(panel, "Yes: May I clear"); await Turn(1.5);
        Press(panel, "No: May I ask"); await Turn(1.5); await Save(panel, "answering");
        ServiceState.SetApprovals([.. ServiceState.Approvals.Where(a => a.ItemId != "a")]); waiting.SetResult(null); await Turn(1.5);
        Console.WriteLine($"ASKED {asked} LEFT {Buttons(panel).Count(b => b.Text == "Yes")}");
        // Two presses at once on one question ask once.
        var last = Buttons(panel).First(b => b.AccessibleName!.StartsWith("Yes: May a second")); last.PerformClick(); if (!last.IsDisposed) last.PerformClick(); await Turn(1);
        Console.WriteLine($"ASKED {asked}");
    }
    const string QueueTableWords = "Not saved: the question changed after you read it. Read it again, then answer.";
    static IEnumerable<PanelButton> Buttons(Control c) => c.Controls.Cast<Control>().SelectMany(x => Buttons(x).Concat(x is PanelButton b ? [b] : []));
    static void Press(Form p, string name) => Buttons(p).First(b => b.AccessibleName?.StartsWith(name) == true).PerformClick();
    static Task Turn(double s) => Task.Delay(TimeSpan.FromSeconds(s));
    static async Task Save(Form panel, string name)
    {
        await Turn(1);
        using var screen = new Bitmap(panel.Width, panel.Height);
        using (var graphics = Graphics.FromImage(screen)) graphics.CopyFromScreen(panel.Location, Point.Empty, panel.Size);
        screen.Save(name + ".png");
    }
}
