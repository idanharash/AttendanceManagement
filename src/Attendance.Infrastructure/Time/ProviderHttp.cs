using System.Text.Json;

namespace Attendance.Infrastructure.Time;

internal static class ProviderHttp
{
    /// <summary>
    /// Sends the GET and reads the whole body under <paramref name="cancellationToken"/>, so the caller's timeout
    /// covers the complete operation. Errors never include the request URL (it carries the API key) or the body.
    /// </summary>
    public static async Task<T> GetJsonAsync<T>(HttpClient http, Uri relativeUri, CancellationToken cancellationToken)
        where T : class
    {
        // The default completion option (ResponseContentRead) buffers the full body before GetAsync returns,
        // under the same token.
        using var response = await http.GetAsync(relativeUri, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new TimeProviderException($"The provider answered HTTP {(int)response.StatusCode}.");

        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            return await JsonSerializer.DeserializeAsync<T>(stream, cancellationToken: cancellationToken)
                ?? throw new TimeProviderException("The response body is empty.");
        }
        catch (JsonException)
        {
            throw new TimeProviderException("The response is not valid JSON.");
        }
    }
}
