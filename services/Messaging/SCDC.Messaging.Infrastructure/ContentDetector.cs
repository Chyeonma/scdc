using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using SCDC.Messaging.Application;
using SCDC.BuildingBlocks.Application.Results;

namespace SCDC.Messaging.Infrastructure;

internal sealed class ContentDetector(HttpClient client) : IContentDetector
{
    public async Task<Detection> CheckAsync(string text, byte[]? image, CancellationToken token)
    {
        try
        {
            using var response = await client.PostAsJsonAsync("v1/check", new { text, image }, token);
            if (response.StatusCode == HttpStatusCode.UnprocessableEntity)
                throw new MessagingAccessFailure(Review.Invalid.Error!);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<Detection>(token) ?? throw new JsonException();
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or IOException
            || error is OperationCanceledException && !token.IsCancellationRequested)
        {
            throw new MessagingAccessFailure(Review.Unavailable.Error!);
        }
    }
}
