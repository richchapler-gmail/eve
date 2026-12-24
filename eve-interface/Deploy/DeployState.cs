using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;


namespace maas.Deploy;

// What a step gets back when it hands over something to remember: null means the value reached the file, anything else is why it did not.
// A step receiving it must fail rather than log and carry on, since it has not finished until it has persisted what it found.
public delegate string? DeployCapture<in T>(T value);

// The file the deployment engine writes what it discovered into. What a person declared lives in the tracked appsettings.json instead.
// See decision-one-key-one-home-in-the-deploy-state-file.
public static class DeployState
{
    public const string FileName = "eve-deploy.result.json";
    public const string PreviousFileName = "eve-deploy.result.prev.json";
    public const string WritingFileName = "eve-deploy.result.writing";

    public const string DeclaredSection = "declared";
    public const string DiscoveredSection = "discovered";
    public const string RunIdKey = "timestamp";

    // Declared values are routed to DeclaredSettings, which is their home; this is kept so callers that set keys on one flat object still land each key in the right file.
    // clientSecret is included here though DeclaredSettings never writes it: a composer must still be refused for trying to put it in the discovered section.
    public static readonly string[] DeclaredKeys = [.. DeclaredSettings.Keys, DeclaredSettings.SecretKey];

    public static bool IsDeclared(string key) => DeclaredSettings.IsDeclared(key) || DeclaredSettings.IsSecret(key);

    // ---- locating -----------------------------------------------------------------------------

    // The deployment record lives with the repository's interface project, never under bin, obj or an installed package directory.
    public static string? FindPath(string fileName)
    {
        string candidate = HomePath(fileName);
        return File.Exists(candidate) ? candidate : null;
    }

