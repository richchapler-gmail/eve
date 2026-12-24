using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace maas.Data;

// How a figure on the Costs tab was reached, said beside every number so no figure claims more precision than its data has.
public enum CostDerivation
{
    Exact,
    Measured,
    Allocated,
    Share,
    Estimated
}

// One figure and how it was reached. Amount is null when the data to reach it is missing, which is never shown as zero.
public sealed record CostFigure(decimal? Amount, CostDerivation Derivation, string Explanation, bool IsFloor = false)
{
    public static CostFigure Unknown(CostDerivation derivation, string why) => new(null, derivation, why);

    public bool IsKnown => Amount.HasValue;

    public string Label => Derivation switch
    {
        CostDerivation.Exact => "exact",
        CostDerivation.Measured => "measured",
        CostDerivation.Allocated => "allocated",
        CostDerivation.Share => "share",
        _ => "estimated"
    };

    public string Display => Amount is decimal amount
        ? (IsFloor ? "at least " : string.Empty) + CostMoney.Format(amount)
        : "-";

    public string Tooltip => Label + ": " + Explanation;
}

// Everything the Costs tab read for one window. A source whose read failed says so here, so its absence reads as unknown rather than as zero.
public sealed record CostAnalysisInputs(
    IReadOnlyList<CostEntry> Calls,
    CostRateTable Rates,
    IReadOnlyList<AzureCostRow> Azure,
    IReadOnlyList<AnthropicCostRow> Anthropic,
    IReadOnlyList<CostTurn> Turns,
    IReadOnlyList<CostManifestResource> Manifest,
    bool LedgerRead = true,
    bool TurnsRead = true);

// One UTC day, the boundary both cost reports bucket by. Azure amounts are null when the day has no AzureCosts rows, so an uncaptured day is never a free one.
// Azure is split by the tie-off the manifest declares, and AzureUndeclared is in no turn's cost: decision-the-manifest-declares-which-channel-a-resources-cost-belongs-to
public sealed record CostDay(
    DateOnly Date,
    bool TurnsKnown,
    int TurnCount,
    bool LedgerKnown,
    CostTotal ClaudeLedger,
    decimal? AnthropicActual,
    decimal? AzureDesktop,
    decimal? AzureShared,
    decimal? AzureUndeclared)
{
    private string DateText => CostAnalysis.DayText(Date);

    public bool HasAzure => AzureShared.HasValue && AzureDesktop.HasValue;

    // What the turns carry: the declared resources only.
    public decimal? AzureTotal => HasAzure ? AzureShared!.Value + AzureDesktop!.Value : (decimal?)null;

    // What Azure billed, undeclared resources included, for the month's spend; with an unread manifest it is all undeclared.
    public decimal? AzureBilled => AzureTotal is decimal declared ? declared + (AzureUndeclared ?? 0m) : AzureUndeclared;

    public CostFigure ClaudeLedgerFigure
    {
        get
        {
            if (!LedgerKnown)
                return CostFigure.Unknown(CostDerivation.Exact, "the Costs read failed, so the ledger for this day is unknown");

            if (ClaudeLedger.CallCount == 0)
                return new CostFigure(0m, CostDerivation.Exact, $"no Costs rows on {DateText} (UTC)");

            if (ClaudeLedger.UnpricedCount == ClaudeLedger.CallCount)
                return CostFigure.Unknown(CostDerivation.Exact, $"all {ClaudeLedger.CallCount} calls on {DateText} are unpriced: give their models a price in Configuration's Models group and run Model Rates on Deploy");

            return new CostFigure(
                ClaudeLedger.Cost,
                CostDerivation.Exact,
                $"{ClaudeLedger.CallCount} calls on {DateText} (UTC), tokens × the rates in force when each ran" + Caveat(ClaudeLedger),
                IsFloor: !ClaudeLedger.IsComplete);
        }
    }

    public CostFigure AnthropicActualFigure => AnthropicActual is decimal actual
        ? new CostFigure(actual, CostDerivation.Measured, $"Anthropic cost report for {DateText} (UTC day), latest capture")
        : CostFigure.Unknown(CostDerivation.Measured, $"AnthropicCosts has no rows for {DateText}");

    // The day's Claude cost: Anthropic's actual where captured, otherwise the ledger, and the figure says which.
    public CostFigure Claude
    {
        get
        {
            if (AnthropicActual.HasValue)
                return AnthropicActualFigure;

            var ledger = ClaudeLedgerFigure;
            return ledger with { Explanation = "no Anthropic actual for this day, so the ledger: " + ledger.Explanation };
        }
    }

    public static string Caveat(CostTotal total)
        => total.IsComplete
            ? string.Empty
            : $"; {total.UnpricedCount} unpriced and {total.UnmeasuredCount} unmeasured calls are not in this figure";
}

