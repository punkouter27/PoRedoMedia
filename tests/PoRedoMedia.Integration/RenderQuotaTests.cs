using Microsoft.Extensions.Logging.Abstractions;
using PoRedoMedia.Api.Common;
using PoRedoMedia.Api.Features.Quota;

namespace PoRedoMedia.IntegrationTests;

[Collection(TestStorageCollection.Name)]
public sealed class RenderQuotaTests(TestStorageFixture testStorage)
{
    private RenderQuotaService Quota(int? limit = null)
    {
        var settings = new Dictionary<string, string?> { ["Storage:ConnectionString"] = testStorage.ConnectionString };
        if (limit is not null)
            settings["RenderQuota:DailyLimit"] = limit.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        return new RenderQuotaService(new StorageClients(configuration), configuration, TimeProvider.System, NullLogger<RenderQuotaService>.Instance);
    }

    [StorageFact]
    public async Task The_daily_quota_refuses_the_eleventh_run_refunds_credits_and_switches_off_at_zero()
    {
        // The eleventh run of the day is refused and other users are unaffected.
        {
            var quota = Quota();
            var user = new UserId($"dev|{Guid.NewGuid()}");

            for (var run = 1; run <= 10; run++)
                Assert.True((await quota.TryConsumeAsync(user)).Allowed, $"run {run} should be allowed");

            var (allowed, status) = await quota.TryConsumeAsync(user);
            Assert.False(allowed);
            Assert.Equal((10, 10, 0), (status.Used, status.Limit, status.Remaining));
            Assert.True(status.ResetsAt > DateTimeOffset.UtcNow);
            Assert.True((await quota.TryConsumeAsync(new UserId($"dev|{Guid.NewGuid()}"))).Allowed);
        }

        // A refunded credit can be spent again.
        {
            var quota = Quota(limit: 1);
            var user = new UserId($"dev|{Guid.NewGuid()}");
            Assert.True((await quota.TryConsumeAsync(user)).Allowed);
            Assert.False((await quota.TryConsumeAsync(user)).Allowed);

            await quota.RefundAsync(user);

            Assert.True((await quota.TryConsumeAsync(user)).Allowed);
        }

        // A limit of zero switches the quota off.
        {
            var quota = Quota(limit: 0);
            var user = new UserId($"dev|{Guid.NewGuid()}");

            Assert.True((await quota.TryConsumeAsync(user)).Allowed);
            Assert.True((await quota.GetStatusAsync(user)).Unlimited);
        }
    }
}
