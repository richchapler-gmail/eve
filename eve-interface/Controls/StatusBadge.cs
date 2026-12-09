using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace maas.Controls;

// The one badge in this app. A control rather than a style, because a style carries only the shape and the state mapping would be duplicated at every call site.
// The shape lives in Themes/Generic.xaml, which the DefaultStyleKey resolves against.
public sealed class StatusBadge : Control
{
    // Fill, stroke, and text, for one state in one theme.
    private sealed record Ink(Color Fill, Color Stroke, Color Text);

    private sealed record Appearance(
        string Glyph,
        string GlyphFont,
        string Label,
        Ink Light,
        Ink Dark,
        bool Emphasised,
        string Meaning = "",
        string? Theme = null);

    private static Color Rgb(uint value)
        => Color.FromArgb(0xFF, (byte)(value >> 16), (byte)(value >> 8), (byte)value);

    private static Color Wash(uint value, byte alpha)
        => Color.FromArgb(alpha, (byte)(value >> 16), (byte)(value >> 8), (byte)value);

    private static readonly Color Transparent = Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF);

    // A deploy state reads as a tinted pill: the hue carries the meaning and the fill is a wash of it so the text stays legible.
    // The font is a parameter because Manual is an icon and Segoe UI has no person.
    private static Appearance Deploy(string glyph, string label, uint light, uint dark, string meaning, string font = "Segoe UI", string? theme = null)
        => new(
            glyph,
            font,
            label,
            new Ink(Wash(light, 0x1F), Wash(light, 0x8C), Rgb(light)),
            new Ink(Wash(dark, 0x28), Wash(dark, 0x99), Rgb(dark)),
            Emphasised: true,
            Meaning: meaning,
            Theme: theme);

    // One table, one place: the state's colour and its meaning sit together so the definition cannot drift from what the code enforces.
    // The hue is for legibility and scanning, never for meaning; the label and glyph are enough on their own.
    private static readonly IReadOnlyDictionary<BadgeState, Appearance> Appearances =
        new Dictionary<BadgeState, Appearance>
        {
            // A question mark because nothing has been asked yet; an empty circle reads as a step not yet done.
            [BadgeState.Unconfirmed] = Deploy("?", "UNCONFIRMED", 0x6B7885, 0x9AA9B8,
                "Nothing has been established about this resource yet: it has not been asked about, or the answer is not back. Any value the row shows is one we hold and are running on, not one Azure has confirmed this session."),

            [BadgeState.Confirming] = Deploy("\u25CC", "CONFIRMING", 0x0A6E8A, 0x5FD7FF,
                "Asking Azure whether this resource exists and, where settings are declared, whether it matches them. The ring turns for as long as that call is in flight. Whatever the row showed before is still what we last knew.",
                theme: StateTheme.Running),

            [BadgeState.Pending] = Deploy("\u25CB", "PENDING", 0x6B7885, 0x9AA9B8,
                "Ticked for this Deploy All and not started yet. It starts once every row it depends on has finished and a place in the run is free; Configure sets how many run at once."),

            // The settings gear, because the remedy is on Configure; NOT PROVEN's amber, the hue a row already wore while it waited on a person.
            [BadgeState.ConfigurationPending] = Deploy("\uE713", "CONFIGURATION PENDING", 0x735400, 0xF0BB55,
                "This step cannot proceed until a value is set on Configuration. Nothing has failed and nothing was written; the row's comment names the setting and where it is. Set it, then run the row again.",
                "Segoe MDL2 Assets"),

            [BadgeState.Running] = Deploy("\u25B6", "RUNNING", 0x0A6E8A, 0x5FD7FF,
                "This step is deploying now. The ring turns for as long as the work is in flight, and when it ends the row is confirmed against Azure rather than taking the step's word for the result.",
                theme: StateTheme.Running),

            // A bare check mark, because U+2611 resolves through Segoe UI Emoji and ignores Foreground.
            [BadgeState.Confirmed] = Deploy("\u2713", "CONFIRMED", 0x116B5C, 0x6FDCC4,
                "Read live from Azure this session and confirmed: all declared settings matched, or no settings were declared and existence was the whole check. The deploy log shows the call and any comparisons.",
                theme: StateTheme.Done),

            [BadgeState.FailedToConfirm] = Deploy("!", "FAILED TO CONFIRM", 0x8A6D0B, 0xE8C46A,
                "Azure was asked and no verdict came back: the call was refused, timed out, or failed in transport. Nothing here says the resource is wrong, only that it could not be established to be right. The reason is on the row."),

            [BadgeState.NotProven] = Deploy("\u2026", "NOT PROVEN", 0x735400, 0xF0BB55,
                "What can be read matches, and something still has to happen before the row can be confirmed; the label says what. BACKFILL PENDING means the graph's tables are still filling. Not a failure."),

            // Found, and not as declared. A DELTA, because that is the whole content of the state:
            // there is a difference, and it is the difference a deploy closes.
            [BadgeState.Divergent] = Deploy("\u0394", "DIVERGENT", 0x8A6D0B, 0xE8C46A,
                "Azure answered, the resource is there, and it does not match what this repository declares. Nothing has failed: the row is out of date, not broken, and the Deploy button on it publishes the difference. The reason is on the row. Distinct from ERROR, which means something is actually wrong — absent, or built by a step that failed."),

            // We reached a verdict and it is bad. About the resource, not about our knowledge.
            [BadgeState.Error] = Deploy("\u2715", "ERROR", 0xB3261E, 0xFF8A8A,
                "Azure answered and the answer is bad: the resource is not deployed, or it is present and does not match what the manifest declares, or the step that would have built it failed, or what we hold belongs to a different deployment than the header names. The reason is on the row.",
                theme: StateTheme.Failed),

            // Who, not what. Violet on purpose, because it is none of the verdict hues and reading it as a state is the mistake it prevents.
            [BadgeState.Entered] = Deploy("\uE823", "ENTERED", 0x3E6A93, 0x8DB6E0,
                "When this turn was said; the badge's text is the time.", "Segoe MDL2 Assets"),

            [BadgeState.Manual] = Deploy("\uE77B", "MANUAL", 0x6D4AAE, 0xB79CEB,
                "A person performs this step's work, because Azure exposes no way to automate it. This is not a state and not a failure: the row's own badge beside it says whether the resource has been confirmed, and a manual step reaches CONFIRMED by exactly the same live read as every other step. A run whose only outstanding work is manual is complete.",
                "Segoe MDL2 Assets"),

            // Two bars for two at a time, in MANUAL's violet family because it says how a row runs, never what state it is in.
            [BadgeState.FewerAtOnce] = Deploy("\u2016", $"{maas.Deploy.DataExplorerClient.CommandsAtOnce} AT A TIME", 0x6D4AAE, 0xB79CEB,
                $"Data Explorer takes this row's commands {maas.Deploy.DataExplorerClient.CommandsAtOnce} at a time and its data loads one at a time, whatever Concurrent Deploys says, because the one-node cluster refuses more."),

            // A link, because the turn before is packed only as part of the turn it leads into.
            [BadgeState.TurnBefore] = Deploy("\uE71B", "TURN BEFORE", 0x3E6A93, 0x8DB6E0,
                "The turn just before a packed turn in its own conversation, packed with it so the answer reads with the line that asked for it. It is part of the turn it leads into, and its number is its own similarity to the prompt.",
                "Segoe MDL2 Assets"),

            [BadgeState.EnrichWaiting] = Deploy("\u25CB", "WAITING", 0x6B7885, 0x9AA9B8,
                "Enrich has not been called for this turn yet; the step runs when it is."),

            [BadgeState.EnrichRunning] = Deploy("\u25B6", "RUNNING", 0x0A6E8A, 0x5FD7FF,
                "Enrich is running this step for this turn; enrich_prompt_stream says each second how long it has run.",
                theme: StateTheme.Running),

            [BadgeState.EnrichDone] = Deploy("\u2713", "DONE", 0x116B5C, 0x6FDCC4,
                "This step ran for this turn; the row says what it found, and pressing it shows the whole of it.",
                theme: StateTheme.Done),

            [BadgeState.EnrichFailed] = Deploy("\u2715", "FAILED", 0xB3261E, 0xFF8A8A,
                "Enrich did not answer for this turn, so the prompt was sent as typed; the bubble says at which step and why.")
        };

    // The word a state is drawn with when no Text is set, so a layout can size a column to the badges it will hold.
    public static string LabelFor(BadgeState state)
        => Appearances.TryGetValue(state, out Appearance? appearance) ? appearance.Label : string.Empty;

    public StatusBadge()
    {
        DefaultStyleKey = typeof(StatusBadge);

        // The System tab flips RequestedTheme at runtime, so the badge has to repaint rather than
        // keep the ink it was born with.
        ActualThemeChanged += (_, _) => Apply();
    }

    public static readonly DependencyProperty StateProperty = DependencyProperty.Register(
        nameof(State), typeof(BadgeState), typeof(StatusBadge),
        new PropertyMetadata(BadgeState.Unconfirmed, (d, _) => ((StatusBadge)d).Apply()));

    public BadgeState State
    {
        get => (BadgeState)GetValue(StateProperty);
        set => SetValue(StateProperty, value);
    }

    // Set only where the label is data rather than a state name, such as a deploy row's pending text; left unset,
    // the state's own word is used.
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(StatusBadge),
        new PropertyMetadata(null, (d, _) => ((StatusBadge)d).Apply()));

    public string? Text
    {
        get => (string?)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    // True for a badge drawn on a dark surface inside a light page, such as the Trials page's dark blue bars: it takes the dark ink whatever the theme.
    // Set as a property because RequestedTheme on the badge alone did not reach the ink it is drawn with.
    public static readonly DependencyProperty OnDarkSurfaceProperty = DependencyProperty.Register(
        nameof(OnDarkSurface), typeof(bool), typeof(StatusBadge),
        new PropertyMetadata(false, (d, _) => ((StatusBadge)d).Apply()));

    public bool OnDarkSurface
    {
        get => (bool)GetValue(OnDarkSurfaceProperty);
        set => SetValue(OnDarkSurfaceProperty, value);
    }

    // The ring lives here because motion is a property of the state, so it shares the badge's tooltip.
    // IsBusy must be true only while the work is in flight; leaving it set over finished work is a bug in the caller.
    public static readonly DependencyProperty IsBusyProperty = DependencyProperty.Register(
        nameof(IsBusy), typeof(bool), typeof(StatusBadge),
        new PropertyMetadata(false, (d, _) => ((StatusBadge)d).Apply()));

    public bool IsBusy
    {
        get => (bool)GetValue(IsBusyProperty);
        set => SetValue(IsBusyProperty, value);
    }

    // The ring stands where the glyph is while the work runs, so it is the badge's own icon that spins.
    public static readonly DependencyProperty SpinnerVisibilityProperty = DependencyProperty.Register(
        nameof(SpinnerVisibility), typeof(Visibility), typeof(StatusBadge),
        new PropertyMetadata(Visibility.Collapsed));

    public Visibility SpinnerVisibility
    {
        get => (Visibility)GetValue(SpinnerVisibilityProperty);
        private set => SetValue(SpinnerVisibilityProperty, value);
    }

    public static readonly DependencyProperty GlyphVisibilityProperty = DependencyProperty.Register(
        nameof(GlyphVisibility), typeof(Visibility), typeof(StatusBadge),
        new PropertyMetadata(Visibility.Visible));

    public Visibility GlyphVisibility
    {
        get => (Visibility)GetValue(GlyphVisibilityProperty);
        private set => SetValue(GlyphVisibilityProperty, value);
    }

    // What the template renders. Written by Apply, never by a call site.
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(StatusBadge), new PropertyMetadata(string.Empty));

    public string Label
    {
        get => (string)GetValue(LabelProperty);
        private set => SetValue(LabelProperty, value);
    }

    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(
        nameof(Glyph), typeof(string), typeof(StatusBadge), new PropertyMetadata(string.Empty));

    public string Glyph
    {
        get => (string)GetValue(GlyphProperty);
        private set => SetValue(GlyphProperty, value);
    }

    public static readonly DependencyProperty GlyphFontFamilyProperty = DependencyProperty.Register(
        nameof(GlyphFontFamily), typeof(FontFamily), typeof(StatusBadge), new PropertyMetadata(null));

    public FontFamily? GlyphFontFamily
    {
        get => (FontFamily?)GetValue(GlyphFontFamilyProperty);
        private set => SetValue(GlyphFontFamilyProperty, value);
    }

    public static readonly DependencyProperty LabelWeightProperty = DependencyProperty.Register(
        nameof(LabelWeight), typeof(Windows.UI.Text.FontWeight), typeof(StatusBadge),
        new PropertyMetadata(Microsoft.UI.Text.FontWeights.Normal));

    public Windows.UI.Text.FontWeight LabelWeight
    {
        get => (Windows.UI.Text.FontWeight)GetValue(LabelWeightProperty);
        private set => SetValue(LabelWeightProperty, value);
    }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        Apply();
    }

    private void Apply()
    {
        if (!Appearances.TryGetValue(State, out Appearance? appearance))
            return;

        var ink = ActualTheme == ElementTheme.Light && !OnDarkSurface ? appearance.Light : appearance.Dark;

        Label = string.IsNullOrWhiteSpace(Text) ? appearance.Label : Text!;
        Glyph = appearance.Glyph;
        GlyphFontFamily = new FontFamily(appearance.GlyphFont);
        SpinnerVisibility = IsBusy ? Visibility.Visible : Visibility.Collapsed;
        GlyphVisibility = IsBusy ? Visibility.Collapsed : Visibility.Visible;
        LabelWeight = appearance.Emphasised
            ? Microsoft.UI.Text.FontWeights.SemiBold
            : Microsoft.UI.Text.FontWeights.Normal;

        // Running, done and failed wear the state theme on any surface, so they look as the footer does; the other states keep their own hues.
        if (appearance.Theme is { } theme)
        {
            Background = StateTheme.Fill(theme);
            BorderBrush = StateTheme.Edge(theme);
            Foreground = StateTheme.Text(theme);
        }
        else
        {
            Background = new SolidColorBrush(ink.Fill);
            BorderBrush = new SolidColorBrush(ink.Stroke);
            Foreground = new SolidColorBrush(ink.Text);
        }

        // Set here rather than at the call sites, so there is one definition per state, beside the state it defines.
        if (!string.IsNullOrEmpty(appearance.Meaning))
            ToolTipService.SetToolTip(this, appearance.Meaning);
    }
}
