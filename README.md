# 执行款分配服务（ExecutionDistribution）

面向法院执行局的**执行款（拍卖/变卖价款）多债权人分配计算服务**，使用 C# / .NET 11 实现。
把题述的分配难点——费用先行扣除、抵押权登记顺位、同顺位比例、劳动报酬优先、首封普通债权人
适当多分（有上限）、企业与个人规则分叉、异议部分提存其余照分——全部实现为**确定性、可勾稽、
可测试**的计算引擎，并附带最小 API 宿主与 44 个 xUnit 测试。

> 所有金额使用 `decimal` 并结算到分（人民币两位小数）；比例分配尾差用**最大余数法**处理，
> 保证「价款 = 费用 + 分配 + 退还」「分配 = 当期发放 + 提存」等分毫不差（引擎内置勾稽校验）。

---

## 一、规则实现对照（需求 → 代码 → 法源）

| 业务规则 | 实现位置 | 法源/口径 |
|---|---|---|
| 先扣执行费用、评估拍卖费 | `DistributionEngine.ApplyCosts`（第一步）；费用类别 `CostCategory`（13 类，含申请执行费、保全费、评估/审计/鉴定/公告/保管/悬赏/拍卖辅助费、划拨土地出让金、过户税费、垫付费用） | 《民诉法解释》第508条；江苏高院参与分配指导意见第9条；《诉讼费用交纳办法》第14条（`ExecutionFeeCalculator` 实现累进费率） |
| 抵押权按登记先后顺位受偿 | `AllocateMortgageStage`：显式顺位 → 登记时间分组排序；同组同顺位 | 《民法典》第414条第1款第1项 |
| 同一顺位按比例 | 组内 `MoneyAllocator.AllocateByWeights`（最大余数法） | 《民法典》第414条；《民诉法解释》第508条 |
| 已登记先于未登记；未登记按比例 | 抵押分组 `SortKind`：显式顺位/登记时间 → 登记信息不明 → 未登记组 | 《民法典》第414条第1款第2、3项 |
| 建设工程价款优先于抵押权 | 独立前置阶段 `ConstructionPriority` | 《民法典》第807条；建工施工合同司法解释（一）第36条 |
| 劳动报酬优先于普通债权 | `LaborRemuneration` 独立优先阶段（工资、医疗伤残补助、抚恤、基本养老/医保、补偿金），先于普通债权按比例 | 《民诉法解释》第508条「应当优先受偿的债权」；《企业破产法》第113条第1款第1项；江苏高院指导意见第2、6条 |
| 普通债权同一顺序按比例 | `AllocateProRataStage` / 参与分配普通阶段基准份额 | 《民诉法解释》第508条 |
| 最先查封的普通债权人适当多分、有上限 | `AllocateParticipationOrdinary` + `SelectBonusRecipients`；默认比例 **20% 硬上限**（`DistributionOptions.LegalCapFirstSeizureBonusRate`），另支持绝对额上限 | 江苏高院《关于正确理解和适用参与分配制度的指导意见》（2020-03-17）第10条：「原则上不超过其按债权比例分配时应分得款项的20%」。**该 20% 属省级法院司法政策裁量尺度，非司法解释强制规定**，故参数可配置、引擎强制不超过 20%；其他辖区按本地细则调整 `FirstSeizureBonusRate` |
| 多分资金的来源 | 受奖人按「基准比例份额＋ capped 奖金」定额定分，其余普通债权人在普通池内按债权比例分配剩余额；池总额不变；受奖人份额同时受其债权额与可分配池约束（极端大额首封场景自动压缩并出具 `BONUS_POOL_CONSTRAINED` 提示） | 分配法理 + 上述意见第10条「应考虑所涉债权及分配财产数额大小」 |
| 被执行人为公民/其他组织 → 参与分配 | `DebtorKind.NaturalPerson/OtherOrganization` → `DistributionMode.Participation`（比例＋首封照顾） | 《民诉法解释》第506、508条 |
| 被执行人为企业法人、不破产 → 按查封先后 | `DebtorKind.Enterprise` + `EnterprisePath.ExecutionSeizureOrder` → `AllocateSeizureOrder`：按查封序号/时间分组，**首封债权人就其债权额优先足额受偿**（远强于个人路径的 20% 照顾）；同时间/同序号同组按比例 | 《民诉法解释》第511–514条（尤其第514条） |
| 企业法人进入破产 → 法定瀑布 | `EnterprisePath.Bankruptcy`：扣费（破产费用/处置费用）→ 抵押别除（登记顺位）→ 职工债权 → 社保/税款（同段按比例）→ 普通破产债权按比例 | 《企业破产法》第109、113条；《民诉法解释》第511–513条 |
| 债权人对方案提出异议 → 被异议部分提存、其余照分 | `ApplyEscrows`：支持三种切割方式（从被异议行 / 从异议人行预留 / 全方案按比例分摊），生成 `EscrowLine` 与逐行 `EscrowedAmount/PaidNowAmount`；`DistributionService.ReleaseEscrow` 处理提存解除发放 | 《民诉法解释》第509、510条（15日书面异议；诉讼期间分配应提存与争议债权数额相应款项） |
| 方案与法源可追溯 | 每份方案含 `LegalTrace`（每步规则＋条文＋本案适用数字）与 `Issues`（提示/警告/错误） | 《民诉法解释》第509条方案应载明分配顺序、比例及数额 |

