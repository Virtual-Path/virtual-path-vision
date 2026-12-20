using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace VirtualPathVision.Integration;

/// <summary>Posts every inspection result as JSON to a generic HTTP webhook.</summary>
public sealed class WebhookPublisher : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly string _url;
    private readonly string? _token;

    public WebhookPublisher(string url, string? token = null, HttpClient? httpClient = null)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new ArgumentException("Webhook URL must be an absolute http/https URL", nameof(url));

        _url = url;
        _token = string.IsNullOrWhiteSpace(token) ? null : token.Trim();
        if (httpClient != null)
        {
            _http = httpClient;
            _ownsHttp = false;
        }
        else
        {
            _http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            _ownsHttp = true;
        }
    }

    public string Url => _url;

    public async Task<bool> PublishAsync(InspectionResultEvent result, CancellationToken ct = default)
    {
        if (result == null) throw new ArgumentNullException(nameof(result));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, _url);
            string json = JsonSerializer.Serialize(result, IntegrationJson.Options);
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if (_token != null)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);

            using var response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseContentRead, ct)
                .ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }
}
