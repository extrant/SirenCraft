using SirenCraft.Core;
using SirenCraft.Solver;

static class GuardedTests
{
    static int passed;
    static void Check(string name, bool ok, string detail = "")
    {
        if (!ok) throw new InvalidOperationException($"{name} {detail}");
        passed++;
    }
    static void Equal<T>(string name, T actual, T expected) =>
        Check(name, Equals(actual, expected), $"得到 {actual}，应为 {expected}");
    public static void Main(string[] args)
    {
        var data = new GameData(Path.GetFullPath("data"));
        Native(data);
        var net = ValueNet.Load(Path.Combine(data.Directory, "solver", "expert.net"));
        var guarded = new GuardedSolver(net, "tools/guarded/models");
        int n = args.Length == 0 ? 1 : int.Parse(args[0]);
        if (n < 1) throw new ArgumentOutOfRangeException(nameof(args));
        foreach (int id in new[] { 33753, 34415, 34473, 34603, 34611, 34619, 35683, 35691 })
        {
            var r = data.Recipes[id];
            var crafter = id >= 35683 ? Crafter.FromTotal(new Stats(3910, 3830, 632), 90, false)
                : Crafter.FromTotal(new Stats(2690, 2600, 605), 80, false);
            var s = CraftFactory.Create(data, r, crafter);
            int top = s.Goal(r);
            var original = new Advisor(new Planner(net), r, s, top);
            int finished = 0, high = 0, prior = 0, protectedHigh = 0;
            for (int i = 0; i < n; i++)
            {
                ulong seed = (ulong)(1000000L * id + (long)i);
                var plain = Simulate(s, seed, st => original.Decide(st));
                if (plain.Progress >= s.MaxProgress)
                {
                    finished++;
                    if (plain.Quality >= top) high++;
                }
                var session = guarded.PrepareCollectable(r, s) ?? throw new Exception($"拒开 {id}");
                var result = Simulate(s, seed, st => session.Next(st));
                Check($"完工 {id}/{i}", result.Progress >= s.MaxProgress && session.UnverifiedSteps == 0);
                if (result.Quality >= top) protectedHigh++;
                if (result.Quality >= s.MinimumQuality) prior++;
            }
            Console.WriteLine($"{id} 原版完工 {finished}/{n} 最高档 {high}，保底版完工 {n}/{n} 任意档 {prior} 最高档 {protectedHigh}");
        }
        var recipe = data.Recipes[36208];
        var spec = CraftFactory.Create(data, recipe, Crafter.FromTotal(new Stats(4012, 3789, 485), 100, true));
        Check("禁用技能时不启用保底", guarded.PrepareHq(recipe, spec.With(banned: 1)) == null);
        foreach (bool fast in new[] { false, true })
        {
            var hq = guarded.PrepareHq(recipe, spec, fast) ?? throw new Exception("HQ 拒开");
            double elapsed = 0;
            try
            {
                var result = Simulate(spec, 24001234, st =>
                {
                    hq.ObserveElapsed(elapsed);
                    var move = hq.Next(st);
                    if (move != CraftAction.None) elapsed += ActionInfo.Of(move).Seconds + .1;
                    return move;
                });
                Check($"脚手架限时完工 {fast}", result.Progress >= spec.MaxProgress && elapsed < recipe.MissionSeconds);
            }
            finally { hq.StopAz(); }
        }
        var clock = guarded.PrepareHq(recipe, spec) ?? throw new Exception("计时测试拒开");
        var last = Simulator.Initial(spec) with { Step = 90, Progress = spec.MaxProgress - 1 };
        const CraftAction move = CraftAction.CarefulSynthesis;
        double boundary = recipe.MissionSeconds - ActionInfo.Of(move).Seconds - .6;
        clock.ObserveElapsed(boundary);
        Check("末步允许释放半秒预留", clock.CanCommitLast(last, [move]));
        Check("不能给两步释放预留", !clock.CanCommitLast(last, [move, move]));
        Check("不允许概率动作", !clock.CanCommitLast(last, [CraftAction.RapidSynthesis]));
        clock.ObserveElapsed(boundary + .001);
        Check("晚一毫秒拒绝末步", !clock.CanCommitLast(last, [move]));
        Console.WriteLine($"通过 {passed} 项");
    }
    private static CraftState Simulate(CraftSpec s, ulong seed, Func<CraftState, CraftAction> decide)
    {
        var x = Simulator.Initial(s);
        var rng = new Rng(seed);
        for (int step = 0; !Simulator.IsFinished(s, x); step++)
        {
            var a = decide(x);
            if (step >= 250 || a == CraftAction.None || Simulator.Check(s, x, a) != ActionError.None)
                throw new InvalidOperationException($"{seed} 第 {step} 步无法继续 {a}");
            x = Simulator.Step(s, x, a, ref rng);
        }
        return x;
    }

