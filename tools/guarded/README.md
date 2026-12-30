# 高难配方保底求解实验

这是可选的 .NET 10 求解库。已有的 CLI、插件和训练程序不引用它。主网络仍读取仓库的 `data/solver/expert.net`，训练入口和权重均未修改。

## 复测

在仓库根目录运行。第一条命令做规则、保底路径、任务预算和计时边界检查，另跑 8 个收藏品和两次限时 HQ。第二条把每个收藏品的配对模拟扩展到 32 炉。

```sh
dotnet run --project tools/guarded -c Release
dotnet run --project tools/guarded -c Release -- 32
```

配方、属性、种子和比较逻辑在 [Program.cs](Program.cs)。每对都从相同初始状态和 RNG 种子开始，动作不同后随机路径可分叉。对照使用默认 Advisor。只模拟已满足开工条件后的制作过程，不检查背包、食品、任务解锁等游戏前置条件。采样和估值使用当前上游的相应规则。时间片到期时采用已有安全候选，因此不同硬件和负载可能导致结果波动。

## 接入

为调用方添加对 `src/SirenCraft.Guarded/SirenCraft.Guarded.csproj` 的项目引用。命名空间与现有求解器相同。进程内可共享模型，每炉创建独立会话，不要跨炉复用会话的后缀或时钟。

```cs
var solver = new GuardedSolver(net, "tools/guarded/models");
var session = solver.PrepareCollectable(recipe, spec);
if (session == null) return;  // 当前配置不支持或未能证明有完工路径
var action = session.Next(observed);
```

- `PrepareCollectable` 面向没有硬性品质门槛的普通高难收藏品。每步先保存一条完成进展的路线，概率动作要检查成功和失败两边。最高档估计机会低于 10% 时把低档重新纳入评分。保住进展仍可能低于最低兑换档。
- `PrepareHq` 用于 100 级、初始品质为零的高难 HQ 单件。计时任务在每次 `Next` 前用 `ObserveElapsed` 传入从开工算起的实际累计秒数，在结束或中止时调用 `StopAz()`。默认保留较大的搜索量，传入 `lowLatency: true` 可给排序和完工证明分别限时。限时属于软预算，可能牺牲 HQ。末步最多释放 500 ms 预留，仅接受一步必定完工的制作动作。
- 先用真实装备、配方和权限验证可开工性。两个入口对禁用技能的配置返回 null。已开工后每步重新读取状态并检查合法性，遇到 `CraftAction.None` 时停止自动动作并交给调用方处理。模拟无法涵盖服务器拒绝、外部状态变化和网络超时。
- `MissionBudget` 和 `RollingBudget` 负责多件任务的资源分摊。调用方负责传入剩余时间和实际可用次数。这里没有接入游戏 UI 或外部评测器的任务调度协议。

## 模型与修改位置

|文件|作用|
|---|---|
|ThresholdSession、FinishPlan、SafetyTree|完工路径与分支复核|
|GradeReverse、RollingGrade|逆向查找可达档位、比较分歧动作的后续制作|
|HqSession、Anytime、ProofClock、StoppingPolicy|保存可中断搜索前的安全候选，核对末步时间|
|models/grade.json、credit.json、duel.json|收藏品估值和配对模拟统计|
|models/setup.bin、portfolio.json、gain.json|比尔格准备动作、开局策略和剩余时间收益|
|models/az.json、duration.json、advantage.json、erm.json|HQ 续搜和时长、候选动作估值|

模型为本地模拟实验的推理快照，使用自己的辅助模型，未替换仓库的网络。二进制表由 SetupPolicy 保存，只有格式标记和浮点值。实验训练脚本、历史轨迹和外部 bench 适配器不在本项目内。模型由调用方显式指定路径，测试不需要联网。

收藏品最多每炉比较 4 个分歧点。每个点并行评估两个已通过保底检查的动作，使用 5 对随机流，每条最多 72 步。至少两对占优且没有一对变差才允许切换。超时或证据不足时保留当前选择。模拟分数只参与排序，实际提交还会检查完工路径。
