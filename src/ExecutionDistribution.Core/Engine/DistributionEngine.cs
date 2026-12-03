using ExecutionDistribution.Core.Domain;
using ExecutionDistribution.Core.Legal;
using ExecutionDistribution.Core.Reporting;

namespace ExecutionDistribution.Core.Engine;

/// <summary>
/// 执行款分配引擎（纯计算、无外部依赖、线程安全：不持有任何案件状态）。
/// <para>实现的规则瀑布（题述规则 + 现行司法解释）：</para>
/// <list type="number">
/// <item>拍卖/执行价款先扣除执行费用与评估、拍卖等处置费用（《民诉法解释》第508条；江苏高院指导意见第9条）；</item>
/// <item>建设工程价款优先受偿权（若有）优先于抵押权（《民法典》第807条、建工解释一第36条）；</item>
/// <item>抵押权按登记先后顺位受偿，同一顺位按比例，未登记按比例（《民法典》第414条）；</item>
/// <item>劳动报酬/职工债权等优先债权先于普通债权（《民诉法解释》第508条；《企业破产法》第113条）；</item>
/// <item>普通债权：公民/其他组织参与分配按比例，首封/贡献债权人在其比例应得款20%上限内适当多分；
/// 企业法人不破产路径按查封先后顺序（《民诉法解释》第514条）；企业破产路径按破产法顺序比例；</item>
/// <item>异议部分按争议数额提存，其余按方案照分（《民诉法解释》第509、510条）。</item>
/// </list>
/// </summary>
public sealed class DistributionEngine
{
    /// <summary>计算分配方案。</summary>
    /// <param name="input">分配案件输入。</param>
    /// <param name="options">策略参数；为空使用 <see cref="DistributionOptions.Default"/>。</param>
    public DistributionPlan Calculate(DistributionCase input, DistributionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        var opt = options ?? DistributionOptions.Default;
        opt.Validate();

        var issues = new List<PlanIssue>();
        ValidateInput(input, issues);

        var planSuffix = Guid.NewGuid().ToString("N")[..8];
        var planId = $"PLAN-{input.CaseId}-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}-{planSuffix}";
        var state = new WaterfallState
        {
            Case = input,
            Options = opt,
            Issues = issues,
            Trace = [],
            Lines = [],
            Available = MoneyAllocator.ToCent(input.GrossProceeds)
        };

        var (costPayments, costsAssessed, costsPaid) = ApplyCosts(state);
        var netAfterCosts = state.Available;

        var mode = ResolveMode(input, issues);
        AddModeTrace(state, mode);

        // 债权按性质分阶段，严格按法定/规则顺序推进瀑布。
        AllocateProRataStage(state, input.Creditors.Where(c => c.Kind == ClaimKind.ConstructionPriority).ToList(),
            "建设工程价款优先受偿权",
            LegalRuleCatalog.Find("CONSTRUCTION_PRIORITY_OVER_MORTGAGE")!.Citation,
            "建设工程价款优先受偿权依法优先于抵押权和其他债权");

        AllocateMortgageStage(state, input.Creditors.Where(c => c.Kind == ClaimKind.Mortgage).ToList());

        AllocateProRataStage(state, input.Creditors.Where(c => c.Kind == ClaimKind.LaborRemuneration).ToList(),
            "劳动报酬/职工债权优先受偿",
            LegalRuleCatalog.Find("LABOR_PRIORITY_OVER_ORDINARY")!.Citation,
            "劳动报酬、职工工资及法定职工费用优先于普通债权受偿");

        AllocateProRataStage(state,
            input.Creditors.Where(c => c.Kind is ClaimKind.SocialInsurance or ClaimKind.Tax).ToList(),
            "社会保险费用与税款",
            "《企业破产法》第113条第1款第2项；《税收征收管理法》第45条",
            "社保费用与税款作为法定优先债权（破产路径中同一顺序按比例）");

        AllocateProRataStage(state, input.Creditors.Where(c => c.Kind == ClaimKind.StatutoryPriority).ToList(),
            "其他法定优先权",
            "各特别法关于法定优先权的规定（如海商法、民用航空法等）",
            "其他法定优先权依法定顺序受偿");

        AllocateOrdinaryStage(state, input.Creditors.Where(c => c.Kind == ClaimKind.Ordinary).ToList(), mode);

        var surplus = MoneyAllocator.ToCent(state.Available);
        if (surplus > 0)
        {
            state.Trace.Add(new LegalTraceEntry
            {
                Step = "剩余价款",
                Rule = "全部债权（含优先债权）足额受偿后仍有剩余的，退还被执行人；被执行人对剩余债务仍负继续清偿责任。",
                Citation = $"{LegalRuleCatalog.SpcInterpretation} 第508条第2款",
                Applied = $"各顺位均足额受偿后剩余 {surplus:0.00} 元，应退还被执行人 {input.DebtorName}。"
            });
        }

        var escrows = ApplyEscrows(state);
        var payments = BuildPayments(input, costPayments, state.Lines, planId);
        var reconciliation = BuildReconciliation(input, costsAssessed, costsPaid, netAfterCosts,
            state.Lines, escrows, surplus);

        var schemeName = mode switch
        {
            DistributionMode.Participation => "参与分配方案（被执行人为公民/其他组织）：扣费→建设工程优先权→抵押登记顺位→劳动报酬→其他优先债权→普通债权比例受偿（首封/贡献债权人20%上限内照顾）",
            DistributionMode.EnterpriseSeizureOrder => "企业法人执行分配方案（不适用参与分配）：扣费→优先债权→普通债权按查封/扣押/冻结先后顺序清偿（《民诉法解释》第514条）",
            DistributionMode.EnterpriseBankruptcy => "企业法人破产分配方案：扣费（破产费用/处置费用）→担保权别除（登记顺位）→职工债权→社保/税款→普通破产债权按比例（《企业破产法》第109、113条）",
            _ => "分配方案"
        };

        return new DistributionPlan
        {
            PlanId = planId,
            CaseId = input.CaseId,
            CourtName = input.CourtName,
            DebtorName = input.DebtorName,
            DebtorKind = input.DebtorKind,
            EnterprisePath = input.DebtorKind == DebtorKind.Enterprise
                ? (mode == DistributionMode.EnterpriseBankruptcy ? EnterpriseDistributionPath.Bankruptcy
                   : EnterpriseDistributionPath.ExecutionSeizureOrder)
                : EnterpriseDistributionPath.NotApplicable,
            SchemeName = schemeName,
            Options = opt,
            GeneratedAt = DateTimeOffset.UtcNow,
            GrossProceeds = MoneyAllocator.ToCent(input.GrossProceeds),
            TotalCosts = costsAssessed,
            NetDistributable = MoneyAllocator.ToCent(netAfterCosts),
            SurplusToDebtor = surplus,
            CostPayments = costPayments,
            Lines = state.Lines,
            Escrows = escrows,
            Payments = payments,
            Reconciliation = reconciliation,
            Issues = issues,
            LegalTrace = state.Trace
        };
    }

    // ───────────────────────── 输入校验 ─────────────────────────

