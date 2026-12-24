using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using maas.Data;
using maas.Service;
static class Draw
{
    static readonly Stopwatch Clock = Stopwatch.StartNew();
    [STAThread]
    static void Main()
    {
        Application.EnableVisualStyles();
        ServiceState.SetInstalledAt(DateTimeOffset.Now.AddHours(-1)); ServiceState.SetBuilds("1.2026.1224.951", ServiceState.NothingNewer);
        var five = Enumerable.Range(1, 5).Select(n => new Approval($"q{n}", "s", $"Question {n}: may I do this one thing that takes a line or two to say?", "What a yes does, what it costs, and whether it can be undone, said in a few plain words that wrap.")).ToArray();
        // As eve-deploy's start does just after an update: whoever starts it is held, then the answer comes.
        async Task Read()
        {
            Thread.Sleep(1500);
            await Task.Delay(400);
            ServiceState.SetApprovals(five);
        }
        using var context = new Control(); context.CreateControl();
        var whole = new List<string>();
        for (int opening = 1; opening <= 10; opening++)
        {
            ServiceState.SetApprovals([]);
            // A new panel each time, so each is a first opening.
            using var panel = new TrayPanel(new TrayPanel.Actions(() => { }, () => { }, () => { }, () => true, () => { }, () => { }, Read), null);
            int name = opening;
            var bounds = new Rectangle(Screen.PrimaryScreen!.WorkingArea.Right - 372, Screen.PrimaryScreen.WorkingArea.Bottom - 660, 360, 650);
            bool done = false;
            var watcher = new Thread(() =>
            {
                string last = "";
                var clock = Stopwatch.StartNew();
                while (clock.ElapsedMilliseconds < 5000)
                {
                    long at = clock.ElapsedMilliseconds;
                    string mark = Save(bounds, null, last);
                    if (mark != last) { last = mark; if (name == 1) Save(bounds, $"open{name}-{at:0000}", ""); Console.WriteLine($"opening {name} at {at}: {mark}"); }
                    Thread.Sleep(30);
                }
                lock (whole) whole.Add(last);
                done = true;
            });
            watcher.Start();
            panel.ShowBesideTray();
            while (!Volatile.Read(ref done)) { Application.DoEvents(); Thread.Sleep(5); }
            panel.Hide(); Application.DoEvents(); Thread.Sleep(300);
        }
        Console.WriteLine($"final pictures alike: {whole.Distinct().Count() == 1}, {whole.Count}");
    }
    static string Save(Rectangle bounds, string? name, string last)
    {
        using var screen = new Bitmap(bounds.Width, bounds.Height);
        using (var graphics = Graphics.FromImage(screen)) graphics.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
        if (name is not null) lock (Clock) screen.Save(name + ".png");
        using var bytes = new MemoryStream(); screen.Save(bytes, System.Drawing.Imaging.ImageFormat.Bmp);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes.ToArray()))[..8];
    }
}
