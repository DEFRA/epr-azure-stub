using EprAzureStub;
using EprAzureStub.Logging;

var builder = WebApplication.CreateBuilder(args);

builder.Configuration.AddEnvironmentVariables();
builder.Services.AddCustomTrustStore(); // This must happen before Mongo and Http client connections
builder.ConfigureLoggingAndTracing();
builder.Services.AddHealthChecks();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddOptions<LoadTestOptions>().BindConfiguration("LoadTest")
    .ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddSingleton<LoadTestSessionState>();
builder.Services.AddSingleton<LoadTestPrnState>();
builder.Services.AddSingleton<NotifyCaptureStore>();
builder.Services.AddOptions<PackagingOptions>().BindConfiguration(PackagingOptions.SectionName)
    .ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddSingleton<PackagingState>();
builder.Services.AddOptions<NotifyCaptureOptions>().BindConfiguration("NotifyCapture")
    .ValidateDataAnnotations().ValidateOnStart();

var app = builder.Build();
app.MapHealthChecks("/health");
app.MapEndpoints();
app.Run();

namespace EprAzureStub
{
    public partial class Program;
}
