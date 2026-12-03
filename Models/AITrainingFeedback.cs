using System.ComponentModel.DataAnnotations;

namespace backend.Models;

public class AITrainingConsent
{
    [Key, MaxLength(100)]
    public string OrganizationId { get; set; } = string.Empty;
    public bool Enabled { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public class AITrainingFeedback
{
    public Guid Id { get; set; } = Guid.NewGuid();
    [Required, MaxLength(100)]
    public string OrganizationId { get; set; } = string.Empty;
    [Required]
    public string UserId { get; set; } = string.Empty;
    [Required, MaxLength(10)]
    public string AnalysisType { get; set; } = string.Empty;
    [Required, MaxLength(20000)]
    public string Input { get; set; } = string.Empty;
    [MaxLength(100)]
    public string? Language { get; set; }
    [Required, MaxLength(10000)]
    public string FindingJson { get; set; } = string.Empty;
    [Required, MaxLength(20)]
    public string Verdict { get; set; } = string.Empty;
    [MaxLength(4000)]
    public string? Correction { get; set; }
    [Required, MaxLength(200)]
    public string Model { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
