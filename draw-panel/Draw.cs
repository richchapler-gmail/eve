using System.Drawing;
using System.Windows.Forms;
using maas.Service;
static class Draw
{
    [STAThread]
    static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        ServiceState.SetInstalledAt(DateTimeOffset.Now.AddHours(-1)); ServiceState.SetBuilds("1.2026.1224.802", ServiceState.NothingNewer);
        ServiceState.Record([new JobResult("Deploy Person Rows", false, "eve-deploy person exited 3: Sign In needed: AADSTS135010"), new JobResult("Send Start to Logs", false, "eve-deploy person exited 1: Resource group evetestrg could not be made")]);
        var panel = new TrayPanel(new TrayPanel.Actions(() => { }, () => { }, () => { }, () => true, () => { }, () => { }), null);
        panel.ShowReleases(PanelContent.Releases(File.ReadAllText(args[0])));
        panel.ShowBesideTray(); Save(panel, "errors");
        panel.ShowTab(errors: false); Save(panel, "new");
        ServiceState.Record([new JobResult("Deploy Person Rows", true, ""), new JobResult("Send Start to Logs", true, "")]);
        panel.ShowState(); Save(panel, "clean"); ServiceState.SetBuilds("1.2026.1224.802", "Build 1.2026.1224.828, waiting on checks"); panel.ShowState(); Save(panel, "waiting"); foreach (Control c in panel.Controls) foreach (Control b in c.Controls) if (b is PanelButton { AccessibleName: "Check for Updates" } wheel) wheel.PerformClick(); Save(panel, "turning");
    }
    static void Save(Form panel, string name)
    {
        for (int turn = 0; turn < 30; turn++) { Application.DoEvents(); Thread.Sleep(30); }
        using var screen = new Bitmap(panel.Width, panel.Height);
        using (var graphics = Graphics.FromImage(screen)) graphics.CopyFromScreen(panel.Location, Point.Empty, panel.Size);
        screen.Save(name + ".png");
    }
}

