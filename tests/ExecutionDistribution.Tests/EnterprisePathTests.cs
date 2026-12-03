using ExecutionDistribution.Core.Domain;
using ExecutionDistribution.Core.Engine;
using Xunit;
using static ExecutionDistribution.Tests.TestData;

namespace ExecutionDistribution.Tests;

public class EnterprisePathTests
{
    private readonly DistributionEngine _engine = new();

    [Fact]
    public void Enterprise_NoBankruptcy_OrdinaryPaidBySeizureOrder_FirstSealInFull()
    {
        // 价款 31 万，费用 6 万 → 普通池 25 万；查封顺位 C1(10万) > C2(20万) > C3(30万)
        var plan = _engine.Calculate(TestData.Case(
            kind: DebtorKind.Enterprise,
            path: EnterpriseDistributionPath.ExecutionSeizureOrder,
            gross: 310_000m,
            costs: [TestData.Cost("C", 60_000m, CostCategory.ExecutionApplicationFee)],
            creditors:
            [
                Ordinary("C1", "首封申请执行人", 100_000m, sealOrder: 1, sealTime: TestData.D(2024, 1, 5), firstSeal: true),
                Ordinary("C2", "轮候查封债权人", 200_000m, sealOrder: 2, sealTime: TestData.D(2024, 1, 20)),
                Ordinary("C3", "另一查封债权人", 300_000m, sealOrder: 3, sealTime: TestData.D(2024, 2, 1))
            ]));

        var byId = plan.Lines.ToDictionary(l => l.CreditorId);
        Assert.Equal(100_000m, byId["C1"].AllocatedAmount);  // 首封全额
        Assert.Equal(1, byId["C1"].Rank);
        Assert.Equal(150_000m, byId["C2"].AllocatedAmount);  // 第二顺位部分受偿
        Assert.Equal(2, byId["C2"].Rank);
        Assert.Equal(0m, byId["C3"].AllocatedAmount);        // 第三顺位无款
        Assert.Equal(3, byId["C3"].Rank);
        Assert.Equal(300_000m, byId["C3"].UnpaidAmount);
        Assert.True(plan.Reconciliation!.IsBalanced);
        Assert.Contains(plan.LegalTrace, t => t.Citation.Contains("第514条"));
        Assert.Equal(EnterpriseDistributionPath.ExecutionSeizureOrder, plan.EnterprisePath);
        // 企业路径不适用首封20%加分机制（首封已享顺序优先）
        Assert.All(plan.Lines, l => Assert.False(l.BonusRecipient));
    }

    [Fact]
    public void Enterprise_SameSeizureTime_TiedGroup_ShallProRata()
    {
        // 普通池 10 万；第1顺位债权人 P1 债权 10 万（足额）；第2顺位同时查封的 P2/P3 各 10 万
        var plan = _engine.Calculate(TestData.Case(
            kind: DebtorKind.Enterprise,
            path: EnterpriseDistributionPath.ExecutionSeizureOrder,
            gross: 210_000m,
            costs: [TestData.Cost("C", 10_000m)],
            creditors:
            [
                Ordinary("P1", "首封", 100_000m, sealOrder: 1),
                Ordinary("P2", "同日查封甲", 100_000m, sealTime: TestData.D(2024, 3, 15)),
                Ordinary("P3", "同日查封乙", 100_000m, sealTime: TestData.D(2024, 3, 15))
            ]));

        var byId = plan.Lines.ToDictionary(l => l.CreditorId);
        Assert.Equal(100_000m, byId["P1"].AllocatedAmount);
        // 注意：P2/P3 只有时间无显式序号，与 P1 的显式序号分属不同排序种类；
        // 显式序号组先于时间组，故 P1 先足额；时间组预算 = 20万-10万费用-10万P1 = 10万，P2/P3 均分
        Assert.Equal(50_000m, byId["P2"].AllocatedAmount);
        Assert.Equal(50_000m, byId["P3"].AllocatedAmount);
        Assert.True(plan.Reconciliation!.IsBalanced);
    }

