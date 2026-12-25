using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using PoRedoMedia.Api.Features.Movies;

namespace PoRedoMedia.Api.Common.Health;

/// <summary>
/// One <see cref="IHealthCheck"/> per thing the app depends on. Only storage can fail <c>/health</c> (503): it holds
/// every user's items, runs and settings. The rest report <see cref="HealthStatus.Degraded"/> when missing, which
/// <c>/health</c> still answers 200 for, because the app runs without them and offers less.
/// </summary>
public static class HealthChecks
{
    /// <summary>
    /// What each check is, for people: its section on <c>/diag</c> (<c>api</c>, <c>data</c> or <c>service</c>), its
    /// name there and what it is for.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, (string Group, string Label, string Purpose)> About =
        new Dictionary<string, (string, string, string)>
        {
            ["server"] = ("api", "App server", "Answers every page and API call."),
            ["storage"] = ("data", "Storage account", "Holds every Library item, run, share link and setting."),
            ["movie-files"] = ("data", "Movie folder", "Holds Create Movie's films and renders on this server while a movie is being made."),
            ["ffmpeg"] = ("service", "FFmpeg", "Renders every video, GIF, comic and movie."),
            ["google-ai"] = ("service", "Google AI (Gemini)", "Looks at pictures, draws images, makes AI video and music."),
            ["azure-openai"] = ("service", "Azure OpenAI", "Writes captions, roasts and movie scripts; a second opinion for pictures."),
            ["ai-foundry"] = ("service", "Azure AI Foundry", "Voices, speech-to-text and FLUX pictures."),
            ["key-vault"] = ("service", "Key Vault", "Where the deployed app's keys are kept; read at startup."),
            ["sign-in"] = ("service", "Microsoft sign-in", "Signs people in with their Microsoft account."),
            ["app-insights"] = ("service", "Application Insights", "Collects errors and timings from the server, when it is set up."),
            ["youtube"] = ("service", "YouTube publishing", "Uploads finished movies to YouTube via per-upload Google sign-in."),
        };

    public static IServiceCollection AddPoHealthChecks(this IServiceCollection services)
    {
        var quick = TimeSpan.FromSeconds(10);
        services.AddServiceProbes();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<HealthReportCache>();
        services.AddHealthChecks()
            .AddCheck("server", () => HealthCheckResult.Healthy("Answering."), timeout: quick)
            .AddCheck<StorageHealthCheck>("storage", HealthStatus.Unhealthy, timeout: quick)
            .AddCheck<MovieFilesHealthCheck>("movie-files", HealthStatus.Degraded, timeout: quick)
            .AddCheck<FFmpegHealthCheck>("ffmpeg", HealthStatus.Degraded, timeout: quick)
            .AddCheck<GoogleAiHealthCheck>("google-ai", HealthStatus.Degraded, timeout: quick)
            .AddTypeActivatedCheck<AzureAiResourceHealthCheck>("azure-openai", HealthStatus.Degraded, [], quick, args: [ConfigKeys.OpenAiEndpoint, ConfigKeys.OpenAiKey])
            .AddTypeActivatedCheck<AzureAiResourceHealthCheck>("ai-foundry", HealthStatus.Degraded, [], quick, args: [ConfigKeys.AiFoundryEndpoint, ConfigKeys.AiFoundryKey])
            .AddCheck<KeyVaultHealthCheck>("key-vault", HealthStatus.Degraded, timeout: quick)
            .AddCheck<SignInHealthCheck>("sign-in", HealthStatus.Degraded, timeout: quick)
            .AddCheck<AppInsightsHealthCheck>("app-insights", HealthStatus.Degraded, timeout: quick)
            .AddCheck<YouTubeHealthCheck>("youtube", HealthStatus.Degraded, timeout: quick);
        return services;
    }
}

/// <summary>The storage account answers (a service-properties read). Unreachable fails <c>/health</c>.</summary>
public sealed class StorageHealthCheck(StorageClients storage) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (!storage.IsConfigured)
            return new HealthCheckResult(context.Registration.FailureStatus, "No storage account is configured.");
        try
        {
            await storage.PingAsync(cancellationToken);
            return HealthCheckResult.Healthy("Reachable.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // The exception goes along for the logs; /api/diag shows its type only.
            return new HealthCheckResult(context.Registration.FailureStatus, "Not reachable.", ex);
        }
    }
}

/// <summary>Create Movie's folder on this server's disk can be written to.</summary>
public sealed class MovieFilesHealthCheck(MovieEngine engine) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var probe = Path.Combine(engine.Root, $".health-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(engine.Root);
            await File.WriteAllTextAsync(probe, "ok", cancellationToken);
            return HealthCheckResult.Healthy("Writable.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new HealthCheckResult(context.Registration.FailureStatus, "Cannot be written to, so Create Movie cannot work.", ex);
        }
        finally
        {
            try { File.Delete(probe); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}

/// <summary>ffmpeg starts and says its version (the bundled copy, the configured one, or PATH).</summary>
public sealed class FFmpegHealthCheck(FFmpegProcess ffmpeg) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        await ffmpeg.StartsAsync(cancellationToken)
            ? HealthCheckResult.Healthy("Found and starts.")
            : new HealthCheckResult(context.Registration.FailureStatus, "Not found on this server, so nothing can be rendered.");
}

/// <summary>
/// YouTube upload: when YouTube OAuth client credentials are configured, checks that Google's OAuth server answers.
/// </summary>
public sealed class YouTubeHealthCheck(MovieEngine engine, IHttpClientFactory http) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (!engine.YouTubeAvailable)
            return ServiceProbe.Off("Not set up here, so Upload to YouTube is not offered.");

        var result = await ServiceProbe.GetAsync(http, context, new Uri("https://oauth2.googleapis.com/"), null, anyAnswerIsHealthy: true, cancellationToken);
        return result.Status == HealthStatus.Healthy ? HealthCheckResult.Healthy("Configured and reachable.") : result;
    }
}
