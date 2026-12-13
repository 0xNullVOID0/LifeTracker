using System.Net;
using LifeTracker.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Xunit;

namespace LifeTracker.Tests.Infrastructure;

public class HealthCheckTests
{
    [Fact]
    public async Task HealthEndpoints_ReturnOk_WhenDatabaseIsReachable()
    {
        await using var factory = new LifeTrackerApiFactory();
        using var client = factory.CreateClient();

        var readiness = await client.GetAsync("/health");
        var liveness = await client.GetAsync("/health/live");

        Assert.Equal(HttpStatusCode.OK, readiness.StatusCode);
        Assert.Equal(HttpStatusCode.OK, liveness.StatusCode);
    }

    [Fact]
    public async Task DbHealthCheck_ReturnsUnhealthy_WhenPostgresIsUnreachable()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=1;Database=nonexistent;Username=none;Password=none;Timeout=1")
            .Options;
        await using var db = new AppDbContext(options);

        var check = new DbHealthCheck(db);
        var result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
    }
}
