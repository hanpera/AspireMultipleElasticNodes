using Elastic.Clients.Elasticsearch;
using Microsoft.Extensions.Hosting;

var builder = WebApplication.CreateBuilder(args);

// Add service defaults & Aspire client integrations.
((IHostApplicationBuilder)builder).AddServiceDefaults();

// Add Elasticsearch client with health check (degraded status allows startup)
((IHostApplicationBuilder)builder).AddElasticsearchClient(includeHealthCheck: true);

// Add services to the container.
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();

var app = builder.Build();

// Configure the HTTP request pipeline.
app.UseExceptionHandler();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

string[] summaries = ["Freezing", "Bracing", "Chilly", "Cool", "Mild", "Warm", "Balmy", "Hot", "Sweltering", "Scorching"];

app.MapGet("/weatherforecast", async (ElasticsearchClient elasticsearchClient, ILogger<Program> logger) =>
{
    // Example: Query Elasticsearch as part of the request
    try
    {
        var health = await elasticsearchClient.Cluster.HealthAsync();
        var clusterStatus = health.Status;
        logger.LogInformation("Elasticsearch cluster health: {Status}", clusterStatus);
    }
    catch (Exception ex)
    {
        logger.LogWarning(ex, "Failed to query Elasticsearch: {Message}", ex.Message);
    }

    var forecast = Enumerable.Range(1, 5).Select(index =>
        new WeatherForecast
        (
            DateOnly.FromDateTime(DateTime.Now.AddDays(index)),
            Random.Shared.Next(-20, 55),
            summaries[Random.Shared.Next(summaries.Length)]
        ))
        .ToArray();
    return forecast;
})
.WithName("GetWeatherForecast");

app.MapDefaultEndpoints();

app.Run();

record WeatherForecast(DateOnly Date, int TemperatureC, string? Summary)
{
    public int TemperatureF => 32 + (int)(TemperatureC / 0.5556);
}
