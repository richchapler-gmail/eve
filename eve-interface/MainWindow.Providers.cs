using System;
using Windows.Storage;
using maas.Providers;

namespace maas;

// Where each model call's chosen model is remembered; a model is a string passed to a function in the function app, so only the choice is stored.
public sealed partial class MainWindow
{
    // LocalSettings only, not SaveLocalSetting, which also writes a user environment variable that a model choice does not need.
    private ModelSelectionStore SelectionStore => _selectionStore ??= new ModelSelectionStore(read: LocalSetting.Read, write: LocalSetting.Write);

    private ModelSelectionStore? _selectionStore;

    // The Configure tab's values, persisted the same way as the model dropdowns above: one key
    // each in LocalSettings, so the deploy can read back what a person typed directly.
    private ConfigureSettingsStore ConfigureSettings => _configureSettings ??= new ConfigureSettingsStore(read: LocalSetting.Read, write: LocalSetting.Write);

    private ConfigureSettingsStore? _configureSettings;

    // Records one model call's choice so a restart restores it.
    private void RememberModelSelection(string call, ModelRow row)
    {
        try
        {
            SelectionStore.SaveCallModel(call, row.StoredValue);
            _log.Info($"Remembered the {ModelCalls.HeaderFor(call)} seat: {row.StoredValue}.");
        }
        catch (Exception ex)
        {
            // A settings store that will not write is not a reason to lose the choice that was just
            // made. It holds for this session and the next launch falls back to the default family.
            _log.Error($"Could not remember the {ModelCalls.HeaderFor(call)} model selection. {ex.Message}");
        }
    }

    // One model call's remembered model id, or null. NOTHING IS WIRED BY THIS - it only tells that call's
    // dropdown which row to show, and the row only decides what string the next turn sends.
    private string? ReadRememberedModelId(string call)
    {
        try
        {
            return SelectionStore.ReadCallModel(call);
        }
        catch (Exception ex)
        {
            _log.Error($"Could not read the remembered {ModelCalls.HeaderFor(call)} model selection. {ex.Message}");
            return null;
        }
    }

    // The one route's name, for the stored provider field and for anything reporting where answers
    // come from. It is the function, because the function is the answer.
    private const string AnsweringRouteId = "evefunction_process";
}