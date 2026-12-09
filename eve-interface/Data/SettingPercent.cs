using System;
using System.Globalization;

namespace maas.Data;

// The words a percent slider on Configure shows: 0.3 reads "30%", and a value saved off its steps of 5, such as 0.01, "1%".
public static class SettingPercent
{
    public static string Text(double share) => Math.Round(share * 100, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture) + "%";
}
