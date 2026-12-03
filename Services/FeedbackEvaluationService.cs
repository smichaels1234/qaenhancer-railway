using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using backend.Data;
using backend.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.ML;

namespace backend.Services;

public interface IFeedbackEvaluationService
{
    Task<FeedbackReadinessResponse?> GetReadinessAsync(string organizationId, CancellationToken cancellationToken);
    Task<FeedbackEvaluationResponse?> EvaluateAsync(string organizationId, CancellationToken cancellationToken);
}

public sealed class FeedbackEvaluationService : IFeedbackEvaluationService
{
    private const int MinimumExamples = 100;
    private const int MinimumTrainPerClass = 15;
    private const int MinimumTestPerClass = 5;
    private const int MaximumFeedbackRows = 10000;
    private static readonly SemaphoreSlim EvaluationLock = new(1, 1);
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private readonly QAEnhancerDbContext _context;
    private readonly ILogger<FeedbackEvaluationService> _logger;

    public FeedbackEvaluationService(QAEnhancerDbContext context, ILogger<FeedbackEvaluationService> logger)
    {
        _context = context;
        _logger = logger;
    }

    public async Task<FeedbackReadinessResponse?> GetReadinessAsync(string organizationId, CancellationToken cancellationToken)
    {
        var data = await LoadAsync(organizationId, cancellationToken);
        return data?.Readiness;
    }

    public async Task<FeedbackEvaluationResponse?> EvaluateAsync(string organizationId, CancellationToken cancellationToken)
    {
        if (!await EvaluationLock.WaitAsync(0, cancellationToken))
            throw new FeedbackEvaluationException("An evaluation is already running. Please try again later.");

        try
        {
            var data = await LoadAsync(organizationId, cancellationToken);
            if (data == null) return null;
            if (!data.Readiness.Ready)
                throw new FeedbackEvaluationException(data.Readiness.Message);

            var result = await Task.Run(() => Evaluate(data), CancellationToken.None);
            cancellationToken.ThrowIfCancellationRequested();
            var consent = await GetConsentAsync(organizationId, cancellationToken);
            if (consent == null || !consent.Enabled || consent.UpdatedAt != data.ConsentUpdatedAt) return null;
            return result;
        }
        finally
        {
            EvaluationLock.Release();
        }
    }

    private async Task<EvaluationData?> LoadAsync(string organizationId, CancellationToken cancellationToken)
    {
        var consent = await GetConsentAsync(organizationId, cancellationToken);
        if (consent == null || !consent.Enabled) return null;

        var rows = await _context.AITrainingFeedback.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId &&
                (item.Verdict == "correct" || item.Verdict == "incorrect"))
            .Select(item => new { item.AnalysisType, item.Input, item.FindingJson, item.Verdict })
            .Take(MaximumFeedbackRows + 1)
            .ToListAsync(cancellationToken);

        if (rows.Count > MaximumFeedbackRows)
            throw new FeedbackEvaluationException("Too many feedback records for an evaluation. Contact an administrator.");

        var examples = new List<FeedbackExample>();
        var invalidCount = 0;
        foreach (var row in rows)
        {
            try
            {
                var finding = JsonSerializer.Deserialize<DetectedBug>(row.FindingJson, JsonOptions);
                if (finding == null || string.IsNullOrWhiteSpace(finding.Description) ||
                    string.IsNullOrWhiteSpace(row.Input) || row.AnalysisType is not ("code" or "url"))
                {
                    invalidCount++;
                    continue;
                }

                var source = Hash($"{row.AnalysisType}\n{row.Input.Trim()}");
                var text = string.Join(" ", new[] { finding.Title, finding.Type, finding.Severity, finding.Description }
                    .Where(part => !string.IsNullOrWhiteSpace(part))).Trim();
                examples.Add(new FeedbackExample(source, text, row.Verdict == "correct"));
            }
            catch (JsonException)
            {
                invalidCount++;
            }
        }

