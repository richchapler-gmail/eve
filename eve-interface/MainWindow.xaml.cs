using maas.Providers;
using maas.Data;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;
using Windows.UI;
using Windows.ApplicationModel.DataTransfer;
using Azure.Core;
using maas.Azure;
using maas.Controls;
using maas.Deploy;
using maas.Diagnostics;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.Streams;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace maas;

public sealed partial class MainWindow : Window
{
    // The enrich call, which runs in the function app and nowhere else; null means the turn is not enriched.
    private EnrichClient? _enrichClient;

    // The record half of Deliver. Null means nothing is configured to record, which the Deliver row says
    // in words rather than leaving the reader to notice an absence.
    private TranscribeClient? _transcribeClient;

    // The desktop's door to fnGenerate, which answers the turn: eve-documentation/DECISIONS.md#decision-fngenerate-is-the-one-model-door-and-never-retries.
    private GenerateClient? _generateClient;

    // The Costs table's writer inside the application; null until a Kusto connection exists, which the Cost tab reports as nothing having happened yet.
    private DataExplorerCostSink? _costSink;

    private SendEvent? _sendEvent;
    private DataExplorerLogStore? _logStore;

    // Read-only and free: Analyze calls no model, here or in Azure Data Explorer.
    private AnalyzeStore? _analysisStore;
    private TranscriptStore? _transcriptStore;
    private KustoStore? _graphStore;

    // Session groups log records; conversation is what recall treats as now, so a chat reset starts a new one.
    private readonly string _sessionId = Guid.NewGuid().ToString("N");
    private string _conversationId = Guid.NewGuid().ToString("N");
    private PrepareConversation? _prepareConversation;

    private readonly AzureAuthService _authService = new();
    private readonly AppLog _log = new();

    // The app's one popup; every wait or result that needs one shows a line in it under its own key.
    private StatusPopup? _statusPopupInstance;
    private StatusPopup _statusPopup => _statusPopupInstance ??= new StatusPopup(() => (Content as FrameworkElement)?.XamlRoot, message => _log.Error(message));
    private readonly DeployLiveValueCache _liveDeploymentValues;


