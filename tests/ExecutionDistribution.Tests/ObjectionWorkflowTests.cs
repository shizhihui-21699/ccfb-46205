using ExecutionDistribution.Core.Domain;
using ExecutionDistribution.Core.Engine;
using ExecutionDistribution.Core.Workflow;
using Xunit;

namespace ExecutionDistribution.Tests;

public class ObjectionWorkflowTests
{
    private readonly DistributionEngine _engine = new();
    private readonly DistributionService _service = new();

    [Fact]
    public void Objection_AgainstTargetLine_DisputedPartEscrowed_RestDistributedAsPlan()
    {
        var objection = TestData.Objection("OBJ-1", objector: "A", target: "F", amount: 10_000m,
            reason: "对首封债权人20%多分有异议");
        var plan = _engine.Calculate(TestData.BonusScenarioCase([objection]));

        var byId = plan.Lines.ToDictionary(l => l.CreditorId);
        var f = byId["F"];
        Assert.Equal(60_000m, f.AllocatedAmount);   // 方案应分配不变
        Assert.Equal(10_000m, f.EscrowedAmount);    // 被异议部分提存
        Assert.Equal(50_000m, f.PaidNowAmount);     // 其余照分
        Assert.Equal(146_666.67m, byId["A"].PaidNowAmount);
        Assert.Equal(293_333.33m, byId["B"].PaidNowAmount);

        var escrow = Assert.Single(plan.Escrows);
        Assert.Equal(10_000m, escrow.Amount);
        Assert.Equal("F", escrow.TargetCreditorId);
        Assert.Equal(EscrowCarvingMode.FromTargetLine, escrow.CarvingMode);
        Assert.Equal(EscrowStatus.Held, escrow.Status);

        Assert.True(plan.Reconciliation!.IsBalanced);
        Assert.Equal(10_000m, plan.Reconciliation.TotalEscrowed);
        Assert.Equal(490_000m, plan.Reconciliation.TotalPaidNow);
        // 付款指令含费用6万 + 当期分配49万；提存不生成付款
        Assert.Equal(5, plan.Payments.Count);
        Assert.DoesNotContain(plan.Payments, p => p.Kind == PaymentKind.EscrowRelease);
    }

    [Fact]
    public void ReleaseEscrow_AfterObjectionResolved_PaysPlannedCreditor()
    {
        var objection = TestData.Objection("OBJ-1", "A", "F", 10_000m);
        var plan = _engine.Calculate(TestData.BonusScenarioCase([objection]));
        var escrowId = plan.Escrows[0].EscrowId;

        _service.ReleaseEscrow(plan, escrowId, note: "异议之诉判决驳回，提存款发放给首封债权人");

        var escrow = plan.Escrows.Single(e => e.EscrowId == escrowId);
        Assert.Equal(EscrowStatus.Released, escrow.Status);
        var release = plan.Payments.Single(p => p.Kind == PaymentKind.EscrowRelease);
        Assert.Equal(10_000m, release.Amount);
        Assert.Equal("F", release.PayeeId);
        Assert.Equal(escrowId, release.EscrowId);
        Assert.Throws<InvalidOperationException>(() => _service.ReleaseEscrow(plan, escrowId));
    }

    [Fact]
    public void Objection_ExceedingTargetLine_IsClamped_WithWarning_AndAllReconciles()
    {
        var objections = new List<Objection>
        {
            TestData.Objection("OBJ-1", "A", "F", 10_000m),
            TestData.Objection("OBJ-2", "B", "F", 999_999m) // 远超 F 剩余可提存 50,000
        };
        var plan = _engine.Calculate(TestData.BonusScenarioCase(objections));

        var f = plan.Lines.Single(l => l.CreditorId == "F");
        Assert.Equal(60_000m, f.EscrowedAmount);  // 60k 全提存
        Assert.Equal(0m, f.PaidNowAmount);
        Assert.Equal(60_000m, plan.Escrows.Sum(e => e.Amount));
        Assert.Contains(plan.Issues, i => i.Code == "ESCROW_EXCEEDS_LINE" && i.Severity == IssueSeverity.Warning);
        Assert.True(plan.Reconciliation!.IsBalanced);
    }

    [Fact]
    public void PoolLevelObjection_NoTarget_ProRataCarving_AndReleaseToDesignatedPayee()
    {
        var objection = TestData.Objection("OBJ-POOL", "A", target: null, amount: 50_000m);
        var plan = _engine.Calculate(TestData.BonusScenarioCase([objection]));

        var escrow = Assert.Single(plan.Escrows);
        Assert.Equal(EscrowCarvingMode.ProRataAcrossLines, escrow.CarvingMode);
        Assert.Null(escrow.TargetCreditorId);
        Assert.Equal(50_000m, escrow.Amount);

        var byId = plan.Lines.ToDictionary(l => l.CreditorId);
        Assert.Equal(6_000.00m, byId["F"].EscrowedAmount);
        Assert.Equal(14_666.67m, byId["A"].EscrowedAmount);
        Assert.Equal(29_333.33m, byId["B"].EscrowedAmount);
        Assert.Equal(450_000m, plan.Reconciliation!.TotalPaidNow);
        Assert.True(plan.Reconciliation.IsBalanced);

        // 无来源债权人的提存，解除时必须指定收款人
        Assert.Throws<InvalidOperationException>(() => _service.ReleaseEscrow(plan, escrow.EscrowId));
        _service.ReleaseEscrow(plan, escrow.EscrowId, payeeCreditorId: "A", note: "方案修正后提存分配给A");
        var release = plan.Payments.Single(p => p.Kind == PaymentKind.EscrowRelease);
        Assert.Equal("A", release.PayeeId);
        Assert.Equal(50_000m, release.Amount);
    }

    [Fact]
    public void ApplyObjections_Service_DoesNotMutateOriginalCase()
    {
        var original = TestData.BonusScenarioCase();
        Assert.Empty(original.Objections);

        var objection = TestData.Objection("OBJ-1", "A", "F", 10_000m);
        var plan = _service.ApplyObjections(original, [objection]);

        Assert.Single(plan.Escrows);
        Assert.Empty(original.Objections); // 原案件未被修改
    }

    [Fact]
    public void ObjectorOwnLine_ReserveMode_CarvesFromObjector()
    {
        // 程序性质异议：为异议人 A 自己的份额预留 20,000
        var objection = TestData.Objection("OBJ-SELF", "A", target: null, amount: 20_000m,
            mode: EscrowCarvingMode.FromObjectorLine);
        var plan = _engine.Calculate(TestData.BonusScenarioCase([objection]));

        var a = plan.Lines.Single(l => l.CreditorId == "A");
        Assert.Equal(146_666.67m, a.AllocatedAmount);
        Assert.Equal(20_000m, a.EscrowedAmount);
        Assert.Equal(126_666.67m, a.PaidNowAmount);
        var escrow = Assert.Single(plan.Escrows);
        Assert.Equal("A", escrow.TargetCreditorId);
        Assert.Equal(EscrowCarvingMode.FromObjectorLine, escrow.CarvingMode);
        Assert.True(plan.Reconciliation!.IsBalanced);
    }
}
