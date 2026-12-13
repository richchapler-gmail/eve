using maas.Azure;
using System.Linq;
using Microsoft.UI.Xaml;

namespace maas;

// The pages the signed-in person may see, by EveAccess: an administrator every page and anyone else none, since the app is Eve's console and a
// conversation reaches her through MCP.
public sealed partial class MainWindow
{
    private EveAccessLevel CurrentAccess()
        => EveAccess.For(_authService.Credential is not null, _authService.FoundrySignedInUser);

    private void ShowWhatTheSignedInPersonMaySee()
    {
        var access = CurrentAccess();
        var administrator = access == EveAccessLevel.Administrator ? Visibility.Visible : Visibility.Collapsed;

        ManageNavGroup.Visibility = administrator;
        ConfigureCogButton.Visibility = administrator;
        EvaluationsNavGroup.Visibility = administrator;
        PrepareNavGroup.Visibility = administrator;
        OperationalTabButton.Visibility = administrator;

        if (access != EveAccessLevel.Administrator)
            foreach (var visual in TabVisuals())
                visual.Panel.Visibility = Visibility.Collapsed;
        // Once the administrator is known, the page already chosen shows at once, so eve does not open on an empty canvas until a read happens to redraw it.
        else if (_pageShown)
            TabVisuals().First(visual => visual.Tab == _selectedTab).Panel.Visibility = Visibility.Visible;
    }
}
