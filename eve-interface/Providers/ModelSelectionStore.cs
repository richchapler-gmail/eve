using System;
using maas.Data;

namespace maas.Providers;

// Which model each call was last set to, so a restart does not undo a choice.
// It takes delegates rather than reading ApplicationData so the type can be linked into eve-tests, and it does not touch the user environment.
public sealed class ModelSelectionStore
{
    public const string ModelKey = "selectedModelId";

    private readonly Func<string, string?> _read;
    private readonly Action<string, string> _write;

    public ModelSelectionStore(Func<string, string?> read, Action<string, string> write)
    {
        _read = read ?? throw new ArgumentNullException(nameof(read));
        _write = write ?? throw new ArgumentNullException(nameof(write));
    }

    // One key per model call, because a single key would restore one call's model into all five dropdowns.
    public static string CallModelKey(string call)
    {
        if (string.IsNullOrWhiteSpace(call))
            throw new ArgumentException("A call-scoped selection must name a model call.", nameof(call));

        return $"{ModelKey}:{call.Trim()}";
    }

    public string? ReadCallModel(string call) => Trimmed(_read(CallModelKey(call)));

    // WHAT A TURN SENDS FOR A CALL: the exact id the seat's family resolves to as the turn is sent, never empty,
    // so the configuration row can say what it ran on. eve-documentation/DECISIONS.md#decision-the-model-catalog-declares-the-choices-and-their-prices
    public static string ModelForTurn(ModelCatalog catalog, string? seat)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return catalog.ModelFor(seat);
    }

    // The seat stores a family, or an id outside the catalog that a person chose before seats named families.
    public void SaveCallModel(string call, string seat)
    {
        if (string.IsNullOrWhiteSpace(seat))
            throw new ArgumentException("A stored selection must name a family or a model.", nameof(seat));

        _write(CallModelKey(call), seat.Trim());
    }

    private static string? Trimmed(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
