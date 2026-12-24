using System.Drawing;
using System.Windows.Forms;
using maas.Data;
using maas.Service;
static class Draw
{
    [STAThread]
    static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        ServiceState.SetInstalledAt(DateTimeOffset.Now.AddHours(-1)); ServiceState.SetBuilds("1.2026.1224.858", ServiceState.NothingNewer);
        var read = new TaskCompletionSource();
        var panel = new TrayPanel(new TrayPanel.Actions(() => { }, () => { }, () => { }, () => true, () => { }, () => { }, () => { ServiceState.SetApprovals([
            new("q-1", "", "Can I spend about 66 cents to see whether my scores hold still?", "If you say yes: I ask myself the same five questions twice, once.\nCost: about 66 cents.\nCan it be undone: the money can't, nothing else changes."),
            new("q-2", "", "Should four things need your own finger, so nobody can talk me into them?", "If you say yes: starting Hearth after a Stop, running commands on Hearth, changing my instructions and erasing memory each wait for a button only you can press. Everything else stays by voice.\nCost: nothing.\nCan it be undone: yes."),
            new("q-3", "", "Can the copy of me that tries changes have a front door of its own?", "If you say yes: a change you haven't approved can no longer reach the real me through the door we share.\nCost: about $48 a month.\nCan it be undone: yes, and the bill stops.")]); return Task.CompletedTask; }), null);
        panel.ShowReleases(PanelContent.Releases(File.ReadAllText(args[0])));
        panel.ShowBesideTray(); Save(panel, "approvals");
        panel.ShowTab(PanelTab.WhatsNew); Save(panel, "new");
        ServiceState.Record([new JobResult("Read Approvals", false, "Sign In needed: AADSTS135010")]); panel.ShowState(); Save(panel, "failed");
        ServiceState.Record([new JobResult("Read Approvals", true, "")]); ServiceState.SetApprovals([]); panel.ShowState(); Save(panel, "none");
    }
    static void Save(Form panel, string name)
    {
        for (int turn = 0; turn < 50; turn++) { Application.DoEvents(); Thread.Sleep(30); }
        using var screen = new Bitmap(panel.Width, panel.Height);
        using (var graphics = Graphics.FromImage(screen)) graphics.CopyFromScreen(panel.Location, Point.Empty, panel.Size);
        screen.Save(name + ".png");
    }
}
