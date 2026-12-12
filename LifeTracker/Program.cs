using LifeTracker.Extensions;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((context, config) =>
    config.ReadFrom.Configuration(context.Configuration).Enrich.FromLogContext());

builder.Services.AddLifeTrackerAuth(builder.Configuration).AddLifeTrackerServices(builder.Configuration, builder.Environment);

var app = builder.Build();

app.UseLifeTrackerPipeline().MapLifeTrackerEndpoints(builder.Configuration);

app.Logger.LogInformation("Starting LifeTracker API");
await app.MigrateAndSeedAsync(builder.Configuration);

app.Logger.LogInformation("API Started");
app.Run();
