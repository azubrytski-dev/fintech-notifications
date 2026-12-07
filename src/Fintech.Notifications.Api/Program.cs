using Fintech.Notifications.Api.Dispatching;
using Fintech.Notifications.Api.Endpoints;
using Fintech.Notifications.Api.Errors;
using Fintech.Notifications.Application.Dispatching;
using Fintech.Notifications.Application.Notifications;
using Fintech.Notifications.Application.Persistence;
using Fintech.Notifications.Infrastructure;
using Fintech.Notifications.Infrastructure.Sms;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);
builder.Services.AddPersistence(builder.Configuration.GetConnectionString("Notifications"));

var providerMode = (builder.Configuration["Sms:Provider"] ?? "MessageBird", builder.Configuration["Sms:Mode"] ?? "Test") switch
{
    ("MessageBird", "Test") => "MessageBirdTest",
    ("Fake", "Test") => "Fake",
    _ => throw new InvalidOperationException("Use Sms:Provider=MessageBird or Fake with Sms:Mode=Test.")
};
builder.Services.AddScoped(services => new NotificationService(services.GetRequiredService<INotificationStore>(), providerMode));

var dispatcherOptions = builder.Configuration.GetSection("Dispatcher").Get<DispatcherOptions>() ?? new DispatcherOptions();
dispatcherOptions.Validate();
if (providerMode == "MessageBirdTest")
{
    var options = MessageBirdOptions.FromConfiguration(builder.Configuration);
    builder.Services.AddMessageBird(options, TimeSpan.FromSeconds(dispatcherOptions.SendTimeoutSeconds));
}
else
{
    var scenarioName = builder.Configuration["Sms:FakeScenario"] ?? "Success";
    if (!Enum.TryParse<FakeSmsScenario>(scenarioName, out var scenario) || !Enum.IsDefined(scenario))
    {
        throw new InvalidOperationException("Sms:FakeScenario must be Success, RetryOnce, PermanentFailure, or Unknown.");
    }

    builder.Services.AddSingleton<ISmsGateway>(new FakeSmsGateway(scenario));
}

if (dispatcherOptions.Enabled)
{
    builder.Services.AddSingleton(dispatcherOptions);
    builder.Services.AddSingleton<DispatchService>();
    builder.Services.AddHostedService<DispatcherWorker>();
}

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();
app.MapNotificationEndpoints();
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });

app.Run();

public partial class Program;
