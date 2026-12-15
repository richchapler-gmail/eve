using maas.Service;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(options => options.ServiceName = "Eve");
// The rows only the owner can run, when this device names eve-deploy, the directory it deploys into and the repository whose main it follows;
// without them the job is not registered.
if (builder.Configuration["Eve:DeployExecutable"] is { Length: > 0 } deployExecutable
    && builder.Configuration["Eve:TenantId"] is { Length: > 0 } tenantId
    && builder.Configuration["Eve:SubscriptionId"] is { Length: > 0 } subscriptionId
    && builder.Configuration["Eve:Repository"] is { Length: > 0 } repository)
    builder.Services.AddSingleton<IServiceJob>(new DeployPersonRows(deployExecutable, tenantId, subscriptionId, repository, () => DateTimeOffset.UtcNow));
builder.Services.AddHostedService<RunJobs>();
builder.Build().Run();
