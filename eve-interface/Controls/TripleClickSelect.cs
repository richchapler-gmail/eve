using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace maas.Controls;

// A third press on selectable text selects all of it, as a browser selects a paragraph, so a whole line can be copied to share. WinUI's TextBlock
// selects a word on a double press and nothing more.
public static class TripleClickSelect
{
    // The presses count as one burst while each follows the last this closely, about the system's double-click time.
    private static readonly TimeSpan Burst = TimeSpan.FromMilliseconds(500);

    private sealed class Presses
    {
        public int Count;
        public DateTimeOffset Last;
    }

    public static void Attach(TextBlock block)
    {
        var presses = new Presses();
        // The TextBlock handles its own presses to select, so this listens to handled ones too.
        block.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) =>
        {
            var now = DateTimeOffset.UtcNow;
            presses.Count = now - presses.Last <= Burst ? presses.Count + 1 : 1;
            presses.Last = now;
            if (presses.Count >= 3 && block.IsTextSelectionEnabled)
            {
                block.SelectAll();
                presses.Count = 0;
            }
        }), handledEventsToo: true);
    }
}
