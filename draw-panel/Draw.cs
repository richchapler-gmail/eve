using System.Drawing;
using System.Windows.Forms;
using maas;
using maas.Deploy;
using maas.Service;
static class Draw
{
    [STAThread]
    static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        ServiceState.SetInstalledAt(DateTimeOffset.Now.AddHours(-1)); ServiceState.SetBuilds("1.2026.1224.951", ServiceState.NothingNewer);
        var panel = new TrayPanel(new TrayPanel.Actions(() => { }, () => { }, () => { }, () => true, () => { }, () => { }, () => Task.CompletedTask), null);
        string[] about = ["Interface", "Deploy", "Documentation", "Interface", "Security", "Error", "Hardware", "Testing", "", "Memory"];
        var releases = PanelContent.Releases(File.ReadAllText(args[0]));
        panel.ShowReleases(releases.Select((r, i) => r with { Note = r.Note with { About = about[i] } }).ToArray());
        panel.ShowBesideTray(); Save(panel, "new");
        panel.ShowReleases(SubjectIcons.Words.Append("").Select(word => new PanelRelease(new ChangeNote(word + " change", "Worker 4", word), "1.2026.1224.951", DateTimeOffset.Now)).Reverse().ToArray()); Save(panel, "all");
    }
    static void Save(Form panel, string name)
    {
        for (int turn = 0; turn < 50; turn++) { Application.DoEvents(); Thread.Sleep(30); }
        using var screen = new Bitmap(panel.Width, panel.Height);
        using (var graphics = Graphics.FromImage(screen)) graphics.CopyFromScreen(panel.Location, Point.Empty, panel.Size);
        screen.Save(name + ".png");
    }
}
