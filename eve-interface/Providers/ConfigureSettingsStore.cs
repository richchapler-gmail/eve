using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using maas.Data;

namespace maas.Providers;

// The Configure tab's local settings; defaults come from their owners so the tab
// and the deploy cannot name different numbers. No daily budget: eve-documentation/DECISIONS.md#decision-spend-is-capped-upstream-not-by-process.
public sealed class ConfigureSettingsStore
{
    // The app's thinking, on by default because the app has always answered with the model's default, which is to think.
    public const string AppThinkingKey = "configure:appThinking";

    // Where the speaker is, so the Analyze function can read "tonight" as a wall clock. Seeded from
    // the PC rather than left blank, because a blank zone is a question nobody would think to answer.
    public const string SpeakerTimeZoneKey = "configure:speakerTimeZone";

    public const string DisplayTimeZoneKey = "configure:displayTimeZone";

    // How many rows Deploy All runs at once; read when a run starts, so a change takes effect on the next run.
    public const string DeployParallelStepsKey = "configure:deployParallelSteps";

    // Minutes without a turn that end the app's thread: eve-documentation/DECISIONS.md#decision-a-thread-ends-after-an-idle-gap-that-defaults-to-thirty-minutes
    public const string ThreadIdleMinutesKey = "configure:threadIdleMinutes";

    // The name the console's header shows; blank is MaaS, so a cleared box never leaves the header empty.
    public const string AssistantNameKey = "configure:assistantName";
    public const string DefaultAssistantName = maas.Data.AssistantNames.Default;
    public const int MostAssistantNameCharacters = maas.Data.AssistantNames.MostCharacters;

    // A day is the longest gap a thread may span, so a forgotten window cannot carry a thread for weeks.
    public const int MinimumThreadIdleMinutes = 1;
    public const int MaximumThreadIdleMinutes = 1440;

    private readonly Func<string, string?> _read;
    private readonly Action<string, string> _write;

    public ConfigureSettingsStore(Func<string, string?> read, Action<string, string> write)
    {
        _read = read ?? throw new ArgumentNullException(nameof(read));
        _write = write ?? throw new ArgumentNullException(nameof(write));
    }

    public string AppThinking
        => ModelThinking.IsAllowed(_read(AppThinkingKey)) ? ModelThinking.Normalize(_read(AppThinkingKey)) : ModelThinking.On;

    public void SaveAppThinking(bool on) => _write(AppThinkingKey, on ? ModelThinking.On : ModelThinking.Off);

    public string SpeakerTimeZone
    {
        get
        {
            string? stored = Trimmed(_read(SpeakerTimeZoneKey));

            return SpeakerTimeZoneSettings.IsAllowed(stored)
                ? SpeakerTimeZoneSettings.Normalize(stored)
                : SpeakerTimeZoneSettings.FromThisComputer();
        }
    }

    public string SpeakerTimeZoneText => SpeakerTimeZone;

    public string AssistantName => Trimmed(_read(AssistantNameKey)) ?? DefaultAssistantName;

    public SettingSaveResult SaveAssistantName(string raw)
    {
        string name = Trimmed(raw) ?? DefaultAssistantName;
        if (name.Length > MostAssistantNameCharacters)
            return SettingSaveResult.Refused($"A name is at most {MostAssistantNameCharacters} characters; {name.Length} was not saved.");
        _write(AssistantNameKey, name);
        return SettingSaveResult.Saved(name);
    }

    public string DisplayTimeZone
    {
        get
        {
            string? stored = Trimmed(_read(DisplayTimeZoneKey));

            return DisplayTimeZoneSettings.IsAllowed(stored)
                ? DisplayTimeZoneSettings.Normalize(stored)
                : DisplayTimeZoneSettings.DefaultZone;
        }
    }

    public string DisplayTimeZoneText => DisplayTimeZone;

    public int DeployParallelSteps
        => ReadInt(DeployParallelStepsKey, DeployConcurrency.DefaultSteps, DeployConcurrency.StepsIsAllowed);

    public int ThreadIdleMinutes
        => ReadInt(ThreadIdleMinutesKey, ThreadModes.DefaultIdleMinutes, ThreadIdleMinutesIsAllowed);

    public string ThreadIdleMinutesText => ThreadIdleMinutes.ToString(CultureInfo.InvariantCulture);

    public SettingSaveResult SaveThreadIdleMinutes(string raw)
        => SaveInt(
            ThreadIdleMinutesKey,
            raw,
            ThreadIdleMinutesIsAllowed,
            value => $"Thread idle minutes must be from {MinimumThreadIdleMinutes} to {MaximumThreadIdleMinutes}; {value} was not saved.",
            "Thread idle minutes");

