using ExecutionDistribution.Core.Domain;
using ExecutionDistribution.Core.Engine;
using ExecutionDistribution.Core.Legal;
using ExecutionDistribution.Core.Reporting;

namespace ExecutionDistribution.Core.Workflow;

/// <summary>
/// 执行款分配应用服务：面向执行局业务流程的门面（facade）。
/// <para>封装 <see cref="DistributionEngine"/> 的纯计算，并提供分配方案异议—提存—解除的
/// 业务工作流操作。服务本身无状态、线程安全；方案持久化由宿主（API/数据库）负责。</para>
/// </summary>
public sealed class DistributionService
{
    private readonly DistributionEngine _engine;

    /// <summary>构造服务。</summary>
    public DistributionService(DistributionEngine? engine = null)
    {
        _engine = engine ?? new DistributionEngine();
    }

    /// <summary>
    /// 计算分配方案（案件中已携带的异议会自动生成提存行）。
    /// </summary>
    public DistributionPlan Calculate(DistributionCase case_, DistributionOptions? options = null)
        => _engine.Calculate(case_, options);

    /// <summary>
    /// 登记/替换异议并重新计算方案：被异议部分按争议数额提存，其余按方案照分。
    /// 不修改传入的案件对象，返回新案件副本的计算结果。
    /// </summary>
    /// <param name="case_">原始案件（异议清单将被 <paramref name="objections"/> 替换）。</param>
    /// <param name="objections">本次方案收到的全部书面异议。</param>
    /// <param name="options">策略参数。</param>
    public DistributionPlan ApplyObjections(DistributionCase case_, IReadOnlyList<Objection> objections,
        DistributionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(objections);
        var withObjections = CloneCase(case_, objections);
        return _engine.Calculate(withObjections, options);
    }

    /// <summary>
    /// 提存解除：异议不成立（或异议之诉裁判生效按原方案）时，将提存款发放给原方案对应权利人；
    /// 异议成立、方案修正时，可通过 <paramref name="payeeCreditorId"/> 指定修正后的收款人。
    /// 操作后在方案的付款指令中追加一笔 <see cref="PaymentKind.EscrowRelease"/> 发放指令。
    /// </summary>
    /// <param name="plan">当前方案（会被更新提存状态并追加付款指令）。</param>
    /// <param name="escrowId">提存记录ID。</param>
    /// <param name="payeeCreditorId">收款人ID；为空时默认发给提存切割来源行的债权人。</param>
    /// <param name="note">发放备注（如“分配方案异议之诉（2026）…号判决驳回异议”）。</param>
    public DistributionPlan ReleaseEscrow(DistributionPlan plan, string escrowId,
        string? payeeCreditorId = null, string? note = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var escrow = plan.Escrows.FirstOrDefault(e => e.EscrowId == escrowId)
            ?? throw new ArgumentException($"未找到提存记录：{escrowId}", nameof(escrowId));

        if (escrow.Status == EscrowStatus.Released)
            throw new InvalidOperationException($"提存 {escrowId} 已解除并发放，不能重复操作。");

        var payeeId = payeeCreditorId ?? escrow.TargetCreditorId
            ?? throw new InvalidOperationException(
                $"提存 {escrowId} 为按总额比例分摊的提存，未指定来源债权人，解除时必须显式指定收款人。");

        var payeeLine = plan.Lines.FirstOrDefault(l => l.CreditorId == payeeId)
            ?? throw new ArgumentException($"收款人 {payeeId} 不在分配方案债权人清单中。", nameof(payeeCreditorId));

        escrow.Status = EscrowStatus.Released;
        var releaseSuffix = Guid.NewGuid().ToString("N")[..6];
        plan.Payments.Add(new PaymentInstruction
        {
            PaymentId = $"PAY-RELEASE-{escrow.EscrowId}-{releaseSuffix}",
            Kind = PaymentKind.EscrowRelease,
            PayeeId = payeeLine.CreditorId,
            PayeeName = payeeLine.CreditorName,
            Amount = escrow.Amount,
            EscrowId = escrow.EscrowId,
            Reference = note ?? "分配方案异议程序终结，提存款解除发放"
        });

        return plan;
    }

    /// <summary>获取本服务实现的规则与法源目录（供前端/文书展示）。</summary>
    public IReadOnlyList<LegalRule> GetLegalRules() => LegalRuleCatalog.Rules;

    /// <summary>深拷贝案件（列表为新集合，元素为不可变/初始化模型，可安全共享引用）。</summary>
    private static DistributionCase CloneCase(DistributionCase source, IReadOnlyList<Objection>? objectionsOverride = null)
    {
        return new DistributionCase
        {
            CaseId = source.CaseId,
            DebtorName = source.DebtorName,
            DebtorKind = source.DebtorKind,
            EnterprisePath = source.EnterprisePath,
            GrossProceeds = source.GrossProceeds,
            CourtName = source.CourtName,
            AsOf = source.AsOf,
            Costs = source.Costs.ToList(),
            Creditors = source.Creditors.ToList(),
            Objections = (objectionsOverride ?? source.Objections).ToList()
        };
    }
}