    private static void ValidateInput(DistributionCase input, List<PlanIssue> issues)
    {
        var hard = new List<PlanIssue>();
        if (string.IsNullOrWhiteSpace(input.CaseId))
            hard.Add(new PlanIssue { Severity = IssueSeverity.Error, Code = "CASE_ID_REQUIRED", Message = "案件ID不能为空。" });
        if (string.IsNullOrWhiteSpace(input.DebtorName))
            hard.Add(new PlanIssue { Severity = IssueSeverity.Error, Code = "DEBTOR_NAME_REQUIRED", Message = "被执行人名称不能为空。" });
        if (input.GrossProceeds < 0)
            hard.Add(new PlanIssue { Severity = IssueSeverity.Error, Code = "NEGATIVE_PROCEEDS", Message = "拍卖/执行价款总额不能为负。" });

        var creditorIds = new HashSet<string>();
        foreach (var c in input.Creditors)
        {
            if (string.IsNullOrWhiteSpace(c.CreditorId))
                hard.Add(new PlanIssue { Severity = IssueSeverity.Error, Code = "CREDITOR_ID_REQUIRED", Message = $"债权人“{c.CreditorName}”缺少ID。" });
            else if (!creditorIds.Add(c.CreditorId))
                hard.Add(new PlanIssue { Severity = IssueSeverity.Error, Code = "DUP_CREDITOR_ID", Message = $"债权人ID重复：{c.CreditorId}。", CreditorId = c.CreditorId });
            if (c.ClaimAmount < 0)
                hard.Add(new PlanIssue { Severity = IssueSeverity.Error, Code = "NEGATIVE_CLAIM", Message = $"债权人 {c.CreditorName} 的债权额不能为负。", CreditorId = c.CreditorId });
            if (c.PriorityAmount is < 0)
                hard.Add(new PlanIssue { Severity = IssueSeverity.Error, Code = "NEGATIVE_PRIORITY_AMOUNT", Message = $"债权人 {c.CreditorName} 的优先受偿额不能为负。", CreditorId = c.CreditorId });
            if (c.Kind == ClaimKind.Mortgage && c.Mortgage is null)
                issues.Add(new PlanIssue { Severity = IssueSeverity.Warning, Code = "MORTGAGE_INFO_MISSING", Message = $"抵押债权人 {c.CreditorName} 未提供抵押登记信息，按登记顺位不明（置于有登记时间者之后）处理，请核对不动产登记簿。", CreditorId = c.CreditorId });
        }

        var costIds = new HashSet<string>();
        foreach (var cost in input.Costs)
        {
            if (string.IsNullOrWhiteSpace(cost.CostId))
                hard.Add(new PlanIssue { Severity = IssueSeverity.Error, Code = "COST_ID_REQUIRED", Message = "存在缺少ID的费用项。" });
            else if (!costIds.Add(cost.CostId))
                hard.Add(new PlanIssue { Severity = IssueSeverity.Error, Code = "DUP_COST_ID", Message = $"费用ID重复：{cost.CostId}。" });
            if (cost.Amount < 0)
                hard.Add(new PlanIssue { Severity = IssueSeverity.Error, Code = "NEGATIVE_COST", Message = $"费用 {cost.CostId} 金额不能为负。" });
            if (cost.AdvancedByCreditorId is { } adv && !creditorIds.Contains(adv))
                hard.Add(new PlanIssue { Severity = IssueSeverity.Error, Code = "ADVANCER_NOT_FOUND", Message = $"费用 {cost.CostId} 的垫付债权人 {adv} 不在债权人清单中。" });
        }

        var objectionIds = new HashSet<string>();
        foreach (var o in input.Objections)
        {
            if (string.IsNullOrWhiteSpace(o.ObjectionId))
                hard.Add(new PlanIssue { Severity = IssueSeverity.Error, Code = "OBJECTION_ID_REQUIRED", Message = "存在缺少ID的异议。" });
            else if (!objectionIds.Add(o.ObjectionId))
                hard.Add(new PlanIssue { Severity = IssueSeverity.Error, Code = "DUP_OBJECTION_ID", Message = $"异议ID重复：{o.ObjectionId}。" });
            if (o.DisputedAmount < 0)
                hard.Add(new PlanIssue { Severity = IssueSeverity.Error, Code = "NEGATIVE_DISPUTED", Message = $"异议 {o.ObjectionId} 的争议金额不能为负。" });
            if (!creditorIds.Contains(o.ObjectorCreditorId))
                hard.Add(new PlanIssue { Severity = IssueSeverity.Error, Code = "OBJECTOR_NOT_FOUND", Message = $"异议 {o.ObjectionId} 的异议人 {o.ObjectorCreditorId} 不在债权人清单中（被执行人异议请走对应程序）。" });
            if (o.TargetCreditorId is { } tgt && !creditorIds.Contains(tgt))
                hard.Add(new PlanIssue { Severity = IssueSeverity.Error, Code = "TARGET_NOT_FOUND", Message = $"异议 {o.ObjectionId} 的被异议债权人 {tgt} 不在债权人清单中。" });
        }

        if (hard.Count > 0)
        {
            issues.AddRange(hard);
            throw new DistributionValidationException(hard);
        }
    }

    private static DistributionMode ResolveMode(DistributionCase input, List<PlanIssue> issues)
    {
        if (input.DebtorKind == DebtorKind.Enterprise)
        {
            return input.EnterprisePath == EnterpriseDistributionPath.Bankruptcy
                ? DistributionMode.EnterpriseBankruptcy
                : DistributionMode.EnterpriseSeizureOrder;
        }

        if (input.EnterprisePath != EnterpriseDistributionPath.NotApplicable)
            issues.Add(new PlanIssue
            {
                Severity = IssueSeverity.Info,
                Code = "ENTERPRISE_PATH_IGNORED",
                Message = $"被执行人为{input.DebtorKind}（非企业法人），企业路径 {input.EnterprisePath} 不适用，按参与分配（比例）规则计算。"
            });
        return DistributionMode.Participation;
    }

    private static void AddModeTrace(WaterfallState s, DistributionMode mode)
    {
        switch (mode)
        {
            case DistributionMode.Participation:
                s.Trace.Add(new LegalTraceEntry
                {
                    Step = "制度适用",
                    Rule = "被执行人为公民或者其他组织且财产不能清偿所有债权的，适用参与分配；普通债权原则上按债权数额比例受偿。",
                    Citation = $"{LegalRuleCatalog.SpcInterpretation} 第506条、第508条",
                    Applied = $"被执行人 {s.Case.DebtorName} 主体类型为 {s.Case.DebtorKind}，适用参与分配制度。"
                });
                break;
            case DistributionMode.EnterpriseSeizureOrder:
                s.Trace.Add(new LegalTraceEntry
                {
                    Step = "制度适用（企业法人·未进入破产）",
                    Rule = "企业法人不适用参与分配；当事人不同意移送破产或破产法院不受理的，扣费及优先债权后，普通债权按查封、扣押、冻结先后顺序清偿。",
                    Citation = $"{LegalRuleCatalog.SpcInterpretation} 第511条、第514条",
                    Applied = $"被执行人 {s.Case.DebtorName} 为企业法人，本案按执行程序中的查封先后顺序分配（未进入破产）。"
                });
                break;
            case DistributionMode.EnterpriseBankruptcy:
                s.Trace.Add(new LegalTraceEntry
                {
                    Step = "制度适用（企业法人·破产）",
                    Rule = "破产法院受理/宣告破产后，担保权人对特定财产享别除权；破产财产按破产费用、共益债务→职工债权→社保税款→普通破产债权顺序分配，同顺序按比例。",
                    Citation = "《企业破产法》第109条、第113条；" + LegalRuleCatalog.SpcInterpretation + " 第511—513条",
                    Applied = $"被执行人 {s.Case.DebtorName} 为企业法人且已进入破产程序，按破产清偿顺序计算。"
                });
                break;
        }
    }

