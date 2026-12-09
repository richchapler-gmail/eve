using System;
using System.Collections.ObjectModel;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;
using maas.Data;
using maas.Providers;
using maas.Deploy;

namespace maas;

// Submit and Judge each have a model seat, side by side on Models as Response and Judge: Submit is the app's, and Judge's travels with each trial queued.
public sealed partial class MainWindow
{
    // One row list per call rather than one shared list, because a ComboBox takes ownership of its
    // ItemsSource selection and two boxes over one collection would move together.
    private readonly Dictionary<string, ObservableCollection<ModelRow>> _modelRows =
        ModelCalls.All.ToDictionary(call => call, _ => new ObservableCollection<ModelRow>(), StringComparer.Ordinal);

    // Held rather than read off the ComboBoxes, so a selection changed mid-turn cannot move the model a running turn is on.
    private readonly Dictionary<string, ModelRow?> _lastAppliedModelRow =
        ModelCalls.All.ToDictionary(call => call, _ => (ModelRow?)null, StringComparer.Ordinal);

    // Stops a selection this class makes on its own behalf - restoring the remembered choice at
    // launch - from being recorded a second time as a person's choice.
    private bool _isApplyingModelSelection;

    private ComboBox BoxFor(string call) => call switch
    {
        ModelCalls.Submit => SubmitModelComboBox,
        ModelCalls.Judge => JudgeModelComboBox,
        _ => throw new ArgumentOutOfRangeException(nameof(call), call, "That is not one of the model calls."),
    };

    // Fills both dropdowns with one row per catalog family and selects each call's remembered family, or the default family.
    private Task LoadModelRowsAsync()
    {
        var catalog = DeployManifest.Catalog();
        var choices = ModelChoices.From(catalog);

        foreach (string call in ModelCalls.All)
            Fill(call, catalog, choices);

        ShowBaselineOnTheSettingsTab(catalog);
        return Task.CompletedTask;
    }

    private void Fill(string call, ModelCatalog catalog, IReadOnlyList<AnsweringModel> choices)
    {
        var rows = _modelRows[call];
        rows.Clear();

        foreach (var model in choices)
            rows.Add(new ModelRow(model));

        string? remembered = ReadRememberedModelId(call) ?? (call == ModelCalls.Judge ? ResponseJudge.DefaultFamily : null);

        // Kept selected and named as outside the catalog rather than moved to the default, so a person sees the seat Deploy and the turns will use.
        if (ModelChoices.StoredOutsideCatalog(catalog, remembered) is string outside)
        {
            rows.Add(new ModelRow(ModelChoices.OutsideCatalog(outside)));
            _log.Warn($"The {ModelCalls.HeaderFor(call)} seat is set to {outside}, which no family in the manifest's models covers, so Model Rates does not price it. Choose a family on Configure.");
        }

        var row = RowFor(rows, catalog, remembered);

        bool wasApplying = _isApplyingModelSelection;
        _isApplyingModelSelection = true;

        try
        {
            var box = BoxFor(call);
            box.ItemsSource = rows;
            box.SelectedItem = row;
            _lastAppliedModelRow[call] = row;
        }
        finally
        {
            _isApplyingModelSelection = wasApplying;
        }
    }

    // The baseline is stated on the tab rather than left to be inferred from which row happens to be
    // selected, because a tab where every dropdown was overridden would otherwise name no baseline at all.
    private void ShowBaselineOnTheSettingsTab(ModelCatalog catalog)
        => SettingsBaselineTextBlock.Text =
            $"The baseline is {ModelCatalog.Label(catalog.DefaultFamily)}, {catalog.DefaultModel} today. Each seat runs its family's newest model, "
            + "resolved when a desktop turn is sent or a trial is queued; every turn records the exact model it ran on.";

    private void PopulateConfigureSettingsBoxes()
    {
        PopulateModelRateCards();

        // A dropdown rather than a typed field, because a zone Data Explorer does not know fails the whole Analyze call.
        PopulateTimeZoneChoices();
    }

    // Rebuilt rather than bound, so a stored value is always in the list; _speakerZoneFilling keeps the
    // SelectionChanged that filling raises from being read as a person choosing.
    private bool _speakerZoneFilling;

    private void PopulateTimeZoneChoices()
    {
        string display = ConfigureSettings.DisplayTimeZoneText;
        string current = ConfigureSettings.SpeakerTimeZoneText;

        if (string.IsNullOrWhiteSpace(display))
            display = DisplayTimeZoneSettings.DefaultZone;

        if (string.IsNullOrWhiteSpace(current))
            current = SpeakerTimeZoneSettings.FromThisComputer();

        _speakerZoneFilling = true;

        try
        {
            DisplayTimeZoneComboBox.ItemsSource = DisplayTimeZoneSettings.Choices(display);
            DisplayTimeZoneComboBox.SelectedItem = display;
            SpeakerTimeZoneComboBox.ItemsSource = SpeakerTimeZoneSettings.Choices(current);
            SpeakerTimeZoneComboBox.SelectedItem = current;
        }
        finally
        {
            _speakerZoneFilling = false;
        }
    }