    public MainWindow()
    {
        _liveDeploymentValues = new DeployLiveValueCache(ReadLiveDeploymentValuesAsync, TimeSpan.FromSeconds(15));

        this.InitializeComponent();
        LogDetailResizeBar.Target = LogDetailBorder;
        ShowLogDetailHeading(LogDetailEmpty, chosen: false);
        ShowAssistantName();
        ShowGraphSidePanel(LocalSetting.Read(GraphSidePanelCollapsedSetting) != "true");

        // Held until the log's sink is attached, then sent with the rest.
        if (maas.Diagnostics.CrashRecord.TakeLast() is { } crash)
            _log.Error($"The last session ended on an exception: {crash}");

        // Sign-in prompts open as Windows' own dialog over this window, and the Windows account is tried silently first.

        // The header carries the build number, so a screenshot of any page says which build it shows.
        try
        {
            var version = Windows.ApplicationModel.Package.Current.Id.Version;
            BuildTextBlock.Text = BuildNumber.Text(version.Major, version.Minor, version.Build, version.Revision);
            using var whatsNew = typeof(MainWindow).Assembly.GetManifestResourceStream(BuildNumber.WhatsNewResource);
            using var reader = whatsNew is null ? null : new StreamReader(whatsNew);
            if (BuildNumber.WhatsNew(reader?.ReadToEnd()) is { } lines)
                ToolTipService.SetToolTip(BuildTextBlock, lines);
        }
        catch (InvalidOperationException)
        {
            // Run unpackaged, there is no package version to show, and the header shows none.
        }

        LoadDeployRowResults();

        // The five per-call model dropdowns are bound in LoadModelRowsAsync, where each is filled
        // and pointed at its own collection, so one call's list cannot be shown under another's header.
        LogListView.ItemsSource = _logs;
        InitializeLogTypeFilter();
        DisplayClock.TimeZone = ConfigureSettings.DisplayTimeZone;
        PopulateConfigureSettingsBoxes();

        // ShowTab starts and stops the timer, so it follows what is visible rather than the markup default.
        _transcripts.CollectionChanged += (_, _) => TranscriptTurnView.Content = _transcripts.FirstOrDefault();
        PrepareTranscriptTimingControls();

        _transcriptsControlsReady = true;

        SeedDeployHeaderFromLastResult();
        InitializeDeploySteps();
        DeployStepItems.ItemsSource = _deployRows;

        // The heading binds its cell widths to the same object every row binds to, so it cannot sit over the wrong column.
        DeployStepHeader.DataContext = _deployColumns;
        LoadDeployAuthFields();

        ShowTab(AppTab.Logs);
        UpdateSessionDisplay();

        HeaderLoginToolTip.Content = "eve";

        _log.EntryAdded += (_, entry) =>
        {
            _ = DispatcherQueue.TryEnqueue(() =>
            {
                // Quiet, as Auto Refresh is: a deploy writes hundreds of lines, and each would otherwise take the status bar from the deploy itself.
                if (_pageShown && _selectedTab == AppTab.Logs)
                    _ = RefreshLogOverlayAsync();
            });
        };
        // A send can fail after the sink validated, so the bar reports it rather than leaving every row silently pending.
        _log.SinkFailed += (_, ex) =>
        {
            _ = DispatcherQueue.TryEnqueue(() => ReportLogSinkSendFailed(ex));
        };
        _log.SinkRecovered += (_, _) =>
        {
            _ = DispatcherQueue.TryEnqueue(ClearLogSinkSendWarning);
        };

        _log.Info("App started");

        ShowSignInState();

        // The saved sign-in is used when there is one and a sign-in asked for only when there is none or it no longer works; Sign Out forgets it, so
        // another person signs in as themselves.
        _ = DispatcherQueue.TryEnqueue(() => AuthenticateWithAzureServicePrincipalAsync(allowInteractive: true));


        // The window size is declared here and nowhere else, because a WinUI 3 Window has no Width or Height in XAML.
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
        var appWindow = AppWindow.GetFromWindowId(windowId);
        PlaceOnOpening(appWindow);
        ApplyWindowIcon(appWindow);
    }

    // The size and screen are PlaceWindow's; a screen that cannot be read leaves the window where Windows put it, at the opening size.
    private void PlaceOnOpening(AppWindow appWindow)
    {
        try
        {
            var primary = DisplayArea.Primary;
            var areas = DisplayArea.FindAll();
            var screens = new List<WindowScreen>();
            for (int index = 0; index < areas.Count; index++)
            {
                var work = areas[index].WorkArea;
                screens.Add(new WindowScreen(new WindowBounds(work.X, work.Y, work.Width, work.Height), areas[index].DisplayId.Value == primary.DisplayId.Value));
            }
            var bounds = PlaceWindow.On(screens);
            appWindow.MoveAndResize(new RectInt32(bounds.X, bounds.Y, bounds.Width, bounds.Height));
        }
        catch (Exception ex)
        {
            _log.Error("The window could not be placed on a screen: " + ex.Message);
            appWindow.Resize(new SizeInt32(PlaceWindow.OpeningWidth, PlaceWindow.OpeningHeight));
        }
    }

    // WinUI does not inherit the window or taskbar icon from ApplicationIcon, so point
    // AppWindow at the .ico that ships next to the executable.
    private void ApplyWindowIcon(AppWindow appWindow)
    {
        try
        {
            string iconPath = Path.Combine(AppContext.BaseDirectory, "Icons", "eve.ico");
            if (!File.Exists(iconPath))
            {
                _log.Error($"Window icon not found at {iconPath}; using the default icon.");
                return;
            }

            appWindow.SetIcon(iconPath);
        }
        catch (Exception ex)
        {
            _log.Error("Window icon could not be applied: " + ex.Message);
        }
    }


    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
                return match;

