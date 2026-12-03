using ExecutionDistribution.Core.Domain;
using ExecutionDistribution.Core.Engine;
using Xunit;

namespace ExecutionDistribution.Tests;

public class MortgageAndPriorityTests
{
    private readonly DistributionEngine _engine = new();

    [Fact]
    public void CostsAreDeductedBeforeAnyClaim()
    {
        var plan = _engine.Calculate(TestData.Case(
            gross: 1_000_000m,
            costs: [TestData.Cost("C1", 100_000m, CostCategory.AppraisalFee),
                    TestData.Cost("C2", 50_000m, CostCategory.AuctionAuxiliaryFee)],
            creditors: [TestData.Ordinary("O", "普通债权人", 500_000m)]));

        Assert.Equal(150_000m, plan.TotalCosts);
        Assert.Equal(850_000m, plan.NetDistributable);
        var o = plan.Lines.Single(l => l.CreditorId == "O");
        Assert.Equal(500_000m, o.AllocatedAmount);            // 债权全额
        Assert.Equal(350_000m, plan.SurplusToDebtor);         // 剩余退还
        Assert.True(plan.Reconciliation!.IsBalanced);
        Assert.Equal(2, plan.CostPayments.Count);
        Assert.Contains(plan.Payments, p => p.Kind == PaymentKind.Cost && p.Amount == 100_000m);
    }

    [Fact]
    public void Mortgages_FollowRegistrationOrder_SameRankProRata_LaterRankGetsZero()
    {
        var plan = _engine.Calculate(TestData.Case(
            gross: 1_000_000m,
            costs: [TestData.Cost("APP", 100_000m, CostCategory.AppraisalFee)],
            creditors:
            [
                TestData.Mortgage("A", "第一顺位银行", 400_000m, regTime: TestData.D(2020, 1, 1)),
                TestData.Mortgage("B", "同日登记抵押B", 300_000m, regTime: TestData.D(2021, 1, 1)),
                TestData.Mortgage("C", "同日登记抵押C", 300_000m, regTime: TestData.D(2021, 1, 1)),
                TestData.Mortgage("D", "后顺位抵押D", 200_000m, regTime: TestData.D(2022, 1, 1))
            ]));

        var byId = plan.Lines.ToDictionary(l => l.CreditorId);
        Assert.Equal(400_000m, byId["A"].AllocatedAmount);
        Assert.Equal(1, byId["A"].Rank);
        Assert.Equal(250_000m, byId["B"].AllocatedAmount);   // 同顺位 300:300 分 50万
        Assert.Equal(250_000m, byId["C"].AllocatedAmount);
        Assert.Equal(2, byId["B"].Rank);
        Assert.Equal(2, byId["C"].Rank);
        Assert.Equal(0m, byId["D"].AllocatedAmount);          // 池在第二顺位用尽
        Assert.Equal(3, byId["D"].Rank);
        Assert.True(plan.Reconciliation!.IsBalanced);
        Assert.Equal(900_000m, plan.Reconciliation.TotalAllocated);
        Assert.Contains(plan.LegalTrace, t => t.Citation.Contains("第414条"));
    }

    [Fact]
    public void ExplicitRegistrationRank_OverridesTimeOrder()
    {
        var plan = _engine.Calculate(TestData.Case(
            gross: 600_000m,
            costs: [TestData.Cost("APP", 0m)],
            creditors:
            [
                TestData.Mortgage("TIME_EARLY", "登记时间早但顺位靠后", 100_000m, regTime: TestData.D(2019, 1, 1), rank: 2),
                TestData.Mortgage("RANK_FIRST", "显式第一顺位", 200_000m, regTime: TestData.D(2023, 1, 1), rank: 1)
            ]));

        var byId = plan.Lines.ToDictionary(l => l.CreditorId);
        Assert.Equal(200_000m, byId["RANK_FIRST"].AllocatedAmount);
        Assert.Equal(1, byId["RANK_FIRST"].Rank);
        Assert.Equal(100_000m, byId["TIME_EARLY"].AllocatedAmount);
        Assert.Equal(2, byId["TIME_EARLY"].Rank);
    }

