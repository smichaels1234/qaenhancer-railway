using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using backend.Data;
using backend.Models;
using backend.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace backend.Controllers;

[ApiController]
[Route("api/ai-training")]
[Authorize]
public sealed class AITrainingFeedbackController : ControllerBase
{
    private readonly QAEnhancerDbContext _context;
    private readonly UserManager<ApplicationUser> _users;
    private readonly PlanEntitlementService _plans;
    private readonly IConfiguration _configuration;
    private readonly IFeedbackEvaluationService _evaluation;

    public AITrainingFeedbackController(QAEnhancerDbContext context, UserManager<ApplicationUser> users,
        PlanEntitlementService plans, IConfiguration configuration, IFeedbackEvaluationService evaluation)
    {
        _context = context;
        _users = users;
        _plans = plans;
        _configuration = configuration;
        _evaluation = evaluation;
    }

    /// <summary>Get readiness counts for the organization's experimental classifier.</summary>
    [HttpGet("evaluation/readiness")]
    [ProducesResponseType(typeof(FeedbackReadinessResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> GetEvaluationReadiness(CancellationToken cancellationToken)
    {
        var user = await _users.GetUserAsync(User);
        if (user == null) return Unauthorized();
        if (!await _plans.IsOrganizationAdminAsync(user.Id, user.OrganizationId)) return Forbid();

        try
        {
            var result = await _evaluation.GetReadinessAsync(user.OrganizationId, cancellationToken);
            return result == null ? Conflict(new { error = "Training feedback collection is disabled." }) : Ok(result);
        }
        catch (FeedbackEvaluationException ex)
        {
            return Conflict(new { error = ex.Message });
        }
    }

    /// <summary>Train and evaluate an experimental classifier without saving or applying it.</summary>
    [HttpPost("evaluation")]
    [ProducesResponseType(typeof(FeedbackEvaluationResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> EvaluateFeedback(CancellationToken cancellationToken)
    {
        var user = await _users.GetUserAsync(User);
        if (user == null) return Unauthorized();
        if (!await _plans.IsOrganizationAdminAsync(user.Id, user.OrganizationId)) return Forbid();

        try
        {
            var result = await _evaluation.EvaluateAsync(user.OrganizationId, cancellationToken);
            return result == null ? Conflict(new { error = "Training feedback collection is disabled." }) : Ok(result);
        }
        catch (FeedbackEvaluationException ex)
        {
            return Conflict(new { error = ex.Message });
        }
    }

    [HttpGet("consent")]
    public async Task<IActionResult> GetConsent()
    {
        var user = await _users.GetUserAsync(User);
        if (user == null) return Unauthorized();
        var enabled = await _context.AITrainingConsents
            .AnyAsync(item => item.OrganizationId == user.OrganizationId && item.Enabled);
        var canManage = await _plans.IsOrganizationAdminAsync(user.Id, user.OrganizationId);
        return Ok(new { enabled, canManage });
    }

    [HttpPut("consent")]
    public async Task<IActionResult> SetConsent([FromBody] TrainingConsentRequest request)
    {
        var user = await _users.GetUserAsync(User);
        if (user == null) return Unauthorized();
        if (!await _plans.IsOrganizationAdminAsync(user.Id, user.OrganizationId)) return Forbid();

        return await _context.Database.CreateExecutionStrategy().ExecuteAsync<IActionResult>(async () =>
        {
            await using var transaction = await _context.Database.BeginTransactionAsync();
            var consent = await _context.AITrainingConsents
                .FromSqlInterpolated($"SELECT * FROM qaenhancer.\"AITrainingConsents\" WHERE \"OrganizationId\" = {user.OrganizationId} FOR UPDATE")
                .SingleOrDefaultAsync();
            if (consent == null)
            {
                consent = new AITrainingConsent { OrganizationId = user.OrganizationId };
                _context.AITrainingConsents.Add(consent);
            }
            consent.Enabled = request.Enabled;
            consent.UpdatedAt = DateTime.UtcNow;
            if (!request.Enabled)
            {
                await _context.AITrainingFeedback
                    .Where(item => item.OrganizationId == user.OrganizationId)
                    .ExecuteDeleteAsync();
            }
            await _context.SaveChangesAsync();
            await transaction.CommitAsync();
            return Ok(new { enabled = consent.Enabled });
        });
    }

    [HttpPost("feedback")]
    public async Task<IActionResult> SubmitFeedback([FromBody] TrainingFeedbackRequest request)
    {
        var user = await _users.GetUserAsync(User);
        if (user == null) return Unauthorized();
        if (!await _plans.HasPaidPlanAsync(user.Id)) return Forbid();
        if (request.AnalysisType is not ("code" or "url") ||
            request.Verdict is not ("correct" or "incorrect" or "corrected") ||
            request.Finding.ValueKind != JsonValueKind.Object ||
            (request.Verdict == "corrected" && string.IsNullOrWhiteSpace(request.Correction)))
        {
            return BadRequest(new { error = "Provide a valid analysis type, verdict, and correction when required." });
        }

        var model = _configuration["Copilot:Model"];
        if (string.IsNullOrWhiteSpace(model) || model.Length > 200)
            return BadRequest(new { error = "The Copilot model is not configured." });
        var findingJson = JsonSerializer.Serialize(request.Finding);
        if (findingJson.Length > 10000)
            return BadRequest(new { error = "Finding is too long." });

        return await _context.Database.CreateExecutionStrategy().ExecuteAsync<IActionResult>(async () =>
        {
            await using var transaction = await _context.Database.BeginTransactionAsync();
            var consent = await _context.AITrainingConsents
                .FromSqlInterpolated($"SELECT * FROM qaenhancer.\"AITrainingConsents\" WHERE \"OrganizationId\" = {user.OrganizationId} FOR UPDATE")
                .SingleOrDefaultAsync();
            if (consent == null || !consent.Enabled)
                return Conflict(new { error = "The organization has not opted in to training data collection." });

            _context.AITrainingFeedback.Add(new AITrainingFeedback
            {
                OrganizationId = user.OrganizationId,
                UserId = user.Id,
                AnalysisType = request.AnalysisType,
                Input = request.Input,
                Language = request.Language,
                FindingJson = findingJson,
                Verdict = request.Verdict,
                Correction = request.Correction,
                Model = model
            });
            await _context.SaveChangesAsync();
            await transaction.CommitAsync();
            return NoContent();
        });
    }
}

public sealed class TrainingConsentRequest
{
    public bool Enabled { get; set; }
}

public sealed class TrainingFeedbackRequest
{
    [Required, MaxLength(10)]
    public string AnalysisType { get; set; } = string.Empty;
    [Required, MaxLength(20000)]
    public string Input { get; set; } = string.Empty;
    [MaxLength(100)]
    public string? Language { get; set; }
    [Required]
    public JsonElement Finding { get; set; }
    [Required, MaxLength(20)]
    public string Verdict { get; set; } = string.Empty;
    [MaxLength(4000)]
    public string? Correction { get; set; }
}
