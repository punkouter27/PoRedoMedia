using System.Diagnostics;
using Azure.Data.Tables;
using Azure.Storage.Blobs;

namespace PoRedoMedia.IntegrationTests;

/// <summary>
/// The Integration tier's storage: the real Azure account <c>stporedomediatest</c> (resource group PoRedoMedia), which
/// holds test data only, never the live site's. No Azurite (owner rule). The connection string comes from
/// <c>TEST_STORAGE_CONNECTION_STRING</c> (CI sets it) or, locally, from <c>az login</c>. Each run starts by emptying the
/// account's tables and containers (the sound library aside, which every run would only upload again), so tests see
/// the same fresh state a new emulator used to give them.
/// </summary>
public sealed class TestStorageFixture : IAsyncLifetime
{
    /// <summary>The connection string for the Azure test storage account.</summary>
    public string ConnectionString => TestStorage.ConnectionString
        ?? throw new InvalidOperationException(TestStorage.NotAvailable);

    public async Task InitializeAsync()
    {
        if (TestStorage.ConnectionString is not { } cs)
            return;

        var tables = new TableServiceClient(cs);
        await foreach (var table in tables.QueryAsync())
        {
            if (table.Name == "SoundAssets")
                continue;
            var client = tables.GetTableClient(table.Name);
            await foreach (var row in client.QueryAsync<TableEntity>(select: ["PartitionKey", "RowKey"]))
                await client.DeleteEntityAsync(row.PartitionKey, row.RowKey);
        }

        var blobs = new BlobServiceClient(cs);
        await foreach (var container in blobs.GetBlobContainersAsync())
        {
            if (container.Name == "sounds")
                continue;
            var client = blobs.GetBlobContainerClient(container.Name);
            await foreach (var blob in client.GetBlobsAsync())
                await client.DeleteBlobIfExistsAsync(blob.Name);
        }
    }

    public Task DisposeAsync() => Task.CompletedTask;
}

[CollectionDefinition(Name)]
public sealed class TestStorageCollection : ICollectionFixture<TestStorageFixture>
{
    public const string Name = "TestStorage";
}

/// <summary>Finds the test account's connection string once per process.</summary>
public static class TestStorage
{
    public const string AccountName = "stporedomediatest";
    public const string ResourceGroup = "PoRedoMedia";

    private static readonly Lazy<string?> Found = new(Find);

    public static string? ConnectionString => Found.Value;

    public static bool Available => ConnectionString is not null;

    /// <summary>The skip message when neither the variable nor <c>az login</c> gives the account.</summary>
    public const string NotAvailable =
        "Skipped: the test storage account is not reachable. Set TEST_STORAGE_CONNECTION_STRING or run `az login` " +
        "(account stporedomediatest, resource group PoRedoMedia) to run the Integration tier.";

    private static string? Find()
    {
        if (Environment.GetEnvironmentVariable("TEST_STORAGE_CONNECTION_STRING") is { Length: > 0 } fromEnv)
        {
            if (PoRedoMedia.Api.Common.StorageClients.IsEmulatorConnectionString(fromEnv))
            {
                throw new InvalidOperationException(
                    "TEST_STORAGE_CONNECTION_STRING must point to real Azure Storage; Azurite/emulator strings are refused.");
            }

            return fromEnv;
        }

        try
        {
            var args = $"storage account show-connection-string -n {AccountName} -g {ResourceGroup} --query connectionString -o tsv";
            var start = OperatingSystem.IsWindows()
                ? new ProcessStartInfo("cmd.exe", $"/c az {args}")
                : new ProcessStartInfo("az", args);
            start.RedirectStandardOutput = true;
            start.RedirectStandardError = true;
            using var az = Process.Start(start)!;
            var output = az.StandardOutput.ReadToEnd().Trim();
            return az.WaitForExit(60_000) && az.ExitCode == 0 && output.Contains("AccountKey=", StringComparison.Ordinal)
                ? output
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}

/// <summary>A fact that needs the test storage account. Without it the test is reported as skipped, never as passed.</summary>
public sealed class StorageFactAttribute : FactAttribute
{
    public StorageFactAttribute()
    {
        if (!TestStorage.Available)
            Skip = TestStorage.NotAvailable;
    }
}

/// <summary>A theory that needs the test storage account.</summary>
public sealed class StorageTheoryAttribute : TheoryAttribute
{
    public StorageTheoryAttribute()
    {
        if (!TestStorage.Available)
            Skip = TestStorage.NotAvailable;
    }
}

/// <summary>A fact that needs the test storage account and ffmpeg on PATH, such as anything that renders or probes a video.</summary>
public sealed class StorageFFmpegFactAttribute : FactAttribute
{
    public StorageFFmpegFactAttribute()
    {
        if (!TestStorage.Available)
            Skip = TestStorage.NotAvailable;
        else if (!FFmpegFactAttribute.Available)
            Skip = FFmpegFactAttribute.NoFFmpeg;
    }
}
