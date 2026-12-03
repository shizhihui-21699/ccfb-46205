namespace ExecutionDistribution.Core.Domain;

/// <summary>
/// 被执行人主体类型。
/// 规则分叉的法定依据：《最高人民法院关于适用〈中华人民共和国民事诉讼法〉的解释》
/// （法释〔2022〕11号修正，下称《民诉法解释》）第506条（参与分配仅适用于公民或者其他组织）、
/// 第511—514条（企业法人执转破与按查封顺序清偿）。
/// </summary>
public enum DebtorKind
{
    /// <summary>公民（自然人）——适用参与分配制度，普通债权原则上按比例受偿（《民诉法解释》第506、508条）。</summary>
    NaturalPerson = 0,

    /// <summary>其他组织（非法人组织）——与公民同样适用参与分配。</summary>
    OtherOrganization = 1,

    /// <summary>企业法人——不适用参与分配；走“执转破”或按查封先后顺序清偿（《民诉法解释》第511—514条）。</summary>
    Enterprise = 2
}

/// <summary>
/// 企业法人被执行人的分配路径。公民/其他组织固定走参与分配路径（<see cref="NotApplicable"/>）。
/// </summary>
public enum EnterpriseDistributionPath
{
    /// <summary>非企业被执行人，路径不适用。</summary>
    NotApplicable = 0,

    /// <summary>
    /// 当事人不同意移送破产，或破产法院不受理破产案件：
    /// 变价款扣除执行费用、清偿优先受偿债权后，普通债权按财产保全和执行中
    /// 查封、扣押、冻结财产的先后顺序清偿（《民诉法解释》第514条）。
    /// </summary>
    ExecutionSeizureOrder = 1,

    /// <summary>
    /// 破产法院已裁定受理破产（或宣告破产）：依《企业破产法》第109条（别除权）、
    /// 第113条（破产财产清偿顺序）分配，普通破产债权同一顺序按比例。
    /// </summary>
    Bankruptcy = 2
}

/// <summary>债权性质（决定分配阶段与顺位）。</summary>
public enum ClaimKind
{
    /// <summary>普通金钱债权——最后顺位；参与分配中按比例，企业非破产路径中按查封先后。</summary>
    Ordinary = 0,

    /// <summary>抵押债权——按抵押权登记时间先后确定顺位，同一顺位按比例（《民法典》第414条）。</summary>
    Mortgage = 1,

    /// <summary>
    /// 建设工程价款优先受偿权——优先于抵押权和其他债权
    /// （《民法典》第807条；《最高人民法院关于审理建设工程施工合同纠纷案件适用法律问题的解释（一）》第36条）。
    /// </summary>
    ConstructionPriority = 2,

    /// <summary>
    /// 劳动报酬/职工债权：拖欠工资、医疗和伤残补助、抚恤费用、应入个人账户的
    /// 基本养老/医疗保险费用、法定补偿金。破产路径中为《企业破产法》第113条第1款第1项；
    /// 参与分配路径中作为“应当优先受偿的债权”予以保护（《民诉法解释》第508条；
    /// 江苏高院《关于正确理解和适用参与分配制度的指导意见》第2、6条）。
    /// </summary>
    LaborRemuneration = 3,

    /// <summary>除职工个人账户以外的社会保险费用（《企业破产法》第113条第1款第2项）。</summary>
    SocialInsurance = 4,

    /// <summary>税款（《企业破产法》第113条第1款第2项；税收优先权另见《税收征收管理法》第45条）。</summary>
    Tax = 5,

    /// <summary>其他法定优先权（如船舶优先权、民用航空器优先权等），依法定顺序受偿。</summary>
    StatutoryPriority = 6
}

/// <summary>首封/查控贡献加分事由（江苏高院参与分配指导意见第10条列举的三类情形）。</summary>
public enum BonusReason
{
    /// <summary>无加分事由。</summary>
    None = 0,

    /// <summary>分配财产系其首先申请查封、扣押、冻结所得（最先查封的普通债权人）。</summary>
    FirstSeizure = 1,

    /// <summary>分配财产系根据其提供的财产线索查控所得。</summary>
    PropertyClueProvided = 2,

    /// <summary>分配财产系其通过撤销权诉讼、执行异议之诉、司法审计、悬赏执行等方式查控所得。</summary>
    LitigationContribution = 3
}

/// <summary>执行/处置费用类别（范围参照江苏高院参与分配指导意见第9条）。</summary>
public enum CostCategory
{
    /// <summary>首查封案件保全费。</summary>
    PreservationFee = 0,

    /// <summary>主持分配案件申请执行费（费率见《诉讼费用交纳办法》第14条，可用 ExecutionFeeCalculator 计算）。</summary>
    ExecutionApplicationFee = 1,

    /// <summary>评估费。</summary>
    AppraisalFee = 2,

    /// <summary>审计费。</summary>
    AuditFee = 3,

    /// <summary>鉴定费。</summary>
    ForensicIdentificationFee = 4,

    /// <summary>拍卖辅助费/拍卖佣金等拍卖变现费用。</summary>
    AuctionAuxiliaryFee = 5,

    /// <summary>公告费。</summary>
    AnnouncementFee = 6,

    /// <summary>保管费。</summary>
    StorageFee = 7,

    /// <summary>悬赏费。</summary>
    RewardFee = 8,

    /// <summary>国有划拨土地使用权依法应缴纳的土地使用权出让金。</summary>
    LandGrantFee = 9,

    /// <summary>办理物权变更登记时依法应由被执行人负担的税费（已明确由买受人负担的除外）。</summary>
    RegistrationTransferTax = 10,

    /// <summary>相关债权人为处置待分配财产垫付的必要费用。</summary>
    CreditorAdvanceCost = 11,

    /// <summary>其他依法应当扣除的必要费用。</summary>
    OtherNecessaryCost = 12
}

/// <summary>提存款项的切割方式。</summary>
public enum EscrowCarvingMode
{
    /// <summary>从被异议债权人（<see cref="Objection.TargetCreditorId"/>）的方案分配额中提存，
    /// 对应《民诉法解释》第510条“与争议债权数额相应的款项”。</summary>
    FromTargetLine = 0,

    /// <summary>从异议人自己的方案分配额中预留（程序性异议/异议人自身份额争议，
    /// 参照江苏高院指导意见第22条“应当为提出异议的债权人预留其相应款项”）。</summary>
    FromObjectorLine = 1,

    /// <summary>对方案总额/计算的异议：按各债权人方案分配额比例分摊提存，其余仍按方案照分。</summary>
    ProRataAcrossLines = 2
}

/// <summary>提存状态。</summary>
public enum EscrowStatus
{
    /// <summary>已提存、待异议程序/异议之诉结果。</summary>
    Held = 0,

    /// <summary>异议程序终结或裁判生效后已解除提存并发放。</summary>
    Released = 1
}

/// <summary>发放指令类型。</summary>
public enum PaymentKind
{
    /// <summary>执行/处置费用支付。</summary>
    Cost = 0,

    /// <summary>分配方案项下的当期分配款（无争议部分照分）。</summary>
    Distribution = 1,

    /// <summary>提存解除后的发放。</summary>
    EscrowRelease = 2
}

/// <summary>方案问题严重程度。</summary>
public enum IssueSeverity
{
    /// <summary>提示（如规则口径选择、数据补充建议）。</summary>
    Info = 0,

    /// <summary>警告（如提存额超过对应分配额、加分比例被法定上限压缩）。</summary>
    Warning = 1,

    /// <summary>错误（如价款不足以扣除费用、勾稽关系无法成立）。</summary>
    Error = 2
}
