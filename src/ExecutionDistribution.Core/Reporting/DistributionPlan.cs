using ExecutionDistribution.Core.Domain;

namespace ExecutionDistribution.Core.Reporting;

/// <summary>一项费用的扣除结果。</summary>
public sealed class CostPayment
{
    /// <summary>费用ID。</summary>
    public required string CostId { get; init; }

    /// <summary>费用类别。</summary>
    public required CostCategory Category { get; init; }

    /// <summary>费用说明。</summary>
    public required string Description { get; init; }

    /// <summary>核定费用金额（元）。</summary>
    public required decimal AssessedAmount { get; init; }

    /// <summary>实际从拍卖/执行价款中扣除的金额（元）。</summary>
    public required decimal PaidAmount { get; init; }

    /// <summary>垫付债权人ID（费用直接支付给垫付人时）。</summary>
    public string? AdvancedByCreditorId { get; init; }
}

/// <summary>
/// 分配方案中的一个债权人分配行。同时承载“方案应分配”与“当期实际发放/提存”三个口径，
/// 满足《民诉法解释》第509条分配方案载明“分配顺序、各债权人的分配比例及数额”的要求。
/// </summary>
public sealed class AllocationLine
{
    /// <summary>债权人ID。</summary>
    public required string CreditorId { get; init; }

    /// <summary>债权人名称。</summary>
    public required string CreditorName { get; init; }

    /// <summary>债权性质。</summary>
    public required ClaimKind Kind { get; init; }

    /// <summary>所属分配阶段（如“抵押权（登记第1顺位）”“普通债权（按比例＋首封照顾）”）。</summary>
    public required string Stage { get; init; }

    /// <summary>执行依据认定的债权总额。</summary>
    public decimal ClaimAmount { get; init; }

    /// <summary>纳入本阶段分配的债权额（优先债权为优先范围）。</summary>
    public decimal EligibleAmount { get; init; }

    /// <summary>顺位序号：抵押登记顺位或查封先后顺位（从1开始）。</summary>
    public int? Rank { get; init; }

    /// <summary>本阶段内的受偿比例（0—1；足额受偿为1）。</summary>
    public decimal? Ratio { get; init; }

    /// <summary>普通债权纯粹按比例计算的应得款（首封多分的计算基准）。</summary>
    public decimal BaseProRataAmount { get; init; }

    /// <summary>首封/贡献多分金额（含被上限压缩后的实际值）。</summary>
    public decimal BonusAmount { get; init; }

    /// <summary>方案确定的应分配金额（元）。</summary>
    public decimal AllocatedAmount { get; set; }

    /// <summary>其中因异议被提存的金额（元）。</summary>
    public decimal EscrowedAmount { get; set; }

    /// <summary>本次即可发放的金额 = <see cref="AllocatedAmount"/> − <see cref="EscrowedAmount"/>。</summary>
    public decimal PaidNowAmount { get; set; }

    /// <summary>分配后未获清偿的债权余额（被执行人应继续清偿，《民诉法解释》第508条第2款）。</summary>
    public decimal UnpaidAmount { get; set; }

    /// <summary>是否为首封/贡献多分受偿人。</summary>
    public bool BonusRecipient { get; init; }

    /// <summary>计算依据的文字说明（可直接载入分配方案）。</summary>
    public string Basis { get; init; } = string.Empty;
}

/// <summary>一笔提存（与一项异议对应）。</summary>
public sealed class EscrowLine
{
    /// <summary>提存记录ID。</summary>
    public required string EscrowId { get; init; }

    /// <summary>对应异议ID。</summary>
    public required string ObjectionId { get; init; }

    /// <summary>异议人ID。</summary>
    public required string ObjectorCreditorId { get; init; }

    /// <summary>被异议/争议债权对应的债权人ID（总额分摊提存时为空）。</summary>
    public string? TargetCreditorId { get; init; }

    /// <summary>被异议债权人名称。</summary>
    public string? TargetCreditorName { get; init; }

    /// <summary>提存金额（元）。</summary>
    public required decimal Amount { get; init; }

    /// <summary>切割方式。</summary>
    public required EscrowCarvingMode CarvingMode { get; init; }

    /// <summary>提存状态。</summary>
    public EscrowStatus Status { get; set; } = EscrowStatus.Held;

    /// <summary>异议理由。</summary>
    public string? Reason { get; init; }

    /// <summary>提存机构/账户。</summary>
    public required string EscrowAgency { get; init; }
}

/// <summary>一笔付款指令（费用支付、当期分配、提存解除发放）。</summary>
public sealed class PaymentInstruction
{
    /// <summary>付款指令ID。</summary>
    public required string PaymentId { get; init; }

    /// <summary>款项类型。</summary>
    public required PaymentKind Kind { get; init; }

