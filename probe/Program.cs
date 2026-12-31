using System.Drawing; using System.Drawing.Imaging; using System.Reflection; using System.Windows.Forms; using maas.Service; using maas.Data;
static class P {
  static void Set(string name, object? value) => typeof(ServiceState).GetProperty(name, BindingFlags.Public | BindingFlags.Static)!.GetSetMethod(true)!.Invoke(null, [value]);
  [STAThread] static void Main(string[] a) {
    Application.EnableVisualStyles();
    Approval Ask(int n, bool all) => new("q-" + n, "2026-12-30T00:00:00Z", $"Question {n}?", "If you say yes, it goes on your page.\nCost: nothing. Can it be undone: yes.", all);
    (string, string, Approval[])[] cases = [("short", "1.2027.101.5", [Ask(1, true), Ask(2, true), Ask(3, false)]), ("long", "1.2026.1230.1821", [Ask(1, false), Ask(2, false)])];
    foreach (var (name, build, asks) in cases) {
      Set("Installed", build); Set("InstalledAt", (DateTimeOffset?)DateTimeOffset.Now); ServiceState.SetApprovals(asks);
      var c = typeof(TrayPanel.Actions).GetConstructors()[0];
      var actions = (TrayPanel.Actions)c.Invoke(new object?[c.GetParameters().Length]);
      using var panel = new TrayPanel(actions, null);
      panel.Location = new Point(10, 10); panel.Show(); panel.ShowState(); panel.ShowTab(PanelTab.Approvals); panel.PerformLayout(); Application.DoEvents();
      using var picture = new Bitmap(panel.Width, panel.Height); panel.DrawToBitmap(picture, new Rectangle(0, 0, panel.Width, panel.Height));
      using var memory = new MemoryStream(); picture.Save(memory, ImageFormat.Png);
      var text = Convert.ToBase64String(memory.ToArray());
      for (int i = 0; i < text.Length; i += 2000) Console.WriteLine($"PIC {name} {text.Substring(i, Math.Min(2000, text.Length - i))}");
    }
  }
}
