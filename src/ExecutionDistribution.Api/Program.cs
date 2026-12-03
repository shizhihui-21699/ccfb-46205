using System.Collections.Concurrent;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using ExecutionDistribution.Core.Domain;
using ExecutionDistribution.Core.Reporting;
using ExecutionDistribution.Core.Workflow;
using Microsoft.AspNetCore.Http.Json;

var builder = WebApplication.CreateBuilder(args);

// 统一 JSON 契约：camelCase、枚举字符串、中文不转义（与 ExecutionDistribution.Core.DistributionJson 一致）
builder.Services.Configure<JsonOptions>(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    options.SerializerOptions.Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
});

builder.Services.AddSingleton<DistributionService>();
builder.Services.AddSingleton<PlanStore>();

var app = builder.Build();

app.MapGet("/health", () => Results.Ok(new
{
    status = "ok",
    service = "ExecutionDistribution",
    version = "1.0.0",
    time = DateTimeOffset.UtcNow
}));

app.MapGet("/api/v1/legal-rules", (DistributionService service) =>
    Results.Ok(service.GetLegalRules()));

// 计算分配方案（请求体可直接携带异议，引擎会自动生成提存）
app.MapPost("/api/v1/plans", (CalculateRequest request, DistributionService service, PlanStore store) =>
{
    if (request.Case is null)
        return Results.BadRequest(new { error = "请求体缺少 case 字段（DistributionCase）。" });

    DistributionPlan plan;
    try
    {
        plan = service.Calculate(request.Case, request.Options);
    }
    catch (DistributionValidationException ex)
    {
        return Results.BadRequest(new { error = ex.Message, issues = ex.Issues });
    }
    catch (ArgumentOutOfRangeException ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }

    store.Save(plan, request.Case, request.Options);
    return Results.Ok(plan);
});

// 对已存方案登记异议并重新计算：被异议部分提存、其余照分（返回新方案，含新 planId）
app.MapPost("/api/v1/plans/{planId}/objections", (string planId, ObjectionsRequest request,
    PlanStore store, DistributionService service) =>
{
    var stored = store.Get(planId);
    if (stored is null) return Results.NotFound(new { error = $"未找到方案：{planId}" });
    if (request.Objections is null || request.Objections.Count == 0)
        return Results.BadRequest(new { error = "objections 不能为空。" });

    DistributionPlan plan;
    try
    {
        plan = service.ApplyObjections(stored.Case, request.Objections, stored.Options);
    }
    catch (DistributionValidationException ex)
    {
        return Results.BadRequest(new { error = ex.Message, issues = ex.Issues });
    }

    store.Save(plan, stored.Case, stored.Options);
    return Results.Ok(plan);
});

// 提存解除/发放（异议程序终结或异议之诉裁判后）
app.MapPost("/api/v1/plans/{planId}/escrows/{escrowId}/release", (string planId, string escrowId,
    ReleaseEscrowRequest request, PlanStore store, DistributionService service) =>
{
    var stored = store.Get(planId);
    if (stored is null) return Results.NotFound(new { error = $"未找到方案：{planId}" });

    try
    {
        service.ReleaseEscrow(stored.Plan, escrowId, request.PayeeCreditorId, request.Note);
    }
    catch (ArgumentException ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
    catch (InvalidOperationException ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }

    return Results.Ok(stored.Plan);
});

app.MapGet("/api/v1/plans/{planId}", (string planId, PlanStore store) =>
{
    var stored = store.Get(planId);
    return stored is null ? Results.NotFound(new { error = $"未找到方案：{planId}" }) : Results.Ok(stored.Plan);
});

app.MapGet("/", () => Results.Text(
    "ExecutionDistribution 执行款分配服务。端点：GET /health；GET /api/v1/legal-rules；" +
    "POST /api/v1/plans；POST /api/v1/plans/{planId}/objections；" +
    "POST /api/v1/plans/{planId}/escrows/{escrowId}/release；GET /api/v1/plans/{planId}。",
    "text/plain; charset=utf-8"));

app.Run();

/// <summary>计算请求：案件 + 可选策略参数。</summary>
public sealed class CalculateRequest
{
    /// <summary>分配案件。</summary>
    public DistributionCase? Case { get; set; }

    /// <summary>策略参数（首封加分比例/上限等）；为空使用默认策略（20%上限）。</summary>
    public DistributionOptions? Options { get; set; }
}

/// <summary>异议登记请求。</summary>
public sealed class ObjectionsRequest
{
    /// <summary>全部书面异议。</summary>
    public List<Objection>? Objections { get; set; }
}

/// <summary>提存解除请求。</summary>
public sealed class ReleaseEscrowRequest
{
    /// <summary>指定收款人（总额分摊提存或方案修正后改付他人时必填）。</summary>
    public string? PayeeCreditorId { get; set; }

    /// <summary>发放备注（如裁判文书文号）。</summary>
    public string? Note { get; set; }
}

/// <summary>内存方案存储（演示/单机部署；生产环境替换为数据库持久化）。</summary>
public sealed class PlanStore
{
    private readonly ConcurrentDictionary<string, StoredPlan> _plans = new();

    /// <summary>保存方案。</summary>
    public void Save(DistributionPlan plan, DistributionCase case_, DistributionOptions? options)
        => _plans[plan.PlanId] = new StoredPlan(plan, case_, options);

    /// <summary>按ID获取。</summary>
    public StoredPlan? Get(string planId) => _plans.TryGetValue(planId, out var plan) ? plan : null;
}

/// <summary>已存储方案及其输入快照。</summary>
public sealed record StoredPlan(DistributionPlan Plan, DistributionCase Case, DistributionOptions? Options);