> 条文条号已按最高人民法院官网公布的现行文本核对（《民诉法解释》法释〔2022〕11号修正：
> 参与分配第506–508条、方案异议第509–510条、企业执转破第511–513条、企业按查封顺序第514条）。

---

## 二、分配瀑布（引擎执行顺序）

```
拍卖/执行到账价款 GrossProceeds
├─ 1. 扣除执行费用 + 评估/拍卖等处置费用（13 类 Cost）         ← 不足时费用按比例受偿并报 Error
│     净额 NetDistributable
├─ 2. 建设工程价款优先受偿权（若有，优先于抵押）              同阶段按比例
├─ 3. 抵押权：按登记顺位分组                                   民法典414
│     ├─ 第1顺位（显式序号/最早登记时间）→ 组内同顺位按比例
│     ├─ 第2顺位 …（前序足额后才有预算；不足则按比例）
│     └─ 未登记抵押（最后，组内按比例）
├─ 4. 劳动报酬/职工债权                                        阶段内按比例
├─ 5. 社保费用 + 税款                                         阶段内按比例
├─ 6. 其他法定优先权（船舶/航空器等）
└─ 7. 普通债权（按被执行人类型分流）
      ├─ 公民/其他组织：纯比例基准 → 首封/贡献债权人 20% 上限内多分
      │     （奖金 = min(基准份额×rate≤20%, 绝对额上限)；其余债权人分剩余池）
      ├─ 企业·不破产：按查封/扣押/冻结先后顺序，逐顺位足额；同顺位组内按比例
      └─ 企业·破产：普通破产债权按比例
      （全部足额后剩余 → SurplusToDebtor 退还被执行人）

异议处理（在方案分配行确定后）：
  对每项 Objection 按争议数额 DisputedAmount 切割提存 → EscrowLine
  分配行：PaidNow = Allocated − Escrowed；无争议部分生成付款指令照常发放
  异议终结/裁判后：ReleaseEscrow → 提存款发放给原权利人或法院指定的修正后收款人
```

输出 `DistributionPlan` 同时给出三个口径：**方案应分配 `AllocatedAmount`、其中提存 `EscrowedAmount`、
当期可发 `PaidNowAmount`**，以及费用付款、债权人付款、提存解除付款三类 `PaymentInstruction`。

---

## 三、项目结构

```
ExecutionDistribution.slnx
global.json                         # 固定 .NET 11 SDK
src/
├─ ExecutionDistribution.Core/       # 纯领域+引擎（无 Web 依赖，可被任意系统引用）
│  ├─ Domain/
│  │  ├─ Enums.cs                   # DebtorKind / ClaimKind / CostCategory / 异议与提存枚举
│  │  ├─ DistributionCase.cs         # DistributionCase / CreditorClaim / Cost / Objection / Options
│  │  └─ PlanIssue.cs
│  ├─ Legal/LegalRuleCatalog.cs     # 10 条规则的法源目录（/api/v1/legal-rules 同源）
│  ├─ Engine/
│  │  ├─ MoneyAllocator.cs          # decimal + 最大余数法尾差处理
│  │  ├─ ExecutionFeeCalculator.cs   # 诉讼费用交纳办法第14条执行费累进计算
│  │  └─ DistributionEngine.cs      # 核心瀑布引擎（无状态、线程安全）
│  ├─ Workflow/DistributionService.cs  # 应用门面：计算 / 登记异议重算 / 提存解除
│  ├─ Reporting/DistributionPlan.cs # 方案、分配行、提存行、付款指令、勾稽结果
│  └─ DistributionJson.cs           # 统一 JSON 契约（camelCase、枚举字符串、中文不转义）
└─ ExecutionDistribution.Api/       # ASP.NET Core Minimal API 宿主（内存存储，可替换为数据库）
   └─ Program.cs
tests/ExecutionDistribution.Tests/  # xUnit：44 个测试，含逐笔手算期望值与全规则勾稽矩阵
samples/bonus-scenario-request.json # 完整示例报文（个人+抵押外的首封加分+异议提存）
```

