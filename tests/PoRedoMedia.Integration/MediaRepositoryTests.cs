using PoRedoMedia.Api.Common;
using PoRedoMedia.Api.Features.Media;
using PoRedoMedia.Shared.Enums;

namespace PoRedoMedia.IntegrationTests;

[Collection(TestStorageCollection.Name)]
public sealed class MediaRepositoryTests(TestStorageFixture testStorage)
{
    private MediaTableRepository Repository() => new(new StorageClients(new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["Storage:ConnectionString"] = testStorage.ConnectionString })
        .Build()));

    private static MediaItem NewItem(UserId owner, DateTimeOffset createdAt) => new()
    {
        Owner = owner,
        Id = MediaId.New(),
        Kind = MediaKind.Video,
        Status = MediaStatus.Ready,
        Origin = "Upload",
        ParentId = MediaId.New(),
        Title = "party.mp4",
        ContentType = "video/mp4",
        Extension = ".mp4",
        SizeBytes = 1234,
        DurationSeconds = 12.5,
        Pinned = true,
        ShareToken = "tok",
        CreatedAt = createdAt,
    };

    [StorageFact]
    public async Task Items_round_trip_list_per_user_newest_first_and_delete()
    {
        // An item round trips with every field.
        {
            var repository = Repository();
            var item = NewItem(new UserId($"dev|{Guid.NewGuid()}@x.y"), new DateTimeOffset(2026, 10, 5, 12, 0, 0, TimeSpan.Zero));

            await repository.SaveAsync(item);

            Assert.Equal(item, await repository.GetAsync(item.Owner, item.Id));
        }

        // A user sees only their own items newest first.
        {
            var repository = Repository();
            var alice = new UserId($"dev|alice-{Guid.NewGuid()}");
            var bob = new UserId($"dev|bob-{Guid.NewGuid()}");
            var older = NewItem(alice, DateTimeOffset.UtcNow.AddHours(-1));
            var newer = NewItem(alice, DateTimeOffset.UtcNow);
            var bobs = NewItem(bob, DateTimeOffset.UtcNow);
            foreach (var item in new[] { older, newer, bobs })
                await repository.SaveAsync(item);

            Assert.Equal([newer.Id, older.Id], (await repository.ListAsync(alice)).Select(m => m.Id));
            Assert.Null(await repository.GetAsync(alice, bobs.Id));
        }

        // A deleted item is gone.
        {
            var repository = Repository();
            var item = NewItem(new UserId($"dev|{Guid.NewGuid()}"), DateTimeOffset.UtcNow);
            await repository.SaveAsync(item);

            await repository.DeleteAsync(item.Owner, item.Id);

            Assert.Null(await repository.GetAsync(item.Owner, item.Id));
        }
    }
}
