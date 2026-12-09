using System;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace maas;

// The one place code reads the chat container chrome that App.xaml declares, so the input and the response stay a pair.
// It throws on a missing key rather than falling back, because a hardcoded default would render the wrong chrome unnoticed.
internal static class ChatContainerChrome
{
    public static Brush BorderBrush => Lookup<Brush>("ChatContainerBorderBrush");

    public static CornerRadius CornerRadius => Lookup<CornerRadius>("ChatContainerCornerRadius");

    // A bubble's chrome by side, for Conversation's benchmark thread.
    // The user's is a rounder blue; the assistant's matches the prompt input, with processing in its own green.
    public static CornerRadius BubbleCornerRadius(bool isUser) => isUser ? new CornerRadius(14) : CornerRadius;

    public static Brush BubbleBackground(bool isUser, bool isProcessing = false) => isUser
        ? new SolidColorBrush(Color.FromArgb(0xFF, 0xD9, 0xEC, 0xFF))
        : isProcessing
            ? new SolidColorBrush(Color.FromArgb(0xFF, 0xF4, 0xFB, 0xF8))
            : new SolidColorBrush(Colors.White);

    public static Brush BubbleBorderBrush(bool isUser, bool isProcessing = false) => isUser
        ? new SolidColorBrush(Color.FromArgb(0xFF, 0xB8, 0xD9, 0xF8))
        : isProcessing
            ? new SolidColorBrush(Color.FromArgb(0xFF, 0x7A, 0xC7, 0xA2))
            : BorderBrush;

    public static Color BubbleInk => Color.FromArgb(0xFF, 0x1F, 0x29, 0x37);

    private static T Lookup<T>(string key)
    {
        var resources = Application.Current?.Resources
            ?? throw new InvalidOperationException($"No application resources are available to resolve '{key}'.");

        if (!resources.TryGetValue(key, out object? value) || value is not T typed)
        {
            throw new InvalidOperationException(
                $"App.xaml must declare '{key}' as {typeof(T).Name}. The chat containers reference it so they stay matched.");
        }

        return typed;
    }
}
