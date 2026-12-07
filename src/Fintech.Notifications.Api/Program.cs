using System.Text.Json.Serialization;
using Fintech.Notifications.Api.Data;
using Fintech.Notifications.Api.Errors;
using Fintech.Notifications.Api.Integrations.MessageBird;
using Fintech.Notifications.Api.Services;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddControllers().AddJsonOptions(options =>
    options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false)));
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddDbContext<AppDbContext>(options => options.UseNpgsql(
    builder.Configuration.GetConnectionString("Notifications")
        ?? throw new InvalidOperationException("ConnectionStrings:Notifications is required.")));
builder.Services.AddSingleton<TemplateRenderer>();
builder.Services.AddScoped<SmsService>();
builder.Services.AddOptions<MessageBirdOptions>()
    .BindConfiguration("Sms")
    .Validate(options => { options.Validate(); return true; })
    .ValidateOnStart();
builder.Services.AddHttpClient<MessageBirdClient>(client =>
    {
        client.BaseAddress = new Uri("https://rest.messagebird.com/");
        client.Timeout = TimeSpan.FromSeconds(15);
        client.MaxResponseContentBufferSize = 65536;
    })
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
    .RemoveAllLoggers();

var app = builder.Build();
app.UseExceptionHandler();
app.UseStatusCodePages();
if (app.Environment.IsDevelopment())
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
    app.UseSwagger();
    app.UseSwaggerUI();
}
app.MapControllers();
app.Run();

public partial class Program;
