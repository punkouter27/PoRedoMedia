using System.Net.Http.Json;
using PoRedoMedia.Shared.Models;

namespace PoRedoMedia.Client.Services;

/// <summary>The gallery and upload calls. A failed call returns the server's reason, never throws for a 4xx.</summary>
public sealed class MediaApi(HttpClient http)
{
    public async Task<List<MediaDto>> ListAsync() =>
        await http.GetFromJsonAsync("api/media", WireJson.Default.ListMediaDto) ?? [];

    /// <summary>One item, or null when it is gone or not the user's.</summary>
    public async Task<MediaDto?> GetAsync(Guid id)
    {
        using var response = await http.GetAsync($"api/media/{id}");
        return response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync(WireJson.Default.MediaDto) : null;
    }

    public async Task<(UploadTicket? Ticket, string? Error)> StartUploadAsync(string fileName, long sizeBytes)
    {
        using var response = await http.PostAsJsonAsync("api/media/sas", new UploadRequest(fileName, sizeBytes), WireJson.Default.UploadRequest);
        return response.IsSuccessStatusCode
            ? (await response.Content.ReadFromJsonAsync(WireJson.Default.UploadTicket), null)
            : (null, await ReasonAsync(response));
    }

    public async Task<(MediaDto? Media, string? Error)> ConfirmUploadAsync(Guid id)
    {
        using var response = await http.PostAsync($"api/media/{id}/confirm", null);
        return response.IsSuccessStatusCode
            ? (await response.Content.ReadFromJsonAsync(WireJson.Default.MediaDto), null)
            : (null, await ReasonAsync(response));
    }

    public async Task<(MediaDto? Media, string? Error)> RepairAsync(Guid id)
    {
        using var response = await http.PostAsync($"api/media/{id}/repair", null);
        return response.IsSuccessStatusCode
            ? (await response.Content.ReadFromJsonAsync(WireJson.Default.MediaDto), null)
            : (null, await ReasonAsync(response));
    }

    public async Task<(MediaDto? Media, string? Error)> UpdateAsync(Guid id, string? title, bool? pinned)
    {
        using var response = await http.PutAsJsonAsync($"api/media/{id}", new MediaUpdateRequest(title, pinned), WireJson.Default.MediaUpdateRequest);
        return response.IsSuccessStatusCode
            ? (await response.Content.ReadFromJsonAsync(WireJson.Default.MediaDto), null)
            : (null, await ReasonAsync(response));
    }

    public async Task<string?> DeleteAsync(Guid id)
    {
        using var response = await http.DeleteAsync($"api/media/{id}");
        return response.IsSuccessStatusCode ? null : await ReasonAsync(response);
    }

    /// <summary>Storage the user takes, or null when the server could not say. Never throws: it is only a readout.</summary>
    public async Task<StorageUsageDto?> GetStorageAsync()
    {
        try
        {
            using var response = await http.GetAsync("api/media/storage");
            return response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync(WireJson.Default.StorageUsageDto) : null;
        }
        catch (Exception e) when (e is HttpRequestException or System.Text.Json.JsonException or TaskCanceledException)
        {
            return null;
        }
    }

    /// <summary>Deletes every item the user has, except any a run is using.</summary>
    public async Task<(DeleteAllResult? Result, string? Error)> DeleteAllAsync()
    {
        using var response = await http.DeleteAsync("api/media");
        return response.IsSuccessStatusCode
            ? (await response.Content.ReadFromJsonAsync(WireJson.Default.DeleteAllResult), null)
            : (null, await ReasonAsync(response));
    }

    /// <summary>The item's existing public link and view count, or null if not shared.</summary>
    public async Task<ShareLinkDto?> GetShareAsync(Guid id)
    {
        using var response = await http.GetAsync($"api/media/{id}/share");
        return response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync(WireJson.Default.ShareLinkDto) : null;
    }

    /// <summary>The item's public link. Asking again returns the same one.</summary>
    public async Task<(ShareLinkDto? Link, string? Error)> ShareAsync(Guid id)
    {
        using var response = await http.PostAsync($"api/media/{id}/share", null);
        return response.IsSuccessStatusCode
            ? (await response.Content.ReadFromJsonAsync(WireJson.Default.ShareLinkDto), null)
            : (null, await ReasonAsync(response));
    }

    /// <summary>Creates a single public share page containing multiple items.</summary>
    public async Task<(ShareBundleDto? Bundle, string? Error)> ShareBundleAsync(ShareBundleRequest request)
    {
        using var response = await http.PostAsJsonAsync("api/share/bundle", request, WireJson.Default.ShareBundleRequest);
        return response.IsSuccessStatusCode
            ? (await response.Content.ReadFromJsonAsync(WireJson.Default.ShareBundleDto), null)
            : (null, await ReasonAsync(response));
    }

    /// <summary>Makes the video's GIF if it has none yet, which uses one run. Returns the reason when it could not.</summary>
    public async Task<string?> MakeGifAsync(Guid id)
    {
        using var response = await http.PostAsync($"api/media/{id}/export/gif", null);
        return response.IsSuccessStatusCode ? null : await ReasonAsync(response);
    }

    /// <summary>Re-frames the video for a feed (<see cref="SocialExport"/>) if not done yet, which uses one run. Returns the reason when it could not.</summary>
    public async Task<string?> MakeSocialAsync(Guid id, string aspect)
    {
        using var response = await http.PostAsync($"api/media/{id}/export/social?aspect={aspect}", null);
        return response.IsSuccessStatusCode ? null : await ReasonAsync(response);
    }

    public Task<byte[]> GetBytesAsync(string url) => http.GetByteArrayAsync(url);

    public async Task SignOutAsync()
    {
        using var _ = await http.PostAsync("logout", null);
    }

    public async Task<string?> StopSharingAsync(Guid id)
    {
        using var response = await http.DeleteAsync($"api/media/{id}/share");
        return response.IsSuccessStatusCode ? null : await ReasonAsync(response);
    }

    /// <summary>The <c>detail</c> of a failed response, or a plain fallback.</summary>
    public static Task<string> ReasonAsync(HttpResponseMessage response) => ProblemDetailsParser.ReadReasonAsync(response);
}
