using ExecutionDistribution.Core;
using ExecutionDistribution.Core.Domain;
using ExecutionDistribution.Core.Engine;
using ExecutionDistribution.Core.Workflow;
using Xunit;
using static ExecutionDistribution.Tests.TestData;

namespace ExecutionDistribution.Tests;

public class ValidationReconciliationJsonTests
{
    private readonly DistributionEngine _engine = new();

    [Fact]
    public void NegativeProceeds_ThrowsValidationException()
    {
        var case_ = TestData.Case(gross: -1m);
        Assert.Throws<DistributionValidationException>(() => _engine.Calculate(case_));
    }

    [Fact]
    public void DuplicateCreditorId_ThrowsValidationException()
    {
        var case_ = TestData.Case(creditors:
        [
            Ordinary("DUP", "甲", 100m),
            Ordinary("DUP", "乙", 200m)
        ]);
        var ex = Assert.Throws<DistributionValidationException>(() => _engine.Calculate(case_));
        Assert.Contains(ex.Issues, i => i.Code == "DUP_CREDITOR_ID");
    }

    [Fact]
    public void ObjectionUnknownTarget_ThrowsValidationException()
    {
        var case_ = TestData.Case(creditors: [Ordinary("O1", "甲", 100m)],
            objections: [TestData.Objection("X1", "O1", "GHOST", 10m)]);
        Assert.Throws<DistributionValidationException>(() => _engine.Calculate(case_));
    }

