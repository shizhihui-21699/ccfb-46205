using ExecutionDistribution.Core.Engine;
using Xunit;

namespace ExecutionDistribution.Tests;

public class MoneyAndFeeTests
{
    [Fact]
    public void AllocateByWeights_LargestRemainder_PreservesTotal()
    {
        var shares = MoneyAllocator.AllocateByWeights([1m, 1m, 1m], 1.00m);
        Assert.Equal([0.34m, 0.33m, 0.33m], shares);
        Assert.Equal(1.00m, MoneyAllocator.Sum(shares));
    }

    [Fact]
    public void AllocateByWeights_ExactRatios_NoRoundingResidual()
    {
        var shares = MoneyAllocator.AllocateByWeights([100m, 300m, 600m], 500_000m);
        Assert.Equal([50_000m, 150_000m, 300_000m], shares);
        Assert.Equal(500_000m, MoneyAllocator.Sum(shares));
    }

    [Fact]
    public void AllocateByWeights_TwoCreditors_ThirdCentGoesToLargerRemainder()
    {
        // 440,000 按 300:600 分：精确 146666.666… / 293333.333…，1 分尾差归余数大者（300 一方）
        var shares = MoneyAllocator.AllocateByWeights([300m, 600m], 440_000m);
        Assert.Equal(146_666.67m, shares[0]);
        Assert.Equal(293_333.33m, shares[1]);
        Assert.Equal(440_000m, MoneyAllocator.Sum(shares));
    }

    [Fact]
    public void AllocateByWeights_ZeroPool_ReturnsAllZero()
    {
        var shares = MoneyAllocator.AllocateByWeights([10m, 20m], 0m);
        Assert.All(shares, s => Assert.Equal(0m, s));
    }

    [Fact]
    public void ExecutionFee_MatchesStatutorySchedule()
    {
        // (执行金额, 期望执行费)；金额单位元
        var cases = new (decimal? Amount, decimal Expected)[]
        {
            (null, 50m),
            (0m, 50m),
            (1m, 50m),
            (10_000m, 50m),
            (100_000m, 1_400m),          // 50 + 9万×1.5%
            (500_000m, 7_400m),          // 50 + 49万×1.5%
            (500_001m, 7_400.01m),       // 边界：超出1元按1%档
            (1_000_000m, 12_400m),       // 50 + 7350 + 50万×1%
            (5_000_000m, 52_400m),       // + 450万×1%
            (10_000_000m, 77_400m),      // + 500万×0.5% = 25000
            (20_000_000m, 87_400m)       // + 1000万×0.1% = 10000
        };

        foreach (var (amount, expected) in cases)
            Assert.Equal(expected, ExecutionFeeCalculator.Calculate(amount));
    }

    [Fact]
    public void FeeDescribe_ContainsAllBrackets()
    {
        var brackets = ExecutionFeeCalculator.Describe(20_000_000m);
        Assert.Equal(5, brackets.Count);
        Assert.Equal(87_400m, MoneyAllocator.Sum(brackets.Select(b => b.Fee)));
    }
}