    [Fact]
    public void UnregisteredMortgages_RankAfterRegistered_AndShareProRata()
    {
        // 净额 900,000：登记抵押 M1 债权 600,000 先足额；剩 300,000 由两笔未登记抵押 300:300 均分
        var plan = _engine.Calculate(TestData.Case(
            gross: 1_000_000m,
            costs: [TestData.Cost("APP", 100_000m)],
            creditors:
            [
                TestData.Mortgage("M1", "已登记银行抵押", 600_000m, regTime: TestData.D(2020, 1, 1)),
                TestData.Mortgage("U1", "未登记抵押一", 300_000m, registered: false),
                TestData.Mortgage("U2", "未登记抵押二", 300_000m, registered: false)
            ]));

        var byId = plan.Lines.ToDictionary(l => l.CreditorId);
        Assert.Equal(600_000m, byId["M1"].AllocatedAmount);
        Assert.Equal(150_000m, byId["U1"].AllocatedAmount);
        Assert.Equal(150_000m, byId["U2"].AllocatedAmount);
        Assert.True(plan.Reconciliation!.IsBalanced);
    }

    [Fact]
    public void LaborClaims_ArePaidBeforeOrdinaryClaims_AndProRataWithinTier()
    {
        // 净额 450,000：抵押 400,000 足额后剩 50,000；两笔劳动债权 60,000:40,000 按比例分
        var plan = _engine.Calculate(TestData.Case(
            gross: 500_000m,
            costs: [TestData.Cost("APP", 50_000m)],
            creditors:
            [
                TestData.Mortgage("M1", "银行抵押", 400_000m, regTime: TestData.D(2020, 1, 1)),
                TestData.Labor("L1", "职工工资（10人）", 60_000m),
                TestData.Labor("L2", "经济补偿金", 40_000m),
                TestData.Ordinary("O1", "普通货款债权人", 1_000_000m)
            ]));

        var byId = plan.Lines.ToDictionary(l => l.CreditorId);
        Assert.Equal(400_000m, byId["M1"].AllocatedAmount);
        Assert.Equal(30_000m, byId["L1"].AllocatedAmount);
        Assert.Equal(20_000m, byId["L2"].AllocatedAmount);
        Assert.Equal(0m, byId["O1"].AllocatedAmount);
        Assert.Equal(1_000_000m, byId["O1"].UnpaidAmount);
        Assert.True(plan.Reconciliation!.IsBalanced);
        Assert.Contains(plan.LegalTrace, t => t.Step.Contains("劳动报酬"));
    }

    [Fact]
    public void LaborClaims_FullSatisfaction_WhenPoolCoversThem()
    {
        var plan = _engine.Calculate(TestData.Case(
            gross: 150_000m,
            costs: [TestData.Cost("APP", 50_000m)],
            creditors:
            [
                TestData.Labor("L1", "拖欠工资", 100_000m),
                TestData.Ordinary("O1", "普通债权人", 500_000m)
            ]));

        var byId = plan.Lines.ToDictionary(l => l.CreditorId);
        Assert.Equal(100_000m, byId["L1"].AllocatedAmount);
        Assert.Equal(0m, byId["O1"].AllocatedAmount);
        Assert.True(plan.Reconciliation!.IsBalanced);
    }

    [Fact]
    public void ConstructionPriority_RanksBeforeMortgage()
    {
        var plan = _engine.Calculate(TestData.Case(
            gross: 700_000m,
            costs: [TestData.Cost("APP", 100_000m)],
            creditors:
            [
                TestData.Mortgage("M1", "银行抵押", 500_000m, regTime: TestData.D(2020, 1, 1)),
                new CreditorClaim
                {
                    CreditorId = "CON", CreditorName = "施工企业工程价款",
                    Kind = ClaimKind.ConstructionPriority, ClaimAmount = 400_000m
                }
            ]));

        var byId = plan.Lines.ToDictionary(l => l.CreditorId);
        // 净额 600,000：建设工程优先权 400,000 先足额；抵押得 200,000（不足，剩余继续执行）
        Assert.Equal(400_000m, byId["CON"].AllocatedAmount);
        Assert.Equal(200_000m, byId["M1"].AllocatedAmount);
        Assert.Contains(plan.Lines, l => l.CreditorId == "CON" && l.Stage.Contains("建设工程"));
        Assert.True(plan.Reconciliation!.IsBalanced);
    }
}
