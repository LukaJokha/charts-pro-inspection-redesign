using Inspection.Api.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Inspection.Api.Seed;

public sealed class SeedOptions
{
    public const string Section = "Seed";
    public bool Migrate { get; set; } = true;
    public bool DemoUsers { get; set; } = true;
    /// <summary>Password of the seeded demo accounts. Override outside local demos.</summary>
    public string DemoPassword { get; set; } = "Inspect-2026!";
}

/// <summary>Applies migrations and seeds the demo users before the app (and the AI worker) start.</summary>
public sealed class StartupTasks(IServiceProvider services, Microsoft.Extensions.Options.IOptions<SeedOptions> options, ILogger<StartupTasks> log)
    : IHostedService
{
    public static readonly (string Email, string Name, bool Supervisor)[] DemoUsers =
    [
        ("nino@demo.test", "Nino", true),
        ("alice@demo.test", "Alice", false),
        ("giorgi@demo.test", "Giorgi", false),
    ];

    public async Task StartAsync(CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (options.Value.Migrate)
        {
            await db.Database.MigrateAsync(ct);
            log.LogInformation("Database migrated.");
            var added = await scope.ServiceProvider.GetRequiredService<Reports.DefectRegister>().BackfillAsync(ct);
            if (added > 0) log.LogInformation("{Count} earlier report(s) added to the lists of defects.", added);
            var drafts = await scope.ServiceProvider.GetRequiredService<Reports.ElementChecks>().BackfillAsync(ct);
            if (drafts > 0) log.LogInformation("Missing items of {Count} open visit(s) are findings now.", drafts);
        }
        if (!options.Value.DemoUsers) return;

        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        foreach (var (email, name, supervisor) in DemoUsers)
        {
            if (await users.FindByEmailAsync(email) is not null) continue;
            var user = new AppUser { Id = Guid.CreateVersion7(), UserName = email, Email = email, EmailConfirmed = true, DisplayName = name, CanCreateProjects = supervisor };
            var result = await users.CreateAsync(user, options.Value.DemoPassword);
            if (!result.Succeeded) throw new InvalidOperationException($"Seeding {email} failed: {string.Join("; ", result.Errors.Select(e => e.Description))}");
            log.LogInformation("Seeded user {Email}.", email);
        }
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