// One resource's Azure cost over a window. A ResourceId under a manifest resource's ARM id rolls up to it and takes its name; the rest keep their own.
public sealed record ResourceCost(string Key, string Name, decimal Cost);

// What the spend box adds up: the month so far, or the last 30, 7 or 2 complete UTC days, since the month so far reads $0.00 on its first day.
public enum CostRange
{
    MonthToDate,
    Last30Days,
    Last7Days,
    Last2Days
}

// One range's spend, Azure and Claude and their total, said over the days it covers.
public sealed record CostRangeSpend(CostRange Range, DateOnly From, DateOnly Through, CostFigure Azure, CostFigure Claude, CostFigure Total)
{
    public string Label => CostAnalysis.RangeLabel(Range);
}

public sealed record CostSpend(
    DateOnly Today,
    int DaysInMonth,
    int RemainingDays,
    CostFigure AzureMonthToDate,
    CostFigure ClaudeMonthToDate,
    CostFigure TotalMonthToDate,
    CostFigure AzureProjected,
    CostFigure ClaudeProjected,
    CostFigure TotalProjected);

// The Costs page's analysis: each UTC day, by resource and the month's spend, from rows already read, so every rule runs in a test.
// Days are UTC, because both cost reports bucket by UTC day and a turn counted on another boundary would be charged the wrong day's meters.
public sealed class CostAnalysis
{
    public const int RunRateDays = 7;

    // The longest range the spend box offers, so the read reaches back far enough for it.
    public const int LongestRangeDays = 30;

    public static string RangeLabel(CostRange range) => range switch
    {
        CostRange.Last30Days => "Last 30 Days",
        CostRange.Last7Days => "Last 7 Days",
        CostRange.Last2Days => "Last 2 Days",
        _ => "Month To Date",
    };

    // Month To Date runs from the month's first day through today; a Last N Days range is the N complete UTC days before today, because today's
    // capture is partial and the Azure report lags.
    public static (DateOnly From, DateOnly Through) RangeDays(CostRange range, DateOnly today) => range switch
    {
        CostRange.Last30Days => (today.AddDays(-30), today.AddDays(-1)),
        CostRange.Last7Days => (today.AddDays(-7), today.AddDays(-1)),
        CostRange.Last2Days => (today.AddDays(-2), today.AddDays(-1)),
        _ => (new DateOnly(today.Year, today.Month, 1), today),
    };
    public const string UnknownChannel = "(unknown)";
    public const string NoResourceId = "(no resource id)";

    private readonly IReadOnlyList<PricedCost> _priced;
    private readonly IReadOnlyList<AzureCostRow> _azure;
    private readonly IReadOnlyList<AnthropicCostRow> _anthropic;
    private readonly IReadOnlyList<CostTurn> _turns;
    private readonly IReadOnlyList<CostManifestResource> _manifest;
    private readonly bool _ledgerKnown;
    private readonly bool _turnsKnown;
    private readonly Dictionary<DateOnly, CostDay> _days;

    public CostAnalysis(CostAnalysisInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);

        _priced = new CostLedger(inputs.Rates).PriceAll(inputs.Calls ?? []);
        _azure = LatestAzure(inputs.Azure ?? []);
        _anthropic = LatestAnthropic(inputs.Anthropic ?? []);
        _turns = DistinctTurns(inputs.Turns ?? []);
        _manifest = inputs.Manifest ?? [];
        _ledgerKnown = inputs.LedgerRead;
        _turnsKnown = inputs.TurnsRead;