        if (invalidCount > 0)
            _logger.LogWarning("Skipped {InvalidCount} invalid feedback records during evaluation preparation", invalidCount);

        var unique = examples
            .GroupBy(item => item.Text.ToUpperInvariant())
            .Where(group => group.Select(item => item.Label).Distinct().Count() == 1)
            .Select(group => group.OrderBy(item => item.Source, StringComparer.Ordinal).First())
            .ToList();
        var training = unique.Where(item => !IsHoldout(item.Source)).ToList();
        var test = unique.Where(item => IsHoldout(item.Source)).ToList();
        var trainCorrect = training.Count(item => item.Label);
        var trainIncorrect = training.Count - trainCorrect;
        var testCorrect = test.Count(item => item.Label);
        var testIncorrect = test.Count - testCorrect;
        var ready = unique.Count >= MinimumExamples &&
            trainCorrect >= MinimumTrainPerClass && trainIncorrect >= MinimumTrainPerClass &&
            testCorrect >= MinimumTestPerClass && testIncorrect >= MinimumTestPerClass;
        var message = ready
            ? "Enough feedback is available for an experimental evaluation."
            : "Need at least 100 distinct findings, including 15 correct and 15 incorrect training examples and 5 of each in the holdout. Feedback from more distinct sources may be needed.";

        return new EvaluationData(consent.UpdatedAt, training, test, new FeedbackReadinessResponse(
            ready, unique.Count, trainCorrect, trainIncorrect, testCorrect, testIncorrect, message));
    }

    private Task<AITrainingConsent?> GetConsentAsync(string organizationId, CancellationToken cancellationToken) =>
        _context.AITrainingConsents.AsNoTracking()
            .SingleOrDefaultAsync(item => item.OrganizationId == organizationId, cancellationToken);

    private static FeedbackEvaluationResponse Evaluate(EvaluationData data)
    {
        var ml = new MLContext(seed: 42);
        var train = ml.Data.LoadFromEnumerable(data.Training.Select(item => new ModelInput { Text = item.Text, Label = item.Label }));
        var test = ml.Data.LoadFromEnumerable(data.Test.Select(item => new ModelInput { Text = item.Text, Label = item.Label }));
        var pipeline = ml.Transforms.Text.FeaturizeText("Features", nameof(ModelInput.Text))
            .Append(ml.BinaryClassification.Trainers.SdcaLogisticRegression());
        var model = pipeline.Fit(train);
        var metrics = ml.BinaryClassification.Evaluate(model.Transform(test));
        return new FeedbackEvaluationResponse(
            data.Readiness, metrics.Accuracy, metrics.PositivePrecision, metrics.PositiveRecall,
            metrics.F1Score, metrics.AreaUnderRocCurve);
    }

    private static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static bool IsHoldout(string source) => Convert.ToByte(source[..2], 16) < 51;

    private sealed record FeedbackExample(string Source, string Text, bool Label);
    private sealed record EvaluationData(DateTime ConsentUpdatedAt, List<FeedbackExample> Training, List<FeedbackExample> Test, FeedbackReadinessResponse Readiness);

    private sealed class ModelInput
    {
        public string Text { get; set; } = string.Empty;
        public bool Label { get; set; }
    }
}

public sealed class FeedbackEvaluationException(string message) : Exception(message);

/// <summary>Counts and requirements for an organization-specific experimental classifier.</summary>
public sealed record FeedbackReadinessResponse(
    bool Ready, int DistinctFindings, int TrainCorrect, int TrainIncorrect,
    int TestCorrect, int TestIncorrect, string Message);

/// <summary>Holdout metrics for an experimental classifier that is not retained or applied.</summary>
public sealed record FeedbackEvaluationResponse(
    FeedbackReadinessResponse Readiness, double Accuracy, double Precision,
    double Recall, double F1, double AreaUnderRocCurve);
