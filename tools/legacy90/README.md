# 90 级旧高难收藏品的可选安全求解器

使用当前上游的 expert.net，保持默认 Advisor、插件和 CLI 入口不变。仅适用 90 级人物与 90 级非任务、固定三档、有奖励表的高难收藏品。其他用途继续调用原入口。插件未接入此入口。

## 调用

```csharp
var session = await LegacyCollectable.PrepareWarmAsync(data, planner, recipe, spec, tuning,
    delineations: charges, cancellation: preparationToken);
if (session == null) return;

// 每次动作已生效后，传入完整实际状态和剩余图纸。
var action = await session.NextAsync(state, charges, cancelQuality);
if (action == CraftAction.None) return;
```

每炉新建一个会话，串行请求，一步只取一次。等待期间若人物、配方、初始状态或图纸数量变化，丢弃失效结果。Prepare 返回 null 表示不适用或限额内找不到确定完工路线，调用方应停止自动制作。不要在框架线程同步等待。PrepareWarmAsync 在后台提前求首步排名，仅在状态和图纸数一致时复用。取消准备可能抛出 OperationCanceledException。NextAsync 的取消标记只用于放弃可选品质搜索，保留完工检查，无法承诺固定毫秒内返回。调用方仍需复查状态、技能可用性和剩余图纸。

## 决策

1. 开工前用同一个网络估算最高档和首档机会，去除时间折扣后分别达到 0.80、0.99 时走 NetworkLed。选择一次后保持到本炉结束。估计值未经概率校准。运行时不按配方 ID、CP 或装备表分流。
2. NetworkLed 采用上游收尾估值，逐一核验并复用已有路线。首档取得前关闭资源重估。拿到首档后，只允许网络候选中原始分差不超过 0.01 的动作参与资源调整。可证明升到最高档、即将提前完工和威胁完工时仍可干预。
3. 其余局面在收尾估值时检查可直接完工的技能，同时评估剩余资源和短程升档机会。在允许重估的中盘，若原建议的首档估计低于 0.90，只考虑近似同分且首档估计至少增加 0.02 的安全候选。默认 SafeBelow 为 10，NetworkLed 的 Pace 为 0.02，其余为 0，显式设置优先。
4. 保存必成路线，对可能失手的动作分别查成功和失败后继。需要时为原建议追加进展束搜索和条件树。每次收到实际状态重新验证退路。HasFallback 对传入状态检查已保存路线。模拟器覆盖范围外的状态、数据误差、执行延迟或断连都可能破坏前提。

## 离线复现

在仓库根目录用 .NET 10 运行。默认入口 `main` 和保护入口 `blend` 各用同一份模型、游戏数据和初始随机种子。首招不同后两条轨迹可进入不同局面。批量模拟默认图纸充足，专项检查另测零图纸、预热缓存失效和取消品质搜索。

```powershell
$env:DOTNET_TieredCompilation='0'
dotnet build tools/legacy90 -c Release -o out/legacy90
dotnet out/legacy90/legacy90.dll test
dotnet out/legacy90/legacy90.dll low main,blend 1000 10 low.csv
dotnet out/legacy90/legacy90.dll author main,blend 5000 10 author.csv
dotnet out/legacy90/legacy90.dll blind main,blend 1000 10 blind.csv
dotnet out/legacy90/legacy90.dll paper main,blend 16000 10 paper.csv
dotnet out/legacy90/legacy90.dll hold38 main,blend 256 10 hold38.csv
dotnet out/legacy90/legacy90.dll stress main,blend 128 10 stress.csv
dotnet out/legacy90/legacy90.dll latency main,blend 40 1 latency.csv
```

第三个参数是每套属性的炉数，第四个是工作线程上限。每个面板打印各入口的总数、每炉分、最高档炉数、完工无奖、未完工、拒开及平均步数。CSV 另存每一步的动作与耗时。除 latency 外，还枚举选中动作的即时成败和可达球色，检查对应后继的完工路线。遇到非法动作、超过步数限制、后继缺少路线时直接报错。

### 同种子结果

基线为 `6347487`，游戏数据版本 `2026.11.25.0000.0000`，expert.net 的 SHA-256 为 `47e4a3c6ea2a687f62d73c30edc467a601eec2a76d08b0ff746f5c95c33e9755`。按配方 TierWorth 换算，最高档 100 分，完工未到首档、未完工、拒开均计 0 分。按全部起点取平均。以下为 main → blend，两组均无拒开。

| 面板 | 每组炉数 | 每炉分 | 最高档炉数 | 完工无奖 | 未完工 | 平均步数 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 固定回归 | 12,000 | 97.0095 → 97.7867 | 9,533 → 9,606 | 1 → 27 | 110 → 0 | 51.39 → 60.96 |
| 作者配装逐题 | 16,000 | 98.6251 → 99.1341 | 14,744 → 14,521 | 0 → 5 | 116 → 0 | 46.48 → 49.67 |
| 新配装 | 4,096 | 95.2119 → 96.1782 | 2,658 → 2,798 | 4 → 22 | 42 → 0 | 56.38 → 72.09 |
| 合计 | 32,096 | 97.5855 → 98.2531 | 26,935 → 26,925 | 5 → 54 | 268 → 0 | 49.58 → 56.75 |

- 固定回归由 low、author、历史面板 blind 组成。paper 同样使用 3910/3830/632 的 90 级非专家，16 道配方各 1,000 炉，使用单独种子。hold38 为本轮独立的 16 套装备，每套 256 炉。代码公开后可作回归集。
- 以消耗一份材料衡量，零奖励合计从 273 炉降至 54 炉。代价是制作更慢、作者配装最高档率从 92.15% 降到 90.76%。按技能标称时长折算，总体每分钟收益从 53.52 分降至 46.38 分。
- 额外的 stress 面板强制概率技能失手并改变球色序列，每组 384 炉，不计入上表。未完工 192 → 0，完工无奖 0 → 222，每炉分 50.00 → 42.10。完工保护无法保证拿到首档。
- 这些数字仅描述模拟器中的样本。该入口适合优先保材料并愿意多用几步的场景，未接入默认自动制作流程。
