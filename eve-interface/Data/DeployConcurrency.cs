namespace maas.Data;

// How many rows Deploy All runs at once; in Data because its settings store is shared with eve-functions. Five, at most eight, because the tree
// rarely has more rows ready and Data Explorer's rows take two at a time regardless.
public static class DeployConcurrency
{
    public const int DefaultSteps = 5;
    public const int MinimumSteps = 1;
    public const int MaximumSteps = 8;

    public static bool StepsIsAllowed(int value) => value is >= MinimumSteps and <= MaximumSteps;

    public static string StepsRefusal(int value)
        => $"Concurrent Deploys must be from {MinimumSteps} to {MaximumSteps}; {value} was not saved.";
}
