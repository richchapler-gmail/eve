using System.Globalization;
using System.Text.RegularExpressions;
using maas.Data;

namespace maas.Tests;

// The cost ledger, executed against linked dependency-free types with no network, so what runs is the code the desktop runs.
// Calls are priced at the rate in force when they ran, unpriced is not free, and the query text names only columns the schema creates.
public sealed class CostLedgerTests
{
    private static readonly DateTimeOffset March = new(2026, 3, 10, 12, 0, 0, TimeSpan.Zero);

    private static CostRate Rate(string model, DateTimeOffset from, decimal input, decimal write, decimal read, decimal output)
        => new(model, from, input, write, read, output);

    private static CostEntry Call(
        DateTimeOffset when,
        string model = "claude-sonnet-5",
        int input = 1_000_000,
        int write = 0,
        int read = 0,
        int output = 0,
        string caller = CostCallers.Generation,
        string channel = CostChannels.RetiredUserDataFunction,
        bool measured = true)
        => new(when, caller, channel, model, input, write, read, output, measured);

    // A call is priced at the rate in force when it ran, so a price change does not rewrite past costs.
    [Fact]
    public void A_call_is_priced_at_the_rate_in_force_when_it_ran_not_the_newest_one()
    {
        var rates = new CostRateTable(
        [
            Rate("m", new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), 3m, 0m, 0m, 0m),
            Rate("m", new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero), 9m, 0m, 0m, 0m)
        ]);

        var ledger = new CostLedger(rates);

        // A million fresh input tokens, so the price is exactly the per-million rate.
        Assert.Equal(3m, ledger.Price(Call(March, "m")).Cost);
        Assert.Equal(9m, ledger.Price(Call(new DateTimeOffset(2026, 7, 1, 0, 0, 0, TimeSpan.Zero), "m")).Cost);
    }

    // The Rates table as Data Explorer answers it, read the one way the Costs tab and the Model Rates deploy row both read it.
    [Fact]
    public void The_rates_answer_parses_into_priceable_rows_and_skips_a_row_with_no_model()
    {
        var rates = CostRateTable.ParseRates("""
            [{"TableKind":"PrimaryResult",
              "Columns":[{"ColumnName":"Model"},{"ColumnName":"EffectiveFrom"},{"ColumnName":"InputPerMillion"},
                         {"ColumnName":"CacheWritePerMillion"},{"ColumnName":"CacheReadPerMillion"},{"ColumnName":"OutputPerMillion"}],
              "Rows":[["claude-sonnet-5","2026-01-01T00:00:00Z",3.0,3.75,0.3,15.0],
                      [null,"2026-01-01T00:00:00Z",9.0,0,0,0]]}]
            """);

        var sonnet = rates.Resolve("claude-sonnet-5", March);

        Assert.Equal(1, rates.Count);
        Assert.NotNull(sonnet);
        Assert.Equal(3.75m, sonnet.CacheWritePerMillion);
    }

    // The boundary belongs to the new rate. A rate "effective from" an instant is in force at that
    // instant, not from the tick after it.
    [Fact]
    public void A_rate_is_in_force_at_the_instant_it_takes_effect()
    {
        var effective = new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);
        var ledger = new CostLedger(new CostRateTable([Rate("m", effective, 9m, 0m, 0m, 0m)]));

        Assert.Equal(9m, ledger.Price(Call(effective, "m")).Cost);
        Assert.Null(ledger.Price(Call(effective.AddTicks(-1), "m")).Cost);
    }

    // An alias goes out, a dated snapshot comes back, and the ledger records what RAN. A table that
    // needed an exact row per snapshot would stop pricing the day Anthropic rolled one.
    [Fact]
    public void A_family_rate_prices_a_dated_snapshot_of_that_family()
    {
        var ledger = new CostLedger(new CostRateTable([Rate("claude-sonnet-5", March.AddYears(-1), 3m, 0m, 0m, 0m)]));

        Assert.Equal(3m, ledger.Price(Call(March, "claude-sonnet-5-20250930")).Cost);
    }

    // A snapshot's own rate beats its family's, so a model priced apart is priced right.
    [Fact]
    public void A_specific_snapshot_rate_beats_the_family_rate_it_sits_under()
    {
        var ledger = new CostLedger(new CostRateTable(
        [
            Rate("claude-sonnet-5", March.AddYears(-1), 3m, 0m, 0m, 0m),
            Rate("claude-sonnet-5-20250930", March.AddYears(-1), 7m, 0m, 0m, 0m)
        ]));

        Assert.Equal(7m, ledger.Price(Call(March, "claude-sonnet-5-20250930")).Cost);
    }

    // The boundary rule. Without it `claude-opus-5` would price `claude-opus-50`, which is a
    // different model at a different price and would look entirely plausible in the total.
    [Fact]
    public void A_prefix_only_matches_at_a_separator()
    {
        var ledger = new CostLedger(new CostRateTable([Rate("claude-opus-5", March.AddYears(-1), 3m, 0m, 0m, 0m)]));

        Assert.Null(ledger.Price(Call(March, "claude-opus-50")).Cost);
        Assert.Equal(3m, ledger.Price(Call(March, "claude-opus-5-20260101")).Cost);
    }

    // A blended input rate would make a cached prompt and an uncached one indistinguishable in the total, which is the comparison caching exists to win.
    [Fact]
    public void The_three_input_rates_are_applied_to_their_own_portions()
    {
        var ledger = new CostLedger(new CostRateTable([Rate("m", March.AddYears(-1), 3m, 3.75m, 0.30m, 15m)]));

        // 1,000,000 input of which 600,000 was written to cache and 300,000 read from it, leaving
        // 100,000 fresh. Plus 200,000 output.
        var priced = ledger.Price(Call(March, "m", input: 1_000_000, write: 600_000, read: 300_000, output: 200_000));

        decimal expected = (0.1m * 3m) + (0.6m * 3.75m) + (0.3m * 0.30m) + (0.2m * 15m);
        Assert.Equal(expected, priced.Cost);
    }

    // The cache figures are a BREAKDOWN of input, not an addition to it. If they were added, this
    // call would be charged for 1.9M input tokens instead of 1M.
    [Fact]
    public void The_cache_counts_are_carved_out_of_input_rather_than_added_to_it()
    {
        var entry = Call(March, input: 1_000_000, write: 600_000, read: 300_000);

        Assert.Equal(100_000, entry.UncachedInputTokens);
        Assert.False(entry.HasImpossibleSplit);
    }

    // A provider reporting cache numbers larger than the total would otherwise produce a NEGATIVE
    // charge, and a negative row in a monthly total is far harder to notice than a zero one.
    [Fact]
    public void An_impossible_split_clamps_at_zero_and_says_so()
    {
        var entry = Call(March, input: 100, write: 90, read: 90);

        Assert.Equal(0, entry.UncachedInputTokens);
        Assert.True(entry.HasImpossibleSplit);
    }

    // A call with no rate is unpriced, never free.
    [Fact]
    public void A_call_with_no_rate_is_unpriced_rather_than_zero()
    {
        var priced = new CostLedger(CostRateTable.Empty).Price(Call(March));

        Assert.Null(priced.Cost);
        Assert.False(priced.IsPriced);
        Assert.Equal("unpriced", priced.DisplayCost);
    }

    // A total with an unpriced call in it says at least, since the real cost is higher.
    [Fact]
    public void A_total_containing_an_unpriced_call_is_a_floor_and_says_at_least()
    {
        var rates = new CostRateTable([Rate("priced", March.AddYears(-1), 3m, 0m, 0m, 0m)]);

        var summary = new CostLedger(rates).Summarize(
            [Call(March, "priced"), Call(March, "unknown-model")],
            March);

        Assert.Equal(3m, summary.Today.Cost);
        Assert.Equal(2, summary.Today.CallCount);
        Assert.Equal(1, summary.Today.UnpricedCount);
        Assert.False(summary.Today.IsComplete);
        Assert.StartsWith("at least ", summary.Today.Display());
    }

    // A reply with no usage block is an unmeasured call, not a free one, so the total is a floor for a second and independent reason.
    [Fact]
    public void An_unmeasured_call_is_counted_separately_from_an_unpriced_one()
    {
        var rates = new CostRateTable([Rate("m", March.AddYears(-1), 3m, 0m, 0m, 0m)]);

        var summary = new CostLedger(rates).Summarize(
            [Call(March, "m", input: 0, measured: false)],
            March);

        Assert.Equal(0, summary.Today.UnpricedCount);
        Assert.Equal(1, summary.Today.UnmeasuredCount);
        Assert.False(summary.Today.IsComplete);
    }

    // A model with no rate must still appear as a row. Dropping it would hide the very thing that
    // needs a rate entered.
    [Fact]
    public void An_unpriced_model_is_still_a_group()
    {
        var summary = new CostLedger(CostRateTable.Empty).Summarize([Call(March, "unknown-model")], March);

        Assert.Equal("unknown-model", Assert.Single(summary.ByModel).Name);
    }

    // No rates at all is reported as no rates, not as a zero bill.
    [Fact]
    public void An_empty_rate_table_is_reported_as_such_rather_than_as_a_zero_bill()
    {
        var summary = new CostLedger(CostRateTable.Empty).Summarize([Call(March)], March);

        Assert.True(summary.HasNoRates);
        Assert.Equal(0, summary.RateCount);
    }

    // Today and this month are counted in the reader's own offset, so a late call lands on the day it was made.
    [Fact]
    public void Today_and_this_month_are_measured_in_the_readers_own_offset()
    {
        // A call at 23:30 local on the 9th is 06:30 UTC on the 10th, and a day boundary computed in UTC would count it as today; a reader's day ends at their midnight.
        var offset = TimeSpan.FromHours(-7);
        var now = new DateTimeOffset(2026, 3, 10, 0, 30, 0, offset);
        var lateYesterday = new DateTimeOffset(2026, 3, 9, 23, 30, 0, offset);

        var rates = new CostRateTable([Rate("m", March.AddYears(-1), 3m, 0m, 0m, 0m)]);
        var summary = new CostLedger(rates).Summarize([Call(now, "m"), Call(lateYesterday, "m")], now);

        Assert.Equal(1, summary.Today.CallCount);
        Assert.Equal(2, summary.Month.CallCount);
    }

    // A call at midnight belongs to the day that starts then.
    [Fact]
    public void A_call_at_exactly_midnight_belongs_to_the_day_that_starts_then()
    {
        var now = new DateTimeOffset(2026, 3, 10, 9, 0, 0, TimeSpan.Zero);
        var midnight = CostLedger.StartOfDay(now);

        var summary = new CostLedger(CostRateTable.Empty).Summarize([Call(midnight)], now);

        Assert.Equal(1, summary.Today.CallCount);
    }

    // Last month's calls are listed but not in this month's total.
    [Fact]
    public void Last_months_calls_are_not_in_this_months_total()
    {
        var now = new DateTimeOffset(2026, 3, 10, 9, 0, 0, TimeSpan.Zero);
        var lastMonth = CostLedger.StartOfMonth(now).AddTicks(-1);

        var summary = new CostLedger(CostRateTable.Empty).Summarize([Call(lastMonth), Call(now)], now);

        Assert.Equal(1, summary.Month.CallCount);
        Assert.Equal(2, summary.Calls.Count);
    }

    // Calls show newest first whatever order they arrive in.
    [Fact]
    public void Calls_are_newest_first_whatever_order_they_arrive_in()
    {
        var older = Call(March.AddHours(-3));
        var newer = Call(March);

        var summary = new CostLedger(CostRateTable.Empty).Summarize([older, newer], March);

        Assert.Equal(newer.Timestamp, summary.Calls[0].Entry.Timestamp);
    }

    // Groups are ordered by spend, biggest first, and ties keep a stable order, so the list does not shuffle on refresh.
    [Fact]
    public void Groups_are_ordered_by_spend_and_break_ties_stably()
    {
        var rates = new CostRateTable(
        [
            Rate("cheap", March.AddYears(-1), 1m, 0m, 0m, 0m),
            Rate("dear", March.AddYears(-1), 10m, 0m, 0m, 0m)
        ]);

        var summary = new CostLedger(rates).Summarize(
            [Call(March, "cheap"), Call(March, "dear"), Call(March, "cheap")],
            March);

        Assert.Equal(["dear", "cheap"], summary.ByModel.Select(group => group.Name));
    }

    // A call with no caller is grouped as unattributed, never dropped from the total.
    [Fact]
    public void A_call_with_no_caller_is_grouped_as_unattributed_rather_than_dropped()
    {
        var summary = new CostLedger(CostRateTable.Empty).Summarize([Call(March, caller: "")], March);

        Assert.Equal("(unattributed)", Assert.Single(summary.ByCaller).Name);
    }

    // The breakdown panels cover the month the header covers, or they would break a month's total into all of history.
    [Fact]
    public void The_panels_cover_the_month_the_header_covers()
    {
        var now = new DateTimeOffset(2026, 3, 10, 9, 0, 0, TimeSpan.Zero);
        var lastMonth = CostLedger.StartOfMonth(now).AddTicks(-1);

        var rates = new CostRateTable([Rate("m", now.AddYears(-1), 3m, 0m, 0m, 0m)]);

        var summary = new CostLedger(rates).Summarize(
            [Call(lastMonth, "m"), Call(now, "m"), Call(now, "m")],
            now);

        Assert.Equal(summary.Month.Cost, summary.ByModel.Sum(group => group.Total.Cost));
        Assert.Equal(summary.Month.CallCount, summary.ByModel.Sum(group => group.Total.CallCount));
        Assert.Equal(summary.Month.Cost, summary.ByCaller.Sum(group => group.Total.Cost));
        Assert.Equal(summary.Month.CallCount, summary.ByCaller.Sum(group => group.Total.CallCount));

        // The call list is still everything, because it is the evidence rather than the breakdown.
        Assert.Equal(3, summary.Calls.Count);
    }

    // One row per model, whichever alias the call was made with, so "what did Haiku cost" has one answer.
    [Fact]
    public void A_dated_snapshot_and_its_undated_alias_are_one_row()
    {
        var rates = new CostRateTable([Rate("claude-haiku-4-5", March.AddYears(-1), 1m, 0m, 0m, 0m)]);

        var summary = new CostLedger(rates).Summarize(
            [Call(March, "claude-haiku-4-5"), Call(March, "claude-haiku-4-5-20251001")],
            March);

        var haiku = Assert.Single(summary.ByModel);

        Assert.Equal("claude-haiku-4-5", haiku.Name);
        Assert.Equal(2, haiku.Total.CallCount);
        Assert.Equal(summary.Month.Cost, haiku.Total.Cost);
    }

    // A model that is not a dated snapshot keeps every character of its name, so the rule cannot
    // quietly merge two models that merely end in digits.
    [Theory]
    [InlineData("claude-haiku-4-5-20251001", "claude-haiku-4-5")] // the dated snapshot this was written for
    [InlineData("claude-haiku-4-5", "claude-haiku-4-5")]          // the undated alias, untouched
    [InlineData("gpt-5-mini", "gpt-5-mini")]                      // a name ending in a word, untouched
    [InlineData("model-1234", "model-1234")]                      // four trailing digits is not a date
    [InlineData("", "")]                                          // an unnamed model stays unnamed
    public void Only_a_dated_snapshot_suffix_is_collapsed(string stored, string expected)
        => Assert.Equal(expected, CostModelVocabulary.Current(stored));

    // Paging uses a timestamp, so new calls landing do not shift the page.
    [Fact]
    public void A_paging_cursor_is_a_timestamp_rather_than_an_offset()
    {
        string query = CostQuery.Build("Costs", null, new DateTimeOffset(2026, 3, 10, 0, 0, 0, TimeSpan.Zero), 50);

        Assert.Contains("| where Timestamp < datetime(2026-03-10T00:00:00.0000000Z)", query);
    }

    // A read can be bounded below and paged at once.
    [Fact]
    public void A_floor_and_a_cursor_can_both_be_set()
    {
        string query = CostQuery.Build(
            "Costs",
            new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 3, 10, 0, 0, 0, TimeSpan.Zero),
            50);

        Assert.Contains("Timestamp >= datetime(2026-03-01T00:00:00.0000000Z)", query);
        Assert.Contains("Timestamp < datetime(2026-03-10T00:00:00.0000000Z)", query);
    }

    // A caller name arrives from a row and could contain a quote. An unescaped one would terminate
    // the literal and change the query being run.
    [Fact]
    public void A_caller_filter_is_escaped()
    {
        string query = CostQuery.Build("Costs", null, null, 10, caller: "it's");

        // The apostrophe must be there, inside one literal; checking only that the raw form is absent would also pass if the caller were dropped.
        Assert.Contains("| where Caller == \"it's\"", query);
    }

    // Every rate is read, old ones included, since a past call is priced at its own time's rate.
    [Fact]
    public void The_rates_read_is_not_filtered_to_current_prices()
    {
        string query = CostQuery.BuildRates("Rates");

        // A read that fetched only today's rates could not price yesterday's calls.
        Assert.DoesNotContain("where", query);
        Assert.Contains("order by Model asc, EffectiveFrom asc", query);
    }

    // Only the override variable can rename the costs table, and a blank one is ignored.
    [Fact]
    public void A_table_name_override_is_honoured_but_nothing_else_is_consulted()
    {
        Assert.Equal("Elsewhere", CostQuery.ResolveTableName(name => name == CostQuery.TableOverrideVariable ? "Elsewhere" : null));
        Assert.Equal(EveTables.Costs, CostQuery.ResolveTableName(_ => "   "));
    }

    // The projection fixes the output column order, so the datatable the writer builds must declare
    // the same columns in the same order or rows land in the wrong ones - which does not throw.
    [Fact]
    public void The_rendered_append_declares_exactly_the_projected_columns_in_order()
    {
        string command = KustoRowRenderer.RenderCosts([Call(March)], "Costs");

        Assert.StartsWith(".set-or-append Costs <|", command);
        Assert.Contains("| project " + string.Join(", ", CostQuery.ProjectedColumns), command);
    }

    // Kusto's bool literal is lower case; `True` parses as an identifier rather than a value.
    [Fact]
    public void The_measured_flag_is_rendered_as_a_kusto_bool()
    {
        Assert.Contains("true", KustoRowRenderer.RenderCosts([Call(March, measured: true)], "Costs"));
        Assert.Contains("false", KustoRowRenderer.RenderCosts([Call(March, measured: false)], "Costs"));
    }

    // A model id is attacker-adjacent in the way a transcript is: it comes back from an API reply.
    // A quote in it must not be able to terminate the literal and change the command being run.
    [Fact]
    public void A_quote_in_a_rendered_value_cannot_escape_the_literal()
    {
        // A double quote, because the rendered row is double-quoted: a single quote never needed escaping there.
        string command = KustoRowRenderer.RenderCosts([Call(March, model: "ev\"il")], "Costs");

        Assert.Contains("\"ev\\\"il\"", command);
    }

    // Every command built by concatenation, the function app's included, quotes text through this one literal.
    [Theory]
    [InlineData("one\ntwo", "\"one\\ntwo\"")] // a newline goes by name
    [InlineData("a\rb\tc", "\"a\\rb\\tc\"")] // so do carriage returns and tabs
    [InlineData("a\u0007b\u0000c", "\"a\\u0007b\\u0000c\"")] // any other control character goes as a code point rather than being dropped
    [InlineData("a\"b\\c", "\"a\\\"b\\\\c\"")] // quotes and backslashes are escaped first
    public void A_value_survives_being_put_in_a_kql_literal(string value, string expected)
        => Assert.Equal(expected, KustoText.Quote(value));

    // Many calls are written in one command, since a command each was throttled.
    [Fact]
    public void Many_calls_render_as_one_command_rather_than_one_each()
    {
        string command = KustoRowRenderer.RenderCosts([Call(March), Call(March.AddMinutes(-1))], "Costs");

        Assert.Single(Regex.Matches(command, @"\.set-or-append"));
    }

    // ----------------------------------------------------------------------------------------

    private static LogQueryException KustoSaysTheTableIsNotThere(string table, string database = "evededb")
        => new(
            database,
            table,
            400,
            "Bad Request",
            $"Semantic error: Failed to resolve table or column expression named '{table}'.",
            $"{table} | take 10");

    // ---- the analysis behind the Daily, Per turn, By resource, Savings and Spend sections ----------------

    private static readonly DateOnly October18 = new(2026, 10, 18);

    private static DateTimeOffset At(DateOnly day, int hour) => new(day.Year, day.Month, day.Day, hour, 0, 0, TimeSpan.Zero);

    private static AzureCostRow Azure(DateOnly day, string meter, decimal cost, string resourceId = "/subscriptions/s/resourcegroups/eve/providers/microsoft.compute/virtualmachines/evevm", int capturedHour = 6)
        => new(At(day.AddDays(1), capturedHour), day, resourceId, meter, cost, "USD");

    private static AnthropicCostRow Anthropic(DateOnly day, decimal cost, string description = "Claude Sonnet 5 Usage - Input Tokens", int capturedHour = 6)
        => new(At(day.AddDays(1), capturedHour), day, description, "claude-sonnet-5", "tokens", cost, "USD");

    private static CostEntry TurnCall(DateOnly day, string turnId, string model = "m", int input = 1_000_000, string channel = CostChannels.Windows)
        => new(At(day, 12), CostCallers.Submit, channel, model, input, 0, 0, 0, Measured: true, CallId: turnId + "-call", TurnId: turnId);

    private static CostAnalysis Analyse(
        IReadOnlyList<CostEntry>? calls = null,
        IReadOnlyList<AzureCostRow>? azure = null,
        IReadOnlyList<AnthropicCostRow>? anthropic = null,
        IReadOnlyList<CostTurn>? turns = null,
        IReadOnlyList<CostManifestResource>? manifest = null,
        CostRateTable? rates = null)
        => new(new CostAnalysisInputs(
            calls ?? [],
            rates ?? new CostRateTable([Rate("m", March.AddYears(-1), 1m, 0m, 0m, 0m)]),
            azure ?? [],
            anthropic ?? [],
            turns ?? [],
            manifest ?? [VirtualMachine]));

    private const string Subscription = "/subscriptions/s/resourceGroups/eve/providers";

    private const string DesktopSpeechId = "/subscriptions/s/resourcegroups/eve/providers/microsoft.cognitiveservices/accounts/evedesktopspeech";
    private const string VaultId = "/subscriptions/s/resourcegroups/eve/providers/microsoft.keyvault/vaults/evekv";
    private const string UndeclaredId = "/subscriptions/s/resourcegroups/eve/providers/microsoft.compute/virtualmachines/evevm";

    private static readonly CostManifestResource DesktopSpeech =
        new("desktop-speech", "evedesktopspeech", Subscription + "/Microsoft.CognitiveServices/accounts/evedesktopspeech", CostTieOff.Desktop);

    private static readonly CostManifestResource Vault =
        new("azure-key-vault", "evekv", Subscription + "/Microsoft.KeyVault/vaults/evekv", CostTieOff.Shared);

    private static readonly IReadOnlyList<CostManifestResource> TiedManifest = [DesktopSpeech, Vault];

    // What Analyse declares when a test names no manifest, so the default Azure row is a shared resource rather than an undeclared one.
    private static readonly CostManifestResource VirtualMachine =
        new("azure-virtual-machine", "evevm", Subscription + "/Microsoft.Compute/virtualMachines/evevm", CostTieOff.Shared);

    private const string DefenderId = "/subscriptions/s/providers/microsoft.security/pricings/virtualmachines";

    // One day: three desktop turns; 0.30 on a desktop resource, 1.50 on a shared one and 4.50 on one the manifest does not declare.
    private static CostAnalysis OneMixedDay()
        => Analyse(
            calls: [TurnCall(October18, "w1"), TurnCall(October18, "w3")],
            azure:
            [
                Azure(October18, "Azure Speech", 0.30m, DesktopSpeechId),
                Azure(October18, "Operations", 1.50m, VaultId),
                Azure(October18, "Virtual Machines Dav4 Series", 4.50m, UndeclaredId)
            ],
            turns:
            [
                new CostTurn("w1", At(October18, 9), CostChannels.Windows),
                new CostTurn("w2", At(October18, 10), CostChannels.Windows),
                new CostTurn("w3", At(October18, 11), CostChannels.Windows)
            ],
            manifest: TiedManifest);

    // A day's Azure cost splits by what each resource declares it serves, desktop, shared or undeclared, so Cost can say what Eve costs a turn.
    [Fact]
    public void A_day_splits_azure_by_the_tie_off_each_resource_declares()
    {
        var day = OneMixedDay().DayOrEmpty(October18);

        Assert.Equal(3, day.TurnCount);
        Assert.Equal(0.30m, day.AzureDesktop);
        Assert.Equal(1.50m, day.AzureShared);
        Assert.Equal(4.50m, day.AzureUndeclared);
        Assert.Equal(1.80m, day.AzureTotal);
        Assert.Equal(6.30m, day.AzureBilled);
    }

    // The latest capture of a day wins, since Azure and Anthropic revise a day's figures as it settles.
    [Fact]
    public void The_latest_capture_of_a_day_and_key_wins_over_earlier_ones()
    {
        var analysis = Analyse(
            azure:
            [
                Azure(October18, "Virtual Machines Dav4 Series", 1.00m, capturedHour: 1),
                Azure(October18, "Virtual Machines Dav4 Series", 5.00m, capturedHour: 9),
                Azure(October18, "Virtual Machines Dav4 Series", 3.00m, capturedHour: 4)
            ],
            anthropic:
            [
                Anthropic(October18, 0.40m, capturedHour: 9),
                Anthropic(October18, 0.25m, capturedHour: 2)
            ]);

        var day = analysis.DayOrEmpty(October18);

        Assert.Equal(5.00m, day.AzureShared);
        Assert.Equal(0.40m, day.AnthropicActual);
    }

    // A charge the latest capture of a day no longer reports is gone, not left standing from an earlier capture.
    [Fact]
    public void A_charge_restated_away_by_a_later_capture_no_longer_counts()
    {
        var analysis = Analyse(
            azure:
            [
                Azure(October18, "Virtual Machines Dav4 Series", 4.00m, capturedHour: 1),
                Azure(October18, "Premium SSD Managed Disks", 1.00m, capturedHour: 1),
                Azure(October18, "Virtual Machines Dav4 Series", 3.00m, capturedHour: 9)
            ]);

        Assert.Equal(3.00m, analysis.DayOrEmpty(October18).AzureShared);
    }

    // Two descriptions on one day are two keys, so both stand; only a repeat of the same key is superseded.
    [Fact]
    public void Different_keys_on_one_day_are_summed_rather_than_superseded()
    {
        var analysis = Analyse(
            anthropic:
            [
                Anthropic(October18, 0.40m, "Claude Sonnet 5 Usage - Input Tokens"),
                Anthropic(October18, 0.60m, "Claude Sonnet 5 Usage - Output Tokens")
            ]);

        Assert.Equal(1.00m, analysis.DayOrEmpty(October18).AnthropicActual);
    }

    // A day whose calls have no rate is unpriced, shown as a dash, never as zero.
    [Fact]
    public void A_day_whose_calls_have_no_rate_is_unpriced_rather_than_zero()
    {
        var analysis = Analyse(
            calls: [TurnCall(October18, "t1", model: "no-rate-model")],
            turns: [new CostTurn("t1", At(October18, 9), CostChannels.Windows)]);

        var day = analysis.DayOrEmpty(October18);

        Assert.Null(day.ClaudeLedgerFigure.Amount);
        Assert.Equal("-", day.ClaudeLedgerFigure.Display);
        Assert.Equal(1, day.ClaudeLedger.UnpricedCount);
    }

    // A day with some unpriced calls says at least.
    [Fact]
    public void A_day_with_some_unpriced_calls_is_a_floor_and_says_at_least()
    {
        var analysis = Analyse(
            calls: [TurnCall(October18, "t1"), TurnCall(October18, "t1", model: "no-rate-model")],
            turns: [new CostTurn("t1", At(October18, 9), CostChannels.Windows)]);

        var claude = analysis.DayOrEmpty(October18).ClaudeLedgerFigure;

        Assert.Equal(1m, claude.Amount);
        Assert.True(claude.IsFloor);
        Assert.StartsWith("at least ", claude.Display);
    }

    // An uncaptured day is unknown, not free: an Azure figure of zero would claim the infrastructure cost nothing.
    [Fact]
    public void A_day_azure_has_not_captured_leaves_the_azure_figures_unknown()
    {
        var analysis = Analyse(
            calls: [TurnCall(October18, "t1")],
            turns: [new CostTurn("t1", At(October18, 9), CostChannels.Windows)]);

        Assert.Null(analysis.DayOrEmpty(October18).AzureBilled);
        Assert.False(analysis.DayOrEmpty(October18).HasAzure);
    }

    // A failed Costs read is not an empty ledger, so the day's Claude figure is unknown rather than $0.00.
    // Each vendor says when its costs were last captured, the newest capture of any day it has, apart from the last day it billed.
    [Fact]
    public void Each_vendor_says_when_its_costs_were_last_pulled()
    {
        var early = new DateTimeOffset(2026, 11, 17, 6, 0, 0, TimeSpan.Zero);
        var late = new DateTimeOffset(2026, 11, 23, 6, 0, 0, TimeSpan.Zero);
        var analysis = new CostAnalysis(new CostAnalysisInputs([], CostRateTable.Empty,
            [new AzureCostRow(early, new DateOnly(2026, 11, 15), "r", "m", 1m, "USD"), new AzureCostRow(late, new DateOnly(2026, 11, 16), "r", "m", 1m, "USD")],
            [], [], []));

        Assert.Equal(late, analysis.AzurePulledAt);
        Assert.Null(analysis.AnthropicPulledAt); // a vendor with no rows was never pulled
    }

    // A failed read of the ledger leaves Claude's cost unknown, never zero.
    [Fact]
    public void A_failed_ledger_read_leaves_claude_unknown_rather_than_zero()
    {
        var analysis = new CostAnalysis(new CostAnalysisInputs([], CostRateTable.Empty, [], [], [], [], LedgerRead: false));

        Assert.Null(analysis.DayOrEmpty(October18).Claude.Amount);
    }

    // A day's Claude cost is what Anthropic billed where it has reported, and the ledger's estimate is kept beside it.
    [Fact]
    public void The_days_claude_cost_is_the_anthropic_actual_where_there_is_one()
    {
        var analysis = Analyse(
            calls: [TurnCall(October18, "t1")],
            anthropic: [Anthropic(October18, 1.50m)]);

        var day = analysis.DayOrEmpty(October18);

        Assert.Equal(1m, day.ClaudeLedgerFigure.Amount);
        Assert.Equal(1.50m, day.AnthropicActualFigure.Amount);
        Assert.Equal(1.50m, day.Claude.Amount);
        Assert.Equal(CostDerivation.Measured, day.Claude.Derivation);
    }

    // Before Anthropic reports a day, its cost is the ledger's estimate and says so.
    [Fact]
    public void Without_an_anthropic_actual_claude_falls_back_to_the_ledger()
    {
        var day = Analyse(calls: [TurnCall(October18, "t1")]).DayOrEmpty(October18);

        Assert.Equal(1m, day.Claude.Amount);
        Assert.Equal(CostDerivation.Exact, day.Claude.Derivation);
    }

    // A cost's resource matches the manifest resource it is or sits under, so a child's cost rolls up to its parent.
    [Theory]
    [InlineData("/subscriptions/s/resourcegroups/eve/providers/microsoft.keyvault/vaults/evekv", "azure-key-vault")] // the resource itself, lower-cased by the API
    [InlineData("/subscriptions/s/resourcegroups/eve/providers/microsoft.keyvault/vaults/evekv/providers/microsoft.eventgrid/extensiontopics/default", "azure-key-vault")] // a child path rolls up to its parent
    [InlineData("/subscriptions/s/resourcegroups/eve/providers/microsoft.keyvault/vaults/evekv2", null)] // a sibling sharing a prefix is not a child
    [InlineData("/subscriptions/s/resourcegroups/eve/providers/microsoft.cognitiveservices/accounts/eveembeddingspike", null)] // a resource the manifest never declared
    [InlineData("", null)] // a charge with no resource id
    public void A_cost_resource_id_matches_the_manifest_resource_it_is_or_sits_under(string resourceId, string? expected)
        => Assert.Equal(expected, CostAnalysis.MatchManifest(resourceId, [DesktopSpeech, Vault])?.Id);

    // Child resources roll up to their parent, and a resource the manifest does not know keeps its own name.
    [Fact]
    public void Child_resources_roll_up_and_unmatched_ids_keep_their_own_name()
    {
        const string parent = VaultId;
        const string spike = "/subscriptions/s/resourcegroups/eve/providers/microsoft.cognitiveservices/accounts/eveembeddingspike";

        var analysis = Analyse(
            azure:
            [
                Azure(October18, "Operations", 2m, parent),
                Azure(October18, "Event Grid", 0.5m, parent + "/providers/microsoft.eventgrid/extensiontopics/default"),
                Azure(October18, "Azure OpenAI", 4m, spike)
            ],
            manifest: [DesktopSpeech, Vault]);

        var resources = analysis.ByResource(October18, October18);

        Assert.Equal(2, resources.Count);
        var vault = Assert.Single(resources, resource => resource.Key == "azure-key-vault");
        Assert.Equal(2.5m, vault.Cost);

        // Undeclared is still listed under its own name, so its spend stays visible on the donut and in the table.
        var unmatched = Assert.Single(resources, resource => resource.Key != "azure-key-vault");
        Assert.Equal("eveembeddingspike", unmatched.Name);
        Assert.Equal(4m, unmatched.Cost);
    }

    // The manifest's spelling of a tie-off, and anything else refused rather than read as shared.
    [Theory]
    [InlineData("desktop", CostTieOff.Desktop, "a desktop-only resource")]
    [InlineData("shared", CostTieOff.Shared, "a resource every turn uses")]
    [InlineData(" Desktop ", CostTieOff.Desktop, "case and spaces do not decide it")]
    [InlineData("", null, "an undeclared tie-off is refused")]
    public void A_declared_tie_off_reads_as_one_channel_or_is_refused(string declared, CostTieOff? expected, string equivalenceClass)
        => Assert.True(expected == CostTieOffs.Parse(declared), equivalenceClass);

    // A resource not in the manifest, a deprecated one or a tenant policy charge, stays on By resource and in the bill.
    [Fact]
    public void An_undeclared_resource_stays_on_by_resource_and_in_the_bill()
    {
        var analysis = Analyse(
            azure: [Azure(October18, "Charge", 2.00m, DefenderId)],
            turns: [new CostTurn("w1", At(October18, 9), CostChannels.Windows)],
            manifest: TiedManifest);

        Assert.Equal(2.00m, Assert.Single(analysis.ByResource(October18, October18)).Cost);
        Assert.Equal(2.00m, analysis.DayOrEmpty(October18).AzureBilled);
    }

    // An unread manifest declares nothing, so the whole bill is still read rather than lost.
    [Fact]
    public void Without_a_manifest_the_day_still_reads_its_azure_bill()
    {
        var analysis = Analyse(
            azure: [Azure(October18, "Operations", 2.00m, VaultId)],
            turns: [new CostTurn("w1", At(October18, 9), CostChannels.Windows)],
            manifest: Array.Empty<CostManifestResource>());

        Assert.Equal(2.00m, analysis.DayOrEmpty(October18).AzureBilled);
    }

    // The projection is the month before today plus the last seven days' rate for each day left, so one odd day does not swing it.
    [Fact]
    public void The_projection_is_month_before_today_plus_the_seven_day_run_rate_times_the_days_left()
    {
        // The 18th of a 31-day month: 17 days before today, 14 left including today.
        var today = October18;
        var azure = new List<AzureCostRow>();
        var anthropic = new List<AnthropicCostRow>();

        for (var day = new DateOnly(2026, 10, 1); day < today; day = day.AddDays(1))
        {
            azure.Add(Azure(day, "Virtual Machines Dav4 Series", day.Day <= 10 ? 1m : 3m));
            anthropic.Add(Anthropic(day, 2m));
        }

        // Today's partial capture is in month to date but in neither the run rate nor the projection.
        azure.Add(Azure(today, "Virtual Machines Dav4 Series", 100m));

        var spend = Analyse(azure: azure, anthropic: anthropic).Spend(today);

        Assert.Equal(14, spend.RemainingDays);
        Assert.Equal(10m * 1m + 7m * 3m + 100m, spend.AzureMonthToDate.Amount);

        // Before today: 10 × 1 + 7 × 3 = 31. The last seven complete days are the 11th to the 17th, all at 3.
        Assert.Equal(31m + 3m * 14, spend.AzureProjected.Amount);
        Assert.Equal(CostDerivation.Estimated, spend.AzureProjected.Derivation);

        Assert.Equal(17m * 2m + 2m * 14, spend.ClaudeProjected.Amount);
        Assert.Equal(spend.AzureProjected.Amount + spend.ClaudeProjected.Amount, spend.TotalProjected.Amount);
    }

    // Without Anthropic's figures the Claude projection comes from the ledger and says so.
    [Fact]
    public void Without_anthropic_actuals_the_claude_projection_comes_from_the_ledger_and_says_so()
    {
        var today = October18;
        var calls = new List<CostEntry>();

        for (var day = today.AddDays(-7); day < today; day = day.AddDays(1))
            calls.Add(TurnCall(day, $"t{day.Day}"));

        var spend = Analyse(calls: calls).Spend(today);

        // A dollar a day for the seven run-rate days, nothing earlier this month in the ledger read.
        Assert.Equal(7m + 1m * 14, spend.ClaudeProjected.Amount);
        Assert.Contains("from the ledger", spend.ClaudeProjected.Explanation);
        Assert.Contains("from the ledger", spend.ClaudeMonthToDate.Explanation);
        Assert.Null(spend.AzureProjected.Amount);
        Assert.True(spend.TotalProjected.IsFloor);
    }

    // The read reaches back to the month's first day or to the longest range's first, whichever is earlier, so Last 30 Days is never short.
    [Theory]
    [InlineData(2026, 10, 3, 2026, 9, 3, "early in a month the 30 days reach into the last one")]
    [InlineData(2026, 10, 31, 2026, 10, 1, "on a 31-day month's last day the month's first is earlier")]
    [InlineData(2026, 10, 18, 2026, 9, 18, "mid-month the 30 days still reach back further")]
    public void The_read_floor_covers_the_month_and_the_longest_range(int y, int m, int d, int fy, int fm, int fd, string equivalenceClass)
        => Assert.True(new DateOnly(fy, fm, fd) == CostAnalysis.ReadFloor(new DateOnly(y, m, d)), equivalenceClass);

    // A Last N Days range is the N complete UTC days before today; Month To Date runs through today.
    [Theory]
    [InlineData(CostRange.MonthToDate, 1, 18, "the month's first through today")]
    [InlineData(CostRange.Last30Days, -12, 17, "thirty complete days ending yesterday")]
    [InlineData(CostRange.Last7Days, 11, 17, "seven complete days ending yesterday")]
    [InlineData(CostRange.Last2Days, 16, 17, "two complete days ending yesterday")]
    public void Each_range_covers_its_days(CostRange range, int fromDay, int throughDay, string equivalenceClass)
    {
        var (from, through) = CostAnalysis.RangeDays(range, October18);
        Assert.True(from == new DateOnly(2026, 10, 1).AddDays(fromDay - 1) && through == new DateOnly(2026, 10, throughDay), equivalenceClass);
    }

    // The last two days add up only those days, Azure as billed and Claude from Anthropic's actuals, and today's partial capture is left out.
    [Fact]
    public void Last_2_days_adds_up_yesterday_and_the_day_before()
    {
        var today = October18;
        var azure = new List<AzureCostRow>();
        var anthropic = new List<AnthropicCostRow>();
        for (var day = new DateOnly(2026, 10, 1); day <= today; day = day.AddDays(1))
        {
            azure.Add(Azure(day, "Virtual Machines Dav4 Series", day.Day));
            anthropic.Add(Anthropic(day, 2m));
        }

        var spent = Analyse(azure: azure, anthropic: anthropic).Spent(CostRange.Last2Days, today);

        Assert.Equal(16m + 17m, spent.Azure.Amount);
        Assert.Equal(4m, spent.Claude.Amount);
        Assert.Equal(16m + 17m + 4m, spent.Total.Amount);
        Assert.Equal("Last 2 Days", spent.Label);
    }

    // A range with no Azure capture says so rather than reading as nothing spent.
    [Fact]
    public void A_range_with_no_azure_rows_is_unknown_not_zero()
    {
        var spent = Analyse(anthropic: [Anthropic(new DateOnly(2026, 10, 17), 2m)]).Spent(CostRange.Last7Days, October18);

        Assert.Null(spent.Azure.Amount);
        Assert.Equal(2m, spent.Claude.Amount);
    }

    // Eve's own group and the test copy's are captured seconds apart, so each keeps its own latest capture of a day and neither hides the other.
    [Fact]
    public void The_azure_read_keeps_the_whole_latest_capture_of_each_day_for_each_resource_group()
    {
        string query = CostQuery.BuildAzureDaily(EveTables.AzureCosts, October18);

        Assert.StartsWith("let costDays = AzureCosts | where UsageDate >= datetime(2026-10-18T00:00:00.0000000Z) | extend ResourceGroup = tolower(extract(", query);
        Assert.Contains("join kind=inner (costDays | summarize CapturedAt = max(CapturedAt) by UsageDate, ResourceGroup) on UsageDate, ResourceGroup, CapturedAt", query);
        Assert.Contains("| project " + string.Join(", ", CostQuery.AzureCostColumns), query);
    }

    // The Anthropic read keeps every row of each day's latest capture.
    [Fact]
    public void The_anthropic_read_keeps_the_whole_latest_capture_of_each_day()
    {
        string query = CostQuery.BuildAnthropicDaily(EveTables.AnthropicCosts, October18);

        Assert.StartsWith("let costDays = AnthropicCosts | where UsageDate >= datetime(2026-10-18T00:00:00.0000000Z);", query);
        Assert.Contains("join kind=inner (costDays | summarize CapturedAt = max(CapturedAt) by UsageDate) on UsageDate, CapturedAt", query);
    }

    // One turn per exchange, as the Transcripts tab groups them, so a row that never got a TurnId is still counted.
    [Fact]
    public void The_turns_read_counts_every_exchange_in_transcripts_once_with_its_channel()
    {
        string query = CostQuery.BuildTurns(EveTables.Transcripts, October18);

        Assert.StartsWith("Transcripts | where Timestamp >= datetime(2026-10-18T00:00:00.0000000Z)", query);
        Assert.Contains($"| where Role != '{TranscriptRoles.Feedback}' and isnotempty(ExchangeId)", query);
        Assert.Contains("| summarize Timestamp = min(Timestamp), TurnId = max(TranscriptId), Channel = max(tostring(Payload.Channel)) by ExchangeId", query);
        Assert.Contains("| extend TurnId = iif(isempty(TurnId), ExchangeId, TurnId)", query);
        Assert.Contains("| project " + string.Join(", ", CostQuery.TurnColumns), query);
    }

    // The analysis reads every call since its floor, so the paging read's page size cannot cut a day's ledger short.
    [Fact]
    public void The_ledger_window_read_takes_every_call_since_the_floor_up_to_the_ceiling()
    {
        string query = CostQuery.BuildWindow(EveTables.Costs, October18);

        Assert.Contains("| where Timestamp >= datetime(2026-10-18T00:00:00.0000000Z)", query);
        Assert.Contains($"| take {CostQuery.WindowRowCeiling}", query);
    }

    // ---- Model Rates: what the deploy row appends -------------------------------------------------

    private static readonly DateTimeOffset Declared = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Edited = new(2026, 10, 19, 14, 30, 45, TimeSpan.Zero);

    private static CatalogModel Catalogued(string model)
        => new(model, model, "Anthropic", "Sonnet", "a test model", new ModelRatePrices(2.0m, 2.5m, 0.2m, 10m), Declared, "https://platform.claude.com/docs/en/about-claude/pricing", new DateOnly(2026, 10, 18), "a test model's list price", []);

    private static ModelRateSetting InForce(string model, decimal input = 2.0m, DateTimeOffset? lastUpdated = null)
        => new(Catalogued(model), new ModelRatePrices(input, 2.5m, 0.2m, 10m), lastUpdated ?? Declared, lastUpdated is not null, null);

    // The decision is made against the LATEST live row for the model, so a price that went away and came back is appended again.
    [Theory]
    [InlineData("", true, false)] // no live row: a fresh table gets the price at its date
    [InlineData("2.0@2026-01-01", false, false)] // the latest row already holds the price: nothing is written
    [InlineData("1.5@2026-01-01", true, false)] // the latest row holds an older price: appended at the new date
    [InlineData("2.0@2025-06-01,1.5@2026-01-01", true, false)] // an older row holds the price but the latest does not, and only the latest is in force
    [InlineData("1.5@2026-10-19T14:30:45Z", false, true)] // a row on the same date holds a different price: append-only, so a new date is needed
    [InlineData("1.5@2026-11-01", false, true)] // a newer row holds a different price: an append dated earlier would never take effect
    public void ModelRatesAppendsOnlyWhenTheLatestLiveRowDiffers(string live, bool appends, bool differs)
    {
        var wanted = InForce("claude-sonnet-5", 2.0m, Edited);
        CostRate[] liveRows = live.Length == 0
            ? Array.Empty<CostRate>()
            : live.Split(',').Select(row => row.Split('@')).Select(parts => Rate(
                "claude-sonnet-5",
                DateTimeOffset.Parse(parts[1], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal),
                decimal.Parse(parts[0], CultureInfo.InvariantCulture), 2.5m, 0.2m, 10m)).ToArray();

        var comparison = maas.Deploy.ModelRatesAppend.Compare([wanted], liveRows);

        Assert.Equal(appends, comparison.ToAppend.Count == 1);
        Assert.Equal(differs, comparison.Differences.Count == 1);
        if (appends)
            Assert.Equal(wanted.ToRate(), Assert.Single(comparison.ToAppend));
    }

    // A price on Configure that cannot be read is a problem and is not appended, so Rates never holds a broken row.
    [Fact]
    public void AnUnreadableConfigurePriceIsAProblemAndNothingIsAppended()
    {
        var unreadable = InForce("claude-sonnet-5") with { Problem = "the stored Claude rate for claude-sonnet-5 is not four non-negative prices and a time" };

        var comparison = maas.Deploy.ModelRatesAppend.Compare([unreadable, InForce("claude-opus-5-5")], []);

        Assert.Single(comparison.Problems);
        Assert.Equal(new[] { "claude-opus-5-5" }, comparison.ToAppend.Select(rate => rate.Model));
    }

    // A retired model's rows stay, so its past calls stay priced; they are reported and never touched.
    [Theory]
    [InlineData("claude-haiku-3-5")] // retired before the catalog existed
    [InlineData("claude-sonnet-5")] // left the catalog when Sonnet 5.5 took its place at the same price
    public void ALiveRowTheCatalogDoesNotNameIsReportedAndLeftAlone(string retiredModel)
    {
        var retired = Rate(retiredModel, Declared, 0.8m, 1m, 0.08m, 4m);

        var comparison = maas.Deploy.ModelRatesAppend.Compare([InForce("claude-sonnet-5-5")], [retired]);

        Assert.Equal(new[] { retiredModel }, comparison.Undeclared);
        Assert.Equal(new[] { "claude-sonnet-5-5" }, comparison.ToAppend.Select(rate => rate.Model));
        Assert.Equal(0.8m, new CostLedger(new CostRateTable([retired])).Price(Call(March, retiredModel)).Cost);
    }

    // The command appends exactly the rows it was given, in the Rates column order, and a price that reads back equal compares equal.
    [Fact]
    public void TheAppendCommandHoldsOnlyTheRowsToAppendAndReadsBackEqual()
    {
        var comparison = maas.Deploy.ModelRatesAppend.Compare(
            [InForce("claude-sonnet-5"), InForce("claude-opus-5-5", 4m, Edited)],
            [Rate("claude-sonnet-5", Declared, 2.0m, 2.5m, 0.2m, 10m)]);

        string command = maas.Deploy.ModelRatesAppend.AppendCommand(EveTables.Rates, comparison.ToAppend);

        Assert.StartsWith(".append Rates <|", command, StringComparison.Ordinal);
        Assert.Contains("\"claude-opus-5-5\", datetime(2026-10-19T14:30:45Z), 4.0, 2.5, 0.2, 10.0", command, StringComparison.Ordinal);
        Assert.DoesNotContain("claude-sonnet-5", command, StringComparison.Ordinal);
        Assert.True(new ModelRatePrices(2.0m, 2.5m, 0.2m, 10m).SameAs(Rate("m", Declared, 2.0000001m, 2.5m, 0.2m, 10m)));
        Assert.Throws<ArgumentException>(() => maas.Deploy.ModelRatesAppend.AppendCommand(EveTables.Rates, []));
    }

    // The table nests the month from the vendor down: Anthropic by model, Azure by resource, then days newest first, then a day's calls or meters.
    [Fact]
    public void TheCostTableNestsVendorThenPartThenDayThenItems()
    {
        var monthStart = new DateOnly(2026, 10, 1);
        var today = new DateOnly(2026, 10, 25);
        var captured = new DateTimeOffset(2026, 10, 25, 6, 0, 0, TimeSpan.Zero);
        var anthropic = new[]
        {
            new AnthropicCostRow(captured, new DateOnly(2026, 10, 24), "Claude Sonnet 5.5 input", "claude-sonnet-5-5", "tokens", 0.20m, "USD"),
            new AnthropicCostRow(captured, new DateOnly(2026, 10, 24), "Claude Sonnet 5.5 output", "claude-sonnet-5-5", "tokens", 0.10m, "USD"),
            new AnthropicCostRow(captured, new DateOnly(2026, 9, 30), "last month", "claude-sonnet-5-5", "tokens", 9m, "USD"),
        };
        var azure = new[]
        {
            new AzureCostRow(captured, new DateOnly(2026, 10, 23), "/sub/rg/evedec", "Compute", 8m, "USD"),
            new AzureCostRow(captured, new DateOnly(2026, 10, 24), "/sub/rg/evedec", "Compute", 10m, "USD"),
            new AzureCostRow(captured, new DateOnly(2026, 10, 24), "/sub/rg/evedec", "Storage", 0.5m, "USD"),
        };
        var call = new CostLedger(CostRateTable.Empty).Price(new CostEntry(new DateTimeOffset(2026, 10, 24, 15, 0, 0, TimeSpan.Zero), "submit", "windows", "claude-sonnet-5-5", 400, 0, 0, 90));

        var tree = CostTree.Build(monthStart, today, anthropic, azure, id => id[(id.LastIndexOf('/') + 1)..], [call], "$0.60", "$40.00");

        var claude = tree[0];
        Assert.Equal(("Anthropic", 0.30m, "$0.60"), (claude.Name, claude.Amount, claude.Projected));
        var day = Assert.Single(Assert.Single(claude.Children).Children);
        Assert.Equal(("2026-10-24", "1 call"), (day.Name, day.Detail));

        var resource = Assert.Single(tree[1].Children);
        Assert.Equal(("evedec", 18.5m), (resource.Name, resource.Amount));
        Assert.Equal(new[] { "2026-10-24", "2026-10-23" }, resource.Children.Select(child => child.Name));
        Assert.Equal(new[] { "Compute", "Storage" }, resource.Children[0].Children.Select(meter => meter.Name));

        Assert.Equal(2, CostTree.Visible(tree, new HashSet<string>()).Count);
        Assert.Equal(3, CostTree.Visible(tree, new HashSet<string> { "azure" }).Count);
    }
}