    // ───────────────────────── 费用扣除 ─────────────────────────

    private static (List<CostPayment> Payments, decimal AssessedTotal, decimal PaidTotal) ApplyCosts(WaterfallState s)
    {
        var costs = s.Case.Costs;
        var payments = new List<CostPayment>();
        var assessedTotal = MoneyAllocator.ToCent(MoneyAllocator.Sum(costs.Select(c => c.Amount)));

        if (costs.Count == 0)
        {
            s.Trace.Add(new LegalTraceEntry
            {
                Step = "第一步：扣除执行费用与评估拍卖费用",
                Rule = "执行所得价款先行扣除执行费用及评估、拍卖等处置费用。",
                Citation = $"{LegalRuleCatalog.SpcInterpretation} 第508条；江苏高院参与分配指导意见第9条",
                Applied = "本案未列明费用项，费用扣除为0。"
            });
            return (payments, 0m, 0m);
        }

        decimal paidTotal;
        if (assessedTotal <= s.Available)
        {
            foreach (var c in costs)
            {
                var paid = MoneyAllocator.ToCent(c.Amount);
                payments.Add(new CostPayment
                {
                    CostId = c.CostId,
                    Category = c.Category,
                    Description = c.Description ?? CostCategoryText(c.Category),
                    AssessedAmount = MoneyAllocator.ToCent(c.Amount),
                    PaidAmount = paid,
                    AdvancedByCreditorId = c.AdvancedByCreditorId
                });
            }
            paidTotal = MoneyAllocator.Sum(payments.Select(p => p.PaidAmount));
            s.Available = MoneyAllocator.ToCent(s.Available - paidTotal);
        }
        else
        {
            // 极端情形：价款不足以扣除全部费用。按各费用核定金额比例分配价款（最大余数法），并出具错误提示。
            var shares = MoneyAllocator.AllocateByWeights(costs.Select(c => c.Amount).ToList(), s.Available);
            for (var i = 0; i < costs.Count; i++)
            {
                payments.Add(new CostPayment
                {
                    CostId = costs[i].CostId,
                    Category = costs[i].Category,
                    Description = costs[i].Description ?? CostCategoryText(costs[i].Category),
                    AssessedAmount = MoneyAllocator.ToCent(costs[i].Amount),
                    PaidAmount = shares[i],
                    AdvancedByCreditorId = costs[i].AdvancedByCreditorId
                });
            }
            paidTotal = MoneyAllocator.Sum(payments.Select(p => p.PaidAmount));
            s.Available = 0m;
            s.Issues.Add(new PlanIssue
            {
                Severity = IssueSeverity.Error,
                Code = "PROCEEDS_INSUFFICIENT_FOR_COSTS",
                Message = $"拍卖/执行价款 {MoneyAllocator.ToCent(s.Case.GrossProceeds):0.00} 元不足以扣除全部费用 {assessedTotal:0.00} 元，费用已按比例受偿，无款项可向债权人分配；请核实成交价款与费用。"
            });
        }

        s.Trace.Add(new LegalTraceEntry
        {
            Step = "第一步：扣除执行费用与评估拍卖费用",
            Rule = "执行所得价款扣除执行费用（申请执行费、保全费等）及评估费、审计费、鉴定费、公告费、保管费、悬赏费、拍卖辅助费、出让金、过户税费、垫付费用等后再行分配。",
            Citation = $"{LegalRuleCatalog.SpcInterpretation} 第508条；《诉讼费用交纳办法》第14条；江苏高院参与分配指导意见第9条",
            Applied = $"共 {costs.Count} 项费用，核定合计 {assessedTotal:0.00} 元，实际扣除 {paidTotal:0.00} 元；扣费后可分配净额 {s.Available:0.00} 元。"
        });
        return (payments, assessedTotal, paidTotal);
    }

    // ───────────────────────── 通用同顺位比例阶段 ─────────────────────────

    private static void AllocateProRataStage(WaterfallState s, List<CreditorClaim> claims,
        string stageName, string citation, string ruleSummary)
    {
        if (claims.Count == 0) return;

        var eligible = claims.Select(c => c.EligiblePriorityAmount).ToList();
        var totalEligible = MoneyAllocator.Sum(eligible);
        var budgetBefore = s.Available;
        decimal[] alloc;
        bool fullyPaid;

        if (s.Available <= 0)
        {
            alloc = new decimal[claims.Count];
            fullyPaid = false;
        }
        else if (totalEligible <= s.Available)
        {
            alloc = eligible.ToArray();
            fullyPaid = true;
            s.Available = MoneyAllocator.ToCent(s.Available - totalEligible);
        }
        else
        {
            alloc = MoneyAllocator.AllocateByWeights(eligible, s.Available).ToArray();
            fullyPaid = false;
            s.Available = MoneyAllocator.ToCent(s.Available - MoneyAllocator.Sum(alloc));
        }

        for (var i = 0; i < claims.Count; i++)
        {
            var c = claims[i];
            var amount = MoneyAllocator.ToCent(alloc[i]);
            var ratio = eligible[i] > 0 ? Math.Round(amount / eligible[i], 6) : 0m;
            string basis;
            if (budgetBefore <= 0 || amount == 0)
                basis = $"{stageName}：本阶段排在前序顺位之后，可分配价款已用尽，本次分配 0.00 元，未获偿部分依法继续执行。";
            else if (fullyPaid)
                basis = $"{stageName}：优先债权范围 {eligible[i]:0.00} 元，可供分配款充足，足额受偿 {amount:0.00} 元。";
            else
                basis = $"{stageName}：同顺位债权合计 {totalEligible:0.00} 元，本阶段可分配 {budgetBefore:0.00} 元，按债权额比例受偿（比例约 {ratio:P2}），分得 {amount:0.00} 元。";

            s.Lines.Add(new AllocationLine
            {
                CreditorId = c.CreditorId,
                CreditorName = c.CreditorName,
                Kind = c.Kind,
                Stage = stageName,
                ClaimAmount = MoneyAllocator.ToCent(c.ClaimAmount),
                EligibleAmount = eligible[i],
                Ratio = ratio,
                AllocatedAmount = amount,
                UnpaidAmount = Math.Max(0m, MoneyAllocator.ToCent(c.ClaimAmount - amount)),
                Basis = basis
            });
        }

        s.Trace.Add(new LegalTraceEntry
        {
            Step = $"顺位阶段：{stageName}",
            Rule = ruleSummary + "；同一顺位债权不足清偿的，按比例分配。",
            Citation = citation,
            Applied = $"{claims.Count} 笔债权纳入本阶段，债权额合计 {totalEligible:0.00} 元，阶段预算 {budgetBefore:0.00} 元，" +
                      (fullyPaid ? "全部足额受偿。" : $"按比例分配，本阶段分出 {MoneyAllocator.Sum(alloc):0.00} 元。")
        });
    }

    // ───────────────────────── 抵押权登记顺位 ─────────────────────────

    private sealed class MortgageGroup
    {
        public required string Key { get; init; }
        public required List<CreditorClaim> Claims { get; init; }
        public required int SortKind { get; init; }   // 0=显式顺位 1=登记时间 2=登记信息不明 3=未登记
        public required long SortValue { get; init; }
        public required string Label { get; init; }
    }

