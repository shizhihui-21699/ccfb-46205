namespace ExecutionDistribution.Core.Domain;

/// <summary>
/// 抵押权登记信息。顺位规则依据《民法典》第414条：
/// 已登记的按登记时间先后；已登记先于未登记；未登记的按债权比例清偿。
/// </summary>
public sealed class MortgageInfo
{
    /// <summary>是否已办理抵押登记（不动产抵押自登记时设立；此处按执行依据/登记簿审查结果填写）。</summary>
    public bool IsRegistered { get; init; } = true;

    /// <summary>抵押登记时间（同一登记时间视为同一顺位）。</summary>
    public DateTimeOffset? RegistrationTime { get; init; }

    /// <summary>
    /// 法院/登记簿确认的顺位序号（1=第一顺位）。与登记时间并用时，
    /// 显式序号优先，用于同日登记或法院已明确顺位的情形。
    /// </summary>
    public int? RegistrationRank { get; init; }

    /// <summary>登记簿载明的被担保债权数额（优先受偿范围的审查参考；优先范围另依《民法典》第389条）。</summary>
    public decimal? RegisteredSecuredAmount { get; init; }
}

/// <summary>
/// 查封/扣押/冻结信息。用于：
/// 1）企业法人非破产路径下普通债权的先后顺序（《民诉法解释》第514条）；
/// 2）参与分配路径下“最先查封的普通债权人”加分认定（江苏高院指导意见第10条）。
/// </summary>
public sealed class SeizureInfo
{
    /// <summary>对本次分配财产首先采取查控措施的时间。</summary>
    public DateTimeOffset? SeizureTime { get; init; }

    /// <summary>法院确定的查封顺位/先后序号（1=首封；显式序号优先于时间）。</summary>
    public int? SeizureOrder { get; init; }

    /// <summary>是否为本次待分配财产的首封债权人。</summary>
    public bool IsFirstSeal { get; init; }

    /// <summary>采取查控措施的法院。</summary>
    public string? SeizureCourt { get; init; }

    /// <summary>查封裁定/协助执行通知书文号。</summary>
    public string? SeizureRulingNo { get; init; }
}

/// <summary>
/// 一个申请执行人（债权人）的债权及其权利外观。
/// 金额单位均为人民币元，计算时统一按分（两位小数）结算。
/// </summary>
public sealed class CreditorClaim
{
    /// <summary>债权人唯一标识（案件系统内ID）。</summary>
    public required string CreditorId { get; init; }

    /// <summary>债权人名称（自然人姓名/法人或非法人组织名称）。</summary>
    public required string CreditorName { get; init; }

    /// <summary>债权性质。</summary>
    public ClaimKind Kind { get; init; } = ClaimKind.Ordinary;

    /// <summary>
    /// 纳入分配的债权数额（以生效法律文书/分配方案审查认定为准，含本金及依法确定的利息、违约金等）。
    /// 普通债权按此数额占全部普通债权额的比例受偿（《民诉法解释》第508条）。
    /// </summary>
    public decimal ClaimAmount { get; init; }

    /// <summary>
    /// 主张优先受偿的金额（担保物权/法定优先权的优先范围）。
    /// 为空时按 <see cref="ClaimAmount"/> 认定。
    /// </summary>
    public decimal? PriorityAmount { get; init; }

    /// <summary>是否已取得执行依据（生效判决/裁定/调解书、仲裁裁决、赋予强制执行效力的公证债权文书等）。
    /// 对查封财产有优先权、担保物权的债权人可直接申请参与分配并主张优先受偿（《民诉法解释》第506条第2款）。</summary>
    public bool HasExecutionTitle { get; init; } = true;

    /// <summary>抵押信息（<see cref="ClaimKind.Mortgage"/> 时必填）。</summary>
    public MortgageInfo? Mortgage { get; init; }

    /// <summary>查封信息（普通债权人用于首封认定与企业路径顺位）。</summary>
    public SeizureInfo? Seizure { get; init; }