    /// <summary>收款人ID（债权人ID或费用项ID）。</summary>
    public required string PayeeId { get; init; }

    /// <summary>收款人名称。</summary>
    public required string PayeeName { get; init; }

    /// <summary>付款金额（元）。</summary>
    public required decimal Amount { get; init; }

    /// <summary>备注/用途。</summary>
    public string? Reference { get; init; }

    /// <summary>关联提存ID（提存解除发放时）。</summary>
    public string? EscrowId { get; init; }
}

/// <summary>分配结果的金额勾稽校验。</summary>
public sealed class Reconciliation
{
    /// <summary>拍卖/执行到账总额。</summary>
    public required decimal GrossProceeds { get; init; }

    /// <summary>核定费用合计。</summary>
    public required decimal TotalCostsAssessed { get; init; }

    /// <summary>实际扣除/支付的费用合计。</summary>
    public required decimal TotalCostsPaid { get; init; }

    /// <summary>价款不足时未获扣除的费用余额（备忘）。</summary>
    public required decimal UnpaidCosts { get; init; }

    /// <summary>扣除费用后可供分配债权的净额。</summary>
    public required decimal NetDistributable { get; init; }

    /// <summary>分配给各债权人的方案金额合计。</summary>
    public required decimal TotalAllocated { get; init; }

    /// <summary>当期实际发放给债权人的金额合计（不含费用）。</summary>
    public required decimal TotalPaidNow { get; init; }

    /// <summary>提存金额合计。</summary>
    public required decimal TotalEscrowed { get; init; }

    /// <summary>全部债权足额受偿后的剩余价款（退还被执行人）。</summary>
    public required decimal SurplusToDebtor { get; init; }

    /// <summary>勾稽是否全部成立（精确到分）。</summary>
    public bool IsBalanced { get; init; }

    /// <summary>各项校验的文字结果。</summary>
    public List<string> Checks { get; init; } = [];
}

/// <summary>一条法律依据追溯（方案/文书可直接引用）。</summary>
public sealed class LegalTraceEntry
{
    /// <summary>分配步骤。</summary>
    public required string Step { get; init; }

    /// <summary>规则内容。</summary>
    public required string Rule { get; init; }

    /// <summary>条文出处。</summary>
    public required string Citation { get; init; }

    /// <summary>本案适用情况（含具体数字/顺位）。</summary>
    public required string Applied { get; init; }
}

/// <summary>
/// 分配方案计算结果。这是服务的核心输出，既可序列化为 JSON 供执行局系统对接，
/// 也可由 API/工作流继续驱动异议提存与提存解除。
/// </summary>
public sealed class DistributionPlan
{
    /// <summary>方案ID（每次计算生成）。</summary>
    public required string PlanId { get; init; }

    /// <summary>案件ID。</summary>
    public required string CaseId { get; init; }

    /// <summary>主持分配法院。</summary>
    public string? CourtName { get; init; }

    /// <summary>被执行人名称。</summary>
    public required string DebtorName { get; init; }

    /// <summary>被执行人类型。</summary>
    public required DebtorKind DebtorKind { get; init; }

    /// <summary>企业路径。</summary>
    public required EnterpriseDistributionPath EnterprisePath { get; init; }

    /// <summary>本方案适用的分配制度名称。</summary>
    public required string SchemeName { get; init; }

    /// <summary>计算所用策略参数快照。</summary>
    public required DistributionOptions Options { get; init; }

    /// <summary>方案生成时间（UTC）。</summary>
    public DateTimeOffset GeneratedAt { get; init; }

    /// <summary>价款总额。</summary>
    public required decimal GrossProceeds { get; init; }

    /// <summary>费用合计（核定）。</summary>
    public required decimal TotalCosts { get; init; }

    /// <summary>扣费后可分配净额。</summary>
    public required decimal NetDistributable { get; init; }

    /// <summary>退还被执行人的剩余价款。</summary>
    public decimal SurplusToDebtor { get; set; }

    /// <summary>费用扣除明细。</summary>
    public List<CostPayment> CostPayments { get; init; } = [];

    /// <summary>各债权人分配行（按分配阶段/顺位排序）。</summary>
    public List<AllocationLine> Lines { get; init; } = [];

    /// <summary>异议提存明细。</summary>
    public List<EscrowLine> Escrows { get; init; } = [];

    /// <summary>付款指令（费用 + 无争议部分当期分配）。</summary>
    public List<PaymentInstruction> Payments { get; init; } = [];

    /// <summary>金额勾稽校验。</summary>
    public Reconciliation? Reconciliation { get; init; }

    /// <summary>计算过程中的问题/提示。</summary>
    public List<PlanIssue> Issues { get; init; } = [];

    /// <summary>法律依据追溯。</summary>
    public List<LegalTraceEntry> LegalTrace { get; init; } = [];
}
