using System.Text.Json;
using PoRedoMedia.Api.Common;

namespace PoRedoMedia.UnitTests;

public sealed class StronglyTypedIdTests
{
    // Table keys and wire payloads hold the bare GUID. Changing this orphans every stored row.
    // A user id (an auth claim) must become a key Table Storage accepts.
    [Fact]
    public void Ids_serialise_as_the_bare_guid_and_user_ids_become_valid_table_keys()
    {
        // A guid id serialises as the bare guid and parses back.
        var id = MediaId.New();

        Assert.Equal($"\"{id.Value}\"", JsonSerializer.Serialize(id));
        Assert.Equal(id, JsonSerializer.Deserialize<MediaId>($"\"{id.Value}\""));
        Assert.Equal(id.Value.ToString(), id.ToString());
        Assert.True(MediaId.TryParse(id.ToString(), null, out var parsed) && parsed == id);
        Assert.False(RunId.TryParse("not-a-guid", null, out _));

        // A user id becomes a key Table Storage accepts.
        (string Claim, string Key)[] cases =
        [
            ("dev|a@b.c", "dev%7Ca%40b.c"),
            ("a/b#c?d\\e", "a%2Fb%23c%3Fd%5Ce"),
        ];
        foreach (var (claim, key) in cases)
            Assert.True(key == new UserId(claim).Key, $"UserId(\"{claim}\").Key: expected {key}, got {new UserId(claim).Key}");
    }
}