        _days = BuildDays();
    }

    // When the costs pipeline last captured each vendor's costs, apart from the last day the vendor has billed, so a stale pull and a vendor's own
    // lag read apart.
    // The rows the analysis was built from, latest capture of each, for the table of the month by vendor, part and day.
    public IReadOnlyList<PricedCost> Priced => _priced;
    public IReadOnlyList<AzureCostRow> AzureRows => _azure;
    public IReadOnlyList<AnthropicCostRow> AnthropicRows => _anthropic;

    // A resource's name where no manifest names it: the last segment of its id.
    public static string ResourceName(string? resourceId) => LastSegment(NormalizeResourceId(resourceId));

    public DateTimeOffset? AzurePulledAt => _azure.Count == 0 ? null : _azure.Max(row => row.CapturedAt);

    public DateTimeOffset? AnthropicPulledAt => _anthropic.Count == 0 ? null : _anthropic.Max(row => row.CapturedAt);

    public static DateOnly DayOf(DateTimeOffset instant) => DateOnly.FromDateTime(instant.UtcDateTime);

    public static string DayText(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    // The earliest day the page needs: the month's first, or the longest range's first day when it reaches into last month.
    public static DateOnly ReadFloor(DateOnly today)
    {
        var monthStart = new DateOnly(today.Year, today.Month, 1);
        var rangeStart = today.AddDays(-Math.Max(RunRateDays, LongestRangeDays));
        return monthStart < rangeStart ? monthStart : rangeStart;
    }

    // What was spent over a range, each vendor by the same rules as the month to date: Azure as billed, Claude as Anthropic's actual where captured
    // and the ledger where not, a missing day making the figure a floor rather than a zero.
    public CostRangeSpend Spent(CostRange range, DateOnly today)
    {
        var (from, through) = RangeDays(range, today);
        int days = through.DayNumber - from.DayNumber + 1;
        string span = $"{DayText(from)} to {DayText(through)} (UTC)";

        decimal azure = 0m;
        int azureDays = 0;
        decimal claude = 0m;
        int claudeActualDays = 0;
        int claudeLedgerDays = 0;
        bool claudeFloor = false;

        for (var date = from; date <= through; date = date.AddDays(1))
        {
            var day = DayOrEmpty(date);

            if (day.AzureBilled is decimal billed)
            {
                azure += billed;
                azureDays++;
            }

            var figure = day.Claude;

            if (figure.Amount is decimal amount)
            {
                claude += amount;

                if (day.AnthropicActual.HasValue)
                    claudeActualDays++;
                else
                    claudeLedgerDays++;
            }

            if (figure.IsFloor || figure.Amount is null)
                claudeFloor = true;
        }

        var azureFigure = azureDays == 0
            ? CostFigure.Unknown(CostDerivation.Measured, $"AzureCosts has no rows from {span}")
            : new CostFigure(azure, CostDerivation.Measured, $"Azure cost report on {azureDays} of {days} days, {span}; the newest days lag 8 to 72 hours",
                IsFloor: azureDays < days);

        var claudeFigure = claudeActualDays + claudeLedgerDays == 0
            ? CostFigure.Unknown(CostDerivation.Exact, $"neither Anthropic actuals nor the ledger are known from {span}")
            : new CostFigure(
                claude,
                claudeActualDays > 0 ? CostDerivation.Measured : CostDerivation.Exact,
                claudeActualDays == 0
                    ? $"from the ledger: no Anthropic actuals from {span} ({claudeLedgerDays} days)"
                    : $"Anthropic actuals on {claudeActualDays} days, the ledger on {claudeLedgerDays} days without actuals, {span}",
                claudeFloor);

        return new CostRangeSpend(range, from, through, azureFigure, claudeFigure, Combine(claudeFigure, azureFigure, CostDerivation.Measured));
    }

    public static string ChannelOf(string? stored)
        => string.IsNullOrWhiteSpace(stored) ? UnknownChannel : CostChannelVocabulary.Current(stored.Trim());

    // The pipeline re-reads a trailing window and appends, so each day stands as the whole of its latest capture; Azure's a resource group at a time,
    // since each group is captured by an append of its own, as CostQuery.BuildAzureDaily reads them.
    public static IReadOnlyList<AzureCostRow> LatestAzure(IEnumerable<AzureCostRow> rows)
        => rows
            .GroupBy(row => (row.UsageDate, Group: CostCopies.GroupOf(row.ResourceId)))
            .SelectMany(day => day.Where(row => row.CapturedAt == day.Max(latest => latest.CapturedAt)))
            .ToList();

    public static IReadOnlyList<AnthropicCostRow> LatestAnthropic(IEnumerable<AnthropicCostRow> rows)
        => rows
            .GroupBy(row => row.UsageDate)
            .SelectMany(day => day.Where(row => row.CapturedAt == day.Max(latest => latest.CapturedAt)))
            .ToList();

    public static string NormalizeResourceId(string? resourceId)
    {
        string id = (resourceId ?? string.Empty).Trim().TrimEnd('/');
        return id.Length == 0 ? NoResourceId : id.ToLowerInvariant();
    }

    // The longest manifest ARM id that is the cost row's id or a parent path of it, so .../extensiontopics/default belongs to its communication service.
    public static CostManifestResource? MatchManifest(string? resourceId, IReadOnlyList<CostManifestResource> manifest)
    {
        string id = (resourceId ?? string.Empty).Trim().TrimEnd('/');

        if (id.Length == 0)
            return null;

        return manifest
            .Where(resource => !string.IsNullOrWhiteSpace(resource.ArmId))
            .Where(resource =>
            {
                string arm = resource.ArmId.Trim().TrimEnd('/');
                return id.Equals(arm, StringComparison.OrdinalIgnoreCase)
                       || id.StartsWith(arm + "/", StringComparison.OrdinalIgnoreCase);
            })
            .OrderByDescending(resource => resource.ArmId.Trim().TrimEnd('/').Length)
            .FirstOrDefault();
    }

    public IReadOnlyList<string> Currencies
        => _azure.Select(row => row.Currency)
            .Concat(_anthropic.Select(row => row.Currency))
            .Where(currency => !string.IsNullOrWhiteSpace(currency))
            .Select(currency => currency.Trim().ToUpperInvariant())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(currency => currency, StringComparer.Ordinal)
            .ToList();

    public CostDay DayOrEmpty(DateOnly date)
        => _days.TryGetValue(date, out var day) ? day : Compose(date, [], [], null, null);

    public IReadOnlyList<ResourceCost> ByResource(DateOnly from, DateOnly through)
        => _azure
            .Where(row => row.UsageDate >= from && row.UsageDate <= through)
            .Select(row => (Row: row, Match: MatchManifest(row.ResourceId, _manifest)))
            .GroupBy(item => item.Match?.Id ?? NormalizeResourceId(item.Row.ResourceId), StringComparer.OrdinalIgnoreCase)
            .Select(group => new ResourceCost(
                group.Key,
                group.First().Match?.Name ?? LastSegment(NormalizeResourceId(group.First().Row.ResourceId)),
                group.Sum(item => item.Row.Cost)))
            .OrderByDescending(resource => resource.Cost)
            .ThenBy(resource => resource.Key, StringComparer.Ordinal)
            .ToList();

    // Null for a resource the manifest does not declare: no turn carries it.
    public static CostTieOff? TieOffOf(CostManifestResource? resource) => resource?.TieOff;

    // Projection = month to date before today + run rate × days left including today; the run rate is the last seven complete days that have data.
    // Today is left out of both, because its capture is partial and would be counted once as spend and again as a day of run rate.
    public CostSpend Spend(DateOnly today)
    {
        var monthStart = new DateOnly(today.Year, today.Month, 1);
        int daysInMonth = DateTime.DaysInMonth(today.Year, today.Month);
        int remaining = daysInMonth - today.Day + 1;
        string todayText = DayText(today);

        decimal azureMonth = 0m;
        decimal azureBeforeToday = 0m;
        int azureMonthDays = 0;
        decimal claudeMonth = 0m;
        decimal claudeBeforeToday = 0m;
        int claudeActualDays = 0;
        int claudeLedgerDays = 0;
        bool claudeFloor = false;

        for (var date = monthStart; date <= today; date = date.AddDays(1))
        {
            var day = DayOrEmpty(date);

            if (day.AzureBilled is decimal azure)
            {
                azureMonth += azure;
                azureMonthDays++;

                if (date < today)
                    azureBeforeToday += azure;
            }

            var claude = day.Claude;

            if (claude.Amount is decimal amount)
            {
                claudeMonth += amount;

                if (date < today)
                    claudeBeforeToday += amount;

                if (day.AnthropicActual.HasValue)
                    claudeActualDays++;
                else
                    claudeLedgerDays++;
            }

            if (claude.IsFloor || claude.Amount is null)
                claudeFloor = true;
        }

        decimal azureRateSum = 0m;
        int azureRateDays = 0;
        decimal claudeRateSum = 0m;
        int claudeRateDays = 0;
        int claudeRateActualDays = 0;
        bool claudeRateFloor = false;

        for (var date = today.AddDays(-RunRateDays); date < today; date = date.AddDays(1))
        {
            var day = DayOrEmpty(date);

            if (day.AzureBilled is decimal azure)
            {
                azureRateSum += azure;
                azureRateDays++;
            }

            var claude = day.Claude;

            if (claude.Amount is decimal amount)
            {
                claudeRateSum += amount;
                claudeRateDays++;

                if (day.AnthropicActual.HasValue)
                    claudeRateActualDays++;
            }

            if (claude.IsFloor || claude.Amount is null)
                claudeRateFloor = true;
        }

        var azureMonthToDate = azureMonthDays == 0
            ? CostFigure.Unknown(CostDerivation.Measured, $"AzureCosts has no rows from {DayText(monthStart)} to {todayText}")
            : new CostFigure(
                azureMonth,
                CostDerivation.Measured,
                $"Azure cost report on {azureMonthDays} of {today.Day} days this month; the newest days lag 8 to 72 hours",
                IsFloor: azureMonthDays < today.Day);

        var claudeMonthToDate = claudeActualDays + claudeLedgerDays == 0
            ? CostFigure.Unknown(CostDerivation.Exact, "neither Anthropic actuals nor the ledger are known this month")
            : new CostFigure(
                claudeMonth,
                claudeActualDays > 0 ? CostDerivation.Measured : CostDerivation.Exact,
                claudeActualDays == 0
                    ? $"from the ledger: no Anthropic actuals this month ({claudeLedgerDays} days)"
                    : $"Anthropic actuals on {claudeActualDays} days, the ledger on {claudeLedgerDays} days without actuals",
                claudeFloor);

        CostFigure azureProjected;

        if (azureRateDays == 0)
        {
            azureProjected = CostFigure.Unknown(CostDerivation.Estimated, $"no AzureCosts rows in the {RunRateDays} complete days before {todayText}, so there is no run rate");
        }
        else
        {
            decimal rate = azureRateSum / azureRateDays;
            azureProjected = new CostFigure(
                azureBeforeToday + rate * remaining,
                CostDerivation.Estimated,
                $"{CostMoney.Format(azureBeforeToday)} this month before {todayText} + run rate {CostMoney.Format(rate)} a day "
                + $"({azureRateDays} captured of the last {RunRateDays} complete days) × {remaining} days left including today");
        }

        CostFigure claudeProjected;

        if (claudeRateDays == 0)
        {
            claudeProjected = CostFigure.Unknown(CostDerivation.Estimated, $"no Claude cost is known in the {RunRateDays} complete days before {todayText}, so there is no run rate");
        }
        else
        {
            decimal rate = claudeRateSum / claudeRateDays;
            string source = claudeRateActualDays == 0
                ? "from the ledger: no Anthropic actuals in those days"
                : $"Anthropic actuals on {claudeRateActualDays} of them, the ledger on the rest";

            claudeProjected = new CostFigure(
                claudeBeforeToday + rate * remaining,
                CostDerivation.Estimated,
                $"{CostMoney.Format(claudeBeforeToday)} this month before {todayText} + run rate {CostMoney.Format(rate)} a day "
                + $"({claudeRateDays} of the last {RunRateDays} complete days, {source}) × {remaining} days left including today",
                claudeRateFloor || claudeFloor);
        }

        return new CostSpend(
            today,
            daysInMonth,
            remaining,
            azureMonthToDate,
            claudeMonthToDate,
            Combine(claudeMonthToDate, azureMonthToDate, CostDerivation.Measured),
            azureProjected,
            claudeProjected,
            Combine(claudeProjected, azureProjected, CostDerivation.Estimated));
    }

    private Dictionary<DateOnly, CostDay> BuildDays()
    {
        var dates = new SortedSet<DateOnly>();

        foreach (var call in _priced)
            dates.Add(DayOf(call.Entry.Timestamp));

        foreach (var row in _azure)
            dates.Add(row.UsageDate);

        foreach (var row in _anthropic)
            dates.Add(row.UsageDate);

        foreach (var turn in _turns)
            dates.Add(DayOf(turn.Timestamp));

        var callsByDay = _priced
            .GroupBy(call => DayOf(call.Entry.Timestamp))
            .ToDictionary(group => group.Key, group => (IReadOnlyList<PricedCost>)group.ToList());

        var turnsByDay = _turns
            .GroupBy(turn => DayOf(turn.Timestamp))
            .ToDictionary(group => group.Key, group => (IReadOnlyList<CostTurn>)group.ToList());

        var azureByDay = _azure
            .GroupBy(row => row.UsageDate)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<AzureCostRow>)group.ToList());

        var actualByDay = _anthropic
            .GroupBy(row => row.UsageDate)
            .ToDictionary(group => group.Key, group => group.Sum(row => row.Cost));

        var days = new Dictionary<DateOnly, CostDay>();

        foreach (var date in dates)
        {
            days[date] = Compose(
                date,
                callsByDay.TryGetValue(date, out var calls) ? calls : [],
                turnsByDay.TryGetValue(date, out var turns) ? turns : [],
                azureByDay.TryGetValue(date, out var azure) ? azure : null,
                actualByDay.TryGetValue(date, out decimal actual) ? (decimal?)actual : null);
        }

        return days;
    }

    private CostDay Compose(
        DateOnly date,
        IReadOnlyList<PricedCost> calls,
        IReadOnlyList<CostTurn> turns,
        IReadOnlyList<AzureCostRow>? azure,
        decimal? actual)
    {
        decimal? desktop = null;
        decimal? shared = null;
        decimal? undeclared = null;

        if (azure is { Count: > 0 })
        {
            var matched = azure.Select(row => (Row: row, Match: MatchManifest(row.ResourceId, _manifest))).ToList();
            undeclared = matched.Where(item => item.Match is null).Sum(item => item.Row.Cost);

            // An unread manifest ties nothing, so the split is unknown rather than every turn carrying $0.
            if (_manifest.Count == 0)
                return Day(date, calls, turns, actual, null, null, undeclared);

            desktop = matched.Where(item => TieOffOf(item.Match) == CostTieOff.Desktop).Sum(item => item.Row.Cost);
            shared = matched.Where(item => TieOffOf(item.Match) == CostTieOff.Shared).Sum(item => item.Row.Cost);
        }

        return Day(date, calls, turns, actual, desktop, shared, undeclared);
    }

    private CostDay Day(
        DateOnly date,
        IReadOnlyList<PricedCost> calls,
        IReadOnlyList<CostTurn> turns,
        decimal? actual,
        decimal? desktop,
        decimal? shared,
        decimal? undeclared)
        => new(
            date,
            _turnsKnown,
            turns.Count,
            _ledgerKnown,
            CostTotal.Of(calls),
            actual,
            desktop,
            shared,
            undeclared);

    private static CostFigure Combine(CostFigure claude, CostFigure azure, CostDerivation derivation)
    {
        if (claude.Amount is null && azure.Amount is null)
            return CostFigure.Unknown(derivation, "neither the Claude nor the Azure figure is known");

        return new CostFigure(
            (claude.Amount ?? 0m) + (azure.Amount ?? 0m),
            derivation,
            $"Claude {Part(claude)} + Azure {Part(azure)}",
            claude.IsFloor || azure.IsFloor || claude.Amount is null || azure.Amount is null);
    }

    private static string Part(CostFigure figure)
        => figure.Amount.HasValue ? $"{figure.Display} ({figure.Label})" : $"unknown ({figure.Label})";

    private static string LastSegment(string id)
    {
        int slash = id.LastIndexOf('/');
        return slash >= 0 && slash < id.Length - 1 ? id[(slash + 1)..] : id;
    }

    private static IReadOnlyList<CostTurn> DistinctTurns(IEnumerable<CostTurn> turns)
        => turns
            .Where(turn => !string.IsNullOrWhiteSpace(turn.TurnId))
            .GroupBy(turn => turn.TurnId.Trim(), StringComparer.Ordinal)
            .Select(group => new CostTurn(
                group.Key,
                group.Min(turn => turn.Timestamp),
                ChannelOf(group.Select(turn => turn.Channel).FirstOrDefault(channel => !string.IsNullOrWhiteSpace(channel)))))
            .OrderByDescending(turn => turn.Timestamp)
            .ThenBy(turn => turn.TurnId, StringComparer.Ordinal)
            .ToList();
}
