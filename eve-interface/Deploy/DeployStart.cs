using System;
using System.Collections.Generic;
using System.Linq;


namespace maas.Deploy;

// Whether a deployment may be started at all, and what to say when it may not.
// It lives here rather than in the window so the rule can be tested without a UI thread.
public static class DeployStart
{
    // A deploy needs a tenant before anything else: every step signs in against it and DeployContext.Validate rejects a blank one.
    public static bool CanStart(string? tenantId) => !string.IsNullOrWhiteSpace(tenantId);
}