    private static void AllocateMortgageStage(WaterfallState s, List<CreditorClaim> mortgages)
    {
        if (mortgages.Count == 0) return;

        var groupMap = new Dictionary<string, MortgageGroup>();
        var keyOrder = new List<string>();
        var mixedRanking = false;

        foreach (var c in mortgages)
        {
            var m = c.Mortgage;
            var registered = m?.IsRegistered ?? true;
            string key;
            int sortKind;
            long sortValue;
            string label;

            if (!registered)
            {
                key = "UNREGISTERED";
                sortKind = 3;
                sortValue = 0;
                label = "未登记抵押（按债权比例）";
            }
            else if (m?.RegistrationRank is { } rank)
            {
                key = $"RANK:{rank}";
                sortKind = 0;
                sortValue = rank;
                label = $"抵押登记第{rank}顺位";
                if (m.RegistrationTime is not null) mixedRanking = true;
            }
            else if (m?.RegistrationTime is { } t)
            {
                key = $"TIME:{t.UtcTicks}";
                sortKind = 1;
                sortValue = t.UtcTicks;
                label = $"抵押登记时间 {t.LocalDateTime:yyyy-MM-dd}";
            }
            else
            {
                key = "UNKNOWN_REGISTERED";
                sortKind = 2;
                sortValue = 0;
                label = "抵押登记顺位不明";
            }

            if (!groupMap.TryGetValue(key, out var g))
            {
                g = new MortgageGroup { Key = key, Claims = [], SortKind = sortKind, SortValue = sortValue, Label = label };
                groupMap[key] = g;
                keyOrder.Add(key);
            }
            g.Claims.Add(c);
        }

        if (mixedRanking)
            s.Issues.Add(new PlanIssue { Severity = IssueSeverity.Info, Code = "MORTGAGE_RANK_MIXED", Message = "部分抵押权同时填写了显式顺位与登记时间，引擎以显式顺位为准排序，请核对登记簿。" });

        var groups = keyOrder.Select(k => groupMap[k])
            .OrderBy(g => g.SortKind)
            .ThenBy(g => g.SortValue)
            .ToList();

        var rankSeq = 0;
        var totalMortgagePaid = 0m;
        foreach (var g in groups)
        {
            rankSeq++;
            var claimsInGroup = g.Claims;
            var eligible = claimsInGroup.Select(c => c.EligiblePriorityAmount).ToList();
            var totalEligible = MoneyAllocator.Sum(eligible);
            var budgetBefore = s.Available;
            decimal[] alloc;
            bool fullyPaid;

            if (s.Available <= 0)
            {
                alloc = new decimal[claimsInGroup.Count];
                fullyPaid = false;
            }
            else if (totalEligible <= s.Available)
            {
                alloc = eligible.ToArray();
                fullyPaid = true;
                s.Available = MoneyAllocator.ToCent(s.Available - totalEligible);
            }
            else
            {
                alloc = MoneyAllocator.AllocateByWeights(eligible, s.Available).ToArray();
                fullyPaid = false;
                s.Available = MoneyAllocator.ToCent(s.Available - MoneyAllocator.Sum(alloc));
            }

            totalMortgagePaid += MoneyAllocator.Sum(alloc);

            foreach (var (c, i) in claimsInGroup.Select((c, i) => (c, i)))
            {
                var amount = MoneyAllocator.ToCent(alloc[i]);
                var ratio = eligible[i] > 0 ? Math.Round(amount / eligible[i], 6) : 0m;
                string basis;
                if (budgetBefore <= 0 || amount == 0)
                    basis = $"{g.Label}：前序抵押顺位已将价款分配完毕，本顺位本次受偿 0.00 元。";
                else if (fullyPaid)
                    basis = $"{g.Label}：优先受偿范围 {eligible[i]:0.00} 元，足额受偿 {amount:0.00} 元（抵押权优先于普通债权）。";
                else if (claimsInGroup.Count > 1)
                    basis = $"{g.Label}（同一登记顺位共 {claimsInGroup.Count} 笔抵押）：该顺位可分配 {budgetBefore:0.00} 元，按各抵押优先债权额比例受偿（比例约 {ratio:P2}），分得 {amount:0.00} 元。";
                else
                    basis = $"{g.Label}：抵押优先债权 {eligible[i]:0.00} 元，本顺位可分配 {budgetBefore:0.00} 元，不足部分按 {ratio:P2} 受偿 {amount:0.00} 元，剩余抵押债权依抵押物/被执行人其他财产继续执行。";

                s.Lines.Add(new AllocationLine
                {
                    CreditorId = c.CreditorId,
                    CreditorName = c.CreditorName,
                    Kind = ClaimKind.Mortgage,
                    Stage = $"担保物权·抵押权（{g.Label}）",
                    ClaimAmount = MoneyAllocator.ToCent(c.ClaimAmount),
                    EligibleAmount = eligible[i],
                    Rank = rankSeq,
                    Ratio = ratio,
                    AllocatedAmount = amount,
                    UnpaidAmount = Math.Max(0m, MoneyAllocator.ToCent(c.ClaimAmount - amount)),
                    Basis = basis
                });
            }
        }

        s.Trace.Add(new LegalTraceEntry
        {
            Step = "顺位阶段：抵押权（按登记先后）",
            Rule = "同一财产上数个抵押权，已登记的按登记时间先后清偿，同一顺位按债权比例；已登记先于未登记；未登记按比例。",
            Citation = "《中华人民共和国民法典》第414条、第389条",
            Applied = $"{mortgages.Count} 笔抵押债权分为 {groups.Count} 个顺位组，抵押阶段共分配 {totalMortgagePaid:0.00} 元。"
        });
    }

    // ───────────────────────── 普通债权：三种模式 ─────────────────────────

    private static void AllocateOrdinaryStage(WaterfallState s, List<CreditorClaim> ordinary, DistributionMode mode)
    {
        if (ordinary.Count == 0) return;

        switch (mode)
        {
            case DistributionMode.Participation:
                AllocateParticipationOrdinary(s, ordinary);
                break;
            case DistributionMode.EnterpriseSeizureOrder:
                AllocateSeizureOrder(s, ordinary);
                break;
            case DistributionMode.EnterpriseBankruptcy:
                AllocateProRataStage(s, ordinary, "普通破产债权（按比例）",
                    "《企业破产法》第113条第1款第3项",
                    "普通破产债权同一顺序不足清偿的，按比例分配");
                break;
        }
    }

