using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;


namespace maas.Deploy;

// Reads a recorded deployment value for every caller: environment override first, then the recorded value, then a named failure.
// A missing value is named, never defaulted: eve-documentation/DECISIONS.md#decision-one-key-one-home-in-the-deploy-state-file.
public sealed class DeployStateValues
{
    private readonly DeployState.Snapshot _snapshot;

    private DeployStateValues(DeployState.Snapshot snapshot)
    {
        _snapshot = snapshot;
    }

    public static DeployStateValues Read()
    {
        var snapshot = DeployState.Load();
        if (snapshot.Problem is not null)
            return new DeployStateValues(snapshot);

        var discovered = snapshot.Discovered.DeepClone() as JsonObject ?? [];
        var live = DeployLiveDiscovery.ReadNow();
        foreach (var pair in live.Values)
        {
            if (!discovered.ContainsKey(pair.Key) && pair.Value is not null)
                discovered[pair.Key] = pair.Value.DeepClone();
        }

        return new DeployStateValues(snapshot with { Discovered = discovered });
    }

    // Where the values came from, or null when no file was found. Worth reporting: "the key is
    // missing" and "there is no file at all" are different problems with different fixes.
    public string? Path => _snapshot.Path;

    public string? Problem => _snapshot.Problem;

    public string? RunId => _snapshot.RunId;

    // The recorded value, or null. Both sections are searched, declared first, since DeployState guarantees they are disjoint.
    public string? Find(string key)
    {
        if (_snapshot.Declared[key]?.GetValue<string>() is { Length: > 0 } declared)
            return declared;

        return _snapshot.Discovered[key]?.GetValue<string>() is { Length: > 0 } discovered
            ? discovered
            : null;
    }

    // The value, or a failure that says what to do about it.
    public string Value(string key, string environmentVariable, string step)
    {
        if (Environment.GetEnvironmentVariable(environmentVariable) is { Length: > 0 } overridden &&
            !string.IsNullOrWhiteSpace(overridden))
            return overridden;

        if (Find(key) is { } recorded)
            return recorded;

        throw new InvalidOperationException(Explain(key, environmentVariable, step));
    }

    // Said in one place so a test can assert it names what is missing, what makes it and what overrides it.
    public string Explain(string key, string environmentVariable, string step)
    {
        var where = Problem is not null
            ? $"{Path} could not be read ({Problem})"
            : Path is null
                ? $"no {DeployState.FileName} was found"
                : $"it is not in {Path}";

        return $"'{key}' is not available: {where}. " +
               $"Sign in so the permanent resource for '{step}' can be read, or set {environmentVariable}.";
    }

    // Several values at once, so a caller reports every missing one rather than only the first.
    public IReadOnlyList<string> Missing(IEnumerable<(string Key, string EnvironmentVariable, string Step)> wanted)
    {
        var missing = new List<string>();

        foreach (var (key, environmentVariable, step) in wanted)
        {
            if (Environment.GetEnvironmentVariable(environmentVariable) is { Length: > 0 })
                continue;

            if (Find(key) is null)
                missing.Add(Explain(key, environmentVariable, step));
        }

        return missing;
    }
}
