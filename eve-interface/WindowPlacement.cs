using System;
using System.Collections.Generic;
using System.Linq;

namespace maas;

// Where the window opens: centred on the primary screen, and never larger than its work area.
public static class PlaceWindow
{
    // Room for the header and three sections, now that every page is on the web.
    public const int OpeningWidth = 720;
    public const int OpeningHeight = 600;

    public static WindowBounds On(IReadOnlyList<WindowScreen> screens)
    {
        if (screens.Count == 0)
            return new WindowBounds(0, 0, OpeningWidth, OpeningHeight);

        var screen = screens.FirstOrDefault(candidate => candidate.IsPrimary) ?? screens[0];
        var area = screen.WorkArea;
        int width = Math.Min(OpeningWidth, area.Width);
        int height = Math.Min(OpeningHeight, area.Height);
        return new WindowBounds(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height);
    }
}

// One connected screen as the window sees it: the part not taken by the taskbar, and whether Windows calls it the main display.
public sealed record WindowScreen(WindowBounds WorkArea, bool IsPrimary);

// A rectangle in screen pixels.
public sealed record WindowBounds(int X, int Y, int Width, int Height);
