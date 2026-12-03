namespace ExecutionDistribution.Core.Domain;

/// <summary>方案计算中的一个问题/提示。</summary>
public sealed class PlanIssue
{
    /// <summary>严重程度。</summary>
    public required IssueSeverity Severity { get; init; }

    /// <summary>机器可读代码（如 <c>ESCROW_EXCEEDS_LINE</c>）。</summary>
    public required string Code { get; init; }

    /// <summary> human-readable 说明。</summary>
    public required string Message { get; init; }

    /// <summary>关联债权人ID（如有）。</summary>
    public string? CreditorId { get; init; }

    /// <summary>转为字符串。</summary>
    public override string ToString() => $"[{Severity}/{Code}] {Message}";
}