    /// <summary>
    /// 参与分配路径：普通债权原则上按比例；最先查封/查控贡献债权人在
    /// “其纯比例应得款 × 配置比例（硬上限20%）＋绝对额上限”内适当多分，
    /// 多分款在普通债权池内由其余普通债权人按比例让渡，池总额始终不变。
    /// </summary>
    private static void AllocateParticipationOrdinary(WaterfallState s, List<CreditorClaim> claims)
    {
        var opt = s.Options;
        var budget = MoneyAllocator.ToCent(s.Available);
        var n = claims.Count;
        var claimAmounts = claims.Select(c => MoneyAllocator.ToCent(c.ClaimAmount)).ToList();
        var totalClaims = MoneyAllocator.Sum(claimAmounts);

        // 价款足以覆盖全部普通债权：全额受偿，无多分适用空间。
        if (budget >= totalClaims)
        {
            for (var i = 0; i < n; i++)
            {
                AddOrdinaryLine(s, claims[i], baseAmount: claimAmounts[i], bonus: 0m,
                    allocated: claimAmounts[i], ratio: 1m, recipient: false,
                    basis: $"普通债权额 {claimAmounts[i]:0.00} 元，普通债权可分配款充足，全额受偿。");
            }
            s.Available = MoneyAllocator.ToCent(budget - totalClaims);
            s.Trace.Add(OrdinaryTrace("普通债权（参与分配·全额）", claims, totalClaims, budget, 0m, "普通债权均足额受偿，首封多分无适用余地。"));
            return;
        }

        // 不足清偿：纯比例基准份额（最大余数法，合计恰为预算）。
        var baseAlloc = MoneyAllocator.AllocateByWeights(claimAmounts, budget).ToArray();
        var finalAlloc = (decimal[])baseAlloc.Clone();
        var bonusActual = new decimal[n];

        var recipients = SelectBonusRecipients(claims, opt, s.Issues);
        var recipientSet = recipients.ToHashSet();
        var bonusEffectiveRate = opt.FirstSeizureBonusRate;
        var bonusApplied = false;

        if (opt.EnableFirstSeizureBonus && recipients.Count > 0)
        {
            if (bonusEffectiveRate > DistributionOptions.LegalCapFirstSeizureBonusRate)
            {
                s.Issues.Add(new PlanIssue
                {
                    Severity = IssueSeverity.Warning,
                    Code = "BONUS_RATE_CLAMPED",
                    Message = $"首封多分比例配置为 {bonusEffectiveRate:P0}，超过参照上限 20%，引擎已按 20% 执行（江苏高院参与分配指导意见第10条）。"
                });
                bonusEffectiveRate = DistributionOptions.LegalCapFirstSeizureBonusRate;
            }

            var desired = new decimal[n];
            foreach (var idx in recipients)
            {
                var capByRate = MoneyAllocator.ToCent(baseAlloc[idx] * bonusEffectiveRate);
                var capAbsolute = opt.FirstSeizureBonusMaxAmount is { } maxAbs ? MoneyAllocator.ToCent(maxAbs) : decimal.MaxValue;
                var nominalBonus = Math.Min(capByRate, capAbsolute);
                desired[idx] = MoneyAllocator.ToCent(Math.Min(baseAlloc[idx] + nominalBonus, claimAmounts[idx]));
            }

            var sumDesired = MoneyAllocator.Sum(recipients.Select(i => desired[i]));
            if (sumDesired <= budget)
            {
                foreach (var idx in recipients)
                {
                    finalAlloc[idx] = desired[idx];
                    bonusActual[idx] = MoneyAllocator.ToCent(desired[idx] - baseAlloc[idx]);
                }

                var remainderPool = MoneyAllocator.ToCent(budget - sumDesired);
                var others = Enumerable.Range(0, n).Where(i => !recipientSet.Contains(i)).ToList();
                if (others.Count > 0)
                {
                    var shares = MoneyAllocator.AllocateByWeights(others.Select(i => claimAmounts[i]).ToList(), remainderPool);
                    for (var k = 0; k < others.Count; k++)
                        finalAlloc[others[k]] = shares[k];
                }
                else
                {
                    // 全部普通债权人均为受奖人：剩余池按债权额比例追加。
                    var shares = MoneyAllocator.AllocateByWeights(claimAmounts, remainderPool);
                    for (var i = 0; i < n; i++)
                        finalAlloc[i] = MoneyAllocator.ToCent(desired[i] + shares[i]);
                }
                bonusApplied = true;
            }
            else
            {
                // 多分目标总额超出普通债权池：受奖人在池内按目标额比例受偿，其余普通债权人本轮为0，出具提示。
                var shares = MoneyAllocator.AllocateByWeights(recipients.Select(i => desired[i]).ToList(), budget);
                for (var k = 0; k < recipients.Count; k++)
                {
                    var idx = recipients[k];
                    finalAlloc[idx] = shares[k];
                    bonusActual[idx] = Math.Max(0m, MoneyAllocator.ToCent(shares[k] - baseAlloc[idx]));
                }
                foreach (var i in Enumerable.Range(0, n).Where(i => !recipientSet.Contains(i)))
                    finalAlloc[i] = 0m;
                s.Issues.Add(new PlanIssue
                {
                    Severity = IssueSeverity.Info,
                    Code = "BONUS_POOL_CONSTRAINED",
                    Message = "首封/贡献债权人的多分目标总额超过普通债权可分配池，已在可分配池内按上限压缩，其余普通债权人本轮受偿为0。"
                });
                bonusApplied = true;
            }
        }

        var totalBonus = MoneyAllocator.Sum(bonusActual);
        for (var i = 0; i < n; i++)
        {
            var c = claims[i];
            var allocated = MoneyAllocator.ToCent(finalAlloc[i]);
            var ratio = claimAmounts[i] > 0 ? Math.Round(allocated / claimAmounts[i], 6) : 0m;
            var isRecipient = recipientSet.Contains(i);
            string basis;

            if (bonusApplied && isRecipient && bonusActual[i] > 0)
            {
                basis = $"普通债权按比例本应分得 {baseAlloc[i]:0.00} 元；因{BonusReasonText(c, s.Options, i, claims)}，" +
                        $"在其比例应得款 {bonusEffectiveRate:P0} 上限内适当多分 {bonusActual[i]:0.00} 元" +
                        (opt.FirstSeizureBonusMaxAmount is { } cap ? $"（绝对额上限 {cap:0.00} 元）" : "") +
                        $"，合计分配 {allocated:0.00} 元（受偿比例 {ratio:P2}）。";
            }
            else if (bonusApplied && isRecipient)
            {
                basis = $"普通债权按比例应得 {baseAlloc[i]:0.00} 元；多分受可分配池/债权额上限约束，实际分配 {allocated:0.00} 元。";
            }
            else if (bonusApplied)
            {
                basis = $"普通债权按债权额比例受偿，有效受偿比例约 {ratio:P2}，分得 {allocated:0.00} 元；" +
                        $"首封/贡献债权人依法规政策多分的资金在普通债权池内统筹（本池多分合计 {totalBonus:0.00} 元）。";
            }
            else
            {
                basis = $"普通债权合计 {totalClaims:0.00} 元，普通债权可分配 {budget:0.00} 元，" +
                        $"按各债权占全部普通债权额的比例受偿（比例约 {budget / totalClaims:P4}），分得 {allocated:0.00} 元。";
            }

            AddOrdinaryLine(s, c, baseAmount: baseAlloc[i], bonus: bonusActual[i], allocated: allocated,
                ratio: ratio, recipient: isRecipient && bonusActual[i] > 0, basis: basis);
        }

        s.Available = MoneyAllocator.ToCent(budget - MoneyAllocator.Sum(finalAlloc));
        s.Trace.Add(OrdinaryTrace("普通债权（参与分配·比例＋首封照顾）", claims, totalClaims, budget, totalBonus,
            opt.EnableFirstSeizureBonus && recipients.Count > 0
                ? $"认定首封/贡献受奖人 {recipients.Count} 名，多分合计 {totalBonus:0.00} 元，比例上限 {bonusEffectiveRate:P0}（硬上限20%）。"
                : "未适用首封多分（未开启或无符合条件的首封/贡献债权人）。"));
    }