---

## 四、构建、测试与运行

要求：.NET SDK 11（本机已验证 `11.0.100`；`global.json` 允许 `latestFeature` 滚动）。

```bash
# 构建整个解决方案
dotnet build ExecutionDistribution.slnx

# 运行全部测试（44 个，覆盖每条规则的精确金额断言）
dotnet test tests/ExecutionDistribution.Tests/ExecutionDistribution.Tests.csproj

# 启动 API（默认 http://127.0.0.1:5180）
ASPNETCORE_URLS=http://127.0.0.1:5180 \
  dotnet run --project src/ExecutionDistribution.Api/ExecutionDistribution.Api.csproj

# 冒烟调用示例
curl -s -X POST http://127.0.0.1:5180/api/v1/plans \
  -H "Content-Type: application/json" \
  --data-binary @samples/bonus-scenario-request.json
```

示例场景（`samples/bonus-scenario-request.json`）的计算结果（已通过 HTTP 实测）：

- 价款 560,000 − 评估费 40,000 − 拍卖辅助费 20,000 = 普通债权池 **500,000**；
- 首封债权人 F（债权 100,000）纯比例基准 50,000，按 20% 上限多分 10,000 → 方案分 **60,000**；
- 乙（300,000）分 **146,666.67**、丙（600,000）分 **293,333.33**（1 分尾差按最大余数法归乙）；
- 乙对 F 的 10,000 多分提出异议 → **10,000 提存**（`ESC-001-OBJ-001`），F 当期发 50,000，
  乙、丙按方案照发；四项勾稽差额均为 0。

---

## 五、HTTP API

| 方法 | 路径 | 说明 |
|---|---|---|
| GET | `/health` | 健康检查 |
| GET | `/api/v1/legal-rules` | 规则与法源目录（10 条） |
| POST | `/api/v1/plans` | 提交 `{ "case": DistributionCase, "options": DistributionOptions? }`，返回 `DistributionPlan`（请求可直接带 `objections`） |
| POST | `/api/v1/plans/{planId}/objections` | 对已存方案登记异议并重新计算（返回**新 planId** 的方案，自动生成提存） |
| POST | `/api/v1/plans/{planId}/escrows/{escrowId}/release` | 提存解除发放；body `{ "payeeCreditorId"?: string, "note"?: string }`（总额分摊提存必须指定收款人） |
| GET | `/api/v1/plans/{planId}` | 读取已存方案 |

输入校验失败返回 **400** 与结构化 `issues`（如 `TARGET_NOT_FOUND`、`DUP_CREDITOR_ID`）。
API 当前用 `PlanStore` 内存字典存储（演示/单机）；生产部署只需把 `PlanStore` 替换为
数据库/案件系统持久化，并在 `Program.cs` 中注册即可，引擎与服务无需改动。

---

## 六、作为类库嵌入现有执行系统

```csharp
using ExecutionDistribution.Core.Domain;
using ExecutionDistribution.Core.Workflow;

var service = new DistributionService();                 // 无状态，可注册为单例
var plan = service.Calculate(distributionCase, DistributionOptions.Default);

// 业务流程：法院收到15日异议 → 登记异议重算（提存+其余照分）
var planWithEscrow = service.ApplyObjections(distributionCase, objections);

// 异议之诉裁判生效后解除提存
service.ReleaseEscrow(planWithEscrow, escrowId: planWithEscrow.Escrows[0].EscrowId,
    note: "(2026)XX民初999号判决驳回异议");
```

策略参数（`DistributionOptions`）可按本院/本省细则调整：

```csharp
new DistributionOptions
{
    EnableFirstSeizureBonus = true,
    FirstSeizureBonusRate = 0.20m,          // 配置超过20%时引擎自动压回20%并出 BONUS_RATE_CLAMPED 警告
    FirstSeizureBonusMaxAmount = 50_000m,  // 可选绝对额上限
    ApplyBonusToAllContributors = true     // 线索/诉讼贡献者是否同样享受
};
```

