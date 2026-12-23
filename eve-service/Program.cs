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
string runningBuild = File.Exists(Path.Combine(installFolder, UpdateSelf.BuildFile)) ? File.ReadAllText(Path.Combine(installFolder, UpdateSelf.BuildFile)).Trim() : string.Empty;
builder.Services.AddSingleton(new WriteServiceState(Path.Combine(installFolder, ServiceStateFile.FileName), runningBuild));
// The rows only the owner can run, when this device names eve-deploy, the directory it deploys into and the repository whose main it follows;
// without them the job is not registered.
if (builder.Configuration["Eve:DeployExecutable"] is { Length: > 0 } deployExecutable
    && builder.Configuration["Eve:TenantId"] is { Length: > 0 } tenantId
    && builder.Configuration["Eve:SubscriptionId"] is { Length: > 0 } subscriptionId
    && builder.Configuration["Eve:Repository"] is { Length: > 0 } repository)
{
    builder.Services.AddSingleton<IServiceJob>(new SendStartToLogs(deployExecutable, tenantId, subscriptionId, runningBuild, Path.Combine(installFolder, UpdateSelf.UpdatedFromFile), ["Deploy Person Rows", "Update Desktop", "Read Device Locks", "Make Device Key", "Update"]));
    builder.Services.AddSingleton<IServiceJob>(new DeployPersonRows(deployExecutable, tenantId, subscriptionId, repository, () => DateTimeOffset.UtcNow));
    builder.Services.AddSingleton(new SendFailureToLogs(deployExecutable, tenantId, subscriptionId));
    builder.Services.AddSingleton(new SignIn(deployExecutable, tenantId));
    builder.Services.AddSingleton<IServiceJob>(new UpdateDesktop(deployExecutable, tenantId, subscriptionId, UpdateDesktop.IsDesktopOpen));
    builder.Services.AddSingleton<IServiceJob>(new ReadDeviceLocks(deployExecutable, tenantId, subscriptionId, () => DateTimeOffset.UtcNow));
    builder.Services.AddSingleton<IServiceJob>(new MakeDeviceKey(deployExecutable, tenantId, subscriptionId, Path.Combine(installFolder, MakeDeviceKey.CertificateFile), () => DateTimeOffset.UtcNow));
    // Eve Remote: Hearth alone calls out for eve's requests, through the door beside the web interface it is given.
    if (TakeHearthWork.IsHearth(Environment.MachineName) && maas.Data.HearthWork.DeviceRouteFromWebInterface(builder.Configuration["Eve:WebInterface"]) is { } deviceRoute)
    {
        string certificatePath = Path.Combine(installFolder, MakeDeviceKey.CertificateFile);
        // One signing a few minutes rather than one a poll, since each is a call into the TPM; the token lives five.
        (string Token, DateTimeOffset Until)? held = null;
        string? Token(string audience)
        {
            var now = DateTimeOffset.UtcNow;
            if (held is { } kept && kept.Until > now)
                return kept.Token;
            if (!File.Exists(certificatePath))
                return null;
            using var key = DeviceKey.OpenOrCreate(new System.Security.Cryptography.CngProvider(DeviceKey.PlatformProvider));
            string made = DeviceKey.Token(key, File.ReadAllBytes(certificatePath), audience, now, Guid.NewGuid().ToString("N"));
            held = (made, now + DeviceKey.TokenLifetime - TimeSpan.FromMinutes(1));
            return made;
        }
        async Task<System.Text.Json.Nodes.JsonObject> Status(CancellationToken cancellationToken)
            => TakeHearthWork.Status(Environment.MachineName, runningBuild, TimeSpan.FromMilliseconds(Environment.TickCount64), await ReadDeviceLocks.ReadMessageAsync(cancellationToken));
        builder.Services.AddHostedService(provider => new PollHearthWork(deviceRoute, Token, Status, new HttpClient { Timeout = TimeSpan.FromSeconds(30) },
            provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<PollHearthWork>>()));
    }
}
// Last in the pass, since an update ends this copy once the new one is built.
if (builder.Configuration["Eve:Repository"] is { Length: > 0 } followed)
    builder.Services.AddSingleton<IServiceJob>(new UpdateSelf(followed, installFolder));
builder.Services.AddHostedService<RunJobs>();
var host = builder.Build();

// The tray runs on a thread of its own in the single-threaded apartment Windows Forms needs, beside the host; Exit there stops the host.
var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
var signIn = host.Services.GetService<SignIn>();
var tray = new Thread(() =>
{
    System.Windows.Forms.Application.EnableVisualStyles();
    System.Windows.Forms.Application.Run(new Tray(builder.Configuration["Eve:WebInterface"], builder.Configuration["Eve:Repository"], signIn, lifetime.StopApplication));
}) { IsBackground = true };
tray.SetApartmentState(ApartmentState.STA);
tray.Start();
host.Run();
