using System.Security.Claims;
using backend.Models;
using backend.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace backend.Controllers;

[ApiController]
[Route("api/aianalysis")]
[Authorize]
public class AIAnalysisController : ControllerBase
{
    private readonly AIBugDetectionService _aiService;
    private readonly PlanEntitlementService _plans;

    public AIAnalysisController(AIBugDetectionService aiService, PlanEntitlementService plans)
    {
        _aiService = aiService;
        _plans = plans;
    }

    [HttpPost("analyze-url")]
    public async Task<IActionResult> AnalyzeUrl([FromBody] AnalysisRequest request)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId) || !await _plans.HasPaidPlanAsync(userId))
        {
            return StatusCode(StatusCodes.Status403Forbidden, new { message = "AI analysis is available with an active Pro or Custom plan." });
        }

        if (!Uri.TryCreate(request.Url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return BadRequest(new AIAnalysisResponse { Success = false, Url = request.Url, Error = "Invalid URL format" });
        }

        var result = await _aiService.AnalyzeAsync(new BugDetectionRequest { AnalysisType = "url", Url = request.Url });
        return Ok(new AIAnalysisResponse
        {
            Success = result.Success,
            Url = request.Url,
            AnalysisTime = result.AnalysisTime,
            Error = result.Error,
            DetectedBugs = result.Bugs.Select(bug => new UrlDetectedBug
            {
                Title = !string.IsNullOrWhiteSpace(bug.Title) ? bug.Title :
                    (string.IsNullOrWhiteSpace(bug.Type) ? "Analysis Issue" : bug.Type),
                Description = bug.Description,
                Severity = bug.Severity,
                Location = bug.Location ?? string.Empty
            }).ToList()
        });
    }
}

public class AnalysisRequest
{
    public string Url { get; set; } = string.Empty;
    public string AnalysisType { get; set; } = "comprehensive";
    public bool IncludeAccessibility { get; set; } = true;
    public bool IncludeSecurity { get; set; } = true;
    public bool IncludePerformance { get; set; } = true;
}

public class UrlDetectedBug
{
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Severity { get; set; } = string.Empty;
    public string Location { get; set; } = string.Empty;
}

public class AIAnalysisResponse
{
    public bool Success { get; set; }
    public string Url { get; set; } = string.Empty;
    public List<UrlDetectedBug> DetectedBugs { get; set; } = new();
    public DateTime AnalysisTime { get; set; }
    public string? Error { get; set; }
}