    /// <summary>
    /// 首封/查控贡献加分事由。为空时引擎按 <see cref="SeizureInfo.IsFirstSeal"/>
    /// 或最早查封时间自动认定首封债权人。
    /// </summary>
    public BonusReason? BonusReason { get; init; }

    /// <summary>执行依据文号。</summary>
    public string? TitleDocumentNo { get; init; }

    /// <summary>备注（如利息计算截止日、债权范围争议说明等）。</summary>
    public string? Remark { get; init; }

    /// <summary>优先受偿金额（已按分取整）。</summary>
    public decimal EligiblePriorityAmount =>
        Math.Round(PriorityAmount ?? ClaimAmount, 2, MidpointRounding.AwayFromZero);
}

/// <summary>一项执行/处置费用（先于任何债权从价款中扣除）。</summary>
public sealed class DistributionCost
{
    /// <summary>费用唯一标识。</summary>
    public required string CostId { get; init; }

    /// <summary>费用类别。</summary>
    public CostCategory Category { get; init; }

    /// <summary>核定金额（元）。</summary>
    public decimal Amount { get; init; }

    /// <summary>费用说明（如“XX房地产评估费（评估报告文号…）”）。</summary>
    public string? Description { get; init; }

    /// <summary>
    /// 垫付该费用的债权人ID。填写后该笔费用作为垫付必要费用从价款中扣除并直接支付给垫付人
    /// （江苏高院指导意见第9条第1项）。
    /// </summary>
    public string? AdvancedByCreditorId { get; init; }
}

/// <summary>
/// 对分配方案的书面异议（《民诉法解释》第509、510条）。
/// 规则落地：被异议部分（<see cref="DisputedAmount"/>）提存，其余款项按原方案照分；
/// 诉讼期间分配的，提存与争议债权数额相应的款项。
/// </summary>
public sealed class Objection
{
    /// <summary>异议唯一标识。</summary>
    public required string ObjectionId { get; init; }

    /// <summary>异议人（提出书面异议的债权人）ID。</summary>
    public required string ObjectorCreditorId { get; init; }

    /// <summary>
    /// 被异议的债权人ID（争议债权的归属人，如异议指向某抵押权/普通债权的数额或顺位）。
    /// 为空且切割方式为 <see cref="EscrowCarvingMode.FromTargetLine"/> 时，
    /// 引擎按 <see cref="EscrowCarvingMode.ProRataAcrossLines"/> 处理。
    /// </summary>
    public string? TargetCreditorId { get; init; }

    /// <summary>
    /// 与争议债权数额相应、应当提存的款项金额（元），由执行法院按争议债权数额核定。
    /// </summary>
    public decimal DisputedAmount { get; init; }

    /// <summary>提存切割方式；为空时按是否指定被异议人自动选择。</summary>
    public EscrowCarvingMode? CarvingMode { get; init; }

    /// <summary>异议理由。</summary>
    public string? Reason { get; init; }

    /// <summary>异议提出时间（记录用）。</summary>
    public DateTimeOffset? FiledAt { get; init; }
}

/// <summary>一个执行案件的款物分配输入。</summary>
public sealed class DistributionCase
{
    /// <summary>执行案件/分配方案批次ID。</summary>
    public required string CaseId { get; init; }

    /// <summary>被执行人名称。</summary>
    public required string DebtorName { get; init; }

    /// <summary>被执行人主体类型（决定适用参与分配还是企业法人特别路径）。</summary>
    public required DebtorKind DebtorKind { get; init; }

    /// <summary>企业法人分配路径；非企业主体保持 <see cref="EnterpriseDistributionPath.NotApplicable"/>。</summary>
    public EnterpriseDistributionPath EnterprisePath { get; init; } = EnterpriseDistributionPath.NotApplicable;

    /// <summary>拍卖/变卖成交价款或执行到账款项总额（元）。</summary>
    public required decimal GrossProceeds { get; init; }

    /// <summary>应先扣除的执行费用与评估拍卖等处置费用清单。</summary>
    public List<DistributionCost> Costs { get; init; } = [];

