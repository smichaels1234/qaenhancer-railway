using backend.Models;
using System.Text.Json;

namespace backend.Services;

public class AIBugDetectionService
{
    private static readonly JsonElement BugResponseFormat = CreateBugResponseFormat();

    private static JsonElement CreateBugResponseFormat()
    {
        using var document = JsonDocument.Parse("""
        {
          "type": "array",
          "items": {
            "type": "object",
            "properties": {
              "title": { "type": "string" },
              "severity": { "type": "string" },
              "type": { "type": "string" },
              "description": { "type": "string", "minLength": 1 },
              "location": { "type": "string" },
              "suggestion": { "type": "string" },
              "codeSnippet": { "type": "string" }
            },
            "required": ["description"],
            "additionalProperties": false
          }
        }
        """);
        return document.RootElement.Clone();
    }

    private readonly ILogger<AIBugDetectionService> _logger;
    private readonly OllamaService _ollama;
    private readonly HttpClient _httpClient;

    public AIBugDetectionService(
        ILogger<AIBugDetectionService> logger,
        OllamaService ollama,
        HttpClient httpClient)
    {
        _logger = logger;
        _ollama = ollama;
        _httpClient = httpClient;
    }

    /// <summary>
    /// Analyzes code or URL for bugs using AI
    /// </summary>
    public async Task<BugDetectionResponse> AnalyzeAsync(BugDetectionRequest request)
    {
        try
        {
            _logger.LogInformation("Starting AI bug detection analysis");

            string contentToAnalyze;
            if (request.AnalysisType == "code" && !string.IsNullOrEmpty(request.Code))
            {
                contentToAnalyze = request.Code;
            }
            else if (request.AnalysisType == "url" && !string.IsNullOrEmpty(request.Url))
            {
                var normalizedUrl = NormalizeUrl(request.Url);
                if (string.IsNullOrEmpty(normalizedUrl))
                {
                    return new BugDetectionResponse
                    {
                        Success = false,
                        Error = "Invalid URL: please provide a valid http or https address"
                    };
                }

                request.Url = normalizedUrl;
                var fetchResult = await FetchUrlContentAsync(normalizedUrl);
                if (fetchResult.Error != null)
                {
                    return new BugDetectionResponse
                    {
                        Success = false,
                        Error = fetchResult.Error,
                        AnalysisTime = DateTime.UtcNow
                    };
                }
                contentToAnalyze = fetchResult.Content!;
            }
            else
            {
                return new BugDetectionResponse
                {
                    Success = false,
                    Error = "Invalid request: Provide either code or a valid URL"
                };
            }

            var analysisResult = await DetectBugsWithAI(contentToAnalyze, request);

            if (!string.IsNullOrWhiteSpace(analysisResult.Error))
            {
                return new BugDetectionResponse
                {
                    Success = false,
                    Error = analysisResult.Error,
                    AnalysisTime = DateTime.UtcNow
                };
            }

            return new BugDetectionResponse
            {
                Success = true,
                Bugs = analysisResult.Bugs,
                Summary = $"Found {analysisResult.Bugs.Count} potential issues",
                AnalysisTime = DateTime.UtcNow
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during AI bug detection");
            return new BugDetectionResponse
            {
                Success = false,
                Error = $"Analysis failed: {ex.Message}"
            };
        }
    }

    /// <summary>
    /// Uses AI to detect bugs in the provided content
    /// </summary>
    private async Task<(List<DetectedBug> Bugs, string? Error)> DetectBugsWithAI(string content, BugDetectionRequest request)
    {
        var systemPrompt = BuildSystemPrompt(request.AnalysisType ?? "code", request.Language);
        var userPrompt = BuildUserPrompt(content, request);
        var aiResponse = await _ollama.GenerateAsync(systemPrompt, userPrompt, BugResponseFormat);
        return (ParseAIResponse(aiResponse), null);
    }

    /// <summary>
    /// Builds the system prompt for the AI
    /// </summary>
    private string BuildSystemPrompt(string analysisType, string? language)
    {
        var languageContext = !string.IsNullOrEmpty(language) ? $" in {language}" : "";
        
        return $@"You are an expert code reviewer and security analyst{languageContext}. 
Your task is to analyze {analysisType} and identify potential bugs, security vulnerabilities, 
performance issues, and code quality problems.

For each issue found, provide:
1. A specific, actionable title
2. Severity (Critical/High/Medium/Low)
3. Type (Security/Performance/Logic/Syntax/BestPractice/Accessibility/SEO)
4. Description of the issue
5. Location (line number or section)
6. Suggestion for fixing it
7. A brief code snippet showing the problem (if applicable)

Return your response as a JSON array with the following structure:
[
  {{
    ""title"": ""Unsafe database query"",
    ""severity"": ""High"",
    ""type"": ""Security"",
    ""description"": ""SQL injection vulnerability detected"",
    ""location"": ""Line 42"",
    ""suggestion"": ""Use parameterized queries instead of string concatenation"",
    ""codeSnippet"": ""SELECT * FROM users WHERE id = ' + userId + ';""
  }}
]

If no issues are found, return an empty array: []
Focus on real, actionable issues. Be thorough but concise.";
    }

    /// <summary>
    /// Builds the user prompt with the content to analyze
    /// </summary>
    private string BuildUserPrompt(string content, BugDetectionRequest request)
    {
        var analysisType = request.AnalysisType == "url" ? "the following webpage content" : "the following code";
        var language = !string.IsNullOrEmpty(request.Language) ? $" ({request.Language})" : "";

        return $@"Please analyze {analysisType}{language} and identify all potential bugs, security issues, 
and code quality problems:

```
{content}
```

Return only the JSON array of detected issues.";
    }

    /// <summary>
    /// Parses the AI response to extract detected bugs
    /// </summary>
    private List<DetectedBug> ParseAIResponse(string aiResponse)
    {
        try
        {
            // Try to extract JSON array from response
            var jsonStart = aiResponse.IndexOf('[');
            var jsonEnd = aiResponse.LastIndexOf(']');

            if (jsonStart >= 0 && jsonEnd > jsonStart)
            {
                var jsonContent = aiResponse.Substring(jsonStart, jsonEnd - jsonStart + 1);
                var bugs = JsonSerializer.Deserialize<List<DetectedBug>>(jsonContent, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });

                if (bugs == null || bugs.Any(bug => bug == null || string.IsNullOrWhiteSpace(bug.Description)))
                    throw new JsonException("The response contains an invalid finding.");
                return bugs;
            }

            throw new JsonException("Ollama did not return a JSON array.");
        }
        catch (JsonException ex)
        {
            _logger.LogError(ex, "Error parsing AI response");
            throw new InvalidOperationException("The AI model returned an invalid response. Please retry.", ex);
        }
    }

