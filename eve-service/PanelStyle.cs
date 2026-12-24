using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace maas.Service;

// The panel's colours, OneDrive's dark greys, and its type in the web interface's sizes, in pixels.
public static class PanelStyle
{
    public static readonly Color Background = Color.FromArgb(32, 32, 32);
    public static readonly Color Hover = Color.FromArgb(56, 56, 56);
    public static readonly Color Pressed = Color.FromArgb(72, 72, 72);
    public static readonly Color Rule = Color.FromArgb(64, 64, 64);
    public static readonly Color Foreground = Color.FromArgb(240, 240, 240);
    public static readonly Color Muted = Color.FromArgb(170, 170, 170);
    public static readonly Color Current = Color.FromArgb(108, 203, 95);
    public static readonly Color Failing = Color.FromArgb(255, 153, 164);

    public static readonly Font Name = new("Segoe Script", 24, GraphicsUnit.Pixel);
    public static readonly Font Tab = new("Segoe UI Semibold", 13, GraphicsUnit.Pixel);
    public static readonly Font Body = new("Segoe UI", 13, GraphicsUnit.Pixel);
    public static readonly Font Caption = new("Segoe UI", 11, GraphicsUnit.Pixel);
    public static readonly Font Icons = new("Segoe MDL2 Assets", 16, GraphicsUnit.Pixel);

    // The turning arrows the desktop's Check for Updates shows.
    public const string RefreshIcon = "\uE895";

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr window, string application, string? idList);

    // uxtheme's SetPreferredAppMode, exported by number alone; 2 is always dark. Windows draws a dark scroll bar only once it is set.
    [DllImport("uxtheme.dll", EntryPoint = "#135")]
    private static extern int SetPreferredAppMode(int mode);

    // A Windows without the export keeps its light scroll bar, and nothing else changes.
    public static void DarkScrollBar(Control scrolling)
    {
        try { SetPreferredAppMode(2); } catch (EntryPointNotFoundException) { }
        scrolling.HandleCreated += (_, _) => SetWindowTheme(scrolling.Handle, "DarkMode_Explorer", null);
    }
}
