using CinemaManagement.Areas.Admin.Controllers;
using CinemaManagement.Controllers;
using CinemaManagement.Data;
using CinemaManagement.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

// Never load web app settings, credentials or connection strings.
var server = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("CINEMA_TEST_POSTGRES") ?? "");
if (server.Host is not ("127.0.0.1" or "::1") || server.Username != "cinema_booking_test" ||
    server.Database != "postgres" || string.IsNullOrEmpty(server.Password))
    throw new InvalidOperationException("CINEMA_TEST_POSTGRES must point to a local test server (Host=127.0.0.1;Database=postgres;Username=cinema_booking_test;Password=...).");

server.Pooling = false;
await using var admin = new NpgsqlConnection(server.ConnectionString);
await admin.OpenAsync();
var database = $"cinema_test_{Guid.NewGuid():N}";
await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
await create.ExecuteNonQueryAsync();
try
{
    server.Database = database;
    await using (var connection = new NpgsqlConnection(server.ConnectionString))
    {
        await connection.OpenAsync();
        await using var check = new NpgsqlCommand("""
            SELECT current_database() = $1 AND NOT EXISTS
                (SELECT 1 FROM pg_tables WHERE schemaname = current_schema())
            """, connection);
        check.Parameters.Add(new NpgsqlParameter { Value = database });
        if (await check.ExecuteScalarAsync() is not true)
            throw new InvalidOperationException("Refusing to seed a database other than the empty test database.");
        var schema = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "schema.sql"));
        await using var seed = new NpgsqlCommand(schema, connection);
        await seed.ExecuteNonQueryAsync();
    }

    var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Admin:InitialPassword"] = Guid.NewGuid().ToString("N"),
        ["Security:PiiMasterKey"] = Guid.NewGuid().ToString("N"),
        ["Security:BlindIndexKey"] = Guid.NewGuid().ToString("N"),
        ["Security:QrSecret"] = Guid.NewGuid().ToString("N"),
        ["VnPay:TmnCode"] = "TESTONLY",
        ["VnPay:HashSecret"] = Guid.NewGuid().ToString("N")
    }).Build();
    var events = new TestEvents();
    await using var services = new ServiceCollection()
        .AddSingleton<IConfiguration>(config)
        .AddLogging().AddMemoryCache()
        .AddDbContext<CinemaDbContext>(options => options.UseNpgsql(server.ConnectionString))
        .AddSingleton<IPiiEncryptionService, PiiEncryptionService>()
        .AddSingleton<IQrTicketService, QrTicketService>()
        .AddSingleton<IVnPayService, VnPayService>()
        .AddSingleton<ISeatRealtimeNotifier>(events)
        .AddSingleton<ISecurityAlertService>(events)
        .AddSingleton<ITicketEmailQueue>(events)
        .AddScoped<IPricingService, PricingService>()
        .AddScoped<ITicketService, TicketService>()
        .AddScoped<CheckInController>()
        .AddScoped<PaymentController>()
        .AddSingleton<PendingBookingCleanupService>()
        .BuildServiceProvider(validateScopes: true);
    EncryptedStringConverter.EncryptionService = services.GetRequiredService<IPiiEncryptionService>();
    DbInitializer.Seed(new ApplicationBuilder(services));
    await new BookingTests(services, events, config["VnPay:HashSecret"]!).RunAsync();
}
finally
{
    await using var drop = new NpgsqlCommand($"DROP DATABASE {database}", admin);
    await drop.ExecuteNonQueryAsync();
}
