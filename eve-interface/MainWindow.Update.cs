using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using maas.Deploy;
using maas.Test;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Management.Deployment;

namespace maas;

// The installed eve keeps herself current: on opening and every few minutes she looks for a newer push and offers it, or tests or a deploy still
// left, on the one bar; its press does that and everything after it.
public sealed partial class MainWindow
{
    private int _updating;

    // Often enough that a push made while eve is open is offered within a coffee, rarely enough that a fetch is never noticed.
    private static readonly TimeSpan UpdateLookInterval = TimeSpan.FromMinutes(10);
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _updateLookTimer;

    private void StartLookingForUpdates()
    {
        if (!IsInstalledPackage() || _updateLookTimer is not null)
            return;
        _updateLookTimer = DispatcherQueue.CreateTimer();
        _updateLookTimer.Interval = UpdateLookInterval;
        _updateLookTimer.Tick += async (_, _) =>
        {
            try { await ShowPendingWorkAsync(look: true); }
            catch (Exception ex) { _log.Warn("Update: the look for a newer build failed: " + ex.Message, maas.Data.LogTypes.Update); }
        };
        _updateLookTimer.Start();
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _autoUpdateTimer;
    private DateTimeOffset _autoUpdateDue;
    private string? _autoUpdateBuild;
    private PendingKind _autoKind = PendingKind.None;
    private string? _updatePutOff;

    private UpdateOffer? _lastOffer;
    private PendingWork _pendingWork = PendingWork.None;

    // The bar says the first thing left to do, or closes; a look for a newer build is a fetch, so only opening and the timer ask for one. Before
    // opening's own tests and deploy, and while either runs, only a newer build is offered, since the rest is under way.
    private async Task<PendingKind> ShowPendingWorkAsync(bool look, bool updateOnly = false)
    {
        if (!IsInstalledPackage() || RepositoryFolder.FindUpward(DesktopPackage.SolutionFileName) is not { } root)
            return PendingKind.None;
        if (look)
        {
            ReportServiceState(root);
            var offer = await DesktopPackage.CheckAsync(root, ChosenUpdateTrack(), CancellationToken.None);
            if (offer.Problem is { } problem)
                _log.Warn("Update: " + problem, maas.Data.LogTypes.Update);
            else
                _lastOffer = offer;
        }
        var running = Windows.ApplicationModel.Package.Current.Id.Version;
        string runningText = $"{running.Major}.{running.Minor}.{running.Build}.{running.Revision}";
        if (look && _lastOffer?.Branch is { Length: > 0 } offeredBranch)
            _offerTitles = maas.Data.ChangelogTitles.Since(await DesktopPackage.ReadOfferedChangelogAsync(root, offeredBranch, CancellationToken.None), runningText);
        // Testing and deploying are GitHub's and eve-service's, so the desktop offers only a newer build of itself.
        var work = PendingWork.Decide(_lastOffer?.Build, _lastOffer?.Branch, runningText,
            testSource: null, testedSource: null, testedPassed: true,
            deploySource: null, deployedSource: null);
        if (updateOnly && work.Kind != PendingKind.Update)
            work = PendingWork.None;
        if (work != _pendingWork && work.Kind != PendingKind.None)
            _log.Info($"Update: {work.Title.ToLowerInvariant()} {work.Message}" + (work.Kind == PendingKind.Update ? $", from {_lastOffer?.Branch}; build {runningText} is running." : "."), maas.Data.LogTypes.Update);
        _pendingWork = work;
        string? offered = work.Kind == PendingKind.Update && _lastOffer?.Build is { Length: > 0 } build ? build : null;
        if (Volatile.Read(ref _updating) != 0)
        {
            ShowUpdatingBar(_lastOffer?.Build);
            return work.Kind;
        }
        SetPendingBarInProgress(false);
        PendingWorkButton.Visibility = work.Kind != PendingKind.None ? Visibility.Visible : Visibility.Collapsed;
        PendingWorkTitle.Text = work.Title;
        // An update says what it brings, each round's title from the offered CHANGELOG, so pressing it is not a guess.
        string said = work.Kind == PendingKind.Update && _offerTitles.Count > 0 ? $"{work.Message}: {string.Join(" | ", _offerTitles)}" : work.Message;
        PendingWorkMessage.Text = said;
        ToolTipService.SetToolTip(PendingWorkMessage, work.Kind == PendingKind.Update && _offerTitles.Count > 0 ? string.Join("\n", _offerTitles) : work.Message);
        string action = work.Kind == PendingKind.Update && _updatePutOff == work.Message ? PendingWork.UpdateNow : work.Action;
        // The button says which build it installs, so the Available line and the press agree.
        PendingWorkButton.Content = offered is not null && action != PendingWork.UpdateLater ? $"{action} to {offered}" : action;
        AutomationProperties.SetName(PendingWorkButton, action);
        PendingWorkNowButton.Visibility = action == PendingWork.UpdateLater ? Visibility.Visible : Visibility.Collapsed;
        PendingWorkBar.Visibility = work.Kind != PendingKind.None ? Visibility.Visible : Visibility.Collapsed;
        CountDownToUpdate(work);
        return work.Kind;
    }

    // The titles of the rounds the offered build brings, newest first, read with each look.
    private IReadOnlyList<string> _offerTitles = [];

    // A newer build installs a minute after it is offered unless Update Later is pressed, and a deploy Azure has not taken runs a minute after it
    // is pending; a run in progress holds either until the run ends.
    private void CountDownToUpdate(PendingWork work)
    {
        bool counting = work.Counts && !(work.Kind == PendingKind.Update && _updatePutOff == work.Message);
        if (!counting)
        {
            _autoUpdateTimer?.Stop();
            _autoUpdateBuild = null;
            return;
        }
        if (_autoUpdateBuild != work.Message || _autoKind != work.Kind)
        {
            _autoUpdateBuild = work.Message;
            _autoKind = work.Kind;
            _autoUpdateDue = DateTimeOffset.Now + PendingWork.Wait(work.Kind);
        }
        if (_autoUpdateTimer is null)
        {
            _autoUpdateTimer = DispatcherQueue.CreateTimer();
            _autoUpdateTimer.Interval = TimeSpan.FromSeconds(1);
            _autoUpdateTimer.Tick += AutoUpdateTick;
        }
        // The bar counts down blue, and Update Later and Update Now stay beside the count, so the owner can put the build off or take it at once.
        SetPendingBarInProgress(true);
        if (work.Kind == PendingKind.Update)
        {
            PendingWorkButton.Content = PendingWork.UpdateLater;
            AutomationProperties.SetName(PendingWorkButton, PendingWork.UpdateLater);
            PendingWorkButton.Visibility = PendingWorkNowButton.Visibility = Visibility.Visible;
        }
        else
            PendingWorkButton.Visibility = PendingWorkNowButton.Visibility = Visibility.Collapsed;
        _autoUpdateTimer.Start();
        AutoUpdateTick(null, null);
    }

    private async void AutoUpdateTick(object? sender, object? e)
    {
        if (_autoUpdateBuild is null || _pendingWork.Kind != _autoKind)
        {
            _autoUpdateTimer?.Stop();
            return;
        }
        if (_autoKind == PendingKind.Update && Volatile.Read(ref _updating) != 0)
        {
            ShowUpdatingBar(_lastOffer?.Build);
            return;
        }
        TimeSpan left = _autoUpdateDue - DateTimeOffset.Now;
        PendingWorkMessage.Text = PendingWork.Countdown(_autoUpdateBuild, left, busy: false, _autoKind);
        if (left > TimeSpan.Zero)
            return;
        _autoUpdateTimer?.Stop();
        _autoUpdateBuild = null;
        PendingWorkBar.Visibility = Visibility.Collapsed;
        try { await RunUpdateAsync(); }
        catch (Exception ex) { _log.Error("Update: the update that waited a minute could not finish: " + ex.Message, maas.Data.LogTypes.Update); }
    }

    // One press does what is left: a newer build installs.
    private async void PendingWorkButton_Click(object sender, RoutedEventArgs e)
    {
        // Update Later puts this build off and leaves the bar offering it; pressed again, as Update Now, it installs.
        if (_pendingWork.Kind == PendingKind.Update && _updatePutOff != _pendingWork.Message)
        {
            _updatePutOff = _pendingWork.Message;
            _log.Info($"Update: put off {_pendingWork.Message}", maas.Data.LogTypes.Update);
            await ShowPendingWorkAsync(look: false);
            return;
        }
        PendingWorkBar.Visibility = Visibility.Collapsed;
        try
        {
            switch (_pendingWork.Kind)
            {
                case PendingKind.Update:
                    await RunUpdateAsync();
                    return;
            }
        }
        catch (Exception ex) { _log.Error("Update: what the bar offered could not finish: " + ex.Message, maas.Data.LogTypes.Update); }
        await ShowPendingWorkAsync(look: false);
    }

    // Update Now beside Update Later installs the counting build at once.
    private async void PendingWorkNowButton_Click(object sender, RoutedEventArgs e)
    {
        _autoUpdateTimer?.Stop();
        _autoUpdateBuild = null;
        PendingWorkBar.Visibility = Visibility.Collapsed;
        try { await RunUpdateAsync(); }
        catch (Exception ex) { _log.Error("Update: the update pressed now could not finish: " + ex.Message, maas.Data.LogTypes.Update); }
    }

    // Closing the bar puts a waiting build off too, so nothing installs behind a bar the owner sent away.
    private void PendingWorkClose_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingWork.Kind == PendingKind.Update)
            _updatePutOff = _pendingWork.Message;
        _autoUpdateTimer?.Stop();
        _autoUpdateBuild = null;
        PendingWorkBar.Visibility = Visibility.Collapsed;
    }

    private async void CheckForUpdatesButton_Click(object sender, RoutedEventArgs e) => await CheckForUpdatesAsync();

    // The timer's look, now and shown as it runs; a look the owner asked for, by the tray, the button or opening eve again, installs what it finds
    // at once, while the one at sign-in (asked false) counts its minute.
    public async Task CheckForUpdatesAsync(bool asked = true)
    {
        if (!CheckForUpdatesButton.IsEnabled)
            return;
        if (!IsInstalledPackage())
        {
            ReportFooterResult("Check for Updates: Visual Studio's copy updates by Run");
            return;
        }
        CheckForUpdatesButton.IsEnabled = false;
        // The look fetches the clone first, which takes seconds, so the status bar says it is looking from the press on.
        int looking = BeginFooterActivity("Checking for updates");
        var spin = new Microsoft.UI.Xaml.Media.Animation.Storyboard { RepeatBehavior = Microsoft.UI.Xaml.Media.Animation.RepeatBehavior.Forever };
        var turn = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation { From = 0, To = 360, Duration = new Duration(TimeSpan.FromSeconds(1)) };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(turn, CheckForUpdatesSpin);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(turn, "Angle");
        spin.Children.Add(turn);
        spin.Begin();
        string? found = null;
        bool install = false;
        try
        {
            // A look the owner asked for installs what it finds at once; the minute's wait is for a build offered unasked.
            if (await ShowPendingWorkAsync(look: true) == PendingKind.Update)
                install = asked;
            else
            {
                var running = Windows.ApplicationModel.Package.Current.Id.Version;
                found = $"Update: {running.Major}.{running.Minor}.{running.Build}.{running.Revision} is the newest on {(_lastOffer?.Branch is { Length: > 0 } branch ? branch : ChosenUpdateTrack().ToString())}";
            }
        }
        catch (Exception ex)
        {
            found = "Update: the look for a newer build failed: " + ex.Message;
        }
        finally
        {
            // The look's own activity ends before its answer is said, so the answer is what the bar keeps.
            spin.Stop();
            CompleteFooterActivity(looking);
            if (found is not null)
                ReportUpdate(found);
            CheckForUpdatesButton.IsEnabled = true;
        }
        if (install)
            PendingWorkNowButton_Click(this, new RoutedEventArgs());
    }

    // Visual Studio's own copy is the development loop and updates by Run, so only the installed package updates itself.
    private static bool IsInstalledPackage()
    {
        try
        {
            return !Windows.ApplicationModel.Package.Current.IsDevelopmentMode;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    // Update installs a newer build, which closes this copy; a copy already current says so and redraws the bar.
    private async Task RunUpdateAsync()
    {
        try
        {
            if (await UpdateFromRepositoryAsync(sayWhenCurrent: true))
                await ShowPendingWorkAsync(look: false);
        }
        catch (Exception ex) { _log.Error("Update: it could not finish: " + ex.Message, maas.Data.LogTypes.Update); }
    }

    // Update follows the newest push, the open branch's included, since a branch is tried on this machine before it merges.
    private static UpdateTrack ChosenUpdateTrack() => UpdateTrack.Latest;

    // False when a newer build was found, which installs and closes this copy, or another update is running, so nothing should start in it after.
    private async Task<bool> UpdateFromRepositoryAsync(bool sayWhenCurrent)
    {
        if (!IsInstalledPackage())
        {
            if (sayWhenCurrent)
                ReportUpdate("This copy runs from Visual Studio, which updates it by Run; the installed eve updates itself.");
            return true;
        }

        if (RepositoryFolder.FindUpward(DesktopPackage.SolutionFileName) is not { } root)
        {
            _log.Warn($"Update: no {DesktopPackage.SolutionFileName} was found above {RepositoryFolder.Searched()}, so there is no clone to update from.");
            if (sayWhenCurrent)
                ReportUpdate("No clone was found to update from.");
            return true;
        }

        if (Interlocked.Exchange(ref _updating, 1) == 1)
            return false;
        // An offered build is named at once; a look that finds one only now names it when it installs.
        if (_pendingWork.Kind == PendingKind.Update && _lastOffer?.Build is { } offered)
            ShowUpdatingBar(offered);

        int activity = BeginFooterActivity("Checking for a newer eve");
        try
        {
            var updateLog = new UpdateLog(this, activity);
            var result = await DesktopPackage.PublishAsync(root, pull: true, updateLog, CancellationToken.None, ChosenUpdateTrack());
            if (!result.Succeeded)
            {
                FailUpdate(activity, "Update: " + result.Summary);
                return true;
            }

            CompleteFooterActivity(activity);

            // Against the running build, not the last publish, since Deploy All may have published one this copy has not installed.
            string? published = DesktopPackage.PublishedVersion(DesktopPackage.OutputFolder(root));
            var running = Windows.ApplicationModel.Package.Current.Id.Version;
            string runningText = $"{running.Major}.{running.Minor}.{running.Build}.{running.Revision}";
            if (!DesktopPackage.IsNewer(published, runningText))
            {
                // A pull the script held back is why eve looks current, so that is what is said, never "current" over it.
                if (updateLog.HeldBack is { } heldBack)
                    FailUpdate(BeginFooterActivity("Update"), "Update: " + heldBack);
                // Windows installs only a newer build, so main behind a branch build already running waits for its next merge.
                else if (sayWhenCurrent && ChosenUpdateTrack() == UpdateTrack.Main && published is not null && published != runningText)
                    ReportUpdate($"Main is build {published}, older than the running {runningText}; it installs once main passes it.");
                else if (sayWhenCurrent)
                    ReportUpdate($"eve is current, build {runningText}.");
                return true;
            }

            ShowUpdatingBar(published);
            await InstallWhenIdleAsync(root, published!);
            return false;
        }
        catch (Exception ex)
        {
            FailUpdate(activity, "Update: " + ex.Message);
            return true;
        }
        finally
        {
            Interlocked.Exchange(ref _updating, 0);
            // Reached when nothing installed, so the bar goes back to what is left to do.
            DispatcherQueue.TryEnqueue(async () =>
            {
                try { await ShowPendingWorkAsync(look: false); }
                catch (Exception ex) { _log.Warn("Update: the bar could not be shown again: " + ex.Message, maas.Data.LogTypes.Update); }
            });
        }
    }

    private DateTimeOffset? _updatingSince;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _updatingTimer;

    // While the update itself runs the bar turns blue, says UPDATING, the build and how long it has run, and offers nothing to press.
    private void ShowUpdatingBar(string? build)
    {
        var work = PendingWork.Updating(build);
        _updatingSince ??= DateTimeOffset.Now;
        if (_updatingTimer is null)
        {
            _updatingTimer = DispatcherQueue.CreateTimer();
            _updatingTimer.Interval = TimeSpan.FromSeconds(1);
            _updatingTimer.Tick += (_, _) =>
            {
                if (Volatile.Read(ref _updating) != 0) { ShowUpdatingBar(_lastOffer?.Build); return; }
                _updatingTimer?.Stop();
                _updatingSince = null;
            };
        }
        _updatingTimer.Start();
        TimeSpan elapsed = DateTimeOffset.Now - _updatingSince.Value;
        PendingWorkTitle.Text = work.Title;
        PendingWorkMessage.Text = $"{work.Message}: elapsed {maas.Data.ElapsedClock.Text(elapsed)}";
        ToolTipService.SetToolTip(PendingWorkMessage, null);
        PendingWorkButton.Visibility = PendingWorkNowButton.Visibility = Visibility.Collapsed;
        SetPendingBarInProgress(true);
        PendingWorkBar.Visibility = Visibility.Visible;
    }

    // Yellow with a warning while something waits on a press, blue with the update glyph while it is under way.
    private void SetPendingBarInProgress(bool inProgress)
    {
        PendingWorkBar.Background = StyleBrushes.Named(inProgress ? "InProgressBarBrush" : "PendingBarBrush");
        PendingWorkBar.BorderBrush = StyleBrushes.Named(inProgress ? "InProgressBarBorderBrush" : "PendingBarBorderBrush");
        PendingWorkIcon.Foreground = StyleBrushes.Named(inProgress ? "InProgressBarIconBrush" : "PendingBarIconBrush");
        PendingWorkIcon.Glyph = inProgress ? "\uE895" : "\uE7BA";
    }

    // Update's verdict, in the status bar and on its page, so the page says how the last one ended.
    private void ReportUpdate(string line)
    {
        ReportFooterResult(line);
        _log.Info(line.StartsWith("Update", StringComparison.Ordinal) ? line : "Update: " + line, maas.Data.LogTypes.Update);
    }

    private void FailUpdate(int activity, string line)
    {
        FailFooterActivity(activity, line);
        _log.Error(line.StartsWith("Update", StringComparison.Ordinal) ? line : "Update: " + line, maas.Data.LogTypes.Update);
    }

    // Installing closes eve, so the status bar says so first.
    private async Task InstallWhenIdleAsync(string root, string build)
    {
        int waiting = BeginFooterActivity($"Build {build} is ready; it installs when nothing is running");
        UpdateFooterActivity(waiting, $"Installing build {build}; eve closes and opens again");
        _log.Info($"Update: installing build {build}; eve closes and opens again.", maas.Data.LogTypes.Update);

        // Windows starts eve again after the update only for a process that asked before it was shut down.
        RegisterApplicationRestart(null, 0);

        var manager = new PackageManager();
        var appInstaller = new Uri(Path.Combine(DesktopPackage.OutputFolder(root), DesktopPackage.AppInstallerFileName));
        var outcome = await manager.AddPackageByAppInstallerFileAsync(appInstaller, AddPackageByAppInstallerOptions.ForceTargetAppShutdown, manager.GetDefaultPackageVolume());

        // Reached only when Windows did not close eve: an error means the install failed; none means the new build waits for the next opening.
        if (outcome.ExtendedErrorCode is not null)
        {
            FailFooterActivity(waiting, $"Build {build} did not install: {outcome.ErrorText}");
            _log.Error($"Update: build {build} did not install: {outcome.ErrorText}");
            return;
        }

        CompleteFooterActivity(waiting);
        ReportFooterResult($"Build {build} is installed; it runs the next time eve opens.");
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterApplicationRestart(string? commandLine, int flags);

    // The publish narrates to Logs and keeps the footer's line on its latest step.
    // Every Update is narrated into Logs as its own Type, the check on opening as much as a press, so what the footer shows is also what Logs keep.
    private sealed class UpdateLog(MainWindow window, int activity) : IDeployStepLog
    {
        private void Info(string message) => window._log.Info(message, maas.Data.LogTypes.Update);

        // The script's line saying it did not pull or move the clone, kept so Update can say so rather than "current".
        public string? HeldBack { get; private set; }

        public void Step(string message) => Say(message, () => Info("Update: " + message.Trim()));

        public void Detail(string message)
        {
            bool heldBack = DesktopPackage.HeldBack(message);
            if (heldBack)
                HeldBack = message;
            Say(message, heldBack ? () => window._log.Warn("Update: " + message.Trim(), maas.Data.LogTypes.Update) : () => Info("Update: " + message.Trim()));
        }

        public void Success(string message) => Say(message, () => Info("Update: " + message.Trim()));

        public void Error(string message) => Say(message, () => window._log.Error("Update: " + message.Trim(), maas.Data.LogTypes.Update));

        private void Say(string message, Action log)
            => window.DispatcherQueue.TryEnqueue(() =>
            {
                log();
                window.UpdateFooterActivity(activity, message);
            });
    }

    private const string ServiceInstalledBuildSetting = "Service.InstalledBuild";

    // eve-service follows the desktop as an update does: once per build, in the background, written to Logs, so it is watched where an update is.
    private async Task InstallServiceIfStaleAsync()
    {
        if (!IsInstalledPackage() || RepositoryFolder.FindUpward(DesktopPackage.SolutionFileName) is not { } root)
            return;
        var running = Windows.ApplicationModel.Package.Current.Id.Version;
        string build = $"{running.Major}.{running.Minor}.{running.Build}.{running.Revision}";
        if (LocalSetting.Read(ServiceInstalledBuildSetting) == build)
            return;

        var declared = DeclaredSettings.LoadLayered(DeclaredSettings.FindPath()).Root;
        string tenant = DeclaredSettings.Text(declared, "foundryTenantId") is { Length: > 0 } foundryTenant ? foundryTenant
            : DeclaredSettings.Text(declared, "tenantId") is { Length: > 0 } declaredTenant ? declaredTenant : _deployTenantId;
        string subscription = DeclaredSettings.Text(declared, "subscriptionId") is { Length: > 0 } declaredSubscription ? declaredSubscription : _deploySubscriptionId;
        if (tenant.Length == 0 || subscription.Length == 0)
        {
            _log.Warn("Service: not installed, since appsettings names no tenant or subscription for it to deploy into", maas.Data.LogTypes.Update);
            return;
        }

        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            string done = await Task.Run(() => maas.Service.EveServiceInstall.InstallAsync(root, tenant, subscription, CancellationToken.None, ServiceWebInterface(), build,
                Windows.ApplicationModel.Package.Current.Id.FamilyName + "!App"));
            LocalSetting.Write(ServiceInstalledBuildSetting, build);
            _log.Info($"Service: build {build}: {done}, elapsed {maas.Data.ElapsedClock.Text(clock.Elapsed)}", maas.Data.LogTypes.Update);
        }
        catch (Exception ex)
        {
            _log.Error($"Service: build {build} could not be installed: {ex.Message}", maas.Data.LogTypes.Update);
        }
    }

    private string? _serviceStateReported;

    // The service's last pass, reported to Logs as Type service through the desktop's own sign-in whenever its jobs go differently, since the
    // service's own rows need eve-deploy's sign-in and when that fails nothing of it reached Logs.
    private void ReportServiceState(string root)
    {
        string text;
        try { text = File.ReadAllText(maas.Service.EveServiceInstall.StatePath(root)); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return; }
        if (maas.Service.ServiceStateFile.Read(text) is not { } state)
            return;
        string fingerprint = maas.Service.ServiceStateFile.Fingerprint(state.Build, state.Jobs);
        if (fingerprint == _serviceStateReported)
            return;
        _serviceStateReported = fingerprint;
        string summary = maas.Service.ServiceStateFile.Summary(state.Build, state.Jobs);
        if (state.Jobs.Any(job => !job.Succeeded))
            _log.Error(summary, maas.Data.LogTypes.Service);
        else
            _log.Info(summary, maas.Data.LogTypes.Service);
    }

    // The web interface's address for the service's tray; empty when the deploy context cannot be built, and the tray offers no link.
    private string ServiceWebInterface()
    {
        try { return WebInterface.Url(BuildDeployContext()); }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException) { return string.Empty; }
    }
}
