namespace maas;

// One row in a model seat: a family labelled "{family} (latest)" over the id it resolves to, or a stored id outside the catalog.
// Immutable and free of WinUI so the selector can be driven by tests; there is no provider or readiness because the model is only a string sent with the turn.
public sealed class ModelRow
{
    public ModelRow(AnsweringModel model) => Model = model;

    public AnsweringModel Model { get; }

    // What the seat stores: the family, so the seat follows the family's newest model.
    public string StoredValue => Model.StoredValue;

    public string ModelId => Model.ModelId;

    public string ModelDisplayName => Model.DisplayName;

    // The dim second line, still called ProviderLine because the XAML binds that name by string at runtime.
    public string ProviderLine => Model.Note;

    // What the closed ComboBox shows when this row is the selection. Falls back to the model name,
    // never to an empty box.
    public override string ToString() => ModelDisplayName;
}