    [Fact]
    public void InvalidBonusRate_AboveOne_Throws()
    {
        var case_ = TestData.BonusScenarioCase();
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            _engine.Calculate(case_, new DistributionOptions { FirstSeizureBonusRate = 1.5m }));
    }

    [Theory]
    [MemberData(nameof(ReconciliationMatrix))]
    public void Reconciliation_Holds_AcrossAllRuleCombinations(DistributionCase case_, DistributionOptions? options)
    {
        var plan = _engine.Calculate(case_, options);
        Assert.True(plan.Reconciliation!.IsBalanced,
            "勾稽失败：\n" + string.Join("\n", plan.Reconciliation.Checks) +
            "\nIssues: " + string.Join("; ", plan.Issues));

        // 恒等式逐行复核
        var r = plan.Reconciliation;
        Assert.Equal(r.GrossProceeds, r.TotalCostsPaid + r.TotalAllocated + r.SurplusToDebtor);
        Assert.Equal(r.TotalAllocated, r.TotalPaidNow + r.TotalEscrowed);
        Assert.Equal(plan.Escrows.Sum(e => e.Amount), plan.Lines.Sum(l => l.EscrowedAmount));
        foreach (var line in plan.Lines)
            Assert.Equal(line.AllocatedAmount, line.PaidNowAmount + line.EscrowedAmount);
    }

    public static IEnumerable<object?[]> ReconciliationMatrix()
    {
        // 1. 个人纯比例
        yield return new object?[]
        {
            TestData.Case(gross: 300_000m, costs: [TestData.Cost("C", 30_000m)],
                creditors:
                [
                    Ordinary("O1", "甲", 100_000m), Ordinary("O2", "乙", 200_000m),
                    Ordinary("O3", "丙", 300_000m)
                ]),
            new DistributionOptions { EnableFirstSeizureBonus = false }
        };

        // 2. 个人 + 首封加分 + 异议提存
        yield return new object?[] { TestData.BonusScenarioCase([TestData.Objection("J1", "A", "F", 10_000m)]), null };

        // 3. 个人 + 劳动/抵押混合
        yield return new object?[]
        {
            TestData.Case(gross: 800_000m, costs: [TestData.Cost("C", 80_000m)],
                creditors:
                [
                    TestData.Mortgage("M", "银行", 500_000m, regTime: TestData.D(2020, 1, 1)),
                    TestData.Labor("L", "职工", 120_000m),
                    Ordinary("O1", "普通甲", 400_000m),
                    Ordinary("O2", "普通乙", 400_000m)
                ]),
            null
        };

        // 4. 企业查封顺序
        yield return new object?[]
        {
            TestData.Case(kind: DebtorKind.Enterprise, path: EnterpriseDistributionPath.ExecutionSeizureOrder,
                gross: 500_000m, costs: [TestData.Cost("C", 50_000m)],
                creditors:
                [
                    Ordinary("E1", "首封", 200_000m, sealOrder: 1),
                    Ordinary("E2", "二封", 300_000m, sealOrder: 2),
                    TestData.Labor("EL", "企业职工工资", 100_000m)
                ]),
            null
        };

        // 5. 企业破产全瀑布 + 异议
        yield return new object?[]
        {
            TestData.Case(kind: DebtorKind.Enterprise, path: EnterpriseDistributionPath.Bankruptcy,
                gross: 3_000_000m, costs: [TestData.Cost("C", 200_000m)],
                creditors:
                [
                    TestData.Mortgage("M", "抵押", 1_000_000m, regTime: TestData.D(2019, 1, 1)),
                    TestData.Labor("L", "职工", 500_000m),
                    TestData.Tax("T", "税款", 300_000m),
                    Ordinary("O1", "普通1", 800_000m),
                    Ordinary("O2", "普通2", 1_200_000m)
                ],
                objections: [TestData.Objection("BJ", "O1", "O2", 100_000m)]),
            null
        };

        // 6. 全部足额受偿 + 剩余退还
        yield return new object?[]
        {
            TestData.Case(gross: 1_000_000m, costs: [TestData.Cost("C", 100_000m)],
                creditors: [Ordinary("O1", "甲", 100_000m), TestData.Labor("L", "乙", 50_000m)]),
            null
        };
    }

    [Fact]
    public void JsonRoundTrip_PreservesEnumsAndAmounts_AndEngineComputesSameResult()
    {
        var original = TestData.BonusScenarioCase();
        var json = DistributionJson.Serialize(original);

        // 枚举以字符串输出、中文不转义
        Assert.Contains("\"debtorKind\": \"naturalPerson\"", json);
        Assert.Contains("首封债权人甲", json);

        var restored = DistributionJson.Deserialize<DistributionCase>(json);
        Assert.NotNull(restored);
        Assert.Equal(DebtorKind.NaturalPerson, restored!.DebtorKind);
        Assert.Equal(EnterpriseDistributionPath.NotApplicable, restored.EnterprisePath);
        Assert.Equal("F", restored.Creditors[0].CreditorId);
        Assert.Equal(ClaimKind.Ordinary, restored.Creditors[0].Kind);
        Assert.Equal(560_000m, restored.GrossProceeds);

        var plan = _engine.Calculate(restored);
        var f = plan.Lines.Single(l => l.CreditorId == "F");
        Assert.Equal(60_000m, f.AllocatedAmount);
        Assert.True(plan.Reconciliation!.IsBalanced);
    }

    [Fact]
    public void LegalRuleCatalog_ContainsAllImplementedRules()
    {
        var service = new DistributionService();
        var rules = service.GetLegalRules();
        var ids = rules.Select(r => r.Id).ToHashSet();
        Assert.Contains("COST_FIRST_DEDUCTION", ids);
        Assert.Contains("MORTGAGE_RANK_BY_REGISTRATION", ids);
        Assert.Contains("LABOR_PRIORITY_OVER_ORDINARY", ids);
        Assert.Contains("ORDINARY_PRO_RATA", ids);
        Assert.Contains("FIRST_SEIZURE_BONUS_CAP", ids);
        Assert.Contains("ENTERPRISE_SEIZURE_ORDER", ids);
        Assert.Contains("ENTERPRISE_BANKRUPTCY_WATERFALL", ids);
        Assert.Contains("OBJECTION_ESCROW_REST_DISTRIBUTED", ids);
        Assert.All(rules, r => Assert.Contains("第", r.Citation));
    }
}
