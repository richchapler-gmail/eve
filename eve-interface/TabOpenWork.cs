using System;
using System.Threading.Tasks;

namespace maas;

// Keeps tab handlers honest: the tab is made visible before any work that can take time begins.
public static class TabOpenWork
{
    public static async Task ShowThenRunAsync(Action show, Func<Task> work)
    {
        ArgumentNullException.ThrowIfNull(show);
        ArgumentNullException.ThrowIfNull(work);

        show();
        await work().ConfigureAwait(true);
    }

}