    [Fact]
    public void Enterprise_Bankruptcy_FollowsStatutoryWaterfall_WithProRataOrdinary()
    {
        // 价款 200 万；费用 10 万 → 可分配 190 万
        // 抵押 80 万（足额）→ 职工债权 30 万（足额）→ 社保10万+税款20万（足额）→ 普通债权 100万 分 50万
        var plan = _engine.Calculate(TestData.Case(
            kind: DebtorKind.Enterprise,
            path: EnterpriseDistributionPath.Bankruptcy,
            gross: 2_000_000m,
            costs:
            [
                TestData.Cost("APP", 40_000m, CostCategory.AppraisalFee),
                TestData.Cost("AUC", 60_000m, CostCategory.AuctionAuxiliaryFee)
            ],
            creditors:
            [
                TestData.Mortgage("M1", "抵押银行（别除权）", 800_000m, regTime: TestData.D(2020, 6, 1)),
                TestData.Labor("L1", "拖欠职工工资", 200_000m),
                TestData.Labor("L2", "经济补偿金", 100_000m),
                TestData.Tax("S1", "欠缴社保费", 100_000m, ClaimKind.SocialInsurance),
                TestData.Tax("T1", "欠缴税款", 200_000m, ClaimKind.Tax),
                Ordinary("O1", "普通破产债权人甲", 400_000m),
                Ordinary("O2", "普通破产债权人乙", 600_000m)
            ]));

        var byId = plan.Lines.ToDictionary(l => l.CreditorId);
        Assert.Equal(800_000m, byId["M1"].AllocatedAmount);
        Assert.Equal(200_000m, byId["L1"].AllocatedAmount);
        Assert.Equal(100_000m, byId["L2"].AllocatedAmount);
        Assert.Equal(100_000m, byId["S1"].AllocatedAmount);
        Assert.Equal(200_000m, byId["T1"].AllocatedAmount);
        Assert.Equal(200_000m, byId["O1"].AllocatedAmount); // 50万 × 400/1000
        Assert.Equal(300_000m, byId["O2"].AllocatedAmount); // 50万 × 600/1000
        Assert.Equal(0m, plan.SurplusToDebtor);
        Assert.True(plan.Reconciliation!.IsBalanced);
        Assert.Equal(1_900_000m, plan.Reconciliation.TotalAllocated);
        Assert.Contains(plan.LegalTrace, t => t.Citation.Contains("企业破产法》第113条"));
    }

    [Fact]
    public void Enterprise_Bankruptcy_InsufficientLaborTier_ShallProRataWithinTier()
    {
        // 净额 100 万：抵押 80 万后剩 20 万；职工债权合计 40 万 → 按比例 50%
        var plan = _engine.Calculate(TestData.Case(
            kind: DebtorKind.Enterprise,
            path: EnterpriseDistributionPath.Bankruptcy,
            gross: 1_100_000m,
            costs: [TestData.Cost("C", 100_000m)],
            creditors:
            [
                TestData.Mortgage("M1", "抵押", 800_000m, regTime: TestData.D(2020, 1, 1)),
                TestData.Labor("L1", "工资", 300_000m),
                TestData.Labor("L2", "补助", 100_000m),
                Ordinary("O1", "普通债权", 500_000m)
            ]));

        var byId = plan.Lines.ToDictionary(l => l.CreditorId);
        Assert.Equal(800_000m, byId["M1"].AllocatedAmount);
        Assert.Equal(150_000m, byId["L1"].AllocatedAmount); // 20万 × 30/40
        Assert.Equal(50_000m, byId["L2"].AllocatedAmount);  // 20万 × 10/40
        Assert.Equal(0m, byId["O1"].AllocatedAmount);
        Assert.True(plan.Reconciliation!.IsBalanced);
    }

    [Fact]
    public void NaturalPerson_WithEnterprisePathFlag_IsIgnored_AndUsesParticipation()
    {
        var plan = _engine.Calculate(TestData.Case(
            kind: DebtorKind.NaturalPerson,
            path: EnterpriseDistributionPath.ExecutionSeizureOrder,
            gross: 200_000m,
            costs: [TestData.Cost("C", 50_000m)],
            creditors: [Ordinary("O1", "债权人", 1_000_000m, sealOrder: 1)]));

        Assert.Equal(DebtorKind.NaturalPerson, plan.DebtorKind);
        Assert.Equal(EnterpriseDistributionPath.NotApplicable, plan.EnterprisePath);
        Assert.Contains(plan.Issues, i => i.Code == "ENTERPRISE_PATH_IGNORED");
        // 个人路径下即便有查封序号也走比例（单笔即全部池），且首封加分受债权额/池约束
        var line = plan.Lines.Single();
        Assert.Equal(150_000m, line.AllocatedAmount);
        Assert.True(plan.Reconciliation!.IsBalanced);
    }
}