    /// <summary>
    /// Fetches content from a URL for analysis
    /// </summary>
    private async Task<(string? Content, string? Error)> FetchUrlContentAsync(string url)
    {
        try
        {
            // Many sites block requests that don't resemble a browser.
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36");
            request.Headers.Accept.ParseAdd("text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
            request.Headers.AcceptLanguage.ParseAdd("en-US,en;q=0.9");

            using var response = await _httpClient.SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                var status = (int)response.StatusCode;
                _logger.LogWarning("URL fetch returned HTTP {StatusCode}", status);
                var error = status == 404
                    ? "The page returned HTTP 404 (Not Found). Check the URL and try again."
                    : $"The page returned HTTP {status} and could not be analyzed.";
                return (null, error);
            }

            var content = await response.Content.ReadAsStringAsync();
            return (TruncateContent(content), null);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "Failed to fetch URL content for {Url}", url);
            return (null, "Could not connect to the page. Check the URL, network connection, proxy and TLS settings, then try again.");
        }
        catch (OperationCanceledException ex)
        {
            _logger.LogWarning(ex, "Timed out fetching URL content for {Url}", url);
            return (null, "The page request timed out. Check the network connection and try again.");
        }
    }

    private static string TruncateContent(string content)
    {
        const int maxLength = 8000;
        if (content.Length <= maxLength)
        {
            return content;
        }

        return content.Substring(0, maxLength) + "\n\n[Content truncated...]";
    }

    private static string? NormalizeUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        var trimmed = url.Trim();
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var absoluteUri) &&
            (absoluteUri.Scheme == Uri.UriSchemeHttp || absoluteUri.Scheme == Uri.UriSchemeHttps))
        {
            return absoluteUri.ToString();
        }

        if (Uri.TryCreate($"https://{trimmed}", UriKind.Absolute, out var httpsUri))
        {
            return httpsUri.ToString();
        }

        return null;
    }
}
