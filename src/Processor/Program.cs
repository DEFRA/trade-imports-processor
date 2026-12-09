using Defra.TradeImports.SQS.Endpoints.Endpoints;
using Defra.TradeImportsProcessor.Processor.Authentication;
using Defra.TradeImportsProcessor.Processor.Configuration;
using Defra.TradeImportsProcessor.Processor.Data.Extensions;
using Defra.TradeImportsProcessor.Processor.Endpoints;
using Defra.TradeImportsProcessor.Processor.Extensions;
using Defra.TradeImportsProcessor.Processor.Health;
using Defra.TradeImportsProcessor.Processor.Metrics;
using Defra.TradeImportsProcessor.Processor.Utils;
using Defra.TradeImportsProcessor.Processor.Utils.Http;
using Defra.TradeImportsProcessor.Processor.Utils.Logging;
using Elastic.CommonSchema.Serilog;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Extensions.Options;
using Microsoft.FeatureManagement;
using Serilog;

Log.Logger = new LoggerConfiguration().WriteTo.Console(new EcsTextFormatter()).CreateBootstrapLogger();

try
{
    var app = CreateWebApplication(args);
    await app.RunAsync();
}
catch (Exception ex)
{
    Log.Fatal(ex, "Application start-up failed");
}
finally
{
    await Log.CloseAndFlushAsync();
}

return;

static WebApplication CreateWebApplication(string[] args)
{
    var builder = WebApplication.CreateBuilder(args);

    builder.Services.AddFeatureManagement(builder.Configuration.GetSection("FeatureFlags"));

    ConfigureWebApplication(builder, args);

    return BuildWebApplication(builder);
}

static void ConfigureWebApplication(WebApplicationBuilder builder, string[] args)
{
    var integrationTest = args.Contains("--integrationTest=true");

    builder.Configuration.AddEnvironmentVariables();

    // Load certificates into Trust Store - Note must happen before Mongo and Http client connections
    builder.Services.AddCustomTrustStore();

    builder.ConfigureLoggingAndTracing();

    builder.Services.AddAuthenticationAuthorization();
    builder.Services.AddProblemDetails();
    builder.Services.AddHealth(builder.Configuration);
    builder.Services.AddProcessorConfiguration(builder.Configuration);
    builder.Services.AddValidators();

    builder.Services.AddDataApiHttpClient();
    builder.Services.AddHttpProxyClient();

    builder.Services.AddConsumers(builder.Configuration);
    builder.Services.AddCustomMetrics();

    builder.Services.AddDbContext(builder.Configuration, integrationTest);
}

static WebApplication BuildWebApplication(WebApplicationBuilder builder)
{
    var app = builder.Build();

    app.UseEmfExporter();
    app.MapHealth();
    app.UseStatusCodePages();
    app.UseHeaderPropagation();
    app.UseMiddleware<MetricsMiddleware>();
    app.MapRawMessageEndpoints();
    var devEndpointsOptions = app.Services.GetRequiredService<IOptions<DevEndpointsOptions>>();
    if (devEndpointsOptions.Value.Enabled)
    {
        app.MapDevEndpoints();
    }
    var resourceEventsOptions = app.Services.GetRequiredService<IOptions<ResourceEventsConsumerOptions>>();
    app.MapDeadLetterQueueEndpoints(
        resourceEventsOptions.Value.QueueName,
        resourceEventsOptions.Value.DeadLetterQueueName,
        policyName: PolicyNames.Execute,
        pattern: "admin/resource-events/dlq",
        nameSuffix: "resource-events",
        tags: "Admin"
    );
    var customsDeclarationsEventsOptions = app.Services.GetRequiredService<
        IOptions<CustomsDeclarationsConsumerOptions>
    >();
    app.MapDeadLetterQueueEndpoints(
        customsDeclarationsEventsOptions.Value.QueueName,
        customsDeclarationsEventsOptions.Value.DeadLetterQueueName,
        policyName: PolicyNames.Execute,
        pattern: "admin/customs-declarations/dlq",
        nameSuffix: "customs-declarations",
        tags: "Admin"
    );
    var iuuNotificationEventsOptions = app.Services.GetRequiredService<IOptions<IuuNotificationConsumerOptions>>();
    app.MapDeadLetterQueueEndpoints(
        iuuNotificationEventsOptions.Value.QueueName,
        iuuNotificationEventsOptions.Value.DeadLetterQueueName,
        policyName: PolicyNames.Execute,
        pattern: "admin/iuu-notifications/dlq",
        nameSuffix: "iuu-notifications",
        tags: "Admin"
    );
    app.UseExceptionHandler(
        new ExceptionHandlerOptions
        {
            AllowStatusCode404Response = true,
            ExceptionHandler = async context =>
            {
                var exceptionHandlerFeature = context.Features.Get<IExceptionHandlerFeature>();
                var error = exceptionHandlerFeature?.Error;
                string? detail = null;

                if (error is BadHttpRequestException badHttpRequestException)
                {
                    context.Response.StatusCode = badHttpRequestException.StatusCode;
                    detail = badHttpRequestException.Message;
                }

                await context
                    .RequestServices.GetRequiredService<IProblemDetailsService>()
                    .WriteAsync(
                        new ProblemDetailsContext
                        {
                            HttpContext = context,
                            AdditionalMetadata = exceptionHandlerFeature?.Endpoint?.Metadata,
                            ProblemDetails = { Status = context.Response.StatusCode, Detail = detail },
                        }
                    );
            },
        }
    );

    return app;
}

#pragma warning disable S2094
namespace Defra.TradeImportsProcessor.Processor
{
    // ReSharper disable once ClassNeverInstantiated.Global
    public class Program;
}
#pragma warning restore S2094
