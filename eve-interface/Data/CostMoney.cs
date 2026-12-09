using System;
using System.Globalization;

namespace maas.Data;

// Two decimals once there is a cent to show, then only as many as it takes to show something, to a ceiling of eight places.
// Always invariant culture because the rates are USD, and only ever handed an amount that is known.
public static class CostMoney
{
    // The smallest amount that can be written without collapsing to zero.
    public const int MaximumDecimals = 8;

    public static string Format(decimal amount)
    {
        if (amount == 0m)
            return "$0.00";

        bool negative = amount < 0m;
        decimal magnitude = Math.Abs(amount);

        if (magnitude >= 0.01m)
            return Sign(negative) + magnitude.ToString("$0.00", CultureInfo.InvariantCulture);

        // Grow the scale until the rounded value stops being zero, then take one more place so that
        // two amounts of the same magnitude do not render identically.
        for (int decimals = 3; decimals <= MaximumDecimals; decimals++)
        {
            if (Math.Round(magnitude, decimals, MidpointRounding.AwayFromZero) == 0m)
                continue;

            int shown = Math.Min(decimals + 1, MaximumDecimals);
            return Sign(negative) + magnitude.ToString(Pattern(shown), CultureInfo.InvariantCulture);
        }

        // Said as a bound, because that is the only honest thing to say about an amount below what eight places can express.
        return Sign(negative) + "<$0." + new string('0', MaximumDecimals - 1) + "1";
    }

    // "~$0.016": three places, which is enough for a trial's cost, with the tilde saying it was rounded.
    public static string Rounded(decimal amount)
        => "~" + Sign(amount < 0m) + "$" + Math.Round(Math.Abs(amount), 3, MidpointRounding.AwayFromZero).ToString("0.000", CultureInfo.InvariantCulture);

    private static string Sign(bool negative) => negative ? "-" : string.Empty;

    private static string Pattern(int decimals) => "$0." + new string('0', decimals);
}
