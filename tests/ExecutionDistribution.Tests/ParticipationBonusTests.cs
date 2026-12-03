using ExecutionDistribution.Core.Domain;
using ExecutionDistribution.Core.Engine;
using Xunit;
using static ExecutionDistribution.Tests.TestData;

namespace ExecutionDistribution.Tests;

public class ParticipationBonusTests
{
    private readonly DistributionEngine _engine = new();

    [Fact]
    public void NaturalPerson_OrdinaryClaims_ProRata_WithoutBonus()
    {
        var plan = _engine.Calculate(TestData.BonusScenarioCase(),
            new DistributionOptions { EnableFirstSeizureBonus = false });

        var byId = plan.Lines.ToDictionary(l => l.CreditorId);
        Assert.Equal(50_000m, byId["F"].AllocatedAmount);
        Assert.Equal(150_000m, byId["A"].AllocatedAmount);
        Assert.Equal(300_000m, byId["B"].AllocatedAmount);
        Assert.Equal(0m, byId["F"].BonusAmount);
        Assert.True(plan.Reconciliation!.IsBalanced);
        Assert.Equal(560_000m, plan.Reconciliation.GrossProceeds);
        Assert.Equal(60_000m, plan.Reconciliation.TotalCostsPaid);
        Assert.Equal(500_000m, plan.Reconciliation.TotalAllocated);
    }

    [Fact]
    public void FirstSealCreditor_GetsTwentyPercentBonus_AsCap_AndOthersShareRemainder()
    {
        var plan = _engine.Calculate(TestData.BonusScenarioCase()); // 默认 rate=20%

        var byId = plan.Lines.ToDictionary(l => l.CreditorId);
        var f = byId["F"];
        var a = byId["A"];
        var b = byId["B"];

        // 纯比例基准：F=50,000；20% 上限奖金=10,000 → F=60,000
        Assert.Equal(50_000m, f.BaseProRataAmount);
        Assert.Equal(10_000m, f.BonusAmount);
        Assert.Equal(60_000m, f.AllocatedAmount);
        Assert.True(f.BonusRecipient);

        // 剩余 440,000 在 A(30万):B(60万) 间按比例，1分尾差归 A
        Assert.Equal(146_666.67m, a.AllocatedAmount);
        Assert.Equal(293_333.33m, b.AllocatedAmount);
        Assert.Equal(0m, a.BonusAmount);
        Assert.False(a.BonusRecipient);

        Assert.Equal(500_000m, plan.Lines.Sum(l => l.AllocatedAmount));
        Assert.True(plan.Reconciliation!.IsBalanced);
        Assert.DoesNotContain(plan.Issues, i => i.Severity == IssueSeverity.Error);
        Assert.Contains(plan.LegalTrace, t => t.Citation.Contains("第508条") && t.Citation.Contains("第10条"));
    }

    [Fact]
    public void AbsoluteBonusCap_Binds_WhenLowerThanRateCap()
    {
        var plan = _engine.Calculate(TestData.BonusScenarioCase(),
            new DistributionOptions { FirstSeizureBonusMaxAmount = 5_000m });

        var byId = plan.Lines.ToDictionary(l => l.CreditorId);
        Assert.Equal(5_000m, byId["F"].BonusAmount);
        Assert.Equal(55_000m, byId["F"].AllocatedAmount);
        // 剩余 445,000 按 300:600：尾差1分归 B（余数 .667 大于 A 的 .333）
        Assert.Equal(148_333.33m, byId["A"].AllocatedAmount);
        Assert.Equal(296_666.67m, byId["B"].AllocatedAmount);
        Assert.True(plan.Reconciliation!.IsBalanced);
    }

    [Fact]
    public void BonusRateAboveTwentyPercent_IsClamped_WithWarning()
    {
        var plan = _engine.Calculate(TestData.BonusScenarioCase(),
            new DistributionOptions { FirstSeizureBonusRate = 0.50m });

        var f = plan.Lines.Single(l => l.CreditorId == "F");
        Assert.Equal(10_000m, f.BonusAmount); // 被压回 20%
        Assert.Equal(60_000m, f.AllocatedAmount);
        Assert.Contains(plan.Issues, i => i.Code == "BONUS_RATE_CLAMPED" && i.Severity == IssueSeverity.Warning);
    }

