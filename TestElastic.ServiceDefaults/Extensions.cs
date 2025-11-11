using Elastic.Clients.Elasticsearch;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.ServiceDiscovery;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using HealthStatus = Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus;

namespace Microsoft.Extensions.Hosting;

// Adds common Aspire services: service discovery, resilience, health checks, and OpenTelemetry.
// This project should be referenced by each service project in your solution.
// To learn more about using this project, see https://aka.ms/dotnet/aspire/service-defaults
public static class Extensions
{
    private const string HealthEndpointPath = "/health";
    private const string AlivenessEndpointPath = "/alive";

    public static T AddServiceDefaults<T>(this T builder) where T : IHostApplicationBuilder
    {
        builder.ConfigureOpenTelemetry();

        builder.AddDefaultHealthChecks();

        builder.Services.AddServiceDiscovery();

        builder.Services.ConfigureHttpClientDefaults(http =>
        {
            // Turn on resilience by default
            http.AddStandardResilienceHandler();

            // Turn on service discovery by default
            http.AddServiceDiscovery();
        });

        // Uncomment the following to restrict the allowed schemes for service discovery.
        // builder.Services.Configure<ServiceDiscoveryOptions>(options =>
        // {
        //     options.AllowedSchemes = ["https"];
        // });

        return builder;
    }

    public static T ConfigureOpenTelemetry<T>(this T builder) where T : IHostApplicationBuilder
    {
        builder.Logging.AddOpenTelemetry(logging =>
        {
            logging.IncludeFormattedMessage = true;
            logging.IncludeScopes = true;
        });

        builder.Services.AddOpenTelemetry()
            .WithMetrics(metrics =>
            {
                metrics.AddAspNetCoreInstrumentation()
                    .AddHttpClientInstrumentation()
                    .AddRuntimeInstrumentation();
            })
            .WithTracing(tracing =>
            {
                tracing.AddSource(builder.Environment.ApplicationName)
                    .AddAspNetCoreInstrumentation(tracing =>
                        // Exclude health check requests from tracing
                        tracing.Filter = context =>
                            !context.Request.Path.StartsWithSegments(HealthEndpointPath)
                            && !context.Request.Path.StartsWithSegments(AlivenessEndpointPath)
                    )
                    // Uncomment the following line to enable gRPC instrumentation (requires the OpenTelemetry.Instrumentation.GrpcNetClient package)
                    //.AddGrpcClientInstrumentation()
                    .AddHttpClientInstrumentation();
            });

        builder.AddOpenTelemetryExporters();

        return builder;
    }

    private static T AddOpenTelemetryExporters<T>(this T builder) where T : IHostApplicationBuilder
    {
        var useOtlpExporter = !string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]);

        if (useOtlpExporter)
        {
            builder.Services.AddOpenTelemetry().UseOtlpExporter();
        }

        // Uncomment the following lines to enable the Azure Monitor exporter (requires the Azure.Monitor.OpenTelemetry.AspNetCore package)
        //if (!string.IsNullOrEmpty(builder.Configuration["APPLICATIONINSIGHTS_CONNECTION_STRING"]))
        //{
        //    builder.Services.AddOpenTelemetry()
        //       .UseAzureMonitor();
        //}

        return builder;
    }

    public static T AddDefaultHealthChecks<T>(this T builder) where T : IHostApplicationBuilder
    {
        builder.Services.AddHealthChecks()
            // Add a default liveness check to ensure app is responsive
            .AddCheck("self", () => HealthCheckResult.Healthy(), ["live"]);

        return builder;
    }

    /// <summary>
    /// Adds Elasticsearch client with optional health check.
    /// Uses connection string from configuration injected via Aspire reference.
    /// </summary>
    public static T AddElasticsearchClient<T>(this T builder, string connectionName = "elasticsearch", bool includeHealthCheck = true) where T : IHostApplicationBuilder
    {
        // Register Elasticsearch client as singleton
        builder.Services.AddSingleton<ElasticsearchClient>(sp =>
        {
            var config = sp.GetRequiredService<IConfiguration>();
            var logger = sp.GetRequiredService<ILogger<ElasticsearchClient>>();
            
            // Try to get connection string from configuration
            var connectionString = config.GetConnectionString(connectionName);
            
            if (string.IsNullOrEmpty(connectionString))
            {
                logger.LogWarning("Elasticsearch connection string '{ConnectionName}' not found in configuration. Using default localhost:9200", connectionName);
                connectionString = "http://localhost:9200";
            }
            else
            {
                logger.LogInformation("Elasticsearch client configured with endpoint: {Endpoint}", connectionString);
            }
            
            var uri = new Uri(connectionString);
            return new ElasticsearchClient(uri);
        });

        // Add optional Elasticsearch health check
        if (includeHealthCheck)
        {
            builder.Services.AddHealthChecks().AddTypeActivatedCheck<ElasticsearchHealthCheck>(
                "elasticsearch",
                failureStatus: HealthStatus.Degraded, // Use Degraded instead of Unhealthy to allow startup
                timeout: TimeSpan.FromSeconds(5),
                tags: ["elasticsearch"]
            );
        }

        return builder;
    }

    public static WebApplication MapDefaultEndpoints(this WebApplication app)
    {
        // Adding health checks endpoints to applications in non-development environments has security implications.
        // See https://aka.ms/dotnet/aspire/healthchecks for details before enabling these endpoints in non-development environments.
        if (app.Environment.IsDevelopment())
        {
            // All health checks must pass for app to be considered ready to accept traffic after starting
            app.MapHealthChecks(HealthEndpointPath);

            // Only health checks tagged with the "live" tag must pass for app to be considered alive
            app.MapHealthChecks(AlivenessEndpointPath, new HealthCheckOptions
            {
                Predicate = r => r.Tags.Contains("live")
            });
        }

        return app;
    }
}

/// <summary>
/// Health check implementation for Elasticsearch cluster with resilience.
/// </summary>
public class ElasticsearchHealthCheck : IHealthCheck
{
    private readonly ElasticsearchClient _client;
    private readonly ILogger<ElasticsearchHealthCheck> _logger;

    public ElasticsearchHealthCheck(ElasticsearchClient client, ILogger<ElasticsearchHealthCheck> logger)
    {
        _client = client;
        _logger = logger;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(4)); // 4 second timeout

            var healthResponse = await _client.Cluster.HealthAsync(cancellationToken: cts.Token);
            
            if (!healthResponse.IsValidResponse)
            {
                _logger.LogWarning("Elasticsearch cluster health check failed: Invalid response");
                return HealthCheckResult.Degraded("Elasticsearch cluster health check failed - invalid response");
            }

            // Get the cluster health status - convert enum to string
            var statusValue = healthResponse.Status.ToString().ToLowerInvariant();

            return statusValue switch
            {
                "green" => HealthCheckResult.Healthy("Elasticsearch cluster is healthy (green)"),
                "yellow" => HealthCheckResult.Degraded("Elasticsearch cluster is degraded (yellow)"),
                "red" => HealthCheckResult.Unhealthy("Elasticsearch cluster is unhealthy (red)"),
                _ => HealthCheckResult.Degraded($"Elasticsearch cluster status: {statusValue}")
            };
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("Elasticsearch health check timed out after 4 seconds");
            return HealthCheckResult.Degraded("Elasticsearch health check timed out");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Elasticsearch health check failed with exception: {Message}", ex.Message);
            return HealthCheckResult.Degraded($"Elasticsearch connection check: {ex.Message}");
        }
    }
}
