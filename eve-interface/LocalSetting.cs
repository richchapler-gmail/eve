using Windows.Storage;

namespace maas;

// This Windows user's settings on this computer, read and written in one place; a stored value that is not text reads as nothing.
public static class LocalSetting
{
    public static string? Read(string name)
        => ApplicationData.Current.LocalSettings.Values.TryGetValue(name, out object? value) && value is string text ? text : null;

    public static void Write(string name, string value) => ApplicationData.Current.LocalSettings.Values[name] = value;

    // True when there was something to remove.
    public static bool Remove(string name) => ApplicationData.Current.LocalSettings.Values.Remove(name);
}