    [Fact]
    public void DominantFirstSealClaim_BonusConstrainedByPool_FullPoolToFirstSeal()
    {
        // 普通债权合计 100 万，普通池 80 万：F 债权 95 万且首封
        var case_ = TestData.Case(
            id: "DOMINANT",
            kind: DebtorKind.NaturalPerson,
            gross: 860_000m,
            costs: [TestData.Cost("C", 60_000m)],
            creditors:
            [
                Ordinary("F", "首封大额债权人", 950_000m, sealOrder: 1, sealTime: TestData.D(2024, 1, 1), firstSeal: true),
                Ordinary("A", "小额债权人A", 25_000m),
                Ordinary("B", "小额债权人B", 25_000m)
            ]);

        var plan = _engine.Calculate(case_);
        var byId = plan.Lines.ToDictionary(l => l.CreditorId);
        Assert.Equal(800_000m, byId["F"].AllocatedAmount); // 池上限
        Assert.Equal(0m, byId["A"].AllocatedAmount);
        Assert.Equal(0m, byId["B"].AllocatedAmount);
        Assert.Contains(plan.Issues, i => i.Code == "BONUS_POOL_CONSTRAINED");
        Assert.True(plan.Reconciliation!.IsBalanced);
    }

    [Fact]
    public void ExplicitContributionReason_PropertyClue_IsEligible_WhenOptionEnabled()
    {
        var case_ = TestData.Case(
            gross: 300_000m,
            costs: [TestData.Cost("C", 100_000m)],
            creditors:
            [
                Ordinary("CLUE", "提供财产线索的债权人", 100_000m, bonusReason: BonusReason.PropertyClueProvided),
                Ordinary("O2", "其他债权人", 200_000m)
            ]);

        var plan = _engine.Calculate(case_);
        var byId = plan.Lines.ToDictionary(l => l.CreditorId);
        // 普通池 20 万；基准 CLUE=66,666.67（最大余数：20万*100/300=66666.666→66666.67），
        // 奖金 cap=13,333.33 → CLUE 目标 80,000.00；余 120,000 全部给 O2
        Assert.True(byId["CLUE"].BonusRecipient);
        Assert.Equal(13_333.33m, byId["CLUE"].BonusAmount);
        Assert.Equal(80_000.00m, byId["CLUE"].AllocatedAmount);
        Assert.Equal(120_000m, byId["O2"].AllocatedAmount);
        Assert.True(plan.Reconciliation!.IsBalanced);
    }

    [Fact]
    public void ContributionBonus_CanBeDisabled_ToOnlyFirstSeal()
    {
        // 仅线索贡献、无首封信息；关闭“所有贡献者”后不享受多分，纯比例
        var case_ = TestData.Case(
            gross: 300_000m,
            costs: [TestData.Cost("C", 100_000m)],
            creditors:
            [
                Ordinary("CLUE", "线索贡献债权人", 100_000m, bonusReason: BonusReason.PropertyClueProvided),
                Ordinary("O2", "其他债权人", 200_000m)
            ]);

        var plan = _engine.Calculate(case_, new DistributionOptions { ApplyBonusToAllContributors = false });
        var byId = plan.Lines.ToDictionary(l => l.CreditorId);
        Assert.Equal(0m, byId["CLUE"].BonusAmount);
        Assert.Equal(66_666.67m, byId["CLUE"].AllocatedAmount);
        Assert.Equal(133_333.33m, byId["O2"].AllocatedAmount);
        Assert.True(plan.Reconciliation!.IsBalanced);
    }

    [Fact]
    public void AutoDetectsEarliestSeal_WhenNoExplicitFirstSealFlag()
    {
        var case_ = TestData.Case(
            gross: 200_000m,
            costs: [TestData.Cost("C", 50_000m)],
            creditors:
            [
                Ordinary("LATE", "后查封", 100_000m, sealOrder: 3),
                Ordinary("FIRST", "最早查封", 100_000m, sealOrder: 1),
                Ordinary("MID", "中间查封", 100_000m, sealOrder: 2)
            ]);

        var plan = _engine.Calculate(case_);
        var first = plan.Lines.Single(l => l.CreditorId == "FIRST");
        Assert.True(first.BonusRecipient);
        // 普通池 15 万，三笔债权各 10 万 → 基准各 5 万；FIRST 奖金 1 万 → 6 万；余 9 万由 LATE/MID 按 1:1 → 各 4.5 万
        Assert.Equal(50_000m, first.BaseProRataAmount);
        Assert.Equal(10_000m, first.BonusAmount);
        Assert.Equal(60_000m, first.AllocatedAmount);
        Assert.Equal(45_000m, plan.Lines.Single(l => l.CreditorId == "LATE").AllocatedAmount);
        Assert.Equal(45_000m, plan.Lines.Single(l => l.CreditorId == "MID").AllocatedAmount);
        Assert.Equal(150_000m, plan.Lines.Sum(l => l.AllocatedAmount));
        Assert.True(plan.Reconciliation!.IsBalanced);
    }
}
