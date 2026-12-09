using System.Collections.Concurrent;


namespace maas.Deploy;

// Which deploy steps succeeded this run, so a probe after a failed step reports what it finds as an error.
// Deploy All calls Reset() as it begins and Record(step.Id, succeeded) after each step; nothing else writes it.
public static class DeployRunOutcomes
{
    private static readonly ConcurrentDictionary<string, bool> Outcomes = new();

    public static void Reset() => Outcomes.Clear();

    public static void Record(string stepId, bool succeeded)
    {
        if (!string.IsNullOrWhiteSpace(stepId))
        {
            Outcomes[stepId] = succeeded;
        }
    }

    // False when the step was never run this pass: a step that did not run did not fail.
    public static bool Failed(string stepId)
        => Outcomes.TryGetValue(stepId, out bool succeeded) && !succeeded;
}