            var nested = FindDescendant<T>(child);
            if (nested != null)
                return nested;
        }

        return null;
    }

    // Every copy in this window goes through here and reports its outcome: nothing to copy, clipboard refused, or copied.
    // The button label is the confirmation; the log line is the durable copy and the only one for keyboard accelerators and menu items.
    private bool CopyTextToClipboard(string text, string what, object? sender = null)
    {
        if (string.IsNullOrEmpty(text))
        {
            ConfirmCopy(sender, "Nothing to copy");
            _log.Info($"Copy {what}: nothing to copy");
            return false;
        }

        try
        {
            var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
            package.SetText(text);
            Clipboard.SetContent(package);
        }
        catch (Exception ex)
        {
            ConfirmCopy(sender, "Copy failed");
            _log.Error($"Copy {what} failed: {ex}");
            return false;
        }

        ConfirmCopy(sender, "Copied");
        _log.Info($"Copied {what} to clipboard ({text.Length:N0} chars)");
        return true;
    }

    // How long the confirmation stays on the button: long enough to be read, short enough that the button says what it does before it is pressed again.
    private static readonly TimeSpan CopyConfirmationDuration = TimeSpan.FromSeconds(1.6);

    // Swaps the pressed button's label for the outcome and restores it, keyed by the button so two quick presses cannot restore each other's labels.
    private readonly Dictionary<ButtonBase, (object Original, DispatcherQueueTimer Timer)> _copyConfirmations = new();

    private void ConfirmCopy(object? sender, string outcome)
    {
        if (sender is not ButtonBase button)
            return;

        // A second press before the first has restored must not capture "Copied" as the original.
        object original = _copyConfirmations.TryGetValue(button, out var pending)
            ? pending.Original
            : button.Content;

        pending.Timer?.Stop();

        DispatcherQueueTimer timer = DispatcherQueue.CreateTimer();
        timer.Interval = CopyConfirmationDuration;
        timer.IsRepeating = false;
        timer.Tick += (t, _) =>
        {
            t.Stop();

            if (_copyConfirmations.Remove(button, out var held))
                button.Content = held.Original;
        };

        _copyConfirmations[button] = (original, timer);
        button.Content = CopyConfirmationContent(original, outcome);
        timer.Start();
    }

    // A word on a word button, a glyph on a glyph button, and both on a button that shows a glyph and a word, as Log's Copy does: a 28-pixel icon
    // button cannot hold Copied.
    private static object CopyConfirmationContent(object original, string outcome)
    {
        string glyph = outcome switch
        {
            "Copied" => "\uE73E",
            "Nothing to copy" => "\uE7BA",
            _ => "\uE711"
        };

        if (original is StackPanel { Orientation: Orientation.Horizontal } panel
            && panel.Children.OfType<FontIcon>().FirstOrDefault() is { } panelIcon
            && panel.Children.OfType<TextBlock>().FirstOrDefault() is { } word)
            return new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = panel.Spacing,
                Children =
                {
                    new FontIcon { Glyph = glyph, FontSize = panelIcon.FontSize, FontFamily = panelIcon.FontFamily },
                    new TextBlock { Text = outcome, VerticalAlignment = word.VerticalAlignment, FontSize = word.FontSize }
                }
            };

        if (original is not FontIcon icon)
            return original is string ? outcome : original;

        return new FontIcon
        {
            Glyph = glyph,
            FontSize = icon.FontSize,
            FontFamily = icon.FontFamily
        };
    }


    private static string GetLocalSetting(string name)
    {
        return LocalSetting.Read(name) ?? Environment.GetEnvironmentVariable(name) ?? string.Empty;
    }

    private static void SaveLocalSetting(string name, string value)
    {
        LocalSetting.Write(name, value);
        Environment.SetEnvironmentVariable(name, value, EnvironmentVariableTarget.Process);
        Environment.SetEnvironmentVariable(name, value, EnvironmentVariableTarget.User);
    }

    // True when there was something to remove, so the log says so only when it happened.
    private static bool RemoveLocalSetting(string name)
    {
        bool held = LocalSetting.Remove(name)
            | Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User) is not null;

        Environment.SetEnvironmentVariable(name, null, EnvironmentVariableTarget.Process);
        Environment.SetEnvironmentVariable(name, null, EnvironmentVariableTarget.User);
        return held;
    }

    private T? FindElement<T>(string name) where T : class
    {
        return this.Content is FrameworkElement root ? root.FindName(name) as T : null;
    }
}
