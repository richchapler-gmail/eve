using System;
using System.Collections.Generic;


namespace maas.Deploy;

// Provenance fills the Comments column, so every value is a short predicate about the row.
// The column is sized to its longest value, so words the surrounding columns already say are left out.
public static class DeployProvenance
{
    // ---- what a row holds before anything is asked ------------------------------------------------

    public const string DeployResult = "last deploy";

    // The application registration's credential is stored per Windows user and carries no deployment
    // stamp, so it is reported without one rather than being given the header's by implication.
    public const string CredentialStore = "credential store";

    // Not a record of anything. A permanent name is composed from the prefix in appsettings.json, so
    // it is known without asking anyone.
    public const string NamingConvention = "permanent prefix";

    // ---- what a row holds while something is happening to it --------------------------------------

    public const string RunningNow = "running now";

    public const string ProducedByThisRun = "produced; confirming";

    public const string ReportedByThisRun = "reported";

    public const string DecidedByThisRun = "decided; confirming";

    public const string AwaitingPerson = "awaiting a person";

    // ---- what a row holds after Azure has been asked ----------------------------------------------

    public static string ConfirmedInAzure(DateTimeOffset at) => $"confirmed {at:HH:mm:ss}";

    public static string CheckedAzure(DateTimeOffset at) => $"checked {at:HH:mm:ss}";

    public static string Refused(DateTimeOffset at) => $"refused {at:HH:mm:ss}";

    public static string NoAnswer(DateTimeOffset at) => $"no answer {at:HH:mm:ss}";

    public static string OperationResult(string operation, DateTimeOffset completedAt, DeployStepState state,
        bool dependencySucceeded, string? zone = null)
    {
        string verdict = state switch
        {
            DeployStepState.Error => "failed",
            DeployStepState.Confirmed => "confirmed",
            DeployStepState.Unconfirmed => dependencySucceeded ? "succeeded, unconfirmed" : "not attempted",
            DeployStepState.NotProven => "not proven",
            DeployStepState.FailedToConfirm => "failed to confirm",
            DeployStepState.Divergent => "divergent",
            DeployStepState.Running => "running",
            DeployStepState.Pending => "pending",
            DeployStepState.ConfigurationPending => "configuration pending",
            _ => throw new ArgumentOutOfRangeException(nameof(state))
        };
        return $"{operation} {maas.Data.DisplayTimeZoneSettings.Format(completedAt, zone ?? maas.Data.DisplayClock.TimeZone, "HH:mm")}, {verdict}";
    }

    // The longest value the column can hold, left long on purpose: it is an exception report, so both timestamps stay.
    public static string FromAnotherDeployment(string held, string? current, string source)
        => $"deployment {held}, not {current} \u00b7 {source}";

    // ---- the line above the list ------------------------------------------------------------------

    // Every value the Comments column can hold, enumerated so that something is able to check each one.
    public static IReadOnlyList<string> EveryValue { get; } = BuildEveryValue();

    private static IReadOnlyList<string> BuildEveryValue()
    {
        var at = new DateTimeOffset(2026, 9, 8, 9, 23, 22, TimeSpan.Zero);

        return
        [
            DeployResult,
            CredentialStore,
            NamingConvention,
            RunningNow,
            ProducedByThisRun,
            ReportedByThisRun,
            DecidedByThisRun,
            AwaitingPerson,
            ConfirmedInAzure(at),
            CheckedAzure(at),
            Refused(at),
            NoAnswer(at),
            FromAnotherDeployment("202607261830", "202609072047", DeployResult)
        ];
    }
}