---

## 七、规则口径的重要说明（提请执行局审核）

1. **首封多分 20% 是政策裁量尺度，不是司法解释硬性规则。** 《民诉法解释》第508条对个人/其他组织
   仅规定普通债权「原则上按比例」；「适当多分、不超过比例应得款 20%」来自江苏高院指导意见第10条
   （同条还列举了提供线索、首封查控、撤销权/异议之诉/审计/悬赏等贡献情形）。本服务将其实现为
   **默认开启且不可突破 20% 比例上限**，但比例、绝对额、适用人群均可由 `DistributionOptions` 配置；
   若贵院所在辖区有不同指导标准，改参数即可，无需改引擎。
2. **企业法人不适用参与分配。** 企业路径下首封普通债权人依《民诉法解释》第514条享有的是
   **查封顺序优先（首封就其债权额优先足额）**，而非 20% 照顾；只有在「执转破」被受理后才切换为
   《企业破产法》第113条瀑布（职工债权→社保税款→普通债权比例）。引擎通过
   `DebtorKind` + `EnterprisePath` 显式分流，并在方案 `SchemeName`/`LegalTrace` 中写明适用制度。
3. **劳动报酬与抵押权的相对顺位**在不同程序中口径不同：破产路径下担保权人依别除权就担保物优先
   （第109条），职工债权在破产费用/共益债务之后按第113条优先于普通破产债权；参与分配/执行分配的
   统一价款池中，本服务按题述顺序将抵押登记顺位置于劳动报酬之前、劳动报酬优先于普通债权，
   与江苏高院意见第10条「（1）享有优先权、担保物权的债权依法定顺序受偿；（2）普通债权按比例」
   及「合理兼顾劳动债权人」的平衡思路一致。如贵院方案模板要求劳动债权先行，可在引擎阶段顺序上调整
   （`DistributionEngine.Calculate` 中阶段调用顺序集中可见）。
4. **异议程序是流程与计算的结合。** 引擎负责「争议数额→提存金额」的确定性切割与勾稽；
   15日异议期、通知未异议方、反对意见、分配方案异议之诉等**时限与文书流程**应由案件管理系统承载
   （`samples` 与 API 已提供状态挂钩点：`EscrowStatus.Held/Released` 与 release 端点）。
5. **提存金额以法院核定的「与争议债权数额相应的款项」为准**（`Objection.DisputedAmount`）；
   若该数额超过对应分配行，引擎按可提存容量核定并出具 `ESCROW_EXCEEDS_LINE` 警告，提示承办法官修正。

---

## 八、当前边界与生产化建议

本服务聚焦「分配金额计算」这一核心难点并已通过测试验证；接入真实办案系统时建议补齐：

- **债权额精算**：本金、一般债务利息/迟延履行期间加倍部分债务利息（《民诉法》第264条）、
  违约金、费用的截止日与分段计算（可在 `CreditorClaim.ClaimAmount` 之前增加利息计算器）；
- **多财产/特定物追踪**：当前以「同一执行款池」建模；若拍卖标的特定且抵押/建设工程优先权
  指向特定财产，应按财产分别建池、担保权在对应变价款内别除，再合并普通池；
- **税收优先权交叉**：《税收征管法》第45条「欠税发生在抵押之前的税收优先于抵押」的时间交叉
  排序（当前税款作为独立优先阶段，未实现与抵押的时间交织）；
- **破产细分**：破产费用与共益债务的逐笔认定、别除权超额/不足部分转入普通债权；
- **工程价款优先范围**：依建工司法解释（一）第40–42条，优先范围不含逾期利息、违约金、损害赔偿金，
  且行使期限为 18 个月；
- **安全与审计**：API 增加法院统一身份认证/权限、操作审计日志、方案版本与电子签章文书生成；
- **持久化**：替换 `PlanStore` 为数据库，保留每次方案版本与异议/提存流水；
- **额外汇总**：分配方案裁定书/送达回证、各债权人收款账户与发放批次、提存凭证对接。

测试与构建状态：`dotnet build ExecutionDistribution.slnx` 0 错误；
`dotnet test` **44/44 通过**；API 已用示例报文完成创建方案、异议重算、提存解除、400 校验的
真实 HTTP 冒烟验证。
