using System;
using System.Threading.Tasks;
using maas.Data;

namespace maas;

// The rate table a run's answers are priced with, kept on the desktop after its Budget page moved to the web interface, since Evaluations
// and run review still show a dollar figure for each answer.
public sealed partial class MainWindow
{
    private DataExplorerCostStore? _costStore;

    // Read once per session: money is derived on read, so a page that shows a dollar figure needs the rates get_cost prices with.
    private CostRateTable? _rates;

    // Best effort and never the reason a turn fails: an unreadable rate table leaves the rows unpriced.
    private async Task<CostRateTable> ReadRatesBestEffortAsync()
    {
        if (_rates != null)
            return _rates;

        try
        {
            InitializeCostStore();

            if (_costStore == null)
                return CostRateTable.Empty;

            _rates = await _costStore.QueryRatesAsync();
            return _rates;
        }
        catch (Exception ex)
        {
            _log.Error("The Rates table could not be read, so a run's answers stay unpriced: " + ex.Message);
            return CostRateTable.Empty;
        }
    }

    private void InitializeCostStore()
    {
        if (_costStore != null)
            return;

        string? queryUri = GetKustoQueryUri();
        string databaseName = GetKustoDatabase();

        if (string.IsNullOrWhiteSpace(queryUri) || string.IsNullOrWhiteSpace(databaseName))
        {
            _log.Error("Kusto cost queries are not configured; run prices cannot be read. Run the Azure Data Explorer step to capture dataExplorerQueryUri.");
            return;
        }

        if (_authService.Credential is null)
        {
            _log.Error("Data Explorer cost queries need the application registration; run prices cannot be read.");
            return;
        }

        // Table names come from the schema resolver, not a deploy capture, so queries cannot outlive the table names they target.
        _costStore = new DataExplorerCostStore(
            queryUri,
            databaseName,
            CostQuery.ResolveTableName(),
            CostQuery.ResolveRatesTableName(),
            _authService.Credential,
            // Resolved as InitializeTranscriptStore resolves it, so turns are counted from the table the Transcripts tab shows.
            Environment.GetEnvironmentVariable("MAAS_DATA_EXPLORER_TRANSCRIPTS_TABLE") ?? _authService.LocalConfig?.DataExplorerTranscriptsTable ?? EveTables.Transcripts);
    }

}
