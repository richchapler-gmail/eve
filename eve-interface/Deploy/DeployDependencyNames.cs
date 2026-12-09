using System;
using System.Collections.Generic;
using System.Linq;


namespace maas.Deploy;

// Labels for expanded dependency details and dependent pills: details use Resource Type, while pills prefer actual names.
// Separate from DeployStepRow, a WinUI type the test project cannot link.
public static class DeployDependencyNames
{
    public static string DisplayName(string? resourceName, string resourceType)
        => string.IsNullOrWhiteSpace(resourceName) ? resourceType : resourceName;

    // Parents (what this row needs) then children (what needs it), blank only when a row has neither.
    public static string CountPairText(int parents, int children)
        => parents == 0 && children == 0
            ? string.Empty
            : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{parents} | {children}");

}