    /// <summary>企业法人非破产路径（《民诉法解释》第514条）：普通债权按查封先后顺序，同时间/同序号同组按比例。</summary>
    private static void AllocateSeizureOrder(WaterfallState s, List<CreditorClaim> claims)
    {
        var groupMap = new Dictionary<string, SeizureGroup>();
        var keyOrder = new List<string>();

        foreach (var c in claims)
        {
            string key;
            int sortKind;
            long sortValue;
            string label;

            if (c.Seizure?.SeizureOrder is { } order)
            {
                key = $"O:{order}";
                sortKind = 0;
                sortValue = order;
                label = $"查封/扣押/冻结第{order}顺位";
            }
            else if (c.Seizure?.SeizureTime is { } t)
            {
                key = $"T:{t.UtcTicks}";
                sortKind = 1;
                sortValue = t.UtcTicks;
                label = $"查控时间 {t.LocalDateTime:yyyy-MM-dd}";
            }
            else
            {
                key = "NONE";
                sortKind = 2;
                sortValue = c.CreditorId.GetHashCode();
                label = "未载明查封时间/顺位";
                s.Issues.Add(new PlanIssue
                {
                    Severity = IssueSeverity.Warning,
                    Code = "SEIZURE_INFO_MISSING",
                    Message = $"普通债权人 {c.CreditorName} 未载明查封/扣押/冻结时间或顺位，已置于查封顺序最后一组，请核对查控裁定。",
                    CreditorId = c.CreditorId
                });
            }

            if (!groupMap.TryGetValue(key, out var g))
            {
                g = new SeizureGroup { Key = key, Claims = [], SortKind = sortKind, SortValue = sortValue, Label = label };
                groupMap[key] = g;
                keyOrder.Add(key);
            }
            g.Claims.Add(c);
        }

        var groups = keyOrder.Select(k => groupMap[k])
            .OrderBy(g => g.SortKind)
            .ThenBy(g => g.SortValue)
            .ToList();

        var rank = 0;
        var totalPaid = 0m;
        foreach (var g in groups)
        {
            rank++;
            var groupClaims = g.Claims;
            var amounts = groupClaims.Select(c => MoneyAllocator.ToCent(c.ClaimAmount)).ToList();
            var totalAmount = MoneyAllocator.Sum(amounts);
            var budgetBefore = s.Available;
            decimal[] alloc;
            bool fullyPaid;

            if (s.Available <= 0)
            {
                alloc = new decimal[groupClaims.Count];
                fullyPaid = false;
            }
            else if (totalAmount <= s.Available)
            {
                alloc = amounts.ToArray();
                fullyPaid = true;
                s.Available = MoneyAllocator.ToCent(s.Available - totalAmount);
            }
            else
            {
                alloc = MoneyAllocator.AllocateByWeights(amounts, s.Available).ToArray();
                fullyPaid = false;
                s.Available = MoneyAllocator.ToCent(s.Available - MoneyAllocator.Sum(alloc));
            }
            totalPaid += MoneyAllocator.Sum(alloc);

            foreach (var (c, i) in groupClaims.Select((c, i) => (c, i)))
            {
                var allocated = MoneyAllocator.ToCent(alloc[i]);
                var ratio = amounts[i] > 0 ? Math.Round(allocated / amounts[i], 6) : 0m;
                string basis;
                if (budgetBefore <= 0 || allocated == 0)
                    basis = $"{g.Label}：依《民诉法解释》第514条按查封先后清偿，本顺位之前的债权已用尽价款，本次受偿 0.00 元，可就被执行人其他财产继续执行。";
                else if (fullyPaid)
                    basis = $"{g.Label}：债权 {amounts[i]:0.00} 元，在本查封顺位优先足额受偿 {allocated:0.00} 元（企业法人不适用参与分配比例规则）。";
                else if (groupClaims.Count > 1)
                    basis = $"{g.Label}（同一查封时间/顺位共 {groupClaims.Count} 名债权人）：该组可分配 {budgetBefore:0.00} 元，组内按债权比例受偿（约 {ratio:P2}），分得 {allocated:0.00} 元。";
                else
                    basis = $"{g.Label}（最先查封普通债权人）：债权 {amounts[i]:0.00} 元，本顺位可分配 {budgetBefore:0.00} 元，依查封先后顺序受偿 {allocated:0.00} 元，未获偿 {Math.Max(0, amounts[i] - allocated):0.00} 元继续执行。";

                s.Lines.Add(new AllocationLine
                {
                    CreditorId = c.CreditorId,
                    CreditorName = c.CreditorName,
                    Kind = ClaimKind.Ordinary,
                    Stage = $"普通债权·查封先后顺序（{g.Label}）",
                    ClaimAmount = amounts[i],
                    EligibleAmount = amounts[i],
                    Rank = rank,
                    Ratio = ratio,
                    AllocatedAmount = allocated,
                    UnpaidAmount = Math.Max(0m, MoneyAllocator.ToCent(c.ClaimAmount - allocated)),
                    Basis = basis
                });
            }
        }

        s.Trace.Add(new LegalTraceEntry
        {
            Step = "普通债权：按查封先后顺序（企业法人路径）",
            Rule = "当事人不同意移送破产或破产法院不受理的，扣除执行费用及优先受偿债权后，普通债权按财产保全和执行中查封、扣押、冻结财产的先后顺序清偿。",
            Citation = LegalRuleCatalog.SpcInterpretation + " 第514条",
            Applied = $"{claims.Count} 笔普通债权分为 {groups.Count} 个查封顺位组，普通阶段共分配 {totalPaid:0.00} 元；首封债权人依顺位优先足额受偿（区别于个人参与分配的比例＋20%照顾）。"
        });
    }

    private sealed class SeizureGroup
    {
        public required string Key { get; init; }
        public required List<CreditorClaim> Claims { get; init; }
        public required int SortKind { get; init; }
        public required long SortValue { get; init; }
        public required string Label { get; init; }
    }

    /// <summary>
    /// 认定首封/贡献受奖债权人（返回 claims 索引，按查封先后排序）。
    /// 优先采用显式 <see cref="CreditorClaim.BonusReason"/>；未显式指定时，
    /// 在有查封信息的普通债权人中自动认定最早查封者为首封。
    /// </summary>
    private static List<int> SelectBonusRecipients(List<CreditorClaim> claims, DistributionOptions opt, List<PlanIssue> issues)
    {
        var result = new List<(int Index, BonusReason Reason, int SortKind, long SortValue)>();
        var autoFirstSealIndex = FindEarliestSealIndex(claims);

        for (var i = 0; i < claims.Count; i++)
        {
            var c = claims[i];
            var reason = c.BonusReason;
            if (reason is null or BonusReason.None && i == autoFirstSealIndex)
                reason = BonusReason.FirstSeizure;

            if (reason is null or BonusReason.None) continue;
            if (!opt.ApplyBonusToAllContributors && reason != BonusReason.FirstSeizure) continue;

            var (sortKind, sortValue) = SeizureSortKey(c, i);
            result.Add((i, reason.Value, sortKind, sortValue));
        }

        if (result.Count == 0 && autoFirstSealIndex is { } auto)
        {
            // 有查封信息但被选项配置排除等情形：仍提示自动认定结果。
            issues.Add(new PlanIssue
            {
                Severity = IssueSeverity.Info,
                Code = "FIRST_SEAL_NOT_BONUS",
                Message = $"最早查封的普通债权人 {claims[auto].CreditorName} 符合首封特征，但当前策略未开启多分或未纳入贡献类债权人，按纯比例分配。",
                CreditorId = claims[auto].CreditorId
            });
        }

        return result.OrderBy(x => x.SortKind).ThenBy(x => x.SortValue).ThenBy(x => x.Index)
            .Select(x => x.Index)
            .ToList();
    }