    /// <summary>全部申请参与分配/申请执行的债权人及其债权。</summary>
    public List<CreditorClaim> Creditors { get; init; } = [];

    /// <summary>已收到的分配方案异议（计算时自动生成对应提存）。</summary>
    public List<Objection> Objections { get; init; } = [];

    /// <summary>主持分配法院名称（方案抬头/输出用）。</summary>
    public string? CourtName { get; init; }

    /// <summary>方案计算基准时间（记录用；不参与任何随机/时效计算）。</summary>
    public DateTimeOffset? AsOf { get; init; }
}

/// <summary>
/// 分配策略参数（法院可按本院所在辖区的细化规则调整）。
/// 默认值固化题述规则与可查证的上限口径：首封多分上限为其按比例应分款的20%
/// （江苏高院《关于正确理解和适用参与分配制度的指导意见》第10条；该比例属地方司法政策裁量尺度，
/// 不是《民诉法解释》的强制性规定，故设计为可配置且引擎强制不超过20%）。
/// </summary>
public sealed class DistributionOptions
{
    /// <summary>金额结算小数位（人民币到分=2）。</summary>
    public int MoneyDecimals { get; init; } = 2;

    /// <summary>参与分配路径下，是否对最先查封/查控有贡献的普通债权人适当多分。</summary>
    public bool EnableFirstSeizureBonus { get; init; } = true;

    /// <summary>
    /// 多分比例（相对于该债权人按债权比例分配时应得款项）。默认0.20，
    /// 引擎硬上限 <see cref="LegalCapFirstSeizureBonusRate"/>（20%）。
    /// </summary>
    public decimal FirstSeizureBonusRate { get; init; } = 0.20m;

    /// <summary>多分绝对额上限（元）；null 表示不设绝对额上限，仅受比例上限与可分配池约束。</summary>
    public decimal? FirstSeizureBonusMaxAmount { get; init; }

    /// <summary>
    /// 是否对提供财产线索、诉讼贡献（撤销权/异议之诉/审计/悬赏等）的债权人同样适用多分；
    /// false 时仅最早查封的普通债权人享受。
    /// </summary>
    public bool ApplyBonusToAllContributors { get; init; } = true;

    /// <summary>提存机构/账户名称（输出文书用）。</summary>
    public string EscrowAgency { get; init; } = "人民法院执行款专户（提存）";

    /// <summary>首封多分比例的法定/政策参考硬上限：20%。</summary>
    public const decimal LegalCapFirstSeizureBonusRate = 0.20m;

    /// <summary>默认策略（题述规则 + 20% 上限）。</summary>
    public static DistributionOptions Default { get; } = new();

    /// <summary>创建副本（服务层在需要调整时使用）。</summary>
    public DistributionOptions Clone() => (DistributionOptions)MemberwiseClone();

    /// <summary>参数自检；明显非法的配置抛出异常，越界的比例由引擎压缩并出具提示。</summary>
    public void Validate()
    {
        if (MoneyDecimals is < 0 or > 4)
            throw new ArgumentOutOfRangeException(nameof(MoneyDecimals), "金额小数位必须在0—4之间。");
        if (FirstSeizureBonusRate < 0 || FirstSeizureBonusRate > 1)
            throw new ArgumentOutOfRangeException(nameof(FirstSeizureBonusRate), "首封多分比例必须在0—1之间。");
        if (FirstSeizureBonusMaxAmount is < 0)
            throw new ArgumentOutOfRangeException(nameof(FirstSeizureBonusMaxAmount), "多分绝对额上限不能为负。");
    }
}

/// <summary>输入数据存在结构性错误时抛出（API 层映射为 400）。</summary>
public sealed class DistributionValidationException : Exception
{
    /// <summary>校验问题清单。</summary>
    public IReadOnlyList<PlanIssue> Issues { get; }

    /// <summary>构造校验异常。</summary>
    public DistributionValidationException(IEnumerable<PlanIssue> issues)
        : base("分配案件输入校验未通过：" + string.Join("；", issues.Select(i => i.Message)))
    {
        Issues = issues.ToList();
    }
}
