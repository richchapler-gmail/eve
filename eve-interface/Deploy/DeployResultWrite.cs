using System;
using System.Collections.Generic;
using System.Linq;


namespace maas.Deploy;

// Deploy All and one pressed step write the same result file through this, so a step pressed alone
// cannot leave the app with no id to call: eve-documentation/DECISIONS.md#incident-a-single-deploy-step-recorded-nothing
public static class DeployResultWrite
{
    // A failed step's outputs are withheld rather than written stale; one cancelled before it confirmed is not, since like a step that did not run
    // nothing it did was seen. Blanks and repeats are dropped because the two callers collect failures differently.
    public static string[] WithheldStepIds(IEnumerable<string?>? failedStepIds, IEnumerable<string>? cancelledStepIds = null)
    {
        var cancelled = new HashSet<string>((cancelledStepIds ?? []).Select(id => id.Trim()), StringComparer.OrdinalIgnoreCase);
        return failedStepIds is null
            ? []
            : failedStepIds
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Select(id => id!.Trim())
                .Where(id => !cancelled.Contains(id))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
    }
}