    private static int? FindEarliestSealIndex(List<CreditorClaim> claims)
    {
        int? best = null;
        int bestKind = int.MaxValue;
        long bestValue = long.MaxValue;
        for (var i = 0; i < claims.Count; i++)
        {
            if (claims[i].Seizure is null) continue;
            var (kind, value) = SeizureSortKey(claims[i], i);
            // 仅在“有明确查封序号/时间”的范围内认定首封；NONE 键（哈希）不参与自动首封。
            if (kind == 2) continue;
            if (kind < bestKind || (kind == bestKind && value < bestValue))
            {
                best = i;
                bestKind = kind;
                bestValue = value;
            }
        }
        return best;
    }

    private static (int SortKind, long SortValue) SeizureSortKey(CreditorClaim c, int index)
    {
        if (c.Seizure?.SeizureOrder is { } order) return (0, order);
        if (c.Seizure?.SeizureTime is { } t) return (1, t.UtcTicks);
        return (2, index);
    }

    private static string BonusReasonText(CreditorClaim c, DistributionOptions opt, int index, List<CreditorClaim> claims)
    {
        var reason = c.BonusReason;
        if (reason is null or BonusReason.None && FindEarliestSealIndex(claims) == index)
            reason = BonusReason.FirstSeizure;
        return reason switch
        {
            BonusReason.FirstSeizure => "其为最先申请查封/扣押/冻结该财产的首封债权人",
            BonusReason.PropertyClueProvided => "分配财产系根据其提供的财产线索查控所得",
            BonusReason.LitigationContribution => "分配财产系其通过撤销权诉讼、执行异议之诉、司法审计或悬赏执行等方式贡献查控所得",
            _ => "其对分配财产的查控具有贡献"
        };
    }

    private static void AddOrdinaryLine(WaterfallState s, CreditorClaim c, decimal baseAmount, decimal bonus,
        decimal allocated, decimal ratio, bool recipient, string basis)
    {
        s.Lines.Add(new AllocationLine
        {
            CreditorId = c.CreditorId,
            CreditorName = c.CreditorName,
            Kind = ClaimKind.Ordinary,
            Stage = "普通债权（参与分配·按比例＋首封/贡献照顾）",
            ClaimAmount = MoneyAllocator.ToCent(c.ClaimAmount),
            EligibleAmount = MoneyAllocator.ToCent(c.ClaimAmount),
            Ratio = ratio,
            BaseProRataAmount = MoneyAllocator.ToCent(baseAmount),
            BonusAmount = MoneyAllocator.ToCent(bonus),
            AllocatedAmount = MoneyAllocator.ToCent(allocated),
            UnpaidAmount = Math.Max(0m, MoneyAllocator.ToCent(c.ClaimAmount - allocated)),
            BonusRecipient = recipient,
            Basis = basis
        });
    }

    private static LegalTraceEntry OrdinaryTrace(string step, List<CreditorClaim> claims, decimal totalClaims,
        decimal budget, decimal totalBonus, string applied) => new()
    {
        Step = step,
        Rule = "普通债权原则上按其占全部申请参与分配债权数额的比例受偿；首封/查控贡献债权人可适当提高比例，原则上不超过其按比例应得款的20%。",
        Citation = LegalRuleCatalog.SpcInterpretation + " 第508条；江苏高院参与分配指导意见第10条",
        Applied = $"{claims.Count} 笔普通债权合计 {totalClaims:0.00} 元，普通池预算 {budget:0.00} 元，多分合计 {totalBonus:0.00} 元。{applied}"
    };

    // ───────────────────────── 异议提存 ─────────────────────────

    private static List<EscrowLine> ApplyEscrows(WaterfallState s)
    {
        var escrows = new List<EscrowLine>();
        var escrowedByCreditor = new Dictionary<string, decimal>();
        var seq = 0;

        foreach (var o in s.Case.Objections)
        {
            seq++;
            var escrowId = $"ESC-{seq:D3}-{o.ObjectionId}";
            var mode = o.CarvingMode ?? (o.TargetCreditorId is not null
                ? EscrowCarvingMode.FromTargetLine
                : EscrowCarvingMode.ProRataAcrossLines);
            var disputed = MoneyAllocator.ToCent(o.DisputedAmount);

            if (disputed <= 0)
            {
                s.Issues.Add(new PlanIssue { Severity = IssueSeverity.Warning, Code = "ESCROW_ZERO", Message = $"异议 {o.ObjectionId} 争议金额为0，未生成提存。" });
                continue;
            }

            if (mode == EscrowCarvingMode.ProRataAcrossLines)
            {
                var weights = s.Lines.Select(l => l.AllocatedAmount).ToList();
                var totalAllocated = MoneyAllocator.Sum(weights);
                var amount = Math.Min(disputed, totalAllocated);
                if (amount < disputed)
                    s.Issues.Add(new PlanIssue
                    {
                        Severity = IssueSeverity.Warning,
                        Code = "ESCROW_EXCEEDS_POOL",
                        Message = $"异议 {o.ObjectionId} 争议金额 {disputed:0.00} 元超过方案分配总额 {totalAllocated:0.00} 元，提存按可分配总额核定为 {amount:0.00} 元。"
                    });

                var shares = MoneyAllocator.AllocateByWeights(weights, amount);
                for (var i = 0; i < s.Lines.Count; i++)
                    s.Lines[i].EscrowedAmount = MoneyAllocator.ToCent(s.Lines[i].EscrowedAmount + shares[i]);

                escrows.Add(new EscrowLine
                {
                    EscrowId = escrowId,
                    ObjectionId = o.ObjectionId,
                    ObjectorCreditorId = o.ObjectorCreditorId,
                    TargetCreditorId = null,
                    Amount = amount,
                    CarvingMode = mode,
                    Reason = o.Reason,
                    EscrowAgency = s.Options.EscrowAgency
                });
            }
            else
            {
                var sourceId = mode == EscrowCarvingMode.FromTargetLine ? o.TargetCreditorId! : o.ObjectorCreditorId;
                var line = s.Lines.FirstOrDefault(l => l.CreditorId == sourceId);
                if (line is null)
                {
                    s.Issues.Add(new PlanIssue { Severity = IssueSeverity.Error, Code = "ESCROW_SOURCE_MISSING", Message = $"异议 {o.ObjectionId} 的提存来源债权人 {sourceId} 无分配行。" });
                    continue;
                }

                var already = escrowedByCreditor.GetValueOrDefault(sourceId);
                var capacity = MoneyAllocator.ToCent(line.AllocatedAmount - already);
                var amount = Math.Min(disputed, capacity);

                if (capacity <= 0)
                    s.Issues.Add(new PlanIssue { Severity = IssueSeverity.Error, Code = "ESCROW_NO_CAPACITY", Message = $"异议 {o.ObjectionId} 对应债权人 {line.CreditorName} 的方案分配额已全部被提存，无额外金额可供提存。" });
                else if (amount < disputed)
                    s.Issues.Add(new PlanIssue
                    {
                        Severity = IssueSeverity.Warning,
                        Code = "ESCROW_EXCEEDS_LINE",
                        Message = $"异议 {o.ObjectionId} 争议金额 {disputed:0.00} 元超过被异议债权人 {line.CreditorName} 的方案分配额（剩余可提存 {capacity:0.00} 元），提存核定为 {amount:0.00} 元；请按争议债权数额修正方案或调整提存金额。",
                        CreditorId = sourceId
                    });

                if (amount > 0)
                {
                    line.EscrowedAmount = MoneyAllocator.ToCent(line.EscrowedAmount + amount);
                    escrowedByCreditor[sourceId] = MoneyAllocator.ToCent(already + amount);
                    escrows.Add(new EscrowLine
                    {
                        EscrowId = escrowId,
                        ObjectionId = o.ObjectionId,
                        ObjectorCreditorId = o.ObjectorCreditorId,
                        TargetCreditorId = sourceId,
                        TargetCreditorName = line.CreditorName,
                        Amount = amount,
                        CarvingMode = mode,
                        Reason = o.Reason,
                        EscrowAgency = s.Options.EscrowAgency
                    });
                }
            }
        }

        foreach (var line in s.Lines)
            line.PaidNowAmount = MoneyAllocator.ToCent(line.AllocatedAmount - line.EscrowedAmount);

        if (escrows.Count > 0)
        {
            s.Trace.Add(new LegalTraceEntry
            {
                Step = "第六步：异议处理与争议款项提存",
                Rule = "对分配方案的书面异议应在收到方案之日起15日内提出；异议程序/异议之诉期间进行分配的，应提存与争议债权数额相应的款项，无争议部分照分。",
                Citation = LegalRuleCatalog.SpcInterpretation + " 第509条、第510条",
                Applied = $"{s.Case.Objections.Count} 项异议，核定提存 {MoneyAllocator.Sum(escrows.Select(e => e.Amount)):0.00} 元，" +
                          $"已生成 {escrows.Count} 笔提存记录；其余款项按方案向各债权人当期发放。"
            });
        }

        return escrows;
    }

