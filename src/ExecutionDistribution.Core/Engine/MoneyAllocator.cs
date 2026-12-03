namespace ExecutionDistribution.Core.Engine;

/// <summary>
/// 人民币金额分配工具。
/// 全链路使用 <see cref="decimal"/>，结算到分（两位小数）；
/// 比例分配产生的尾差用“最大余数法”（Largest Remainder Method）处理，
/// 保证各分配行金额之和与待分池严格相等，满足执行款发放的勾稽要求。
/// </summary>
public static class MoneyAllocator
{
    /// <summary>人民币最小结算单位（分）对应的小数位数。</summary>
    public const int CentDecimals = 2;

    /// <summary>按四舍五入（ away from zero ）取到分。</summary>
    public static decimal ToCent(decimal value) =>
        Math.Round(value, CentDecimals, MidpointRounding.AwayFromZero);

    /// <summary>
    /// 按权重把 <paramref name="pool"/> 分配为若干个到分的金额，返回与 <paramref name="weights"/> 平行的数组，
    /// 其合计恰好等于 <see cref="ToCent(decimal)"/> 后的池总额。
    /// <para>算法：先按精确比例求“分”的整数部分（向下取整），剩余的分按小数余数从大到小逐分补给；
    /// 余数相同按原索引（即输入顺序）稳定优先。</para>
    /// </summary>
    /// <param name="weights">各受偿方的权重（债权额/顺位内优先额等，非负）。</param>
    /// <param name="pool">待分配总额（元，非负）。</param>
    /// <returns>与权重平行的分配额数组（元，两位小数）。</returns>
    public static IReadOnlyList<decimal> AllocateByWeights(IReadOnlyList<decimal> weights, decimal pool)
    {
        ArgumentNullException.ThrowIfNull(weights);
        if (pool < 0) throw new ArgumentOutOfRangeException(nameof(pool), "待分配金额不能为负。");

        int n = weights.Count;
        var result = new decimal[n];
        if (n == 0) return result;

        decimal target = ToCent(pool);
        long totalCents = (long)(target * 100m);
        if (totalCents == 0) return result; // 全零

        decimal weightSum = 0m;
        foreach (var w in weights)
        {
            if (w < 0) throw new ArgumentException("权重不能为负。", nameof(weights));
            weightSum += w;
        }

        if (weightSum == 0m)
        {
            // 权重全部为0（理论上不应出现在债权分配中）：按人数平均分配。
            return AllocateByWeights(Enumerable.Repeat(1m, n).ToList(), pool);
        }

        var floorCents = new long[n];
        var fractions = new decimal[n];
        long assigned = 0;
        for (var i = 0; i < n; i++)
        {
            // 以“分”为单位的精确份额
            decimal exactCents = totalCents * weights[i] / weightSum;
            long floor = (long)Math.Floor(exactCents);
            floorCents[i] = floor;
            assigned += floor;
            fractions[i] = exactCents - floor;
        }

        long leftover = totalCents - assigned;
        if (leftover < 0)
        {
            // 数学上不会发生；防御性处理：从超出的行扣回。
            for (var i = 0; i < n && leftover < 0; i++)
            {
                var take = Math.Min(floorCents[i], -leftover);
                floorCents[i] -= take;
                leftover += take;
            }
        }

        // 剩余的分：余数大者得；平局按索引小者得（确定性）。
        var order = Enumerable.Range(0, n)
            .OrderByDescending(i => fractions[i])
            .ThenBy(i => i)
            .ToList();
        var cursor = 0;
        while (leftover > 0)
        {
            var idx = order[cursor % n];
            floorCents[idx]++;
            leftover--;
            cursor++;
        }

        for (var i = 0; i < n; i++)
            result[i] = floorCents[i] / 100m;

        return result;
    }

    /// <summary>求和（decimal 精确）。</summary>
    public static decimal Sum(IEnumerable<decimal> values)
    {
        var s = 0m;
        foreach (var v in values) s += v;
        return s;
    }
}
