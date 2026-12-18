namespace maas.Data;

// Time taken as minutes and seconds, 3:18, the one way every status and log line says it; the unit is read from the colon, so it carries none.
public static class ElapsedClock
{
    public static string Text(System.TimeSpan elapsed)
        => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{(int)System.Math.Max(0, elapsed.TotalMinutes)}:{System.Math.Max(0, elapsed.Seconds):00}");
}
