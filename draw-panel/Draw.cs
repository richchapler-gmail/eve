using System.Drawing;
using System.Windows.Forms;
using maas.Service;
static class Draw
{
    [STAThread]
    static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        foreach (var font in new[] { "Segoe Script", "Segoe UI", "Segoe UI Semibold", "Segoe MDL2 Assets" })
            Console.WriteLine($"{font}: {FontFamily.Families.Any(family => family.Name == font)}");
        ServiceState.SetBuilds("1.2026.1222.922", ServiceState.NothingNewer);
        ServiceState.Record([new JobResult("Update", true, "")]);
        var panel = new TrayPanel(new TrayPanel.Actions(() => { }, () => { }, () => { }, () => true, () => { }, () => { }), null);
        panel.ShowReleases(PanelContent.Releases(File.ReadAllText(args[0])));
        panel.ShowBesideTray();
        Save(panel, "current");
        ServiceState.SetBuilds("1.2026.1222.847", "Build 1.2026.1222.922, installing");
        ServiceState.Record([new JobResult("Deploy Person Rows", false, "eve-deploy exited 1: Test Resource Group: failed, the sign-in has no rights on the subscription, so the group was not made"), new JobResult("Start", false, "Sign In needed: the sign-in kept on this device expired")]);
        panel.ShowState();
        var spot = panel.PointToScreen(new Point(180, 510));
        Cursor.Position = spot;
        Save(panel, "errors-pointer-on-settings");
        Cursor.Position = panel.PointToScreen(new Point(290, 88));
        Save(panel, "pointer-on-check");
        Console.WriteLine("drawn");
    }
    static void Save(Form panel, string name)
    {
        for (int turn = 0; turn < 30; turn++) { Application.DoEvents(); Thread.Sleep(30); }
        using var screen = new Bitmap(panel.Width, panel.Height);
        using (var graphics = Graphics.FromImage(screen)) graphics.CopyFromScreen(panel.Location, Point.Empty, panel.Size);
        screen.Save(name + ".png");
        using var drawn = new Bitmap(panel.Width, panel.Height);
        panel.DrawToBitmap(drawn, new Rectangle(Point.Empty, panel.Size));
        drawn.Save(name + "-drawn.png");
    }
}
