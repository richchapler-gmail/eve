using maas.Gateway;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(options => options.ServiceName = "Eve Gateway");
builder.Services.AddHostedService<RunJobs>();
builder.Build().Run();
