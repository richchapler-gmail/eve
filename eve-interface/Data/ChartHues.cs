namespace maas.Data;

// The charts' one set of colours, as numbers both the app's charts and the Grafana house style read, so a type is the same colour in both.
public static class ChartHues
{
    public static readonly uint[] Hues = [0x4E79A7, 0xF28E2B, 0x59A14F, 0xE15759, 0x76B7B2, 0xEDC948, 0xB07AA1, 0xFF9DA7, 0x9C755F, 0xBAB0AC];

    public static uint Hue(int index) => Hues[((index % Hues.Length) + Hues.Length) % Hues.Length];

    public static string Hex(int index) => $"#{Hue(index):X6}";
}