// How money is written, tested by running it, because a fixed "$0.00" format makes a real sub-cent call look free or unpriced.
public sealed class CostMoneyTests
{
    // Only exactly zero is zero. This is the one case where "$0.00" is the truth.
    [Fact]
    public void ZeroIsTheOnlyThingWrittenAsZero()
    {
        Assert.Equal("$0.00", CostMoney.Format(0m));
    }

    // A cent or more is written as a bill is written. Nobody wants $4.19999 on a budget line.
    [Theory]
    [InlineData("0.01", "$0.01")] // exactly one cent
    [InlineData("4.2", "$4.20")] // a trailing zero is written
    [InlineData("4.199", "$4.20")] // rounds up to the cent
    [InlineData("123.456", "$123.46")] // more than one whole dollar
    public void ACentOrMoreIsWrittenInCents(string amount, string expected)
    {
        Assert.Equal(expected, CostMoney.Format(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture)));
    }

    // Sub-cent amounts grow the scale only as far as they have to.
    [Theory]
    [InlineData("0.009", "$0.0090")] // just under a cent
    [InlineData("0.0005", "$0.0005")] // one significant digit
    [InlineData("0.000314", "$0.00031")] // rounds at the second significant digit
    [InlineData("0.0000012", "$0.0000012")] // millionths still show
    public void SubCentAmountsGrowTheScaleUntilSomethingShows(string amount, string expected)
    {
        Assert.Equal(expected, CostMoney.Format(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture)));
    }

    // Smaller than the format can express is said as a bound, never as nothing, so "too small to write" cannot become "free".
    [Fact]
    public void SomethingTooSmallToWriteIsNotWrittenAsNothing()
    {
        string written = CostMoney.Format(0.000000001m);

        Assert.NotEqual("$0.00", written);
        Assert.StartsWith("<$0.", written, StringComparison.Ordinal);
    }

    // Invariant culture always: rates are quoted in USD, and a locale must not put another currency sign on a dollar amount.
    [Fact]
    public void TheCurrencyIsAlwaysDollarsRegardlessOfTheMachine()
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;

        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");

            Assert.Equal("$4.20", CostMoney.Format(4.2m));
            Assert.Equal("$0.00031", CostMoney.Format(0.000314m));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }

    // A refund or a correction is still money. Not produced by anything today; asserted so that the
    // scale-growing loop cannot be written in a way that loops forever or drops the sign.
    [Fact]
    public void ANegativeAmountKeepsItsSign()
    {
        Assert.Equal("-$4.20", CostMoney.Format(-4.2m));
        Assert.Equal("-$0.00031", CostMoney.Format(-0.000314m));
    }

    // get_cost takes one to thirty days through today, and anything else, a word among them, is the default week.
    [Theory]
    [InlineData("""{"days":3}""", 3, "a number in range")]
    [InlineData("""{"days":90}""", 30, "past the longest range the Costs page reads")]
    [InlineData("""{"days":0}""", 1, "below one")]
    [InlineData("""{"days":"ten"}""", 7, "a word")]
    [InlineData("{}", 7, "left out")]
    public void GetCostTakesOneToThirtyDays(string body, int days, string equivalenceClass)
        => Assert.True(CostAnswer.Days(System.Text.Json.Nodes.JsonNode.Parse(body)!.AsObject()) == days, equivalenceClass);

    // get_cost's days run oldest first through today, and a day Azure has not billed is null, never a free day.
    [Fact]
    public void GetCostsDaysRunThroughTodayAndAnUnbilledDayIsUnknown()
    {
        var analysis = new CostAnalysis(new CostAnalysisInputs([], CostRateTable.Empty, [], [], [], []));
        var today = new DateOnly(2026, 12, 11);

        var answer = CostAnswer.Answer(analysis, today, 3, ["a note"]);

        var days = answer["days"]!.AsArray();
        Assert.Equal(new[] { "2026-12-09", "2026-12-10", "2026-12-11" }, days.Select(day => day!["date"]!.GetValue<string>()));
        Assert.All(days, day => Assert.Null(day!["azure"]));
        Assert.All(days, day => Assert.Null(day!["total"]));
        Assert.Equal("a note", answer["notes"]![0]!.GetValue<string>());
    }

    // get_cost's jobs are each day's spend by the job that paid, named verb then noun, the biggest first, zero on a day it spent nothing,
    // an unknown caller shown as stored so a new job is never hidden, and a call no rate prices left out rather than counted as free.
    [Fact]
    public void GetCostSplitsEachDaysSpendByJob()
    {
        var march = new DateTimeOffset(2026, 3, 10, 12, 0, 0, TimeSpan.Zero);
        var today = new DateOnly(2026, 3, 11);
        var rates = new CostRateTable([new CostRate("claude-sonnet-5", march.AddYears(-1), 1m, 0m, 0m, 0m)]);
        CostEntry Call(DateTimeOffset when, string caller, string model = "claude-sonnet-5")
            => new(when, caller, CostChannels.Automated, model, 1_000_000, 0, 0, 0);
        var analysis = new CostAnalysis(new CostAnalysisInputs(
            [Call(march, TurnSummary.Caller), Call(march.AddDays(1), TurnSummary.Caller), Call(march.AddDays(1), TurnSummary.Caller),
             Call(march.AddDays(1), CostCallers.Enrich), Call(march.AddDays(1), "enrich_node"), Call(march.AddDays(1), ResponseJudge.Caller, "unpriced")],
            rates, [], [], [], []));

        var jobs = CostAnswer.Answer(analysis, today, 2, [])["jobs"]!.AsArray();

        Assert.Equal(["Chunk Transcript", "Enrich Prompt", "enrich_node"], jobs.Select(job => job!["job"]!.GetValue<string>()));
        Assert.Equal([1m, 2m], jobs[0]!["amounts"]!.AsArray().Select(amount => amount!.GetValue<decimal>()));
        Assert.Equal([0m, 1m], jobs[1]!["amounts"]!.AsArray().Select(amount => amount!.GetValue<decimal>()));
    }

    // get_cost's services are each day's bill by service, a resource named by its id's type, two of one type together, the biggest first, and a
    // type with no name shown as billed.
    [Fact]
    public void GetCostSplitsEachDaysBillByService()
    {
        var captured = new DateTimeOffset(2026, 3, 12, 0, 0, 0, TimeSpan.Zero);
        var today = new DateOnly(2026, 3, 11);
        AzureCostRow Row(int day, string type, string name, decimal cost)
            => new(captured, new DateOnly(2026, 3, day), $"/subscriptions/s/resourceGroups/g/providers/{type}/{name}", "m", cost, "USD");
        var analysis = new CostAnalysis(new CostAnalysisInputs([], CostRateTable.Empty,
            [Row(10, "Microsoft.Kusto/clusters", "one", 9m), Row(11, "microsoft.kusto/clusters", "one", 8m), Row(11, "microsoft.kusto/clusters", "two", 1m),
             Row(11, "Microsoft.Storage/storageAccounts", "files", 2m), Row(11, "microsoft.new/things", "thing", 1m)], [], [], []));

        var services = CostAnswer.Answer(analysis, today, 2, [])["services"]!.AsArray();

        Assert.Equal(["Data Explorer", "Storage", "microsoft.new"], services.Select(service => service!["service"]!.GetValue<string>()));
        Assert.Equal([9m, 9m], services[0]!["amounts"]!.AsArray().Select(amount => amount!.GetValue<decimal>()));
        Assert.Equal([0m, 2m], services[1]!["amounts"]!.AsArray().Select(amount => amount!.GetValue<decimal>()));
    }

    // get_cost's Azure bill is split by the copy of eve that took it, each test copy's being a group named, however it is cased, and every other the
    // live one's, the group she was billed under before her rename among them; a day a copy was not billed is null, never free. The two are
    // captured seconds apart, and neither hides the other in the split or in the day's total.
    [Fact]
    public void GetCostSplitsEachDaysAzureBillByLiveAndTestCopy()
    {
        var captured = new DateTimeOffset(2026, 3, 12, 0, 0, 0, TimeSpan.Zero);
        var today = new DateOnly(2026, 3, 11);
        AzureCostRow Row(int day, string group, decimal cost)
            => new(captured.AddSeconds(group == "copy" ? 4 : 0), new DateOnly(2026, 3, day), $"/subscriptions/s/resourcegroups/{group}/providers/microsoft.storage/storageaccounts/files", "m", cost, "USD");
        var analysis = new CostAnalysis(new CostAnalysisInputs([], CostRateTable.Empty, [Row(10, "before", 9m), Row(11, "live", 8m), Row(11, "before", 1m), Row(11, "copy", 2m), Row(11, "copy02rg", 3m)], [], [], []));

        var answer = CostAnswer.Answer(analysis, today, 2, [], testGroup: "COPY,copy02rg");
        var copies = answer["copies"]!.AsArray();

        Assert.Equal([CostCopies.Live, CostCopies.Test, "Test Copy 02"], copies.Select(copy => copy!["copy"]!.GetValue<string>()));
        Assert.Equal([9m, 9m], copies[0]!["amounts"]!.AsArray().Select(amount => amount?.GetValue<decimal>()));
        Assert.Equal([9m, 14m], answer["days"]!.AsArray().Select(day => day!["azure"]!.GetValue<decimal>()));
        Assert.Equal([null, 2m], copies[1]!["amounts"]!.AsArray().Select(amount => amount?.GetValue<decimal>()));
        Assert.Equal([null, 3m], copies[2]!["amounts"]!.AsArray().Select(amount => amount?.GetValue<decimal>()));
        Assert.Empty(CostAnswer.Answer(analysis, today, 2, [])["copies"]!.AsArray());
    }

    // get_cost's range names the span the vendor totals and the per-turn figure cover, and anything it does not name is the month so far.
    [Theory]
    [InlineData("""{"range":"Last7Days"}""", CostRange.Last7Days, "a range named as CostRange names it")]
    [InlineData("""{"range":"last30days"}""", CostRange.Last30Days, "a name in another case")]
    [InlineData("""{"range":"fortnight"}""", CostRange.MonthToDate, "a word it does not name")]
    [InlineData("{}", CostRange.MonthToDate, "left out")]
    public void GetCostTakesARangeOrTheMonthSoFar(string body, CostRange range, string equivalenceClass)
        => Assert.True(CostAnswer.Range(System.Text.Json.Nodes.JsonNode.Parse(body)!.AsObject()) == range, equivalenceClass);

    // get_cost answers what the web interface's Cost page shows: cost by resource at one grain, never a vendor beside its parts, and the month by
    // vendor, part and day, listing what is beneath a day only when asked, since the calls made the answer megabytes that no page drew.
    [Theory]
    [InlineData("{}", 0, "left out")]
    [InlineData("""{"callsSince":"2026-12-09"}""", 1, "the day itself")]
    [InlineData("""{"callsSince":"2026-12-10"}""", 0, "a day after it")]
    [InlineData("""{"callsSince":"yesterday"}""", 0, "a word, not a day")]
    public void GetCostAnswersEachVendorWhoWasPaidAndTheMonthByVendorAndPart(string body, int listed, string equivalenceClass)
    {
        var captured = new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero);
        var analysis = new CostAnalysis(new CostAnalysisInputs([], CostRateTable.Empty,
            [new AzureCostRow(captured, new DateOnly(2026, 12, 9), "/subscriptions/s/resourceGroups/g/providers/p/clusters/exampledataexplorer", "m", 2m, "USD")],
            [new AnthropicCostRow(captured, new DateOnly(2026, 12, 10), "Claude Sonnet 5.5 input", "claude-sonnet-5-5", "tokens", 3m, "USD")],
            [], []));

        var answer = CostAnswer.Answer(analysis, new DateOnly(2026, 12, 11), 3, [], callsSince: CostAnswer.CallsSince(System.Text.Json.Nodes.JsonNode.Parse(body)!.AsObject()));

        Assert.Equal("2026-12-10", answer["vendors"]!["anthropic"]!["reportedThrough"]!.GetValue<string>());
        Assert.Equal("2026-12-09", answer["vendors"]!["azure"]!["reportedThrough"]!.GetValue<string>());
        Assert.Equal(new[] { answer["tree"]![0]!["children"]![0]!["name"]!.GetValue<string>(), "exampledataexplorer" }, answer["paid"]!.AsArray().Select(part => part!["name"]!.GetValue<string>()));
        Assert.DoesNotContain(answer["paid"]!.AsArray(), part => part!["name"]!.GetValue<string>() == "Anthropic");
        Assert.Equal(new[] { "Anthropic", "Azure" }, answer["tree"]!.AsArray().Select(node => node!["name"]!.GetValue<string>()));
        var azurePart = answer["tree"]![1]!["children"]![0]!;
        Assert.Equal("exampledataexplorer", azurePart["name"]!.GetValue<string>());
        Assert.Equal(("2026-12-09", 2m, "1 meter"), (azurePart["children"]![0]!["name"]!.GetValue<string>(), azurePart["children"]![0]!["amount"]!.GetValue<decimal>(), azurePart["children"]![0]!["detail"]!.GetValue<string>()));
        Assert.True(azurePart["children"]![0]!["children"]!.AsArray().Count == listed, equivalenceClass);
    }

    // get_prices gives each model its price in force, the latest, and every price oldest first, so a page can draw a model's cost over time.
    [Fact]
    public void GetPricesGivesEachModelItsPriceInForceAndItsHistory()
    {
        var rates = new CostRateTable([
            new CostRate("claude-haiku-5-5", new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), 1m, 1.25m, 0.1m, 5m),
            new CostRate("claude-haiku-5-5", new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero), 0.5m, 0.625m, 0.05m, 2.5m)]);

        var model = PriceAnswer.Answer(rates)["models"]![0]!;

        Assert.Equal(0.5m, model["current"]!["inputPerMillion"]!.GetValue<decimal>());
        Assert.Equal(new[] { 1m, 0.5m }, model["history"]!.AsArray().Select(price => price!["inputPerMillion"]!.GetValue<decimal>()));
    }

    // set_prices appends a price only for a model Rates already prices, keeps a rate left out at the price in force, and refuses a price that
    // would change nothing or that is not a number of dollars zero or more.
    [Theory]
    [InlineData("""{"model":"claude-haiku-5-5","inputPerMillion":0.4}""", true, "one rate changed, the rest kept")]
    [InlineData("""{"model":"claude-unknown","inputPerMillion":0.4}""", false, "a model Rates does not price")]
    [InlineData("""{"inputPerMillion":0.4}""", false, "no model named")]
    [InlineData("""{"model":"claude-haiku-5-5","inputPerMillion":-1}""", false, "a negative rate")]
    [InlineData("""{"model":"claude-haiku-5-5","inputPerMillion":"cheap"}""", false, "a rate that is a word")]
    [InlineData("""{"model":"claude-haiku-5-5","inputPerMillion":1}""", false, "the price already in force")]
    public void SetPricesSavesOnlyARealChangeToAPricedModel(string body, bool saved, string equivalenceClass)
    {
        var rates = new CostRateTable([new CostRate("claude-haiku-5-5", new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), 1m, 1.25m, 0.1m, 5m)]);
        var now = new DateTimeOffset(2026, 12, 11, 15, 0, 0, TimeSpan.Zero);

        var (rate, refusal) = PriceAnswer.NewPrice(System.Text.Json.Nodes.JsonNode.Parse(body)!.AsObject(), rates, now);

        Assert.True((rate is not null) == saved, equivalenceClass + ": " + refusal);
        if (rate is not null)
            Assert.Equal((0.4m, 1.25m, now), (rate.InputPerMillion, rate.CacheWritePerMillion, rate.EffectiveFrom));
    }

    private const string SizeColumns = """[{"TableKind":"PrimaryResult","Columns":[{"ColumnName":"Name"},{"ColumnName":"TotalRowCount"},{"ColumnName":"TotalExtentSize"},{"ColumnName":"TotalOriginalSize"},{"ColumnName":"HotExtentSize"},{"ColumnName":"TotalExtents"},{"ColumnName":"CachingPolicy"},{"ColumnName":"RetentionPolicy"}],"Rows":[""";
    private const string WriteColumns = """[{"TableKind":"PrimaryResult","Columns":[{"ColumnName":"Table"},{"ColumnName":"Writes"},{"ColumnName":"Rows"},{"ColumnName":"Bytes"}],"Rows":[""";
    private const string DayColumns = """[{"TableKind":"PrimaryResult","Columns":[{"ColumnName":"Day"},{"ColumnName":"Writes"},{"ColumnName":"Rows"},{"ColumnName":"Bytes"}],"Rows":[""";

    private static readonly string LogsAndEmpty = SizeColumns + """
        ["Empty",0,0.0,0.0,0.0,0,null,null],
        ["Logs",900,3.5E9,9.0E9,1.0E9,40,"{\"DataHotSpan\":{\"Value\":\"7.00:00:00\"}}","{\"SoftDeletePeriod\":\"3650.00:00:00\"}"]]}]
        """;

    private static System.Text.Json.Nodes.JsonObject DataSizeAnswer(string viewRows, string? viewsRefusal = null)
        => DataSize.Answer(
            KustoTable.Read(LogsAndEmpty),
            KustoTable.Read(SizeColumns + viewRows + "]}]"),
            KustoTable.Read(WriteColumns + """["Logs",120,300,5000],["Dropped",2,10,70]]}]"""),
            KustoTable.Read(DayColumns + """["2026-12-22T00:00:00Z",500,1000,9000],["2026-12-23T00:00:00Z",122,310,5070]]}]"""),
            viewsRefusal);

    // The biggest first, each beside what the last day wrote to it, and a table since dropped still counted in the day's writes, since it was billed.
    [Fact]
    public void What_eve_stores_reads_biggest_first_beside_what_the_last_day_wrote()
    {
        var answer = DataSizeAnswer("""["NodeFirstAndLastSeen",50,1000000,2000000,1000000,3,null,null]""");

        var tables = answer["tables"]!.AsArray();
        Assert.Equal(["Logs", "NodeFirstAndLastSeen", "Empty"], tables.Select(row => (string?)row!["table"]));
        Assert.Equal(["Table", "View", "Table"], tables.Select(row => (string?)row!["kind"]));
        Assert.Equal(3_500_000_000L, (long)tables[0]!["bytes"]!);
        Assert.Equal((7d, 3650d), ((double)tables[0]!["hotDays"]!, (double)tables[0]!["keptDays"]!));
        Assert.Equal(120L, (long)tables[0]!["writesLastDay"]!);
        Assert.Equal(0L, (long)tables[2]!["writesLastDay"]!);
        Assert.Equal(3_501_000_000L, (long)answer["bytes"]!);
        Assert.Equal(122L, (long)answer["writesLastDay"]!);
        Assert.Equal(["2026-12-22", "2026-12-23"], answer["days"]!.AsArray().Select(day => (string?)day!["date"]));
        Assert.Empty(answer["notes"]!.AsArray());
        Assert.Equal("Each noun and place once, with when it was first and last said.", (string?)tables[1]!["description"]);
    }

    // The cluster dates the last write of a table nothing was ever written to as the year 1, which the Tables list drew as a date.
    [Theory]
    [InlineData("0001-01-01T00:00:00Z", null)]                             // never written
    [InlineData("2026-12-24T15:21:27Z", "2026-12-24T15:21:27Z")]           // written
    public void A_table_never_written_to_has_no_last_write(string cluster, string? lastWrite)
    {
        var rows = KustoTable.Read($$"""{"Tables":[{"TableName":"T","Columns":[{"ColumnName":"Name"},{"ColumnName":"MaxExtentsCreationTime"}],"Rows":[["Photos","{{cluster}}"]]}]}""");

        Assert.Equal(lastWrite, (string?)DataSize.Answer(rows, [], [], [])["tables"]![0]!["lastWrite"]);
    }

    // Refused views leave the tables standing and are said, rather than read as no views.
    [Fact]
    public void What_eve_stores_says_so_when_its_views_cannot_be_read()
    {
        var answer = DataSizeAnswer("", viewsRefusal: "refused");

        Assert.Equal(2, answer["tables"]!.AsArray().Count);
        Assert.Contains("refused", (string?)Assert.Single(answer["notes"]!.AsArray()));
    }

    // The Tables list says what fills each table as the cluster says it: a policy turned off fills nothing, and a table nothing feeds is left out.
    [Fact]
    public void What_fills_each_table_reads_from_its_policy_or_its_view()
    {
        const string columns = """{"Tables":[{"TableName":"T","Columns":[{"ColumnName":"EntityName"},{"ColumnName":"Policy"}],"Rows":[""";
        var filled = DataSize.FilledBy(
            KustoTable.Read(columns + """
                ["[evededb].[Nodes]","[{\"IsEnabled\":true,\"Source\":\"Transcripts\",\"Query\":\"fnNodesFromTranscripts()\"}]"],
                ["[evededb].[Edges]","[{\"IsEnabled\":false,\"Source\":\"Transcripts\",\"Query\":\"fnEdgesFromTranscripts()\"}]"],
                ["[evededb].[Rates]",null]]}]}
                """),
            KustoTable.Read("""{"Tables":[{"TableName":"T","Columns":[{"ColumnName":"Name"},{"ColumnName":"SourceTable"}],"Rows":[["NodeFirstAndLastSeen","Nodes"]]}]}"""));

        Assert.Equal(["Nodes=Transcripts by fnNodesFromTranscripts", "NodeFirstAndLastSeen=Nodes, as a view"], filled.Select(each => $"{each.Key}={each.Value}"));
    }

    // One list of both kinds of function, by name, and one that could not be read is said rather than read as none.
    [Fact]
    public void Eves_functions_read_as_one_list_and_say_what_could_not_be_read()
    {
        AppFunction[] app = [new("send_event", "HTTP", ""), new("embed_turn", "Event Hub", "Private: embeds each turn.")];
        var read = FunctionList.Answer(app, KustoTable.Read("""{"Tables":[{"TableName":"T","Columns":[{"ColumnName":"Name"},{"ColumnName":"DocString"}],"Rows":[["fnParse","Each word."]]}]}"""));
        var refused = FunctionList.Answer(app, [], "refused");

        Assert.Equal(["embed_turn, Function App, Event Hub", "fnParse, Data Explorer, Query", "send_event, Function App, HTTP"],
            read["functions"]!.AsArray().Select(row => $"{row!["function"]}, {row["livesIn"]}, {row["calledBy"]}"));
        Assert.Empty(read["notes"]!.AsArray());
        Assert.Equal(2, refused["functions"]!.AsArray().Count);
        Assert.Contains("refused", (string?)Assert.Single(refused["notes"]!.AsArray()));
    }

    [Theory]
    [InlineData("""{"DataHotSpan":{"Value":"31.00:00:00"}}""", 31d)]     // a span under Value
    [InlineData("""{"DataHotSpan":"12:00:00"}""", 0.5d)]                 // a bare span, under a day
    [InlineData("null", null)]                                           // no policy, as the cluster writes it
    [InlineData("""{"Other":"1.00:00:00"}""", null)]                     // a policy without the span
    [InlineData("not json", null)]                                       // unreadable
    public void A_policys_span_reads_in_days_or_not_at_all(string policy, double? days)
        => Assert.Equal(days, DataSize.Days(policy, "DataHotSpan"));
}
