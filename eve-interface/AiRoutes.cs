using System;
using System.Collections.Generic;

namespace maas;

// One line of the [AI Model] section, a plain triple because DeployRow carries Brush and cannot be linked into the test project.
public readonly record struct AiRouteLine(string Label, string? Value, string Source);

// One route, one endpoint and the model the desktop answers on, all through fnGenerate.
public static class AiRoutes
{
    // Printed instead of the route when the function is not deployed yet. "NULL" would say the
    // value was missing; the truth is that nothing is answering, which is a different statement.
    public const string NoSeat = "nothing wired yet";

    // Printed when the picker has not been used yet; not NoSeat, because the route is live and the function's default would answer.
    public const string NoModel = "nothing chosen yet";

    // The route and endpoint share one source, the deployed function, while the model comes from the picker or the function default.
    public static IReadOnlyList<AiRouteLine> Describe(
        string? route,
        string? endpoint,
        string routeSource,
        string? desktopModel,
        string desktopModelSource)
    {
        return new[]
        {
            new AiRouteLine("Answers", Or(route, NoSeat), routeSource),
            new AiRouteLine("Endpoint", Or(endpoint, NoSeat), routeSource),
            new AiRouteLine("Desktop model", Or(desktopModel, NoModel), desktopModelSource)
        };
    }

    // A blank value is a statement about the world, not a hole in the row, so it is replaced by the
    // sentence saying which statement it is rather than left to render as an empty cell.
    internal static string Or(string? value, string whenBlank)
        => string.IsNullOrWhiteSpace(value) ? whenBlank : value;
}
