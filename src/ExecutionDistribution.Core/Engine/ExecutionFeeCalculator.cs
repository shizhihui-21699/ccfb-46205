namespace ExecutionDistribution.Core.Engine;

/// <summary>
/// 申请执行费计算器。
/// 依据《诉讼费用交纳办法》（国务院令第481号）第十四条第一项：
/// 1. 没有执行金额或者价额的，每件交纳50元至500元（本服务取下限50元，法院可按当地标准调整）；
/// 2. 执行金额或价额不超过1万元的，每件交纳50元；
/// 3. 超过1万元至50万元的部分，按1.5%交纳；
/// 4. 超过50万元至500万元的部分，按1%交纳；
/// 5. 超过500万元至1000万元的部分，按0.5%交纳；
/// 6. 超过1000万元的部分，按0.1%交纳。
/// 申请执行费不由申请执行人预交，执行后由被执行人负担，在分配价款中作为执行费用先行扣除。
/// </summary>
public static class ExecutionFeeCalculator
{
    /// <summary>无执行金额时的默认每件费用（办法规定50—500元区间，取最低档）。</summary>
    public const decimal NoAmountFlatFee = 50m;

    /// <summary>1万元以下每件固定费用。</summary>
    public const decimal Under10kFlatFee = 50m;

    /// <summary>按执行金额计算申请执行费（元，四舍五入到分）。</summary>
    /// <param name="executionAmount">执行金额/价额（元）；null 表示无执行金额。</param>
    /// <param name="noAmountFee">无执行金额时的每件收费（法院可在50—500区间调整）。</param>
    public static decimal Calculate(decimal? executionAmount, decimal noAmountFee = NoAmountFlatFee)
    {
        if (executionAmount is null or <= 0)
            return MoneyAllocator.ToCent(noAmountFee);

        var a = executionAmount.Value;
        if (a <= 10_000m)
            return Under10kFlatFee;

        var fee = Under10kFlatFee; // 1万元以下部分的固定费用

        // 1万 — 50万：1.5%
        if (a > 10_000m)
            fee += (Math.Min(a, 500_000m) - 10_000m) * 0.015m;

        // 50万 — 500万：1%
        if (a > 500_000m)
            fee += (Math.Min(a, 5_000_000m) - 500_000m) * 0.01m;

        // 500万 — 1000万：0.5%
        if (a > 5_000_000m)
            fee += (Math.Min(a, 10_000_000m) - 5_000_000m) * 0.005m;

        // 1000万以上：0.1%
        if (a > 10_000_000m)
            fee += (a - 10_000_000m) * 0.001m;

        return MoneyAllocator.ToCent(fee);
    }

    /// <summary>返回各档累进明细，便于在方案/票据中展示计算过程。</summary>
    public static IReadOnlyList<FeeBracket> Describe(decimal? executionAmount)
    {
        var brackets = new List<FeeBracket>();
        if (executionAmount is null or <= 0)
        {
            brackets.Add(new FeeBracket("无执行金额", 0, decimal.MaxValue, NoAmountFlatFee, "每件50—500元（默认50元）"));
            return brackets;
        }

        var a = executionAmount.Value;
        brackets.Add(new FeeBracket("不超过1万元部分", 0, Math.Min(a, 10_000m), 50m, "每件50元（固定）"));

        if (a > 10_000m)
        {
            var span = Math.Min(a, 500_000m) - 10_000m;
            brackets.Add(new FeeBracket("超过1万至50万元部分", 10_000m, Math.Min(a, 500_000m), MoneyAllocator.ToCent(span * 0.015m), "1.5%"));
        }
        if (a > 500_000m)
        {
            var span = Math.Min(a, 5_000_000m) - 500_000m;
            brackets.Add(new FeeBracket("超过50万至500万元部分", 500_000m, Math.Min(a, 5_000_000m), MoneyAllocator.ToCent(span * 0.01m), "1%"));
        }
        if (a > 5_000_000m)
        {
            var span = Math.Min(a, 10_000_000m) - 5_000_000m;
            brackets.Add(new FeeBracket("超过500万至1000万元部分", 5_000_000m, Math.Min(a, 10_000_000m), MoneyAllocator.ToCent(span * 0.005m), "0.5%"));
        }
        if (a > 10_000_000m)
        {
            var span = a - 10_000_000m;
            brackets.Add(new FeeBracket("超过1000万元部分", 10_000_000m, a, MoneyAllocator.ToCent(span * 0.001m), "0.1%"));
        }
        return brackets;
    }
}

/// <summary>执行费累进档明细。</summary>
/// <param name="Name">档位名称。</param>
/// <param name="Lower">下限（元）。</param>
/// <param name="Upper">上限（元）。</param>
/// <param name="Fee">该档费用（元）。</param>
/// <param name="RateText">费率说明。</param>
public sealed record FeeBracket(string Name, decimal Lower, decimal Upper, decimal Fee, string RateText);
