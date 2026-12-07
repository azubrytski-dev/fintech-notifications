using Fintech.Notifications.Migrations;
using Npgsql;

if (args is ["--help"])
{
    Console.WriteLine("Apply database migrations: dotnet run --project src/Fintech.Notifications.Migrations [-- --seed]");
    Console.WriteLine("Set ConnectionStrings__Notifications. --seed requires DOTNET_ENVIRONMENT=Development.");
    return 0;
}

if (args.Any(arg => arg != "--seed"))
{
    Console.Error.WriteLine("Unknown argument. Use --help for migration command usage.");
    return 2;
}

var seed = args.Contains("--seed", StringComparer.Ordinal);
var environment = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT")
    ?? Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT")
    ?? "Production";

if (seed && !string.Equals(environment, "Development", StringComparison.OrdinalIgnoreCase))
{
    Console.Error.WriteLine("Synthetic data may only be seeded in Development.");
    return 2;
}

var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Notifications");
if (string.IsNullOrWhiteSpace(connectionString))
{
    Console.Error.WriteLine("ConnectionStrings__Notifications is required.");
    return 2;
}

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancellation.Cancel();
};

try
{
    await using var dataSource = NpgsqlDataSource.Create(connectionString);
    var migrator = new DatabaseMigrator(dataSource);
    await migrator.MigrateAsync(cancellation.Token);
    if (seed)
    {
        await migrator.SeedDevelopmentAsync(cancellation.Token);
    }

    Console.WriteLine(seed ? "Database migrations and development seeding completed." : "Database migrations completed.");
    return 0;
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Database migrations cancelled.");
    return 130;
}
catch (PostgresException exception)
{
    Console.Error.WriteLine($"Database migrations failed (PostgreSQL {exception.SqlState}).");
    return 1;
}
catch (Exception exception) when (exception is NpgsqlException or TimeoutException or ArgumentException)
{
    Console.Error.WriteLine("Database migrations failed. Check PostgreSQL connectivity and connection configuration.");
    return 1;
}
catch (InvalidOperationException exception)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}
