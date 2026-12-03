using System.Net.Http.Json;
using System.Text.Json;

namespace backend.Services;

public sealed class OllamaService
{
    private readonly HttpClient _client;
    private readonly IConfiguration _configuration;

    public OllamaService(HttpClient client, IConfiguration configuration)
    {
        _client = client;
        _configuration = configuration;
    }

    public async Task<string> GenerateAsync(string systemPrompt, string userPrompt, JsonElement responseFormat, CancellationToken cancellationToken = default)
    {
        var endpoint = _configuration["Ollama:Endpoint"];
        var model = _configuration["Ollama:Model"];
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var baseUri) ||
            (baseUri.Scheme != Uri.UriSchemeHttp && baseUri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(model))
        {
            throw new InvalidOperationException("Configure Ollama:Endpoint and Ollama:Model before running AI analysis.");
        }

        var uri = new Uri(baseUri.ToString().TrimEnd('/') + "/api/chat");
        HttpResponseMessage responseMessage;
        try
        {
            responseMessage = await _client.PostAsJsonAsync(uri, new
            {
                model,
                stream = false,
                format = responseFormat,
                messages = new[]
                {
                    new { role = "system", content = systemPrompt },
                    new { role = "user", content = userPrompt }
                },
                options = new { temperature = 0.3 }
            }, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            throw new InvalidOperationException("Could not connect to Ollama. Check that the server is running and Ollama:Endpoint is reachable from the backend.", ex);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException("The Ollama request timed out. Check the server and model, then try again.", ex);
        }

        using var response = responseMessage;
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"Ollama returned HTTP {(int)response.StatusCode}. Check the configured model and server.");
        }

        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
        if (!json.RootElement.TryGetProperty("message", out var message) ||
            !message.TryGetProperty("content", out var content) ||
            content.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(content.GetString()))
        {
            throw new InvalidOperationException("Ollama returned an empty or invalid response.");
        }

        return content.GetString()!;
    }
}