    // ───────────────────────── 付款指令与勾稽 ─────────────────────────

    private static List<PaymentInstruction> BuildPayments(DistributionCase input,
        List<CostPayment> costPayments, List<AllocationLine> lines, string planId)
    {
        var payments = new List<PaymentInstruction>();
        var creditorNames = input.Creditors.ToDictionary(c => c.CreditorId, c => c.CreditorName);

        foreach (var cp in costPayments.Where(p => p.PaidAmount > 0))
        {
            var payeeId = cp.AdvancedByCreditorId ?? $"COST:{cp.CostId}";
            var payeeName = cp.AdvancedByCreditorId is { } adv && creditorNames.TryGetValue(adv, out var name)
                ? $"{name}（垫付费用）"
                : cp.Description;
            payments.Add(new PaymentInstruction
            {
                PaymentId = $"PAY-COST-{cp.CostId}",
                Kind = PaymentKind.Cost,
                PayeeId = payeeId,
                PayeeName = payeeName,
                Amount = cp.PaidAmount,
                Reference = $"执行/处置费用扣除：{cp.Category}"
            });
        }

        foreach (var line in lines.Where(l => l.PaidNowAmount > 0))
        {
            payments.Add(new PaymentInstruction
            {
                PaymentId = $"PAY-DIST-{line.CreditorId}",
                Kind = PaymentKind.Distribution,
                PayeeId = line.CreditorId,
                PayeeName = line.CreditorName,
                Amount = line.PaidNowAmount,
                Reference = $"分配方案 {planId} 无争议款项当期发放"
            });
        }

        return payments;
    }

    private static Reconciliation BuildReconciliation(DistributionCase input, decimal costsAssessed,
        decimal costsPaid, decimal netAfterCosts, List<AllocationLine> lines,
        List<EscrowLine> escrows, decimal surplus)
    {
        var gross = MoneyAllocator.ToCent(input.GrossProceeds);
        var unpaidCosts = Math.Max(0m, MoneyAllocator.ToCent(costsAssessed - costsPaid));
        var totalAllocated = MoneyAllocator.Sum(lines.Select(l => l.AllocatedAmount));
        var totalPaidNow = MoneyAllocator.Sum(lines.Select(l => l.PaidNowAmount));
        var totalEscrow = MoneyAllocator.Sum(escrows.Select(e => e.Amount));
        var lineEscrowSum = MoneyAllocator.Sum(lines.Select(l => l.EscrowedAmount));

        var checks = new List<string>
        {
            $"价款总额 {gross:0.00} = 费用实扣 {costsPaid:0.00} + 债权人方案分配 {totalAllocated:0.00} + 退还被执行人 {surplus:0.00}；差额 {gross - costsPaid - totalAllocated - surplus:0.00} 元。",
            $"方案分配 {totalAllocated:0.00} = 当期发放 {totalPaidNow:0.00} + 提存 {totalEscrow:0.00}；差额 {totalAllocated - totalPaidNow - totalEscrow:0.00} 元。",
            $"提存记录合计 {totalEscrow:0.00} = 分配行提存栏合计 {lineEscrowSum:0.00}；差额 {totalEscrow - lineEscrowSum:0.00} 元。",
            $"扣费后净额 {netAfterCosts:0.00} = 债权人分配 {totalAllocated:0.00} + 剩余退还 {surplus:0.00}；差额 {netAfterCosts - totalAllocated - surplus:0.00} 元。"
        };

        var balanced =
            Math.Abs(gross - costsPaid - totalAllocated - surplus) < 0.005m &&
            Math.Abs(totalAllocated - totalPaidNow - totalEscrow) < 0.005m &&
            Math.Abs(totalEscrow - lineEscrowSum) < 0.005m &&
            Math.Abs(netAfterCosts - totalAllocated - surplus) < 0.005m;

        return new Reconciliation
        {
            GrossProceeds = gross,
            TotalCostsAssessed = costsAssessed,
            TotalCostsPaid = costsPaid,
            UnpaidCosts = unpaidCosts,
            NetDistributable = MoneyAllocator.ToCent(netAfterCosts),
            TotalAllocated = totalAllocated,
            TotalPaidNow = totalPaidNow,
            TotalEscrowed = totalEscrow,
            SurplusToDebtor = surplus,
            IsBalanced = balanced,
            Checks = checks
        };
    }

    /// <summary>费用类别中文名称。</summary>
    public static string CostCategoryText(CostCategory category) => category switch
    {
        CostCategory.PreservationFee => "首查封案件保全费",
        CostCategory.ExecutionApplicationFee => "申请执行费",
        CostCategory.AppraisalFee => "评估费",
        CostCategory.AuditFee => "审计费",
        CostCategory.ForensicIdentificationFee => "鉴定费",
        CostCategory.AuctionAuxiliaryFee => "拍卖辅助费（拍卖佣金）",
        CostCategory.AnnouncementFee => "公告费",
        CostCategory.StorageFee => "保管费",
        CostCategory.RewardFee => "悬赏费",
        CostCategory.LandGrantFee => "土地使用权出让金",
        CostCategory.RegistrationTransferTax => "过户登记税费（被执行人负担部分）",
        CostCategory.CreditorAdvanceCost => "债权人垫付的处置必要费用",
        CostCategory.OtherNecessaryCost => "其他必要费用",
        _ => category.ToString()
    };

    private enum DistributionMode
    {
        Participation,
        EnterpriseSeizureOrder,
        EnterpriseBankruptcy
    }

    private sealed class WaterfallState
    {
        public required DistributionCase Case { get; init; }
        public required DistributionOptions Options { get; init; }
        public required List<PlanIssue> Issues { get; init; }
        public required List<LegalTraceEntry> Trace { get; init; }
        public required List<AllocationLine> Lines { get; init; }
        public decimal Available { get; set; }
    }
}
