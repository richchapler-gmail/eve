using maas.Service;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

// One copy per sign-in: a second start, by hand, by the task or by an update, leaves at once, so the tray never shows two icons.
using var single = new Mutex(initiallyOwned: true, @"Local\eve-service", out bool first);
if (!first)
    return;
// A copy from before the mutex holds none, so it would run on beside this one, with its own icon and its own jobs; the first copy ends it.
using (var self = System.Diagnostics.Process.GetCurrentProcess())
    foreach (var older in System.Diagnostics.Process.GetProcessesByName(self.ProcessName))
    {
        using (older)
            if (older.Id != self.Id && older.SessionId == self.SessionId)
                try { older.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { }
    }

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(options => options.ServiceName = "Eve");
string installFolder = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)) ?? AppContext.BaseDirectory;
string runningBuild = File.Exists(Path.Combine(installFolder, InstalledFiles.Build)) ? File.ReadAllText(Path.Combine(installFolder, InstalledFiles.Build)).Trim() : string.Empty;
builder.Services.AddSingleton(new WriteServiceState(Path.Combine(installFolder, ServiceStateFile.FileName), runningBuild));
// The build's file is written only as an install finishes, so its time is when this build was installed.
if (runningBuild.Length > 0)
    ServiceState.SetInstalledAt(File.GetLastWriteTime(Path.Combine(installFolder, InstalledFiles.Build)));
string? deployExecutable = builder.Configuration["Eve:DeployExecutable"] is { Length: > 0 } named ? named : null;
string? tenantId = builder.Configuration["Eve:TenantId"] is { Length: > 0 } tenant ? tenant : null;
string? subscriptionId = builder.Configuration["Eve:SubscriptionId"] is { Length: > 0 } subscription ? subscription : null;
string? repository = builder.Configuration["Eve:Repository"] is { Length: > 0 } followed ? followed : null;
string? deviceRoute = maas.Data.HearthWork.DeviceRouteFromWebInterface(builder.Configuration["Eve:WebInterface"]);
bool isHearth = TakeHearthWork.IsHearth(Environment.MachineName);
var planned = DeviceJobs.Planned(isHearth, deployExecutable is not null && tenantId is not null && subscriptionId is not null, deviceRoute is not null, repository is not null);
string certificatePath = Path.Combine(installFolder, MakeDeviceKey.CertificateFile);
SendStartToLogs SendStart(Func<string, CancellationToken, Task> send)
    => new(send, runningBuild, Path.Combine(installFolder, UpdateSelf.UpdatedFromFile), planned.Where(job => job != DeviceJobs.SendStart).ToArray());
// The owner's rows, and the Logs rows written with his sign-in, on any device but Hearth; Planned names them only when all three are set.
if (planned.Contains(DeviceJobs.DeployPersonRows))
{
    Task SendInfo(string message, CancellationToken cancellationToken) => RunDeploy.SendInfoAsync(deployExecutable!, tenantId!, subscriptionId!, message, cancellationToken);
    builder.Services.AddSingleton<IServiceJob>(SendStart(SendInfo));
    builder.Services.AddSingleton<IServiceJob>(new DeployPersonRows(deployExecutable!, tenantId!, subscriptionId!, repository!, () => DateTimeOffset.UtcNow));
    builder.Services.AddSingleton(new SendFailureToLogs(async (message, cancellationToken) => (await RunDeploy.RunAsync(deployExecutable!, tenantId!, subscriptionId!, ["service-failure", message], cancellationToken)).ExitCode == 0));
    builder.Services.AddSingleton(new SignIn(deployExecutable!, tenantId!));
    builder.Services.AddSingleton(new ReadApprovals(deployExecutable!, tenantId!, subscriptionId!));
    builder.Services.AddSingleton<IServiceJob>(new UpdateDesktop(deployExecutable!, tenantId!, subscriptionId!, UpdateDesktop.IsDesktopOpen));
    builder.Services.AddSingleton<IServiceJob>(new SendReading(DeviceJobs.ReadDeviceLocks, ReadDeviceLocks.ReadMessageAsync, TimeSpan.Zero, SendInfo, () => DateTimeOffset.UtcNow));
    // Hourly, since a name nobody answers to takes some seconds to be given up on.
    builder.Services.AddSingleton<IServiceJob>(new SendReading(DeviceJobs.ReadHearthName, ReadHearthName.ReadMessageAsync, TimeSpan.FromHours(1), SendInfo, () => DateTimeOffset.UtcNow));
    builder.Services.AddSingleton<IServiceJob>(new MakeHearthShortcut(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), installFolder));
}
if (planned.Contains(DeviceJobs.MakeDeviceKey))
    builder.Services.AddSingleton<IServiceJob>(new MakeDeviceKey(certificatePath, () => DateTimeOffset.UtcNow));