    private static CraftSpec Spec(int progress, int quality, int maxProgress = 10000, int maxQuality = 50000, int durability = 80) => new()
    {
        MaxProgress = maxProgress,
        MaxQuality = maxQuality,
        MaxDurability = durability,
        MaxCP = 700,
        BaseProgress = progress,
        BaseQuality = quality,
        Level = 100,
        Specialist = true,
        ConditionOdds = [1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0],
        GoodReturnsToNormal = true,
    };
    private static void Native(GameData data)
    {
        var s = Spec(300, 430, 1000, 4000, 40);
        var p = new Planner(new ValueNet());
        var x = new CraftState { Step = 8, Progress = 900, Quality = 1000, Durability = 10, CP = 32 };
        var hard = new ThresholdSession(p, s, 1400, []);
        var a = hard.Next(x);
        Equal("硬门槛只剩一按", a, CraftAction.DelicateSynthesis);
        Equal("进入三步精算", hard.ExactSearches, 1);
        var finished = Simulator.Apply(s, x, a, true, Condition.Normal);
        Equal("达标且完工", Simulator.Outcome(s.With(goal: 1400), finished), CraftOutcome.Completed);
        Equal("已完成不再动", hard.Next(finished), CraftAction.None);
        var grades = new ThresholdSession(p, s, 0, [2000, 1000, 2000, 0]);
        Equal("合并重复档位", grades.Grades, 2);
        Equal("剩一按保底", grades.Next(x, 3), CraftAction.BasicSynthesis);
        Equal("零 CP 仍可完工", grades.Next(x with { CP = 0 }), CraftAction.BasicSynthesis);
        var recipe = data.Recipes.Values.First(r => r.Collectable && !r.ScoredByQuality);
        var judge = new Advisor(p, recipe, s, 4000);
        var earned = new ThresholdSession(p, s, 0, [1000, 2000, 4000], beforeFirstGrade: judge);
        var early = x with { Quality = 0, Durability = 30, CP = 100 };
        Equal("未达一档沿用原策略", earned.Next(early), judge.Decide(early));
        Equal("未达一档但即将超时", earned.Next(early, 3), CraftAction.BasicSynthesis);
        Equal("达一档后只剩一按", earned.Next(x, 3), CraftAction.BasicSynthesis);
        var gate = new ThresholdSession(p, s, 1400, [], beforeFirstGrade: judge);
        Equal("保守模式硬门槛只剩一按", gate.Next(x), CraftAction.DelicateSynthesis);
        Equal("保守模式精确搜索次数", gate.ExactSearches, 1);
        Equal("技能保留给难件", MissionBudget.Allocate(1, [[.99, 1], [.3, .9]], true).Reserved, 1);
        Equal("难件先用", MissionBudget.Allocate(1, [[.3, .9], [.99, 1]], true).Reserved, 0);
        var b = MissionBudget.Allocate(2, [[.1, .8, .9], [.1, .8, .9]], false);
        Equal("重复件收益递减", b.Allowance, 1);
        var charged = x with { SteadyHandLeft = 2, MaterialMiracleLeft = 2 };
        Equal("扣留后可用", b.Limit(charged, 2).MaterialMiracleLeft, (byte)1);
        Equal("下一步不可重复借用", b.Limit(charged, 1).SteadyHandLeft, (byte)0);
        Equal("计时限制", MissionBudget.Horizon(10, 170, 80, 0, 100, false), 2);
        Equal("库存限制", MissionBudget.Horizon(2, double.PositiveInfinity, 80, 0, 100, false), 2);
        Equal("阶段刷新边界", MissionBudget.Horizon(10, 500, 80, 1500, 150, true), 1);
        Equal("无刷新不预支", MissionBudget.Horizon(10, 500, 80, 1500, 150, false), 6);
        var mission = s.With(goal: 4000, miracles: 4);
        var roll = new RollingBudget(p, mission, new MissionBudget(4, 3, 2), 100, 2000, 1000);
        var live = Simulator.Initial(mission);
        Equal("首步按原计划", roll.Update(live, 4, 240).MaterialMiracleLeft, (byte)1);
        Equal("没有下一炉时间立即释放", roll.Update(live, 4, 20).MaterialMiracleLeft, (byte)4);
        Equal("预留单向递减", roll.Released, 3);
        Equal("扣掉已用次数", roll.Update(live, 2, 18).MaterialMiracleLeft, (byte)2);
        Equal("不可借用未到账奖励", roll.Update(live, 0, 10).MaterialMiracleLeft, (byte)0);
        Equal("四次观测之间只有三次转移", roll.Stalled, 3);
        roll.Update(live, 0, 9);
        Equal("连续四步无进展", roll.Stalled, 4);
        roll.Update(live with { Quality = 10 }, 0, 8);
        Equal("品质推进后解除停滞", roll.Stalled, 0);
        var buffed = new RollingBudget(p, mission, new MissionBudget(4, 3, 2), 100, 0, 1000);
        buffed.Update(live, 4, 200);
        buffed.Update(live with { MaterialMiracleMs = 2000 }, 3, 20);
        Equal("生效期间不反复释放", buffed.Released, 0);
        var adaptive = new ThresholdSession(p, s, 0, [1000, 2000, 4000], beforeFirstGrade: judge, adaptive: true);
        Equal("自适应临期完工", adaptive.Next(x, 3), CraftAction.BasicSynthesis);
        Equal("自适应硬门槛", new ThresholdSession(p, s, 1400, [], adaptive: true).Next(x), CraftAction.DelicateSynthesis);
        var normal = Spec(288, 430);
        var protocol = normal.With(rules: RuleOptions.Default with { TruncateBeforeMalleable = true });
        var orb = x with { Condition = Condition.Malleable };
        Equal("原模拟器保留一次取整", Simulator.ProgressGain(normal, orb, CraftAction.BasicSynthesis), 518);
        Equal("评测器先取整再乘球色", Simulator.ProgressGain(protocol, orb, CraftAction.BasicSynthesis), 517);
        var total = new Stats(5200, 4870, 650);
        Equal("专精总属性不重复加成", Crafter.FromTotal(total, 100, true).Total, total);
        var last = Spec(288, 430, 7400, 26300, 80).With(rules: protocol.Rules);
        var near = new CraftState { Step = 36, Quality = 26300, CP = 31, Durability = 5, Progress = 7054, Condition = Condition.Primed };
        var rescue = new ThresholdSession(p, last, 0, [15000, 21000, 26300], adaptive: true);
        var chosen = rescue.Next(near);
        Check("还差346时拒绝只能推进345的最后一按", Simulator.Apply(last, near, chosen, true, Condition.Normal).Progress == 7400);
        var safe = new ThresholdSession(p, s, 1400, [], adaptive: true);
        Check("尚未达到品质门槛时保留进展", safe.RequireProgress(x));
        Equal("保进展时优先同时过品质线", safe.Next(x), CraftAction.DelicateSynthesis);
        var impossible = new ThresholdSession(p, s, 0, [1000, 2000], adaptive: true);
        Check("无必成路线拒开", !impossible.RequireProgress(x with { Progress = 0, CP = 0, Durability = 5 }));
        foreach (var condition in Enum.GetValues<Condition>())
        {
            var t = new ThresholdSession(p, s, 0, [1000, 2000, 4000], beforeFirstGrade: judge, adaptive: true);
            var current = x with { Condition = condition, Quality = 0, Durability = 5, CP = 0 };
            Check($"保底预检 {condition}", t.RequireProgress(current));
            for (int i = 0; i < 12 && !Simulator.IsFinished(s, current); i++)
            {
                var move = t.Next(current);
                if (move == CraftAction.None || Simulator.Check(s, current, move) != ActionError.None) break;
                current = Simulator.Apply(s, current, move, Simulator.SuccessRate(current, move) == 1, Condition.Normal);
            }
            Check($"最低档之前仍可完工 {condition}", current.Progress == s.MaxProgress);
        }
        var branchSpec = new CraftSpec
        {
            MaxProgress = 1000,
            MaxQuality = 4000,
            MaxDurability = 40,
            MaxCP = 550,
            BaseProgress = 300,
            BaseQuality = 430,
            Level = 80,
            Expert = true,
            GoodReturnsToNormal = false,
            ConditionOdds = [.5, .5, 0, 0, 0, 0, 0, 0, 0, 0, 0]
        };
        var tree = new SafetyTree(branchSpec, new FinishFrontier(branchSpec));
        var paths = new Dictionary<Condition, CraftAction[]>();
        var low = new CraftState { Step = 8, Progress = 100, CP = 13, Durability = 5, Condition = Condition.GoodOmen };
        Check("预兆后确认高品质", tree.Cover(low, CraftAction.Observe, true, paths) &&
            paths.Count == 1 && paths[Condition.Good].SequenceEqual(new[] { CraftAction.IntensiveSynthesis }));
        low.Condition = Condition.Normal;
        Check("不能赌随机高品质", !tree.Cover(low, CraftAction.Observe, true, paths) && paths.Count == 0);
        low.Progress = 740;
        Check("多球色保底覆盖", tree.Cover(low, CraftAction.Observe, true, paths) && paths.Count == 2);
        low.Durability = 10;
        Check("高速作业成功可完工", tree.Cover(low, CraftAction.RapidSynthesis, true, paths));
        Check("高速作业失败破损不可放行", !tree.Cover(low, CraftAction.RapidSynthesis, false, paths));
        var priced = MarginalPrice.At(p, branchSpec, low with { Durability = 1, CP = 0 });
        Check("零资源价格边界", priced.CP == 0 && priced.Wear == 0);
        var finishSpec = Spec(300, 430, 1000, 4000, 40);
        var counter = new PairedFinish(finishSpec, 100);
        var bank = new CraftState
        {
            Step = 20,
            Progress = 250,
            CP = 31,
            Durability = 21,
            Condition = Condition.Normal,
            InnerQuiet = 10
        };
        Check("比尔格后保留两次作业", counter.Cash(bank, 7800) > 0);
        Check("少一CP不能把两个资源下界分别取最小", counter.Cash(bank with { CP = 30 }, 7800) < 0);
        Check("少一点耐久不能多做一次作业", counter.Cash(bank with { Durability = 20 }, 7800) < 0);
        Check("少一毫秒不能接受三步方案", counter.Cash(bank, 7799) < 0);
        Check("成对收益下界排除单次幸运", PairedFinish.Lower([0, 0, 0, 30]) < 0);
        Check("稳定收益可保留", PairedFinish.Lower([3, 3, 3, 3]) == 3);
        Check("单样本不能认证", double.IsNegativeInfinity(PairedFinish.Lower([80])));
        Check("当前加工会挤占必需资源时兑现品质",
            counter.Decide(bank, CraftAction.BasicTouch, 20000, out var lower) == CraftAction.ByregotsBlessing && lower > 1);
        var quick = new PairedFinish(finishSpec, 100, true);
        Check("短作业证明保留耐久下界", quick.Cash(bank, 7800) > 0 &&
            quick.Cash(bank with { Durability = 20 }, 7800) < 0 && quick.Cash(bank with { CP = 30 }, 7800) < 0);
        var tail = new TailValue(new double[TailValue.Size]);
        var azModel = new AzModel(new double[AzModel.Size]);
        var azTree = new AzTree(finishSpec, azModel, 100);
        var inverse = new GradeReverse(finishSpec, 1000);
        var locked = inverse.Find(bank);
        Check("逆向规划给出确定达标路线", locked != null && locked.Need <= bank.Quality);
        var verifyGrade = bank;
        for (var t = locked; t != null && t.Move != CraftAction.None; t = t.Tail)
        {
            Check("反推路线动作有效", Simulator.Check(finishSpec, verifyGrade, t.Move) == ActionError.None &&
                Simulator.SuccessRate(verifyGrade, t.Move) == 1);
            verifyGrade = Simulator.Apply(finishSpec, verifyGrade, t.Move, true, Condition.Normal);
        }
        Check("反推完成进展且过档", verifyGrade.Progress >= finishSpec.MaxProgress && verifyGrade.Quality >= 1000);
        Check("耗尽逆向预算不能凭空达标", inverse.Find(bank, 0) == null);
        Check("耐久不足时不接受伪路线", inverse.Find(bank with { Durability = 1, CP = 0 }) == null);
        var noAdv = new AdvantageNet(new double[AdvantageNet.Size]);
        Check("无优势输入保持中性", noAdv.Predict(finishSpec, bank, 20000, CraftAction.Observe) == 0);
        var corrupt = new double[AdvantageNet.Size]; corrupt[0] = double.NaN;
        bool invalidPair = false;
        try { _ = new AdvantageNet(corrupt); } catch (InvalidDataException) { invalidPair = true; }
        Check("成对模型拒绝非有限权重", invalidPair);
        var timedValue = new HorizonModel(new double[HorizonModel.Size]);
        double baseHq = timedValue.Forecast(finishSpec, bank, 20000, out var farMass);
        Check("分层价值空权重", Math.Abs(farMass - 1d / 3) < 1e-8 &&
            Math.Abs(baseHq - CraftFactory.HqPercent(bank.Quality, finishSpec.MaxQuality)) < 1e-8);
        Check("已达最高档", timedValue.Grade(finishSpec, bank with { Quality = 3000 }, 3000) == 1);
        Check("未达最高档已结束", timedValue.Grade(finishSpec, bank with { Progress = 1000 }, 3000) == 0);
        var variable = new CraftOptions(finishSpec, timedValue, 100, azTree);
        Check("选项超时不发放估值", variable.Evaluate(bank, CraftAction.Observe, 20000, 0, 8).Samples == 0);
        var paid = variable.Evaluate(bank, CraftAction.ByregotsBlessing, 20000, long.MaxValue, 8);
        Check("兑现动作持续时间", paid.Samples == 8 && Math.Abs(paid.Seconds - 2.6) < 1e-5);
        var canceled = new FinishFrontier(finishSpec) { Clock = new ProofClock { Until = 1 } };
        bool interrupted = false;
        try { canceled.Budgets(bank); } catch (ProofExpired) { interrupted = true; }
        canceled.Clock = null;
        Check("中断不缓存无解", interrupted && canceled.Budgets(bank).Length > 0);
        var cutResources = new ResourcePlan(finishSpec) { Clock = new ProofClock { Until = 1 } };
        interrupted = false;
        var workBuffer = new CraftAction[28];
        try { cutResources.Find(bank, workBuffer, out _); } catch (ProofExpired) { interrupted = true; }
        cutResources.Clock = null;
        Check("中断后能重建完工证明", interrupted && cutResources.Find(bank, workBuffer, out _));
        var budgetClock = new ProofClock();
        budgetClock.Reset(1, 64);
        for (int it = 0; it < 64; it++) budgetClock.Check();
        Check("时间到但尚未用完最小证明工作量", !budgetClock.Expired);
        interrupted = false;
        try { budgetClock.Check(); } catch (ProofExpired) { interrupted = true; }
        Check("到达递归检查点中断", interrupted && budgetClock.Expired);
        budgetClock.Reset(0, 0);
        budgetClock.Check();
        Check("跨步中断标志重置", !budgetClock.Expired && budgetClock.Work == 0);
        var newPlan = new FinishPlan { Clock = new ProofClock { Until = 1 } };
        interrupted = false;
        try { newPlan.Find(finishSpec, bank, workBuffer, out _); } catch (ProofExpired) { interrupted = true; }
        newPlan.Clock = null;
        Check("深搜取消后可复用", interrupted && newPlan.Find(finishSpec, bank, workBuffer, out _));
        var newBeam = new ProgressBeam(finishSpec) { Clock = new ProofClock { Until = 1 } };
        interrupted = false;
        try { newBeam.Find(bank, workBuffer, out _); } catch (ProofExpired) { interrupted = true; }
        newBeam.Clock = null;
        Check("束搜索取消后可复用", interrupted && newBeam.Find(bank, workBuffer, out _));
        var root = azTree.Search(bank, 20000, 96)!;
        Check("根节点所有候选均验证并访问", root.Visits == 96 && root.Edges.Count > 1 &&
            root.Edges.All(e => e.Visits >= 1 && azTree.Safe(bank, e.Action, 20000)));
        Check("高速作业失败后耐久不足时不扩展", !azTree.Safe(bank with { Durability = 10 }, CraftAction.RapidSynthesis, 20000));
        Check("超预算的树不参与改招", azTree.Search(bank, 20000, 96, 0) == null);
        Check("时间分桶保守取整", AzCache.Bucket(9.99f) == 8000);
        var cache = new AzCache(finishSpec, azModel, 100);
        var observed = Simulator.Apply(finishSpec, bank, CraftAction.Observe, true, Condition.Normal);
        Check("安排跨步预搜索", cache.Schedule(bank, CraftAction.Observe, 20000));
        Check("预搜索与同步访问分布一致", SpinWait.SpinUntil(() => cache.Lookup(observed, 20000) != null, 2000) &&
            cache.Lookup(observed, 20000)!.Edges.Select(e => (e.Action, e.Visits, e.Q)).SequenceEqual(
                azTree.Search(observed, 20000, 96)!.Edges.Select(e => (e.Action, e.Visits, e.Q))));
        Check("时间和球色变化不能复用", cache.Lookup(observed, 18000) == null &&
            cache.Lookup(observed with { Condition = Condition.Good }, 20000) == null &&
            cache.Lookup(observed with { CP = 23 }, 20000) == null);
        cache.Stop();
        Check("结束时清空预搜索", cache.Lookup(observed, 20000) == null);
        bool invalidAz = false;
        try { _ = new AzModel(new double[4]); } catch (InvalidDataException) { invalidAz = true; }
        Check("策略价值模型维度校验", invalidAz);
        Check("无增益模型不能改变已有品质", tail.Predict(finishSpec, bank, 30) ==
            CraftFactory.HqPercent(bank.Quality, finishSpec.MaxQuality));
        var capped = new Continuation(finishSpec, tail, quick, 100);
        var late = capped.Compare(bank, CraftAction.BasicTouch, CraftAction.ByregotsBlessing, 20000,
            System.Diagnostics.Stopwatch.GetTimestamp() - System.Diagnostics.Stopwatch.Frequency, 1, 10);
        Check("搜索过期丢弃未完成样本", late.Exhausted && late.Pairs == 0 && !late.Take);
        var bankFull = bank with { Progress = finishSpec.MaxProgress, Quality = finishSpec.MaxQuality };
        Check("满品质终值", tail.Predict(finishSpec, bankFull, 0) == 100);
        bool rejected = false;
        try { _ = new TailValue([double.NaN]); } catch (InvalidDataException) { rejected = true; }
        Check("模型维度校验", rejected);
    }
}