    public static string HomePath(string fileName)
        => DeclaredSettings.FindPath() is { } settings
            ? Path.Combine(Path.GetDirectoryName(settings)!, "eve-interface", fileName)
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "eve",
                fileName);

    public static string ResolveWritePath() => HomePath(FileName);

    // ---- reading ------------------------------------------------------------------------------

    public sealed record Snapshot(string? RunId, JsonObject Declared, JsonObject Discovered, string? Path, string? Problem)
    {
        public static Snapshot Empty { get; } = new(null, [], [], null, null);

        // The config view: both as one object, not a merge with a winner, because DeclaredKeys keeps them disjoint.
        // If that stops being true this must return the conflict rather than silently prefer one.
        public JsonObject Flatten(out IReadOnlyList<string> conflicts)
        {
            var flat = new JsonObject();
            var collisions = new List<string>();

            foreach (var pair in Declared)
                flat[pair.Key] = pair.Value?.DeepClone();

            foreach (var pair in Discovered)
            {
                if (flat.ContainsKey(pair.Key))
                {
                    collisions.Add(pair.Key);
                    continue;
                }

                flat[pair.Key] = pair.Value?.DeepClone();
            }

            conflicts = collisions;
            return flat;
        }

        // Where eve's parts are: what Azure just answered, and the record only for a key it did not, since nothing writes the record any more
        // and an old address in it would point the app at a part that has been replaced.
        public Dictionary<string, string> WithLive(IReadOnlyDictionary<string, string> live)
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in Discovered)
                values[pair.Key] = pair.Value?.ToString() ?? string.Empty;
            foreach (var pair in live.Where(pair => !string.IsNullOrWhiteSpace(pair.Value)))
                values[pair.Key] = pair.Value;
            return values;
        }
    }

    // The two homes read as one view: what a person declared, from the tracked settings file, and what a deployment discovered, from this one.
    public static Snapshot Load()
    {
        var state = LoadFrom(Locate());
        var settings = DeclaredSettings.Load();

        return state with
        {
            Declared = settings.Declared(),
            Problem = state.Problem ?? settings.Problem
        };
    }

    public static string? Locate() => FindPath(FileName);

    // Split out from Load so a test can drive a file it wrote, and so the harnesses and the desktop
    // parse the same bytes the same way rather than each reaching for `discovered` themselves.
    public static Snapshot LoadFrom(string? path)
    {
        if (path is null)
            return Snapshot.Empty;

        try
        {
            if (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject root)
                return Snapshot.Empty with { Path = path, Problem = "its root is not a JSON object" };

            return new Snapshot(
                (root[RunIdKey] as JsonValue)?.GetValue<string>(),
                root[DeclaredSection] as JsonObject ?? [],
                root[DiscoveredSection] as JsonObject ?? [],
                path,
                null);
        }
        catch (Exception ex)
        {
            // No file and an unreadable file are different claims: a machine that has never deployed has no file, and a file that cannot be parsed is a fault.
            // See decision-a-failed-read-is-not-an-empty-result.
            return Snapshot.Empty with { Path = path, Problem = $"{ex.GetType().Name}: {ex.Message}" };
        }
    }

    // ---- writing ------------------------------------------------------------------------------

    // Replaces the state file through a sibling so a reader never sees a partial file; nothing a person declared is written here.
    // File.Move with overwrite rather than File.Replace, which throws when the destination does not exist on a first run.
    public static bool Write(string path, string? runId, JsonObject declared, JsonObject discovered, out string failure)
    {
        var declaredValues = new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase);

        foreach (var pair in declared)
        {
            // clientSecret is dropped rather than refused, because a caller that set it on a flat object does not know which file it would land in.
            if (!DeclaredSettings.IsSecret(pair.Key))
                declaredValues[pair.Key] = pair.Value?.DeepClone();
        }

        if (declaredValues.Count > 0 && !DeclaredSettings.Update(declaredValues, out failure))
            return false;

        string directory = Path.GetDirectoryName(path) ?? AppContext.BaseDirectory;
        string writing = Path.Combine(directory, WritingFileName);
        string previous = Path.Combine(directory, PreviousFileName);

        var root = new JsonObject
        {
            // The run identity is a field and not the filename; it identifies the run that produced the discovered section, so it sits above it.
            [RunIdKey] = runId,
            [DiscoveredSection] = discovered.DeepClone()
        };

        try
        {
            Directory.CreateDirectory(directory);

            File.WriteAllText(writing, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

            if (File.Exists(path))
                File.Move(path, previous, overwrite: true);

            File.Move(writing, path, overwrite: true);

            failure = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            failure = $"{ex.GetType().Name}: {ex.Message}";
            return false;
        }
        finally
        {
            TryDelete(writing);
        }
    }

    // Changes some values and leaves everything else alone; the caller does not choose a file, and each key is routed home by DeclaredKeys.
    // See decision-one-key-one-home-in-the-deploy-state-file.
    public static bool Update(Action<JsonObject> apply, out string failure)
    {
        lock (Writing)
            return UpdateLocked(apply, out failure);
    }

    // Deploy All runs rows together, and two read-modify-writes of one file that overlap would lose one of them.
    private static readonly object Writing = new();

    private static bool UpdateLocked(Action<JsonObject> apply, out string failure)
    {
        var snapshot = Load();

        if (snapshot.Problem is { } problem)
        {
            // Refuses rather than overwrites: this is the only record of both, and rebuilding it from a file that would not parse would lose everything else it holds.
            failure = $"{FileName} could not be read ({problem}), so it was not modified. Overwriting it would discard everything only this file holds.";
            return false;
        }

        var flat = snapshot.Flatten(out _);
        apply(flat);

        var declared = new JsonObject();
        var discovered = new JsonObject();

        foreach (var pair in flat)
            (IsDeclared(pair.Key) ? declared : discovered)[pair.Key] = pair.Value?.DeepClone();

        return Write(snapshot.Path ?? ResolveWritePath(), snapshot.RunId, declared, discovered, out failure);
    }

    // What a deployment run recorded, merged over what was already there, because steps capture values as they go that the run does not compose at the end.
    // A null is a deletion, so a step that ran and failed erases a name it can no longer vouch for; a step that did not run carries its value forward.
    public static bool RecordRun(string runId, JsonObject composed, out string failure)
    {
        lock (Writing)
            return RecordRunLocked(runId, composed, out failure);
    }

    private static bool RecordRunLocked(string runId, JsonObject composed, out string failure)
    {
        var snapshot = Load();

        if (snapshot.Problem is { } problem)
        {
            failure = $"{FileName} could not be read ({problem}), so this run was not recorded.";
            return false;
        }

        var discovered = snapshot.Discovered.DeepClone() as JsonObject ?? [];

        foreach (var pair in composed)
        {
            if (pair.Value is null)
                discovered.Remove(pair.Key);
            else
                discovered[pair.Key] = pair.Value.DeepClone();
        }

        // The composer must not reach into the other section. Asserted here rather than trusted,
        // because this is the one write that touches many keys at once.
        var offending = discovered.Select(pair => pair.Key).Where(IsDeclared).ToArray();

        if (offending.Length > 0)
        {
            failure = $"{string.Join(", ", offending)} belongs to the declared section and a deployment must not overwrite it.";
            return false;
        }

        // Nothing declared is passed through: a deployment records what it found and never rewrites what a person chose.
        return Write(snapshot.Path ?? ResolveWritePath(), runId, [], discovered, out failure);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // A leftover in-progress file is not worth failing a deployment over; the next write overwrites it.
        }
    }
}