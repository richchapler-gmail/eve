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
        int asked = 0;
        // As eve-deploy's start does just after an update: whoever starts it is held, then the answer comes.
        async Task Read()
        {
            int turn = ++asked; Console.WriteLine($"{Clock.ElapsedMilliseconds} read {turn} on thread {Environment.CurrentManagedThreadId}");
            Thread.Sleep(3000);
            await Task.Delay(200);
            ServiceState.SetApprovals(five);
        }
        using var context = new Control(); context.CreateControl();
        var panel = new TrayPanel(new TrayPanel.Actions(() => { }, () => { }, () => { }, () => true, () => { }, () => { }, Read), null);
        for (int opening = 1; opening <= 4; opening++)
        {
            Console.WriteLine($"{Clock.ElapsedMilliseconds} opening {opening}");
            int name = opening;
            // A user sees the screen from outside the panel's thread, and so does this.
            var bounds = new Rectangle(Screen.PrimaryScreen!.WorkingArea.Right - 372, Screen.PrimaryScreen.WorkingArea.Bottom - 660, 372, 660);
            var watcher = new Thread(() => { foreach (int at in new[] { 1500, 4500 }) { Thread.Sleep(at == 1500 ? 1500 : 3000); Save(bounds, $"open{name}-{at}"); } });
            watcher.Start();
            panel.ShowBesideTray();
            var until = Clock.ElapsedMilliseconds + (opening == 1 ? 1700 : 5000);
            while (Clock.ElapsedMilliseconds < until || watcher.IsAlive) { Application.DoEvents(); Thread.Sleep(10); if (opening == 1 && Clock.ElapsedMilliseconds > until) break; }
            panel.Hide(); Application.DoEvents();
            watcher.Join(); Thread.Sleep(600);
        }
    }
    static void Save(Rectangle bounds, string name)
    {
        using var screen = new Bitmap(bounds.Width, bounds.Height);
        using (var graphics = Graphics.FromImage(screen)) graphics.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
        lock (Clock) screen.Save(name + ".png");
    }
}
