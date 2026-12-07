using Dapper;
using Fintech.Notifications.Application.Dispatching;
using Fintech.Notifications.Application.Persistence;
using Fintech.Notifications.Infrastructure.Persistence;
using Fintech.Notifications.Infrastructure.Sms;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;

namespace Fintech.Notifications.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddMessageBird(this IServiceCollection services, MessageBirdOptions options, TimeSpan timeout)
    {
        options.Validate();
        services.AddSingleton(options);
        services.AddHttpClient<ISmsGateway, MessageBirdSmsGateway>(client => client.Timeout = timeout)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5)
            })
            .RemoveAllLoggers();
        return services;
    }

    public static IServiceCollection AddPersistence(this IServiceCollection services, string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("ConnectionStrings:Notifications is required. Use local user secrets or environment variables.");
        }

        try
        {
            _ = new NpgsqlConnectionStringBuilder(connectionString);
        }
        catch (ArgumentException)
        {
            throw new InvalidOperationException("ConnectionStrings:Notifications must be a valid PostgreSQL connection string.");
        }

        SqlMapper.AddTypeHandler(new DateOnlyHandler());
        services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString));
        services.AddScoped<INotificationStore, NotificationStore>();
        services.AddSingleton<IOutboxStore, PostgresOutboxStore>();
        services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("postgresql", tags: ["ready"]);
        return services;
    }
}

internal sealed class DatabaseHealthCheck(NpgsqlDataSource dataSource) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
            var migrated = await connection.ExecuteScalarAsync<bool>(new CommandDefinition("""
                SELECT EXISTS (SELECT 1 FROM schema_migrations WHERE name =
                    'Fintech.Notifications.Infrastructure.Persistence.Migrations.001_Initial.sql')
                """, cancellationToken: cancellationToken));
            return migrated ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy("Database migrations are pending.");
        }
        catch (Exception exception) when (exception is NpgsqlException or TimeoutException)
        {
            return HealthCheckResult.Unhealthy("PostgreSQL is unavailable or not initialized.");
        }
    }
}