    private void DisplayTimeZoneComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_speakerZoneFilling)
            return;

        if (DisplayTimeZoneComboBox.SelectedItem is not string chosen)
            return;

        var result = ConfigureSettings.SaveDisplayTimeZone(chosen);
        if (result.Accepted)
            DisplayClock.TimeZone = result.Text;

        SaveConfigureSetting(
            result,
            "The display time zone",
            "Every tab uses it the next time its rows are drawn; stored timestamps and KQL queries stay UTC.");
    }

    private void SpeakerTimeZoneComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_speakerZoneFilling)
            return;

        if (SpeakerTimeZoneComboBox.SelectedItem is not string chosen)
            return;

        SaveConfigureSetting(
            ConfigureSettings.SaveSpeakerTimeZone(chosen),
            "The speaker's time zone",
            "A remembered turn's time is read in it.");
    }

    // One card per catalog model; a saved change rebuilds the cards so Last updated shows the new stamp.
    private void PopulateModelRateCards()
    {
        double child = DeploySetting.ChildFontSize;
        var cards = new List<ModelRateCard>();

        foreach (var setting in ModelRateCards.CheapestFirst(ConfigureSettings.ModelRatesFor(DeployManifest.CatalogModels())))
        {
            var model = setting.Model;
            var prices = new List<DeploySetting>();

            foreach (var part in ModelRateSettings.Parts)
            {
                var savedPart = part;
                prices.Add(new DeploySetting(
                    ModelRateCards.ShortLabel(part),
                    ModelRateSettings.Text(setting.Prices.Of(part)),
                    false,
                    "$",
                    child,
                    value =>
                    {
                        var result = ConfigureSettings.SaveModelRate(model, savedPart, value, DateTimeOffset.UtcNow);
                        SaveConfigureSetting(result, $"{model.DisplayName} {ModelRateSettings.Label(savedPart)}", ModelRatesReachTheTableNote);
                        if (result.Accepted)
                            PopulateModelRateCards();
                    }));
            }

            string lastUpdated = ModelRateCards.LastUpdatedLine(setting, DisplayClock.TimeZone);
            cards.Add(new ModelRateCard(setting, prices, lastUpdated));
        }

        ConfigureModelRateCardItems.ItemsSource = cards;
    }

    // Past calls keep the price in force when they ran, because Rates rows are appended and never changed.
    private const string ModelRatesReachTheTableNote =
        "A changed price reaches the Rates table as a new row at the next Deploy All, dated by Last updated.";

    private void SaveConfigureSetting(SettingSaveResult result, string label, string note)
    {
        if (!result.Accepted)
        {
            _log.Warn(result.Reason);
            PopulateConfigureSettingsBoxes();
            return;
        }

        _log.Info($"{label} set to {result.Text}. {note}");
    }

    // The remembered family's row, an exact id's family row, the outside-catalog row Fill added, or the default family's row when nothing is stored.
    private static ModelRow RowFor(ObservableCollection<ModelRow> rows, ModelCatalog catalog, string? stored)
    {
        string? wanted = catalog.FamilyOf(stored) ?? (string.IsNullOrWhiteSpace(stored) ? catalog.DefaultFamily : stored.Trim());

        foreach (var row in rows)
        {
            if (string.Equals(row.StoredValue, wanted, StringComparison.OrdinalIgnoreCase))
                return row;
        }

        return rows[0];
    }

    // Choosing is recording: a model that cannot answer fails its own call in the function it was sent to.
    private void SubmitModelComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        => Chose(ModelCalls.Submit);

    private void JudgeModelComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        => Chose(ModelCalls.Judge);

    private void Chose(string call)
    {
        if (_isApplyingModelSelection)
            return;

        if (BoxFor(call).SelectedItem is not ModelRow row)
            return;

        _lastAppliedModelRow[call] = row;
        RememberModelSelection(call, row);

        string header = ModelCalls.HeaderFor(call);

        if (call == ModelCalls.Judge)
        {
            _log.Info($"{header} set to {row.ModelDisplayName}, {row.ModelId} today. It travels with the next trial queued; trials already queued keep the judge they were queued with.");
            return;
        }

        string baseline = DeployManifest.Catalog().DefaultModel;
        _log.Info(AnsweringModels.SourceOf(row.ModelId, baseline) == AnsweringModels.BaselineSource
            ? $"{header} is back on the baseline, {row.ModelDisplayName}, {row.ModelId} today."
            : $"{header} set to {row.ModelDisplayName}, {row.ModelId} today. It travels with the next desktop turn.");
    }

    // What this turn sends for each call: the row's family resolved now. The fallback itself lives in
    // ModelSelectionStore.ModelForTurn, where a test can reach it; this only supplies the row.
    private string ModelForThisTurn(string call)
        => ModelSelectionStore.ModelForTurn(DeployManifest.Catalog(), _lastAppliedModelRow[call]?.StoredValue);

    // The Judge seat as a trial is queued: its family resolved now, Sonnet while the seat was never chosen.
    private string JudgeModelForTrial(ModelCatalog catalog)
        => catalog.ModelFor(_lastAppliedModelRow[ModelCalls.Judge]?.StoredValue ?? ReadRememberedModelId(ModelCalls.Judge) ?? ResponseJudge.DefaultFamily);

    // The per-turn Submit seat is read once so a selection change cannot alter a running turn.
    private Dictionary<string, string> ModelsForThisTurn()
        => ModelCalls.PerTurn.ToDictionary(call => call, ModelForThisTurn, StringComparer.Ordinal);
}
