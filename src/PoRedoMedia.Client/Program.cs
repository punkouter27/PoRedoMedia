using FluentValidation;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using PoRedoMedia.Client.Services.Http;
using PoRedoMedia.Client.Services.LocalAi;
using PoRedoMedia.Client.Services;
using PoRedoMedia.Shared.Models;
using PoRedoMedia.Shared.Validation;
using Radzen;

var builder = WebAssemblyHostBuilder.CreateDefault(args);

var baseAddress = new Uri(builder.HostEnvironment.BaseAddress);

// Errors on the user's screen reach the server's logs too.
var errors = new ClientErrorReporter(baseAddress);
builder.Logging.AddProvider(errors);
builder.Services.AddScoped(services => new HttpClient(
    new SessionExpiredHandler(services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>())
    {
        InnerHandler = new AntiforgeryTokenHandler(() => new HttpClient { BaseAddress = baseAddress }) { InnerHandler = new HttpClientHandler() },
    })
{
    BaseAddress = baseAddress,
    // Long enough for a chained image run; video runs report progress over SignalR instead.
    Timeout = TimeSpan.FromMinutes(4),
});

builder.Services.AddScoped<AppConfigService>();
builder.Services.AddScoped<MediaApi>();
builder.Services.AddScoped<BlobUploadService>();
builder.Services.AddScoped<RunApi>();
builder.Services.AddScoped<SessionCostService>();
builder.Services.AddScoped<RunTracker>();
builder.Services.AddScoped<UiStore>();
builder.Services.AddScoped<Shortcuts>();
builder.Services.AddScoped<AppSettings>();
builder.Services.AddScoped<LocalAiService>();
builder.Services.AddScoped<MarkovTastePredictor>();
builder.Services.AddScoped<BehavioralTasteModel>();
builder.Services.AddScoped<MovieApi>();
builder.Services.AddScoped<MovieStore>();
builder.Services.AddScoped<ComicApi>();
// The form rules (Shared/Validation), registered from one source of truth shared with the API.
PoRedoMediaValidators.RegisterAll(new ScopedValidatorRegistrar(builder.Services));
builder.Services.AddRadzenComponents();

// Claims only, serialized by the server. The browser never holds a token.
builder.Services.AddAuthorizationCore();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddAuthenticationStateDeserialization();

var host = builder.Build();
errors.Page = () => host.Services.GetService<Microsoft.AspNetCore.Components.NavigationManager>()?.Uri;
await host.RunAsync();

file sealed class ScopedValidatorRegistrar(IServiceCollection services) : IValidatorRegistrar
{
    public void Register<TModel, [System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicConstructors)] TValidator>()
        where TValidator : class, IValidator<TModel> =>
        services.AddScoped<IValidator<TModel>, TValidator>();
}
