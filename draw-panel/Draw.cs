using System.Drawing;
using System.Windows.Forms;
using maas.Service;
static class Draw
{
    [STAThread]
    static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        ServiceState.SetBuilds("1.2026.1222.1048", ServiceState.NothingNewer);
        const string Missing = "System.IO.FileNotFoundException: deploy-manifest.json was not found. The deploy engine cannot check a permanent resource without the declaration of what it must be.";
        ServiceState.Record([new JobResult("Deploy Person Rows", false, "eve-deploy person exited -532462766: " + Missing), new JobResult("Send Start to Logs", false, "eve-deploy service-started exited -532462766: " + Missing)]);
        var panel = new TrayPanel(new TrayPanel.Actions(() => { }, () => { }, () => { }, () => true, () => { }, () => { }), null);
        panel.ShowReleases(PanelContent.Releases(File.ReadAllText(args[0])));
        panel.ShowBesideTray();
        Save(panel, "error");
        ServiceState.Record([new JobResult("Deploy Person Rows", false, "eve-deploy person exited 3: Sign In needed: AADSTS135010"), new JobResult("Send Start to Logs", false, "eve-deploy person exited 1: Resource group evetestrg could not be made")]);
        panel.ShowState(); Save(panel, "signin");
        ServiceState.Record([new JobResult("Deploy Person Rows", true, ""), new JobResult("Send Start to Logs", true, "")]);
        panel.ShowState(); Save(panel, "clean");
    }
    static void Save(Form panel, string name)
    {
        for (int turn = 0; turn < 30; turn++) { Application.DoEvents(); Thread.Sleep(30); }
        using var screen = new Bitmap(panel.Width, panel.Height);
        using (var graphics = Graphics.FromImage(screen)) graphics.CopyFromScreen(panel.Location, Point.Empty, panel.Size);
        screen.Save(name + ".png");
    }
}