    public static bool ThreadIdleMinutesIsAllowed(int value) => value is >= MinimumThreadIdleMinutes and <= MaximumThreadIdleMinutes;

    public string DeployParallelStepsText => DeployParallelSteps.ToString(CultureInfo.InvariantCulture);

    public SettingSaveResult SaveDeployParallelSteps(string raw)
        => SaveInt(
            DeployParallelStepsKey,
            raw,
            DeployConcurrency.StepsIsAllowed,
            DeployConcurrency.StepsRefusal,
            "Concurrent Deploys");

    // Each catalog model's price as Configure holds it, under ModelRateSettings.KeyFor(model); a model never edited reads as its list price.
    // The catalog is passed in because eve-functions compiles this file without the manifest reader.
    public IReadOnlyList<ModelRateSetting> ModelRatesFor(IEnumerable<CatalogModel> catalog)
        => catalog
            .Select(model => ModelRateSettings.Read(model, StoredModelRate(model)))
            .ToArray();

    // The legacy key is read only while the current one is empty, and the next edit writes the current one.
    private string? StoredModelRate(CatalogModel model)
        => Trimmed(_read(ModelRateSettings.KeyFor(model.Model))) ?? Trimmed(_read(ModelRateSettings.LegacyKeyFor(model.Model)));

    // A changed price stamps Last updated with now; an unchanged one writes nothing, so Last updated keeps meaning "the price changed".
    public SettingSaveResult SaveModelRate(CatalogModel model, ModelRatePart part, string raw, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(model);

        string label = $"{model.DisplayName} {ModelRateSettings.Label(part)}";

        if (ModelRateSettings.RefusalForPrice(raw, label, out decimal price) is string reason)
            return SettingSaveResult.Refused(reason);

        var current = ModelRateSettings.Read(model, StoredModelRate(model));
        var next = ModelRateSettings.Stamp(current, part, price, now);

        if (!ReferenceEquals(next, current))
            _write(ModelRateSettings.KeyFor(model.Model), ModelRateSettings.Format(next.Prices, next.LastUpdated));

        return SettingSaveResult.Saved(ModelRateSettings.Text(price));
    }

    public SettingSaveResult SaveSpeakerTimeZone(string raw)
    {
        string? trimmed = Trimmed(raw);

        if (SpeakerTimeZoneSettings.RefusalFor(trimmed) is string reason)
            return SettingSaveResult.Refused(reason);

        string normalized = SpeakerTimeZoneSettings.Normalize(trimmed);
        _write(SpeakerTimeZoneKey, normalized);
        return SettingSaveResult.Saved(normalized);
    }

    public SettingSaveResult SaveDisplayTimeZone(string raw)
    {
        string? trimmed = Trimmed(raw);

        if (DisplayTimeZoneSettings.RefusalFor(trimmed) is string reason)
            return SettingSaveResult.Refused(reason);

        string normalized = DisplayTimeZoneSettings.Normalize(trimmed);
        _write(DisplayTimeZoneKey, normalized);
        return SettingSaveResult.Saved(normalized);
    }

    private int ReadInt(string key, int fallback, Func<int, bool> allowed)
        => int.TryParse(Trimmed(_read(key)), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) && allowed(value)
            ? value
            : fallback;

    // A value that does not parse at all is refused in the same breath as one out of range, because to
    // the person who typed it they are the same mistake: the box did not take what they meant.
    private SettingSaveResult SaveInt(
        string key,
        string raw,
        Func<int, bool> allowed,
        Func<int, string> refusal,
        string label)
    {
        string? trimmed = Trimmed(raw);

        if (!int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
            return SettingSaveResult.Refused($"{label} must be a whole number; \"{trimmed ?? string.Empty}\" was not saved.");

        if (!allowed(parsed))
            return SettingSaveResult.Refused(refusal(parsed));

        _write(key, parsed.ToString(CultureInfo.InvariantCulture));
        return SettingSaveResult.Saved(parsed);
    }

    private static string? Trimmed(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

// A record rather than a bool because the reason is the point; Text as well as Value because not every
// setting on this tab is a number.
public readonly record struct SettingSaveResult(bool Accepted, int Value, string Text, string Reason)
{
    public static SettingSaveResult Saved(int value) => new(true, value, value.ToString(CultureInfo.InvariantCulture), string.Empty);

    public static SettingSaveResult Saved(string text) => new(true, 0, text, string.Empty);

    public static SettingSaveResult Refused(string reason) => new(false, 0, string.Empty, reason);
}
