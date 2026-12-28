using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;

// An inert test host: no Worker, settings, network, authorization endpoint, or installation code.
if(!OperatingSystem.IsWindows()||!WindowsServiceHelpers.IsWindowsService())throw new InvalidOperationException("Expected isolated SCM test host");
var builder=Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(o=>o.ServiceName="F5GuestInternetWitnessCI");
builder.Services.AddSingleton(new GuestInternetSessionWitness(TimeProvider.System));
builder.Services.AddSingleton<IHostLifetime,GuestInternetWitnessLifetime>();
await builder.Build().RunAsync();