SendHearthLog? hearthLog = null;
HearthStop? hearthStop = planned.Contains(DeviceJobs.PollHearthWork) ? new HearthStop(installFolder, message => hearthLog?.Add(maas.Data.LogLevels.Info, message)) : null;
// Eve Remote: Hearth alone calls out for eve's requests, through the door beside the web interface it is given.
if (planned.Contains(DeviceJobs.PollHearthWork))
{
    // One signing a few minutes rather than one a poll, since each is a call into the TPM; the token lives five, and a new number from eve needs a new one.
    (string Token, string Number, DateTimeOffset Until)? held = null;
    // The poll and the home backup both sign, so one at a time.
    var signing = new object();
    string? Token(string audience, string number) { lock (signing) return Sign(audience, number); }
    string? Sign(string audience, string number)
    {
        var now = DateTimeOffset.UtcNow;
        if (held is { } kept && kept.Until > now && kept.Number == number)
            return kept.Token;
        if (!File.Exists(certificatePath))
            return null;
        using var key = DeviceKey.OpenOrCreate(new System.Security.Cryptography.CngProvider(DeviceKey.PlatformProvider));
        string made = DeviceKey.Token(key, File.ReadAllBytes(certificatePath), audience, now, number);
        held = (made, number, now + DeviceKey.TokenLifetime - TimeSpan.FromMinutes(1));
        return made;
    }
    var memoryFiles = KeepMemoryFiles.On(Path.GetPathRoot(installFolder)!, installFolder);
    // At once, so the folders are in order before anybody asks for a file; the status answer says what could not be.
    memoryFiles.Arrange();
    var hearthCalls = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
    hearthLog = new SendHearthLog(Path.Combine(installFolder, SendHearthLog.FileName), RunHearthLog.Caller(hearthCalls, deviceRoute!, Token), () => DateTimeOffset.UtcNow);
    Task Say(string message, CancellationToken cancellationToken) { hearthLog.Add(maas.Data.LogLevels.Info, message); return Task.CompletedTask; }
    builder.Services.AddSingleton<IServiceJob>(SendStart(Say));
    builder.Services.AddSingleton<IServiceJob>(new SendReading(DeviceJobs.ReadDeviceLocks, ReadDeviceLocks.ReadMessageAsync, TimeSpan.Zero, Say, () => DateTimeOffset.UtcNow));
    builder.Services.AddSingleton(new SendFailureToLogs((message, _) => { hearthLog.Add(maas.Data.LogLevels.Error, message); return Task.FromResult(true); }));
    builder.Services.AddHostedService(provider => new RunHearthLog(hearthLog, provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<RunHearthLog>>()));
    // Its failures also travel in the status answer, for when somebody asks how it is now.
    JobResult MemoryFilesResult() => memoryFiles.Arrange() is { } why ? new("Memory Files", false, why) : new("Memory Files", true, "");
    async Task<System.Text.Json.Nodes.JsonObject> Status(CancellationToken cancellationToken)
        => TakeHearthWork.Status(Environment.MachineName, runningBuild, TimeSpan.FromMilliseconds(Environment.TickCount64), await ReadDeviceLocks.ReadMessageAsync(cancellationToken),
            ServiceState.Available, ServiceState.Jobs().Append(MemoryFilesResult()));
    builder.Services.AddHostedService(provider => new PollHearthWork(deviceRoute!, Token, Status, new HttpClient { Timeout = TimeSpan.FromSeconds(30) }, hearthStop!,
        repository is null ? null : ReadChange.Of(repository, installFolder).GatherAsync,
        memoryFiles,
        RunHearthJob.On(Path.GetPathRoot(installFolder)!),
        new ShowPhotos(ClosedFolder.RootOn(Path.GetPathRoot(installFolder)!), DrawPhoto.Draw),
        provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<PollHearthWork>>()));
    if (KeepBackup.RunsHere(Environment.MachineName, Environment.UserName))
        builder.Services.AddHostedService(provider => new RunBackup(Path.GetPathRoot(installFolder)!, deviceRoute!, Token, hearthStop!.Held,
            long.TryParse(builder.Configuration["Eve:BackupMostBytes"], out long most) && most > 0 ? most : KeepBackup.DefaultMostBytes,
            provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<RunBackup>>()));
}
if (planned.Contains(DeviceJobs.KeepCode))
    builder.Services.AddSingleton<IServiceJob>(KeepCode.Of(repository!, Path.GetPathRoot(installFolder)!, hearthStop is null ? null : hearthStop.Held));
// Last in the pass, since an update ends this copy once the new one is built.
if (planned.Contains(DeviceJobs.Update))
    builder.Services.AddSingleton<IServiceJob>(new UpdateSelf(repository!, installFolder, hearthStop is null ? null : hearthStop.Held));
builder.Services.AddHostedService<RunJobs>();
var host = builder.Build();

// The tray runs on a thread of its own in the single-threaded apartment Windows Forms needs, beside the host; Exit there stops the host.
var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
var signIn = host.Services.GetService<SignIn>();
var approvals = host.Services.GetService<ReadApprovals>();
var tray = new Thread(() =>
{
    System.Windows.Forms.Application.EnableVisualStyles();
    System.Windows.Forms.Application.Run(new Tray(builder.Configuration["Eve:WebInterface"], builder.Configuration["Eve:Repository"], signIn, approvals, lifetime.StopApplication));
}) { IsBackground = true };
tray.SetApartmentState(ApartmentState.STA);
tray.Start();
host.Run();
