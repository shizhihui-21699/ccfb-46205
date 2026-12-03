using ExecutionDistribution.Core.Domain;

namespace ExecutionDistribution.Tests;

/// <summary>测试用案件构造助手，数字单位均为元。</summary>
internal static class TestData
{
    public static DateTimeOffset D(int year, int month = 1, int day = 1) =>
        new DateTimeOffset(year, month, day, 0, 0, 0, TimeSpan.Zero);

    public static CreditorClaim Ordinary(string id, string name, decimal amount,
        int? sealOrder = null, DateTimeOffset? sealTime = null, bool firstSeal = false,
        BonusReason? bonusReason = null) => new()
    {
        CreditorId = id,
        CreditorName = name,
        Kind = ClaimKind.Ordinary,
        ClaimAmount = amount,
        Seizure = sealOrder is not null || sealTime is not null || firstSeal
            ? new SeizureInfo { SeizureOrder = sealOrder, SeizureTime = sealTime, IsFirstSeal = firstSeal }
            : null,
        BonusReason = bonusReason
    };

    public static CreditorClaim Mortgage(string id, string name, decimal claim,
        DateTimeOffset? regTime = null, int? rank = null, bool registered = true, decimal? priority = null) => new()
    {
        CreditorId = id,
        CreditorName = name,
        Kind = ClaimKind.Mortgage,
        ClaimAmount = claim,
        PriorityAmount = priority,
        Mortgage = new MortgageInfo
        {
            IsRegistered = registered,
            RegistrationTime = regTime,
            RegistrationRank = rank
        }
    };

    public static CreditorClaim Labor(string id, string name, decimal amount) => new()
    {
        CreditorId = id,
        CreditorName = name,
        Kind = ClaimKind.LaborRemuneration,
        ClaimAmount = amount
    };

    public static CreditorClaim Tax(string id, string name, decimal amount, ClaimKind kind = ClaimKind.Tax) => new()
    {
        CreditorId = id,
        CreditorName = name,
        Kind = kind,
        ClaimAmount = amount
    };

    public static DistributionCost Cost(string id, decimal amount, CostCategory category = CostCategory.AppraisalFee,
        string? advancedBy = null) => new()
    {
        CostId = id,
        Category = category,
        Amount = amount,
        Description = $"{category} {id}",
        AdvancedByCreditorId = advancedBy
    };

    public static DistributionCase Case(string id = "C1", DebtorKind kind = DebtorKind.NaturalPerson,
        decimal gross = 1_000_000m, EnterpriseDistributionPath path = EnterpriseDistributionPath.NotApplicable,
        List<DistributionCost>? costs = null, List<CreditorClaim>? creditors = null,
        List<Objection>? objections = null) => new()
    {
        CaseId = id,
        DebtorName = "测试被执行人",
        DebtorKind = kind,
        EnterprisePath = path,
        GrossProceeds = gross,
        CourtName = "测试人民法院执行局",
        Costs = costs ?? [],
        Creditors = creditors ?? [],
        Objections = objections ?? []
    };

    public static Objection Objection(string id, string objector, string? target, decimal amount,
        EscrowCarvingMode? mode = null, string? reason = null) => new()
    {
        ObjectionId = id,
        ObjectorCreditorId = objector,
        TargetCreditorId = target,
        DisputedAmount = amount,
        CarvingMode = mode,
        Reason = reason ?? "对分配方案中债权数额/顺位提出异议"
    };

    /// <summary>题述主场景：个人被执行人，拍卖款 56 万，费用 6 万，
    /// 首封普通债权人 F 债权 10 万，A 30 万，B 60 万；普通池 50 万。</summary>
    public static DistributionCase BonusScenarioCase(List<Objection>? objections = null) => Case(
        id: "BONUS-01",
        kind: DebtorKind.NaturalPerson,
        gross: 560_000m,
        costs: [Cost("COST-APP", 40_000m, CostCategory.AppraisalFee),
                Cost("COST-AUC", 20_000m, CostCategory.AuctionAuxiliaryFee)],
        creditors:
        [
            Ordinary("F", "首封债权人甲（某银行？不，普通供货商）", 100_000m, sealOrder: 1, sealTime: D(2024, 1, 10), firstSeal: true),
            Ordinary("A", "普通债权人乙", 300_000m, sealOrder: 2, sealTime: D(2024, 2, 1)),
            Ordinary("B", "普通债权人丙", 600_000m, sealOrder: 3, sealTime: D(2024, 2, 15))
        ],
        objections: objections);
}
