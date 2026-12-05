namespace PoRedoMedia.Api.Common;

/// <summary>
/// Local runs are Development, Azure is Production, and the integration and E2E tiers are Test.
/// </summary>
public static class PoEnvironments
{
    public const string Test = "Test";

    /// <summary>The local dev loop's origin (Properties/launchSettings.json), allowed by the storage account's blob CORS.</summary>
    public const string LocalOrigin = "http://localhost:4100";

    /// <summary>True for the local dev loop and for test runs, both of which use plain HTTP.</summary>
    public static bool IsDevOrTest(this IHostEnvironment env) =>
        env.IsDevelopment() || env.IsEnvironment(Test);
}
