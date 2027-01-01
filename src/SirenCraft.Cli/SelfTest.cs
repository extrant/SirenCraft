using System.Text.Json;
using SirenCraft.Core;
using SirenCraft.Solver;

/// <summary>不依赖外部参考的自检：数据完整、属性对得上公布值、规则的已知数值、随机制作不越界。</summary>
static class SelfTest
{
    private static int _failed, _passed;

    private static void Check(string name, bool ok, string detail = "")
    {
        if (ok) _passed++; else { _failed++; Console.WriteLine($"失败 {name} {detail}"); }
    }

    private static void Equal<T>(string name, T actual, T expected) => Check(name, Equals(actual, expected), $"得到 {actual}，应为 {expected}");

    /// <param name="only">只跑这一组，不填就全跑</param>
    public static int Run(GameData data, string? only = null)
    {
        foreach (var (name, test) in new (string, Action)[] { ("Tables", () => Tables(data)), ("Skills", () => Skills(data)), ("Wiring", () => Wiring(data)), ("Presets", () => Presets(data)), ("Rules", () => Rules()), ("AllRecipes", () => AllRecipes(data)), ("Facility", () => Facility(data)), ("StatNeeds", () => StatNeeds(data)), ("Fuzz", () => Fuzz(data)), ("Known", () => Known(data)), ("LastMiracle", () => LastMiracle(data)), ("Tracker", () => Tracker(data)), ("Service", () => Service(data)), ("Live", () => Live(data)), ("Mission", () => Mission(data)), ("Sharing", () => Sharing(data)), ("Hurried", () => Hurried(data)), ("Auto", () => Auto(data)), ("Records", () => Records(data)), ("Materials", () => Materials(data)), ("Tunings", () => Tunings(data)), ("Macro", () => Macro(data)) })
            if (only == null || name.Equals(only, StringComparison.OrdinalIgnoreCase)) test();
        Check("有东西可测", _passed > 0, only == null ? "" : $"没有叫 {only} 的一组");
        Console.WriteLine($"自检：通过 {_passed}，失败 {_failed}");
        return _failed == 0 ? 0 : 1;
    }

    /// <summary>算宏：品质上限不能低估，不然会扔掉好路线；防黑球的保底和已知的最好结果对得上。</summary>
    /// <summary>
    /// 技能数值还和记下那些标准答案时一样。游戏改了数值，算出来的最好结果当然会变，这时只查规则，不比答案；
    /// 重新核对过标准答案以后，把这里换成新的指纹。
    /// </summary>
    private static readonly bool Recorded = Fingerprint() == "B900D72F90F19707";
    private static string Fingerprint()
    {
        var all = string.Join('\n', ActionInfo.All.ToArray().Select(a => $"{a} {string.Join(',', Enumerable.Range(1, 100).Select(l => (ActionInfo.ProgressAt(l, a.Action), ActionInfo.QualityAt(l, a.Action), ActionInfo.TurnsAt(l, a.Action))))}"));
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(all)))[..16];
    }

    private static void Macro(GameData data)
    {
        var rng = new Rng(20261231);
        var recipes = data.Recipes.Values.Where(r => r.RequiredStatus == 0).ToArray();
        int low = 0, looked = 0, macros = 0, same = 0, other = 0;
        for (var i = 0; i < 60; i++)
        {
            var r = recipes[(int)(rng.NextDouble() * recipes.Length)];
            CraftSpec s;
            try { s = CraftFactory.Create(data, r, Crafter.FromTotal(new(4000 + (int)(rng.NextDouble() * 1800), 3900 + (int)(rng.NextDouble() * 1700), 400 + (int)(rng.NextDouble() * 380)), 100, i % 4 == 3)); } catch (NotSupportedException) { continue; }
            if (s.MaxQuality == 0 || s.TrainedEyeAllowed) continue;
            var start = Simulator.Initial(s);
            foreach (var black in new[] { false, true })
            {
                var bound = new MacroBound(s, start, black);
                var exact = new MacroExact(s, start, black, bound);
                if (exact.Sweep(s.MaxQuality, -1, 20, 60) is { } good) Follow(s, start, black, bound, good);
                for (var k = 0; k < 300; k++)
                {
                    var (st, path) = (start, new List<CraftAction>());
                    while (!Simulator.IsFinished(s, st) && path.Count < 50)
                    {
                        var can = ActionInfo.All.ToArray().Where(a => MacroSolver.Certain(s, st, a.Action)).ToArray();
                        if (can.Length == 0) break;
                        path.Add(can[(int)(rng.NextDouble() * can.Length)].Action);
                        st = Simulator.Apply(s, st, path[^1], true, Condition.Normal);
                    }
                    // 宇宙稳手和秘诀精确搜索不用，起手技能也只放在第一个
                    if (path.Contains(CraftAction.SteadyHand)) continue;
                    if (!path.Exists(a => a is CraftAction.FinalAppraisal or CraftAction.TricksOfTheTrade) && path.FindLastIndex(a => a is CraftAction.MuscleMemory or CraftAction.Reflect) <= 0)
                    {
                        same++;
                        var (now, at) = (start, new MacroSolver.Low(start.Quality, MacroSolver.Low.Never, MacroSolver.Low.Never));
                        foreach (var a in path) { if (black) at = at.After(s, now, a); now = Simulator.Apply(s, now, a, true, Condition.Normal); if (!black) at = new(now.Quality, MacroSolver.Low.Never, MacroSolver.Low.Never); }
                        if (exact.Replay(path) != (now.Progress, now.Durability, now.CP, at)) { other++; if (other < 4) Console.WriteLine($"{r.Name} {string.Join(' ', path)}：{exact.Replay(path)}，应为 {(now.Progress, now.Durability, now.CP, at)}"); }
                    }
                    if (st.Progress >= s.MaxProgress) Follow(s, start, black, bound, path);
                }
            }
        }
        Check("查表的规则和模拟器一样", other == 0 && same > 800, $"{same} 条里有 {other} 条不一样");
        Check("上限没有低估过", low == 0, $"{looked} 处里有 {low} 处");
        Check("上限测到了足够多的宏", macros > 200, $"只有 {macros} 条");

        if (!Recorded) Console.WriteLine($"技能数值变了（指纹 {Fingerprint()}），指环那条已知最好的宏没有核对");
        // 宫廷爱人咏咒指环，初期品质 5140：最坏时最多保住 19966（和 raphael-rs 算出来的一样），不防时能满
        var ring = CraftFactory.Create(data, data.Recipes[37910], Crafter.FromTotal(new(5702, 5707, 780), 100, false));
        var from = Simulator.Initial(ring); from.Quality = 5140;
        foreach (var (black, want) in new[] { (true, 19966), (false, 21200) })
        {
            var table = new MacroBound(ring, from, black);
            if (Recorded) Check("上限不低于已知最好的", table.Most(from, from.Quality, int.MaxValue, int.MaxValue) >= want);
            var path = new MacroExact(ring, from, black, table).Sweep(ring.MaxQuality, -1, 1000, 60);
            var plan = path == null ? null : new MacroSolver(null!, ring, from, black).Run(path);
            Check("算宏走得完", plan != null && plan.End.Progress >= ring.MaxProgress);
            if (!Recorded) continue;
            var got = plan == null ? 0 : black ? plan.Worst : plan.End.Quality;
            Check(black ? "防黑球接近最好" : "不防时做满", got <= want && got >= want * .985, $"{got}，最好 {want}");
        }

        void Follow(CraftSpec s, CraftState st, bool black, MacroBound bound, IReadOnlyList<CraftAction> path)
        {
            var now = new MacroSolver.Low(st.Quality, MacroSolver.Low.Never, MacroSolver.Low.Never);
            var tops = new List<float>();
            foreach (var a in path)
            {
                tops.Add(bound.Most(st, now.Normal, now.Excellent, now.Poor));
                var to = Simulator.Apply(s, st, a, true, Condition.Normal);
                now = black ? now.After(s, st, a) : new(to.Quality, MacroSolver.Low.Never, MacroSolver.Low.Never);
                if (black) to.Quality = now.Min;
                st = to;
            }
            if (s.Specialist) return;
            macros++; looked += tops.Count;
            // 单精度累加，留一点点余地
            low += tops.Count(t => Math.Min(t, s.MaxQuality) < st.Quality - 1);
        }
    }

    /// <summary>插件只看得到界面上的数值：随机制作，检查能否由前后两次画面认出技能，并还原看不到的部分。</summary>
    private static void Tracker(GameData data)
    {
        var rng = new Rng(20261229);
        var recipes = data.Recipes.Values.ToArray();
        int steps = 0, unknown = 0, hidden = 0, blind = 0, rounded = 0, misread = 0;
        for (var i = 0; i < 4000; i++)
        {
            var r = recipes[(int)(rng.NextDouble() * recipes.Length)];
            CraftSpec s;
            try { s = CraftFactory.Create(data, r, Crafter.FromTotal(new(5300, 5100, 640), 100, rng.NextDouble() < 0.5)); } catch (NotSupportedException) { continue; }
            var st = Simulator.Initial(s);
            var guess = st;
            while (!Simulator.IsFinished(s, st) && st.Step < 60)
            {
                var usable = ActionInfo.All.ToArray().Where(a => Simulator.Check(s, st, a.Action) == ActionError.None).ToArray();
                if (usable.Length == 0) break;
                var a = usable[(int)(rng.NextDouble() * usable.Length)].Action;
                var before = st;
                st = Simulator.Step(s, st, a, ref rng);
                var seen = CraftTracker.Visible(st) with { MaterialMiracleMs = st.MaterialMiracleMs };
                var found = CraftTracker.Advance(s, before, seen, a);
                steps++;
                if (found.Action == CraftAction.None) unknown++;
                else if (!Simulator.IsFinished(s, st) && found.State != st) hidden++;
                // 游戏的品质和推演差 1 时也要认得出，并以游戏的为准
                if (st.Quality > before.Quality && st.Quality < s.MaxQuality)
                {
                    rounded++;
                    var off = seen with { Quality = seen.Quality + (steps % 2 == 0 ? 1 : -1) };
                    var near = CraftTracker.Advance(s, before, off, a);
                    if (near.Action == CraftAction.None || near.State.Quality != off.Quality) misread++;
                }
                // 不给提示、并且一路沿用自己认出来的状态
                guess = CraftTracker.Advance(s, guess, seen).State;
                if (!Simulator.IsFinished(s, st) && guess != st) blind++;
            }
        }
        Check("认出每一步", unknown == 0, $"{unknown}/{steps} 步认不出");
        Check("品质差 1 也认得出", rounded > 0 && misread == 0, $"{misread}/{rounded} 步认不出");
        Check("还原看不到的状态", hidden == 0, $"{hidden}/{steps} 步还原错");
        Console.WriteLine($"按键识别：{steps} 步，认不出 {unknown}，按提示还原错 {hidden}；完全不给提示时隐藏状态有出入 {100.0 * blind / steps:0.00}%");
    }

    /// <summary>奇迹之材快到时间时用设计变动，又抽到同样的球色：看不出变化，但不能当成又用了一次奇迹之材。</summary>
    private static void LastMiracle(GameData data)
    {
        var who = new SolveRequest { Recipe = 38219, Craftsmanship = 5700, Control = 5600, Cp = 650, Specialist = true };
        var service = SolveService.Load(data.Directory);
        var s = service.Prepare(who).Spec;
        var (live, st, time) = (new LiveCraft(service, background: false), Simulator.Initial(s), 1000L);
        void See(bool busy, int frames) { for (var i = 0; i < frames; i++) live.Update(new(who, CraftTracker.Visible(st) with { MaterialMiracleMs = st.MaterialMiracleMs }, (s.MaxProgress, s.MaxQuality, s.MaxDurability), busy, 6, true, null, time += 16)); }
        void Use(CraftAction a) { See(true, 5); st = Simulator.Apply(s, st, a, true, st.Condition); See(false, 60); }
        See(false, 5);
        Use(CraftAction.MaterialMiracle);
        while (st.MaterialMiracleMs > 5000) Use(CraftAction.Observe);
        Use(CraftAction.CarefulObservation);
        Check("奇迹之材快结束时的设计变动", st is { MaterialMiracleMs: > 0, MaterialMiracleLeft: 1 } && live.State == st, $"实际 {st} 剩 {st.MaterialMiracleLeft} 次，以为 {live.State} 剩 {live.State.MaterialMiracleLeft} 次");
    }

    /// <summary>判断“这个人物有没有这个技能”的规则只能有一份说法：说用不了的，模拟器在任何局面都要拒绝。</summary>
    private static void Known(GameData data)
    {
        var rng = new Rng(20261230);
        var recipes = data.Recipes.Values.ToArray();
        int steps = 0, wrong = 0;
        var used = new HashSet<CraftAction>();
        for (var i = 0; i < 6000; i++)
        {
            var r = recipes[rng.Next(recipes.Length)];
            CraftSpec s;
            try { s = CraftFactory.Create(data, r, new Crafter { Level = 1 + rng.Next(Resources.TopLevel), Gear = new(3000 + rng.Next(3000), 3000 + rng.Next(3000), 400 + rng.Next(400)), Specialist = rng.Next(2) == 0, ManipulationUnlocked = rng.Next(3) > 0 }); } catch (NotSupportedException) { continue; }
            s = s.With(banned: rng.Next(3) == 0 ? 0 : 1UL << (1 + rng.Next(ActionInfo.Count)) | 1UL << (1 + rng.Next(ActionInfo.Count)), miracles: rng.Next(2), steadyHands: rng.Next(3));
            var st = Simulator.Initial(s);
            while (!Simulator.IsFinished(s, st) && st.Step < 40)
            {
                var usable = ActionInfo.All.ToArray().Where(a => Simulator.Check(s, st, a.Action) == ActionError.None).Select(a => a.Action).ToArray();
                steps++;
                wrong += usable.Count(a => !s.CanUse(a));
                if (usable.Length == 0) break;
                var a = usable[rng.Next(usable.Length)];
                used.Add(a);
                st = Simulator.Step(s, st, a, ref rng);
            }
        }
        Check("用不了的技能不会放行", steps > 10000 && wrong == 0, $"{wrong} 次，共 {steps} 步");
        Check("每个技能都测到了", used.Count == ActionInfo.All.Length, string.Join(" ", ActionInfo.All.ToArray().Where(a => !used.Contains(a.Action)).Select(a => a.Name)));
    }

    /// <summary>跨插件接口：JSON 进出、连续打完一次制作、出错时给出说明。</summary>
    private static void Service(GameData data)
    {
        // 状态里每一项都填上不同的数，经过接口的格式转一圈，一项都不能丢：加了新增益却忘了接口，这里会报
        object full = new CraftState();
        var fields = typeof(CraftState).GetFields();
        for (var i = 0; i < fields.Length; i++)
            fields[i].SetValue(full, fields[i].FieldType == typeof(bool) ? true : fields[i].FieldType.IsEnum ? Enum.ToObject(fields[i].FieldType, 1) : Convert.ChangeType(i + 1, fields[i].FieldType));
        object back = JsonSerializer.Deserialize<StateDto>(JsonSerializer.Serialize(StateDto.From((CraftState)full), SolveService.Json), SolveService.Json)!.ToState();
        foreach (var f in fields) Check($"接口带上了 {f.Name}", Equals(f.GetValue(full), f.GetValue(back)));
        var service = SolveService.Load(data.Directory);
        SolveReply Ask(string json) => JsonSerializer.Deserialize<SolveReply>(service.Solve(json), SolveService.Json)!;
        const string Who = "\"craftsmanship\":5700,\"control\":5600,\"cp\":650,\"level\":100";
        foreach (var bad in new[] { "", "null", "[]", "{", "{\"recipe\":-1," + Who + "}", "{\"recipe\":38253}", "{\"recipe\":38253," + Who + ",\"state\":{\"condition\":\"乱写\"}}" })
            Check($"错误请求 {bad}", Ask(bad) is { Ok: false, Error.Length: > 0 });
        var finished = 0;
        foreach (var (id, _, _) in data.Suite)
        {
            if (!service.CanSolve(id)) continue;
            var request = new SolveRequest { Recipe = id, Craftsmanship = 5700, Control = 5600, Cp = 650, Specialist = true };
            var (r, s, _) = service.Prepare(request);
            var st = Simulator.Initial(s);
            var rng = new Rng((ulong)id);
            while (!Simulator.IsFinished(s, st) && st.Step < 200)
            {
                var reply = Ask(JsonSerializer.Serialize(request with { State = StateDto.From(st) }, SolveService.Json));
                if (!reply.Ok) { Check($"{id} 第 {st.Step} 步", false, reply.Error!); break; }
                Check($"{id} 技能编号", data.ActionOf(reply.ActionId) == reply.Action && reply.ActionId == data.ActionId(reply.Action, r.Job));
                Check($"{id} 技能可用", Simulator.Check(s, st, reply.Action) == ActionError.None, $"第 {st.Step} 步 {reply.Name}");
                st = Simulator.Step(s, st, reply.Action, ref rng);
            }
            if (Simulator.Outcome(s, st) == CraftOutcome.Completed) finished++;
        }
        Console.WriteLine($"求解接口：{data.Suite.Count} 个代表配方各做一次，做成 {finished}");
        // 收藏品低于最低档算没做成：选"做完就行"、自己填的目标太低，都要至少做到最低档
        var (low, sold) = (0, 0);
        foreach (var r in data.Recipes.Values.Where(r => r.Collectable && r.RequiredQuality == 0).OrderBy(r => r.Id).Where((_, i) => i % 50 == 0))
            foreach (var request in new[] { new SolveRequest { Goal = Aim.Finish }, new SolveRequest { Quality = 1 } })
            {
                var (_, s, advisor) = service.Prepare(request with { Recipe = r.Id, Craftsmanship = 5700, Control = 5600, Cp = 650 });
                var (st, rng) = (Simulator.Initial(s), new Rng((ulong)r.Id));
                while (!Simulator.IsFinished(s, st) && st.Step < 200) st = Simulator.Step(s, st, advisor.Decide(st), ref rng);
                sold++;
                if (Simulator.Outcome(s, st) == CraftOutcome.BelowRequirement) low++;
            }
        Check("收藏品至少做到最低档", low == 0 && sold > 0, $"{low}/{sold}");
        foreach (var level in new[] { 20, 60, 70, 89, 90, 100 })
        {
            var r = data.Recipes.Values.First(r => !r.ExpertFlag && r.CanHq && data.RecipeLevels[r.RecipeLevel].Level == level);
            double Good(double given) => service.Prepare(new() { Recipe = r.Id, Level = level, Craftsmanship = 5700, Control = 5600, Cp = 650, GoodChance = given }).Spec.ConditionOdds[(int)Condition.Good];
            Check($"{level} 级普通配方的高品质概率", Good(0) == SolveService.UsualGoodChance && Good(0.3) == 0.3, $"{Good(0)}");
        }
        Parallel.For(0, 200, i => Check2(service, i));
        static void Check2(SolveService x, int i)
        {
            var q = new SolveRequest { Recipe = i % 2 == 0 ? 38253 : 35499, Craftsmanship = 5700, Control = 5600, Cp = 650 };
            if (!x.Solve(q).Ok) throw new InvalidOperationException("并发求解出错");
        }
    }

    /// <summary>假装是游戏：按 60 帧喂画面，技能执行中数值先变、增益晚几帧才变，有时不听建议自己乱按。</summary>
    private static void Live(GameData data)
    {
        var service = SolveService.Load(data.Directory);
        var rng = new Rng(7);
        int wrong = 0, presses = 0, ended = 0, mismatched = 0, crafts = 0, missing = 0, miracles = 0, overdrawn = 0, views = 0;
        var phases = new int[3];
        var live = new LiveCraft(service, background: false) { Analyse = true, SearchDepth = 2 };
        live.Ended += o => { ended++; if (o != _expected) mismatched++; };
        long time = 1000;
        foreach (var (id, _, _) in data.Suite)
        {
            if (!service.CanSolve(id)) continue;
            for (var round = 0; round < 5; round++)
            {
                crafts++;
                var who = new SolveRequest { Recipe = id, Craftsmanship = 5700, Control = 5600, Cp = 650, Specialist = round % 2 == 0 };
                var (r, s, _) = service.Prepare(who);
                var st = Simulator.Initial(s);
                var (tick, done) = (0, 0.0);
                // 能工巧匠图纸从 0 到 5 张都试，用一次专家技能少一张
                var sheets = crafts % 6;
                bool Costs(CraftAction x) => x is CraftAction.CarefulObservation or CraftAction.HeartAndSoul or CraftAction.QuickInnovation;
                // 奇迹之材的倒计时每帧都在走
                Sighting See(in CraftState x, bool busy) => new(who, CraftTracker.Visible(x) with { MaterialMiracleMs = x.MaterialMiracleMs > 0 ? Math.Max(1, x.MaterialMiracleMs - tick++ % 50 * 16) : 0 }, (s.MaxProgress, s.MaxQuality, s.MaxDurability), busy, sheets, true, null, time += 16);
                // 界面刚打开时制作力晚几帧才回满
                for (var i = 0; i < 5; i++) live.Update(See(st with { CP = 3 }, false));
                for (var i = 0; i < 3; i++) live.Update(See(st, false));
                if (!live.FromStart) missing++;
                while (!Simulator.IsFinished(s, st) && st.Step < 200)
                {
                    miracles += st.MaterialMiracleMs > 0 ? 1 : 0;
                    if (live.State with { MaterialMiracleMs = 0 } != st with { MaterialMiracleMs = 0 } || live.State.MaterialMiracleMs > 0 != st.MaterialMiracleMs > 0) { wrong++; break; }
                    if (live.Advice is not { Ok: true } advice) { missing++; break; }
                    if (live.Game is { } playing) { if (playing.Done < done || playing.Done > 1) views++; done = playing.Done; phases[(int)Phases.Of(done)]++; }
                    var a = advice.Action;
                    if (Costs(a) && sheets == 0) overdrawn++;
                    if (live.ShortOfDelineations != (sheets < Advisor.SpecialistUses(st))) overdrawn++;
                    if (round == 4 && rng.NextDouble() < 0.3)
                    {
                        var usable = ActionInfo.All.ToArray().Where(x => Simulator.Check(s, st, x.Action) == ActionError.None && !(Costs(x.Action) && sheets == 0)).ToArray();
                        a = usable[rng.Next(usable.Length)].Action;
                    }
                    var before = st;
                    st = Simulator.Step(s, st, a, ref rng);
                    if (Costs(a)) sheets--;
                    presses++;
                    for (var i = 0; i < 5; i++) live.Update(See(before, true));
                    // 数值先到，增益和球色还是旧的；动作标记有时比增益先结束
                    var half = before with { Progress = st.Progress, Quality = st.Quality, Durability = st.Durability, CP = st.CP, Step = st.Step };
                    var late = rng.NextDouble() < 0.3;
                    if (!Simulator.IsFinished(s, st)) for (var i = 0; i < 6; i++) live.Update(See(half, !late || i < 3));
                    // 技能之间隔约一秒，设计变动抽到同样球色时要靠这段时间认出来
                    for (var i = 0; i < 60; i++) live.Update(See(st, false));
                }
                _expected = Simulator.Outcome(s, st);
                live.Update(null);
                if (live.Game is not { } game) { views++; continue; }
                if (game.Done != 1 || game.Outcome != _expected || game.Quality != st.Quality || game.Looks.Count != game.Steps.Count) views++;
                foreach (var x in game.Looks.Values)
                    if (x.Win < 0 || x.Made > 1 || x.Win > x.Made || x.Lines.Length == 0 || x.Lines.Any(l => l.Actions.Length == 0) || x.Tiers.Zip(x.Tiers.Skip(1)).Any(t => t.First.Chance < t.Second.Chance)) views++;
                foreach (var (i, loss) in game.Losses) if (loss is < 0 or > 1 || game.Steps[i].Action == game.Steps[i].Suggested) views++;
            }
        }
        Check("逐帧跟踪状态一致", wrong == 0 && missing == 0, $"{wrong} 局跟丢，{missing} 局没有建议");
        Check("前期、中期、后期都有份", phases.All(x => x > presses / 6), string.Join("/", phases));
        Check("局面分析完整且合理", views == 0, $"{views} 处");
        Check("专家技能不超过图纸张数", overdrawn == 0, $"{overdrawn} 次");
        Check("每局都有结果且正确", ended == crafts && mismatched == 0, $"{ended}/{crafts}，结果不符 {mismatched}");
        Console.WriteLine($"前期 / 中期 / 后期的步数：{string.Join(" / ", phases)}");
        Console.WriteLine($"逐帧跟踪：{crafts} 局 {presses} 次按键（奇迹之材期间 {miracles} 次），跟丢 {wrong}，没有建议 {missing}，结果不符 {mismatched}");
    }
    /// <summary>制作记录：写进去的读回来一样，按记录能重放出同样的结果；坏行和旧格式不影响别的，写不进去不出错。</summary>
    private static void Records(GameData data)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"sirencraft-{Guid.NewGuid():N}");
        try
        {
            var service = SolveService.Load(data.Directory);
            var failures = 0;
            var log = new CraftLog(dir, "测试", _ => failures++);
            var kept = new List<(CraftSpec Spec, LiveStep[] Steps, CraftOutcome Outcome)>();
            foreach (var (id, stopAt) in new[] { (38253, 999), (37703, 999), (37703, 3) }) // 最后一局做到一半就关掉
            {
                var who = new SolveRequest { Recipe = id, Level = data.RecipeLevels[data.Recipes[id].RecipeLevel].Level, Craftsmanship = 5853, Control = 5469, Cp = 664, Specialist = true };
                var s = service.Prepare(who).Spec;
                var (live, st, rng, time) = (new LiveCraft(service, background: false), Simulator.Initial(s), new Rng(5), 1000L);
                live.Ended += o => { kept.Add((s, [.. live.Steps], o)); log.Save(data, live, o, auto: true); };
                void See(bool busy, int frames) { for (var i = 0; i < frames; i++) live.Update(new(who, CraftTracker.Visible(st), (s.MaxProgress, s.MaxQuality, s.MaxDurability), busy, 0, true, null, time += 16)); }
                See(false, 5);
                for (var k = 0; k < stopAt && !Simulator.IsFinished(s, st) && live.Advice is { Ok: true } a; k++)
                {
                    See(true, 5);
                    st = Simulator.Step(s, st, a.Action, ref rng);
                    See(false, 60);
                }
                live.Update(null);
            }
            log.Flush();
            var file = System.IO.Directory.GetFiles(dir).Single();
            var back = CraftLog.Read(file).ToArray();
            Equal("记录·局数", back.Length, 3);
            for (var i = 0; i < back.Length && i < kept.Count; i++)
            {
                var (x, (s, steps, outcome)) = (back[i], kept[i]);
                Check("记录·步骤一致", x.Steps.SequenceEqual(steps), $"第 {i + 1} 局");
                Equal("记录·结果", x.Outcome, outcome);
                Check("记录·附带信息", x is { App: "测试", Auto: true, UseSpecialist: true, FromStart: true, Cp: 664, Unexplained: 0 }, x.ToString());
                var st = Simulator.Initial(s);
                var same = true;
                foreach (var step in x.Steps)
                {
                    st = Simulator.Apply(s, st, step.Action, step.Success, step.Next);
                    same &= (st.Progress, st.Quality, (int)st.Durability, (int)st.CP) == (step.Progress, step.Quality, step.Durability, step.Cp) && (step.Chance is > 0 and <= 1 || step.Chance == 0 && outcome != CraftOutcome.Completed); // 救不回来的局，把握就是 0
                }
                Check("记录·能重放", same && st.Quality == x.Quality, $"第 {i + 1} 局");
            }
            Equal("记录·没做完就关", back[^1].Outcome, CraftOutcome.InProgress);
            // 旧版插件的一行，加一行写坏的
            File.AppendAllText(file, "{\"time\":\"2026-12-29T15:33:43Z\",\"recipe\":37703,\"level\":100,\"outcome\":\"Completed\",\"steps\":[{\"action\":\"Reflect\",\"success\":true,\"next\":\"Good\",\"drawn\":true,\"millis\":2047}]}\n{\"time\":\"20\n");
            var again = new CraftLog(dir, "测试");
            again.Load(data);
            Equal("记录·旧格式和坏行", again.Crafts, 4);
            // 目录的位置被一个文件占了
            var blocked = new CraftLog(file, "测试", _ => failures++);
            var other = new LiveCraft(service, background: false);
            other.Ended += o => blocked.Save(data, other, o, false);
            var (w2, begin) = (new SolveRequest { Recipe = 37703, Craftsmanship = 5853, Control = 5469, Cp = 664 }, 1000L);
            var s2 = service.Prepare(w2).Spec;
            var st2 = Simulator.Initial(s2);
            for (var round = 0; round < 2; round++)
            {
                for (var i = 0; i < 70; i++) other.Update(new(w2, CraftTracker.Visible(st2), (s2.MaxProgress, s2.MaxQuality, s2.MaxDurability), false, 0, false, null, begin += 16));
                if (round == 0) st2 = Simulator.Apply(s2, st2, CraftAction.Reflect, true, Condition.Normal);
            }
            other.Update(null);
            blocked.Flush();
            Equal("记录·写不进去只提醒", failures, 1);
        }
        finally { if (System.IO.Directory.Exists(dir)) System.IO.Directory.Delete(dir, true); }
    }

    /// <summary>宇宙稳手的次数：实机里长持续时使用给 5 次，按 3 次算会认不出，次数就一直不扣，用完了还在推荐。</summary>
    private static void Mission(GameData data)
    {
        const int id = 37742; // 只给一次宇宙稳手
        if (!data.Recipes.ContainsKey(id)) return;
        var service = SolveService.Load(data.Directory);
        var who = new SolveRequest { Recipe = id, Craftsmanship = 5833, Control = 5449, Cp = 649 };
        var s = service.Prepare(who).Spec;
        var start = Simulator.Initial(s);
        Equal("稳手·开局次数", start.SteadyHandLeft, (byte)1);
        var before = Play(s, start, CraftAction.Reflect, CraftAction.Manipulation, CraftAction.Veneration) with { Condition = Condition.Primed };

        LiveCraft Watch(out Action<CraftState, int?, bool, int> see)
        {
            var (live, time) = (new LiveCraft(service, background: false), 1000L);
            see = (st, charges, busy, frames) => { for (var i = 0; i < frames; i++, time += 16) live.Update(new(who, CraftTracker.Visible(st), (s.MaxProgress, s.MaxQuality, s.MaxDurability), busy, 0, false, charges, time)); };
            return live;
        }

        // 中途接手：看得到次数就用看到的，看不到就当作用过了
        foreach (var (charges, left) in new[] { ((int?)null, 0), (0, 0), (1, 1) })
        {
            var taken = Watch(out var see);
            see(before, charges, false, 80);
            Equal($"稳手·中途接手（游戏剩余 {charges?.ToString() ?? "读不到"}）", (int)taken.State.SteadyHandLeft, left);
        }

        // 从开局走到长持续，用掉稳手。给 5 次认得出；给别的数认不出，也要扣
        foreach (var given in new byte[] { 5, 4 })
            foreach (var readable in new[] { true, false })
            {
                var live = Watch(out var see);
                int? Left(int n) => readable ? n : null;
                var st = start;
                see(st, Left(1), false, 80);
                foreach (var a in new[] { CraftAction.Reflect, CraftAction.Manipulation, CraftAction.Veneration })
                {
                    see(st, Left(1), true, 60);
                    st = Simulator.Apply(s, st, a, true, a == CraftAction.Veneration ? Condition.Primed : Condition.Normal);
                    see(st, Left(1), false, 80);
                }
                Equal("稳手·用之前", (int)live.State.SteadyHandLeft, 1);
                see(st, Left(1), true, 60);
                var after = Simulator.Apply(s, st, CraftAction.SteadyHand, true, Condition.Normal);
                Equal("稳手·长持续时给几次", after.SteadyHand, (byte)5);
                after.SteadyHand = given;
                see(after, Left(0), false, 80);
                var name = $"稳手·用后（给 {given} 次，{(readable ? "读得到" : "读不到")}剩余）";
                Equal(name + "认出", live.Steps[^1].Action, given == 5 ? CraftAction.SteadyHand : CraftAction.None);
                Equal(name + "剩余", (int)live.State.SteadyHandLeft, 0);
                Check(name + "不再推荐", live.Advice is { Ok: true } x && x.Action != CraftAction.SteadyHand && x.Options.All(o => o.Action != CraftAction.SteadyHand));
            }

        // 不知为何没扣到，但游戏显示已经是 0：以游戏为准
        var late = Watch(out var show);
        show(start, 1, false, 80);
        show(start, 0, false, 5);
        Equal("稳手·以游戏剩余为准", (int)late.State.SteadyHandLeft, 0);
        Check("稳手·以游戏剩余为准，重算建议", late.Advice is { Ok: true } y && y.Options.All(o => o.Action != CraftAction.SteadyHand));
    }

    /// <summary>任务技能整个任务共用：第一件要给后面留，留的次数用不出去也不能认错。</summary>
    private static void Sharing(GameData data)
    {
        var service = SolveService.Load(data.Directory);
        // 实际得到过的评价分
        foreach (var (id, quality, score) in new[] { (37730, 7804, 720), (37730, 8133, 750), (37731, 8819, 710), (37731, 8790, 700), (37741, 19840, 740), (37741, 22600, 1000) })
            Equal($"任务得分 {id} 品质 {quality}", service.Prepare(new() { Recipe = id, Craftsmanship = 5833, Control = 5449, Cp = 649 }).Spec.MissionScore(quality), score);

        (int, int, int)? Ahead(int mission, int recipe, int score) => MissionPlan.Ahead(data, data.Missions[mission], recipe, score) is { } x ? (x.Number, x.Total, x.Later.Count) : null;
        Equal("任务·交两件，第一件", Ahead(1090, 37558, 0), ((int, int, int)?)(1, 2, 1));
        Equal("任务·交两件，第二件", Ahead(1090, 37558, 800), ((int, int, int)?)(2, 2, 0));
        Equal("任务·第一件是普通品质", Ahead(1090, 37558, 200), ((int, int, int)?)(2, 2, 0));
        Equal("任务·按得分算，第一件", Ahead(1232, 37741, 0), ((int, int, int)?)(1, 2, 1));
        Equal("任务·按得分算，第二件", Ahead(1232, 37741, 740), ((int, int, int)?)(2, 2, 0));
        Equal("任务·还想多做一件", Ahead(1232, 37741, 1480), ((int, int, int)?)(2, 2, 0));
        Equal("任务·先做半成品", Ahead(1149, 37634, 0), ((int, int, int)?)(1, 1, 1));
        Equal("任务·再做成品", Ahead(1149, 37635, 80), ((int, int, int)?)(1, 1, 0));
        Equal("任务·两套，第一套半成品", Ahead(1052, 37510, 0), ((int, int, int)?)(1, 2, 3));
        Equal("任务·两套，第一套成品", Ahead(1052, 37511, 250), ((int, int, int)?)(1, 2, 2));
        Equal("任务·两套，第二套半成品", Ahead(1052, 37510, 1050), ((int, int, int)?)(2, 2, 1));
        Equal("任务·两套，第二套成品", Ahead(1052, 37511, 1300), ((int, int, int)?)(2, 2, 0));
        Equal("任务·件数不固定", Ahead(1395, 38198, 0), ((int, int, int)?)null);
        // 限时计分的只有三个超难任务，每个职业一份；有件数或分数线的限时任务、不限时的都不算
        var timed = data.Recipes.Values.Where(r => r.TimedScore).ToArray();
        Check("限时计分任务", timed.Length == 24 && timed.GroupBy(r => r.Job).All(g => g.Count() == 3) && new[] { 38198, 38199, 38200 }.All(id => data.Recipes[id].TimedScore), $"{timed.Length} 个");
        Check("限时计分任务·别的不算", new[] { 36193, 36992, 37707, 37741 }.All(id => !data.Recipes[id].TimedScore));
        foreach (var m in data.Missions.Values)
            foreach (var (recipe, _) in m.Crafts)
                foreach (var score in new[] { 0, 80, 700, 1000, 5000 })
                    Check($"任务 {m.Id} 配方 {recipe} 得分 {score}", MissionPlan.Ahead(data, m, recipe, score) is not { } x || x.Number >= 1 && x.Number <= x.Total && x.Later.Count <= x.Total * m.Crafts.Length);

        const int craft = 37741; // 两次奇迹之材，做两件
        var who = new SolveRequest { Recipe = craft, Craftsmanship = 5833, Control = 5449, Cp = 649 };
        var s = service.Prepare(who).Spec;
        foreach (var (score, charges, reserve) in new[] { (0, 2, 1), (740, 1, 0), (1000, 2, 0) })
            foreach (var extra in new[] { false, true })
            {
                var (live, time, rng, used) = (new LiveCraft(service, background: false), 1000L, new Rng((ulong)(score + 3)), 0);
                var st = Simulator.Initial(s) with { MaterialMiracleLeft = (byte)charges };
                void See(bool busy, int frames) { for (var i = 0; i < frames; i++, time += 16) live.Update(new(who, CraftTracker.Visible(st) with { MaterialMiracleMs = st.MaterialMiracleMs }, (s.MaxProgress, s.MaxQuality, s.MaxDurability), busy, 0, false, st.MaterialMiracleLeft, time, new(1232, score))); }
                See(false, 80);
                Equal($"任务得分 {score} 时留几次", live.Plan?.Reserved, (int?)reserve);
                Check($"任务得分 {score} 时的提示", Labels.MissionOf(live.Plan, live.State) is { } line && line.EndsWith($"金星 2000 分，已有 {score} 分") && line.Contains("留 1 次给后面") == (reserve == 1), Labels.MissionOf(live.Plan, live.State) ?? "空");
                while (!Simulator.IsFinished(s, st) && st.Step < 100 && live.Advice is { Ok: true } a)
                {
                    // 不听建议，自己把留的那次也用掉：要认得出，之后不再推荐
                    var act = extra && st.MaterialMiracleMs <= 0 && st.MaterialMiracleLeft > 0 && st.Step > 3 ? CraftAction.MaterialMiracle : a.Action;
                    if (act == CraftAction.MaterialMiracle) { used++; if (!extra) Check($"任务得分 {score}，不动用留的", used <= charges - reserve); }
                    Check($"任务得分 {score}，技能可用", Simulator.Check(s, st, act) == ActionError.None);
                    if (Simulator.Check(s, st, act) != ActionError.None) break;
                    See(true, 60);
                    st = Simulator.Step(s, st, act, ref rng);
                    See(false, 60);
                }
                Check($"任务得分 {score}{(extra ? "，多用了" : "")}，全程认得出", live.Unexplained == 0 && Simulator.IsFinished(s, st), $"认不出 {live.Unexplained}");
            }
    }

    /// <summary>用户能调的参数：没调过的和默认一样，调了只影响该影响的，离谱的值要收回来。</summary>
    private static void Tunings(GameData data)
    {
        foreach (var k in Knob.All)
        {
            Check($"参数 {k.Name} 的档位", k.Presets.Count(p => p.Value == k.Default) == 1 && k.Presets.All(p => p.Value >= k.Min && p.Value <= k.Max && p.Note.Length > 0) && k.PresetOf(null)?.Value == k.Default);
            foreach (var p in k.Presets) Check($"参数 {k.Name}·{p.Name}", k.PresetOf(k.Set(new(), p.Value)) == p && Math.Abs(k.Of(k.Set(new(), p.Value)) - p.Value) < 1e-4);
            Check($"参数 {k.Name} 调回默认就等于没调", k.Set(k.Set(new(), k.Presets[^1].Value), k.Default).IsDefault());
            Check($"参数 {k.Name} 超出范围", k.Of(k.Set(new(), 1e9f)) == k.Max && k.Of(k.Set(new(), -5)) == k.Min && k.Of(k.Set(new(), float.NaN)) == k.Default);
        }
        Equal("参数·手改配置改坏了", (Knob.Pace.Of(new() { Pace = 99 }), Knob.Depth.Of(new() { Depth = 0 }), Knob.SafeBelow.Of(new() { SafeBelow = float.NaN })), (1f, 2f, 40f));
        var odd = new Tuning { Pace = 0.3f, SafeBelow = 15 };
        Equal("参数存取", System.Text.Json.JsonSerializer.Deserialize<Tuning>(System.Text.Json.JsonSerializer.Serialize(odd)), odd);

        var service = SolveService.Load(data.Directory);
        SolveRequest Who(int id, Tuning? t) => new() { Recipe = id, Craftsmanship = 5500, Control = 5300, Cp = 640, Tuning = t };
        double Steps(int id, Tuning? t, Tuning? other, out int differ, int games = 25)
        {
            var (_, s, mine) = service.Prepare(Who(id, t));
            var theirs = service.Prepare(Who(id, other)).Advisor;
            (differ, var steps) = (0, 0);
            for (var i = 0; i < games; i++)
            {
                var (st, rng) = (Simulator.Initial(s), new Rng((ulong)i + 7));
                while (!Simulator.IsFinished(s, st) && st.Step < 100)
                {
                    var a = mine.Decide(st);
                    if (theirs.Decide(st) != a) differ++;
                    st = Simulator.Step(s, st, a, ref rng);
                    steps++;
                }
            }
            return (double)steps / games;
        }
        const int hard = 38253, timed = 38198, plain = 38282;
        foreach (var id in new[] { hard, timed, plain })
        {
            Steps(id, new(), null, out var same);
            Equal($"参数·空的和不给一样 {id}", same, 0);
        }
        Steps(hard, new() { TimedPace = 1.2f }, null, out var untouched);
        Equal("参数·限时任务节奏不影响别的配方", untouched, 0);
        Steps(timed, new() { Pace = 1, SafeBelow = 5 }, null, out untouched);
        Equal("参数·节奏和求稳时机不影响限时任务", untouched, 0);
        Check("参数·节奏越快步数越少", Steps(hard, new() { Pace = 0.3f }, null, out _) + 2 < Steps(hard, new() { Pace = 0 }, null, out _));
        // 网练好以后两头都已经很快，差不出几步，所以只要求赶的不明显更慢
        double rushed = Steps(timed, new() { TimedPace = 1.2f }, null, out var hurry, 100), calm = Steps(timed, new() { TimedPace = 0 }, null, out _, 100);
        Check("参数·限时任务赶的不比不赶的慢", rushed < calm * 1.05 && hurry > 0, $"赶 {rushed:0.0} 步，不赶 {calm:0.0} 步");
        Equal("参数·搜索层数", (service.Prepare(Who(hard, new() { Depth = 3 })).Advisor.Depth, service.Prepare(Who(hard, null)).Advisor.Depth), (3, 2));
        Check("参数·别的插件也能传", service.Solve("{\"recipe\":38253,\"craftsmanship\":5500,\"control\":5300,\"cp\":640,\"tuning\":{\"pace\":0.3,\"depth\":3}}").Contains("\"ok\":true"));
    }

    /// <summary>
    /// 别的程序在连按，或用了技能预输入：两步之间只空 15～70 毫秒，这边隔一会儿才看一眼。节奏照实机记录：
    /// 制作力在起手后 80 毫秒扣，增益在动作结束前 30 毫秒变，数值和球色到动作结束才变，然后马上又起手。
    /// </summary>
    private static void Hurried(GameData data)
    {
        var service = SolveService.Load(data.Directory);
        // 从第一步看起；或做到第几步才打开窗口
        foreach (var (every, from) in new[] { (7, 0), (15, 0), (31, 0), (50, 0), (15, 3), (15, 6) })
        {
            int crafts = 0, missed = 0, lost = 0, steps = 0, wrong = 0, shorter = 0, shortest = 0;
            var rng = new Rng((ulong)(every + from));
            foreach (var id in new[] { 37549, 37742, 38253, 37558, 35499 })
                for (var round = 0; round < 6; round++, crafts++)
                {
                    var who = new SolveRequest { Recipe = id, Craftsmanship = 5833, Control = 5449, Cp = 649 };
                    var (r, s, _) = service.Prepare(who);
                    var advisor = service.AdvisorFor(who, r, s);
                    var live = new LiveCraft(service, background: false);
                    var (st, time, next) = (Simulator.Initial(s), 1000L, 1000L + rng.Next(every));
                    var (done, ended) = (new List<CraftAction>(), CraftOutcome.InProgress);
                    var count = 0;
                    live.Ended += o => (ended, count) = (o, live.Steps.Count);
                    void Show(CraftState seen, bool busy, long until)
                    {
                        for (; time < until; time++)
                            if (time >= next && done.Count >= from) { next = time + every + rng.Next(every / 3 + 1); live.Update(new(who, CraftTracker.Visible(seen) with { MaterialMiracleMs = seen.MaterialMiracleMs }, (s.MaxProgress, s.MaxQuality, s.MaxDurability), busy, 0, false, r.MissionAction == 0 ? null : Math.Max(seen.SteadyHandLeft, seen.MaterialMiracleLeft), time)); }
                    }
                    Show(st, false, time + 30);
                    while (!Simulator.IsFinished(s, st) && done.Count < 100)
                    {
                        var a = advisor.Advise(st).Action;
                        var after = Simulator.Step(s, st, a, ref rng);
                        var length = ActionInfo.Of(a).Seconds > 1.5 ? 2030 : 1000;
                        var begin = time;
                        Show(st, true, begin + 80);
                        var paid = st with { CP = after.CP };
                        Show(paid, true, begin + length - 30);
                        var buffs = after with { Progress = st.Progress, Quality = st.Quality, Durability = st.Durability, Step = st.Step, Condition = st.Condition };
                        Show(buffs, true, begin + length);
                        st = after;
                        done.Add(a);
                        Show(st, false, time + 15 + rng.Next(55));
                    }
                    Show(st, true, time + 600);
                    // 打开窗口前就做完了，没东西可跟
                    if (done.Count <= from + 1) { shorter++; shortest = Math.Max(shortest, done.Count); continue; }
                    if (from == 0 && !live.FromStart || live.Spec == null) missed++;
                    live.Update(null);
                    steps += done.Count;
                    if (ended != Simulator.Outcome(s, st)) lost++;
                    // 中途打开的，最多再过两步就要跟上
                    if (from == 0 ? count != done.Count : done.Count - from - count is < 0 or > 2) wrong++;
                }
            Console.WriteLine($"连按，每 {every} 毫秒看一眼，第 {from} 步起：{crafts} 局 {steps} 步，没跟上 {missed}，没跟到最后 {lost}，步数不对 {wrong}；{shorter} 局还没看就做完了（最多 {shortest} 步）");
            Check($"连按，每 {every} 毫秒看一眼，第 {from} 步起", missed == 0 && lost == 0 && wrong <= (every == 50 ? 2 : 0), $"{crafts} 局 {steps} 步：没从头跟上 {missed}，没跟到最后 {lost}，步数不对 {wrong}");
        }
    }

    private static CraftOutcome _expected;

    /// <summary>
    /// 由自动按技能驱动整局。时间照实机：长动作 2.06 秒、短动作 1.03 秒，结果在动作中途出现，增益和球色随机晚到，偶尔按键被吞。
    /// 检查按出去的每一下都是当时状态的正解，并量出动作结束到按下一个的空档。
    /// </summary>
    private static void Auto(GameData data)
    {
        var service = SolveService.Load(data.Directory);
        var rng = new Rng(11);
        int lost = 0, presses = 0, stopped = 0, foreseen = 0, steps = 0, crafts = 0, bad = 0;
        long idle = 0, recorded = 0;
        var (gaps, real) = (new List<int>(), new List<int>());
        foreach (var (id, _, _) in data.Suite)
        {
            if (!service.CanSolve(id)) continue;
            for (var round = 0; round < 3; round++)
            {
                crafts++;
                var live = new LiveCraft(service, background: false) { SearchDepth = round == 2 ? 3 : 2 };
                var auto = new AutoPilot();
                var who = new SolveRequest { Recipe = id, Craftsmanship = 5700, Control = 5600, Cp = 650, Specialist = round != 1 };
                var (_, s, advisor) = service.Prepare(who with { Depth = live.SearchDepth });
                var (st, shown) = (Simulator.Initial(s), Simulator.Initial(s));
                var sheets = rng.Next(6);
                // 制作练习会不会消耗图纸还不确定，两种都试
                var practice = round == 2;
                // 实机见到的是动作结束那一帧才出结果；中途就出的也试
                var atEnd = round != 0;
                var time = 1000L;
                CraftAction Frame(bool busy)
                {
                    live.Update(new(who, CraftTracker.Visible(shown) with { MaterialMiracleMs = shown.MaterialMiracleMs }, (s.MaxProgress, s.MaxQuality, s.MaxDurability), busy, sheets, true, null, time));
                    time += 16;
                    return busy ? CraftAction.None : auto.Next(live, time, _ => true);
                }
                var free = time;
                while (!Simulator.IsFinished(s, st) && st.Step < 200 && auto.Stopped == null)
                {
                    var a = Frame(false);
                    if (a == CraftAction.None) { if (time - free > 20_000) break; continue; }
                    if (rng.NextDouble() < 0.02) continue; // 按键被吞
                    if (Simulator.Check(s, st, a) != ActionError.None || a != advisor.Advise(live.Plan?.Own(st) ?? st, delineations: sheets).Action) { bad++; break; }
                    presses++;
                    if (presses > 1 && time - free < 2500) { (atEnd ? real : gaps).Add((int)(time - free)); idle += time - free; }
                    var before = st;
                    st = Simulator.Step(s, st, a, ref rng);
                    var frames = ActionInfo.Of(a).Seconds > 2 ? 128 : 64;
                    var (values, buffs, color) = atEnd ? (frames, 0, 0) : (frames / 2 + rng.Next(10), rng.Next(8), rng.Next(16));
                    for (var f = 0; f < frames; f++)
                    {
                        if (f >= values) shown = shown with { Progress = st.Progress, Quality = st.Quality, Durability = st.Durability, CP = st.CP, Step = st.Step };
                        if (f >= values + buffs) shown = st with { Condition = shown.Condition };
                        if (f >= values + color) shown.Condition = st.Condition;
                        if (f == values && !practice && a is CraftAction.CarefulObservation or CraftAction.HeartAndSoul or CraftAction.QuickInnovation && f == values && !practice) sheets--;
                        Frame(true);
                        if (Simulator.IsFinished(s, live.State)) break;
                    }
                    shown = st;
                    if (atEnd && !practice && a is CraftAction.CarefulObservation or CraftAction.HeartAndSoul or CraftAction.QuickInnovation && atEnd && !practice) sheets--;
                    free = time;
                }
                if (auto.Stopped != null) stopped++;
                if (!Simulator.IsFinished(s, st)) lost++;
                foreseen += live.Foreseen;
                recorded += live.Steps.Skip(1).Where(x => x.Gap is > 0 and < 2500).Sum(x => (long)x.Gap);
                steps += live.Steps.Count;
                live.Update(null);
            }
        }
        // 间隔：从上一个技能做完、可以按下一个算起，不到时间不按，到了就按
        foreach (var wait in new[] { 0, 500, 1200 })
        {
            var who = new SolveRequest { Recipe = 38253, Craftsmanship = 5700, Control = 5600, Cp = 650, Specialist = true };
            var s = service.Prepare(who).Spec;
            var (live, auto, st, time, off) = (new LiveCraft(service, background: false), new AutoPilot { IntervalMs = wait }, Simulator.Initial(s), 1000L, 0);
            CraftAction Look(bool busy) { live.Update(new(who, CraftTracker.Visible(st), (s.MaxProgress, s.MaxQuality, s.MaxDurability), busy, 20, true, null, time += 16)); return auto.Next(live, time, _ => true); }
            for (var n = 0; n < 8 && !Simulator.IsFinished(s, st); n++)
            {
                var (from, a) = (time, CraftAction.None);
                while (a == CraftAction.None && time - from < 5000) a = Look(false);
                if (a == CraftAction.None || n > 0 && (time - from < wait || time - from > wait + 200)) off++;
                if (a == CraftAction.None) break;
                for (var i = 0; i < 40; i++) if (Look(true) != CraftAction.None) off++;
                st = Simulator.Step(s, st, a, ref rng);
            }
            Check($"自动操作间隔 {wait} 毫秒", off == 0, $"{off} 次不对");
        }
        Check("自动按技能全程正确", lost == 0 && stopped == 0 && bad == 0, $"{lost} 局没做完，{stopped} 局停下，按错 {bad}");
        Check("记录的空档和实际一致", Math.Abs(recorded - idle) <= 40L * (gaps.Count + real.Count), $"记录 {recorded}，实际 {idle}");
        real.Sort();
        Console.WriteLine($"自动按技能：{crafts} 局 {presses} 次，按错 {bad}，停下 {stopped}，没做完 {lost}；提前算好 {100.0 * foreseen / steps:0}%；动作结束到按下一个平均 {real.Average():0} 毫秒，90% 在 {real[real.Count * 9 / 10]} 毫秒内（结果中途就出时平均 {gaps.Average():0}）");
    }

    private static void Tables(GameData data)
    {
        // 导出时数过的数目，确认读进来没有少
        using var version = JsonDocument.Parse(File.ReadAllText(Path.Combine(data.Directory, "version.json")));
        int Exported(string name) => version.RootElement.GetProperty(name).GetInt32();
        Equal("配方数", data.Recipes.Count, Exported("recipes"));
        Equal("高难配方数", data.Recipes.Values.Count(r => r.ExpertFlag), Exported("expert"));
        Equal("限定专家配方数", data.Recipes.Values.Count(r => r.SpecialistOnly), Exported("specialist"));
        var actions = data.Actions.ToDictionary(a => a.Id);
        foreach (var i in ActionInfo.All)
        {
            Check($"技能表含 {i.Name}", actions.ContainsKey(i.GameId));
            if (!actions.TryGetValue(i.GameId, out var a)) continue;
            Equal($"{i.Name} 名称", i.Name, a.Name);
            if (!i.Has(ActionTraits.Mission)) Equal($"{i.Name} 等级", (int)i.Level, a.Level);
            Equal($"{i.Name} 制作力", (int)i.CP, a.CP);
            Equal($"{i.Name} 专家专用", i.Has(ActionTraits.Specialist), a.Specialist);
        }
        foreach (var (id, kind, _) in data.Suite)
            Check($"代表配方 {id}", data.Recipes.TryGetValue(id, out var r) && r.Kind == kind);
    }

    /// <summary>模拟器里的技能效果和客户端的技能说明逐项比。效果随等级变的，每一段的头尾两级都比。</summary>
    private static void Skills(GameData data)
    {
        var known = ActionInfo.All.ToArray().ToDictionary(i => i.GameId);
        // 新技能不算错：求解器不会用它，别的照常
        foreach (var a in data.Actions)
            if (!known.ContainsKey(a.Id)) Console.WriteLine($"求解器还不会用“{a.Name}”（编号 {a.Id}，{a.Level} 级，制作力 {a.CP}），要用就写进模拟器");
        for (var a = (CraftAction)1; (int)a <= ActionInfo.Count; a++)
            if (!ActionInfo.Of(a).Exists) Console.WriteLine($"数据里没有 {a}，求解器不会用它");
        Equal("满级", Resources.TopLevel, data.Recipes.Values.Max(r => data.RecipeLevels[r.RecipeLevel].Level));
        var path = Path.Combine(data.Directory, "action_effects.tsv");
        if (!File.Exists(path)) { Console.WriteLine("没有 action_effects.tsv，技能效果没有核对"); return; }
        var lines = File.ReadAllLines(path);
        var head = lines[0].Split('\t');
        var rows = lines.Skip(1).Select(l => head.Zip(l.Split('\t')).ToDictionary(x => x.First, x => x.Second)).GroupBy(r => uint.Parse(r["id"])).ToDictionary(g => g.Key, g => g.ToArray());
        var top = Resources.TopLevel;
        foreach (var (id, info) in known)
        {
            if (!rows.TryGetValue(id, out var parts)) { Check($"{info.Name} 有说明", false); continue; }
            for (var i = 0; i < parts.Length; i++)
            {
                var r = parts[i];
                if (r["text"] == "") { Check($"{info.Name} 有说明", false, "说明是空的，没法核对"); break; }
                foreach (var level in new[] { int.Parse(r["level"]), i + 1 < parts.Length ? int.Parse(parts[i + 1]["level"]) - 1 : top }.Distinct())
                    foreach (var (key, label, ours) in Effects(info, level))
                        if (ours != r[key]) Check($"{info.Name} {label}", false, $"（{level} 级）模拟器 {(ours == "" ? "没有" : ours)}，客户端 {(r[key] == "" ? "没写" : r[key])}：{r["text"]}");
                        else _passed++;
                // 增益说明里写了加进展还是加品质，两样都写就两样都要有
                if (r["percent"] != "" && r["turns"] != "" && info.Action != CraftAction.QuickInnovation)
                {
                    var s = Spec(1000, 1000, 1000000, 1000000, 200);
                    CraftState was = new() { Step = 2, Durability = 100, CP = 500, TrainedPerfectionReady = true }, now = Simulator.Apply(s, was with { Step = 1 }, info.Action, true, Condition.Normal) with { InnerQuiet = 0 };
                    Equal($"{info.Name} 加不加进展", Simulator.ProgressGain(s, now, CraftAction.BasicSynthesis) > Simulator.ProgressGain(s, was, CraftAction.BasicSynthesis), r["text"].Contains("进展") || r["text"].Contains("Synthesis action"));
                    Equal($"{info.Name} 加不加品质", Simulator.QualityGain(s, now, CraftAction.BasicTouch) > Simulator.QualityGain(s, was, CraftAction.BasicTouch), r["text"].Contains("品质的技能") || r["text"].Contains("加工系") || r["text"].Contains("Touch action"));
                }
            }
        }
    }

    /// <summary>状态里记着“还剩几次作业”的各项：内静、剩余次数不算</summary>
    private static readonly System.Reflection.FieldInfo[] Counters = [.. typeof(CraftState).GetFields().Where(f => f.FieldType == typeof(byte) && f.Name != nameof(CraftState.InnerQuiet) && !f.Name.EndsWith("Left"))];

    /// <summary>实际用一下这个技能，量出它的效果。写法和 action_effects.tsv 一致：没有这种效果就是空。</summary>
    private static IEnumerable<(string Key, string Label, string Value)> Effects(ActionInfo info, int level)
    {
        var a = info.Action;
        var s = new CraftSpec
        {
            MaxProgress = 1000000, MaxQuality = 1000000, MaxDurability = 200, MaxCP = 700, BaseProgress = 100, BaseQuality = 100, Level = level, Specialist = true, TrainedEyeAllowed = true,
            MaterialMiracleCharges = 1, SteadyHandCharges = 1, ConditionOdds = [1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], GoodReturnsToNormal = true,
        };
        static string Some(double v) => v == 0 ? "" : v.ToString("0.##");
        CraftState After(CraftState x, CraftAction b) => Simulator.Apply(s, x, b, true, Condition.Normal);
        var st = Simulator.Initial(s) with { Durability = 30, CP = 300 };
        var done = After(st, a);
        int quality = Simulator.QualityGain(s, st, a), progress = Simulator.ProgressGain(s, st, a), wear = Simulator.DurabilityCost(st, a);
        bool touch = info.Has(ActionTraits.Quality), work = touch || progress > 0;

        yield return ("progress", "制作效率", Some(progress));
        yield return ("quality", "加工效率", quality == s.MaxQuality ? "max" : Some(quality));
        if (a != CraftAction.TrainedEye) yield return ("durability", "耐久消耗", work || a == CraftAction.TrainedPerfection ? wear.ToString() : Some(wear));
        yield return ("success", "成功率", work ? Some(Math.Round(Simulator.SuccessRate(st, a) * 100)) : "");
        // 一次次放空，数到新上的增益全没了为止
        var (lasts, wait) = (0, done);
        for (; lasts < 50 && Counters.Any(f => (byte)f.GetValue(wait)! > (byte)f.GetValue(st)!); lasts++) wait = After(wait, CraftAction.Observe) with { Durability = 30, CP = 300 };
        yield return ("turns", "持续次数", Some(lasts));
        yield return ("seconds", "持续秒数", Some(done.MaterialMiracleMs / 1000.0));

        // 增益的幅度：用之前和之后，同一个技能的进展、品质、耐久消耗差多少
        var buffed = done with { InnerQuiet = 0, Condition = Condition.Normal };
        double Change(Func<CraftState, int> f) => Math.Abs(100.0 * f(buffed) / f(st) - 100);
        // 快速改革的说明只写了附加改革，幅度看改革那一条
        if (a != CraftAction.QuickInnovation) yield return ("percent", "增益幅度", Some(Math.Max(Change(x => Simulator.DurabilityCost(x, CraftAction.BasicTouch)),
            Math.Max(Change(x => Simulator.ProgressGain(s, x, CraftAction.CarefulSynthesis)), Change(x => Simulator.QualityGain(s, x, CraftAction.BasicTouch))))));

        var linked = Enum.GetValues<Combo>().Min(c => Simulator.CPCost(st with { Combo = c }, a));
        yield return ("combo_cp", "连击制作力", linked == info.CP ? "" : linked.ToString());
        if (!info.Has(ActionTraits.Mission))
        {
            var (n, x) = (0, st);
            for (; n < 10 && Simulator.Check(s, x, a) == ActionError.None; n++) x = After(x, a) with { Innovation = 0, Durability = 30, CP = 300 };
            yield return ("uses", "可用次数", n is > 0 and < 10 && Simulator.Check(s, x, a) == ActionError.NoChargesLeft ? n.ToString() : "");
        }

        // 掌握是之后每次作业恢复，多做一次观察再看
        var rested = After(done, CraftAction.Observe).Durability - done.Durability;
        var gained = done.Durability - st.Durability + wear;
        yield return ("restore_durability", "恢复耐久", gained > 0 && After(st with { Durability = 5 }, a).Durability == s.MaxDurability ? "max" : Some(gained > 0 ? gained : rested));
        yield return ("restore_cp", "恢复制作力", Some(done.CP - st.CP + Simulator.CPCost(st, a)));
        if (touch && level >= 11)
        {
            int Quiet(Combo c) => After(st with { InnerQuiet = 3, Combo = c }, a).InnerQuiet - 3;
            var blessing = a == CraftAction.ByregotsBlessing;
            yield return ("inner_quiet", "内静多加", blessing ? "" : Some(Quiet(Combo.None) - 1));
            yield return ("combo_inner_quiet", "连击内静多加", blessing ? "" : Some(Enum.GetValues<Combo>().Max(Quiet) - Quiet(Combo.None)));
            // 内静本身每档另加 10%，除掉它剩下的就是效率
            int Efficiency(int quiet) => (int)Math.Round(Simulator.QualityGain(s, st with { InnerQuiet = (byte)quiet }, a) / (1 + quiet / 10.0));
            if (a != CraftAction.TrainedEye)
            {
                yield return ("per_inner_quiet", "每档内静加的效率", Some((Efficiency(5) - Efficiency(0)) / 5.0));
                yield return ("max_efficiency", "最大效率", Efficiency(10) == Efficiency(0) ? "" : Some(Efficiency(10)));
            }
        }
        // 任务技能占不占作业次数，说明里没写
        if (!info.Has(ActionTraits.Mission)) yield return ("free", "不占作业次数", info.Has(ActionTraits.Free) ? "1" : "0");
    }

    /// <summary>加技能时容易漏掉、漏了又不报错的几处：搜索会不会考虑它，状态里的每一项网络看不看得到。</summary>
    private static void Wiring(GameData data)
    {
        var recipe = data.Recipes.Values.First(r => r.ExpertFlag && data.LevelRow(r, Resources.TopLevel).Level == Resources.TopLevel);
        var s = CraftFactory.Create(data, recipe, new Crafter { Level = Resources.TopLevel, Gear = new(5800, 5500, 650), Specialist = true }).With(miracles: 2, steadyHands: 2);
        var easy = data.Recipes.Values.Select(r => CraftFactory.Create(data, r, new Crafter { Level = Resources.TopLevel, Gear = new(5800, 5500, 650), Specialist = true })).First(x => x.TrainedEyeAllowed && x.MaxQuality > 0);
        easy = easy.With(goal: easy.MaxQuality);
        var offered = 0UL;
        var rng = new Rng(5);
        for (var g = 0; g < 3000; g++)
        {
            var spec = g % 10 == 0 ? easy : s;
            var st = Simulator.Initial(spec);
            while (!Simulator.IsFinished(spec, st) && st.Step < 60)
            {
                var list = new Planner.Actions();
                var n = Planner.Candidates(spec, st, ref list);
                if (n == 0) break;
                for (var i = 0; i < n; i++)
                {
                    offered |= 1UL << (int)list[i];
                    // 有的技能只在刚用过另一个之后才考虑
                    if (!Planner.KeepsCondition(spec, list[i])) continue;
                    var next = new Planner.Actions();
                    var m = Planner.Candidates(spec, Simulator.Apply(spec, st, list[i], true, st.Condition), ref next, list[i]);
                    for (var k = 0; k < m; k++) offered |= 1UL << (int)next[k];
                }
                st = Simulator.Step(spec, st, list[rng.Next(n)], ref rng);
            }
        }
        foreach (var a in ActionInfo.All) Check($"搜索会考虑 {a.Name}", (offered >> (int)a.Action & 1) != 0);

        // 状态里的每一项单独改一下，网络的输入都要跟着变。步数不影响做法，不算
        static string Seen(CraftSpec s, in CraftState st)
        {
            Span<int> index = stackalloc int[Encoder.MaxActive]; Span<float> weight = stackalloc float[Encoder.MaxActive];
            var n = Encoder.Encode(s, st, index, weight);
            return string.Join(' ', index[..n].ToArray().Zip(weight[..n].ToArray()).OrderBy(x => x.First));
        }
        var plain = new CraftState { Step = 2, Durability = 40, CP = 300 };
        foreach (var f in typeof(CraftState).GetFields())
        {
            if (f.Name == nameof(CraftState.Step)) continue;
            object changed = plain;
            f.SetValue(changed, f.FieldType == typeof(bool) ? true : f.FieldType.IsEnum ? Enum.ToObject(f.FieldType, 1) : Convert.ChangeType(Convert.ToInt32(f.GetValue(plain)) + (f.FieldType == typeof(int) ? 2000 : 2), f.FieldType));
            Check($"网络看得到 {f.Name}", Seen(s, (CraftState)changed) != Seen(s, plain));
        }

        // 名字以 Left、Ready 结尾的是界面上看不到的：比对时要抹掉，认不出这一步时要沿用上一步
        object before = plain with { Progress = 100 };
        var hidden = typeof(CraftState).GetFields().Where(f => f.Name.EndsWith("Left") || f.Name.EndsWith("Ready")).ToArray();
        foreach (var f in hidden) f.SetValue(before, f.FieldType == typeof(bool) ? true : (byte)1);
        var lost = CraftTracker.Advance(s, (CraftState)before, CraftTracker.Visible((CraftState)before) with { Progress = 137, Quality = 1, CP = 299 });
        Equal("凭空编的一步认不出来", lost.Action, CraftAction.None);
        foreach (var f in hidden)
        {
            Check($"看不到的 {f.Name} 比对时抹掉", Convert.ToInt32(f.GetValue(CraftTracker.Visible((CraftState)before))) == 0);
            Check($"认不出时沿用 {f.Name}", Equals(f.GetValue(lost.State), f.GetValue(before)));
        }
    }

    private static void Presets(GameData data)
    {
        for (var job = 0; job < 8; job++)
            foreach (var g in GearSet.Load(data, job))
            {
                if (g.Published is { } p) Equal($"{Recipe.JobNames[job]} {g.Name} 总属性", g.Stats, p);
                Equal($"{Recipe.JobNames[job]} {g.Name} 主副手", g.Pieces.Count, 12);
            }
        // 来源给出的带食药结果：全禁断套 649 制作力 + 椒麻鳗鱼 HQ 100 + 魔匠药液 HQ 27
        var high = GearSet.Load(data, 0).Single(g => g.Id == "high");
        Equal("高档套食药后", high.ToCrafter().Total, new Stats(5811, 5461 + 115, 649 + 100 + 27));
        Equal("专家加成", high.ToCrafter(false, true).Total, new Stats(5831, 5481, 664));
    }

    private static CraftSpec Spec(int progress, int quality, int maxProgress = 10000, int maxQuality = 50000, int durability = 80) => new()
    {
        MaxProgress = maxProgress, MaxQuality = maxQuality, MaxDurability = durability, MaxCP = 700, BaseProgress = progress, BaseQuality = quality, Level = 100,
        Specialist = true, ConditionOdds = [1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], GoodReturnsToNormal = true,
    };

    private static CraftState Play(CraftSpec s, CraftState st, params CraftAction[] actions)
    {
        foreach (var a in actions)
        {
            Equal($"可以使用 {a}", Simulator.Check(s, st, a), ActionError.None);
            st = Simulator.Apply(s, st, a, true, Condition.Normal);
        }
        return st;
    }

    private static void Rules()
    {
        var s = Spec(300, 430);
        // 期望值按技能表的数算，游戏改了数值这里不用跟着改；下面几条是游戏里记下来的整数，数值变了就对不上，跳过
        static ActionInfo Of(CraftAction a) => ActionInfo.Of(a);
        static int Turns(CraftAction a) => ActionInfo.TurnsOf(a);
        static bool Has(params CraftAction[] list) => list.All(a => Of(a).Exists);
        var recorded = ActionInfo.QualityAt(100, CraftAction.PreparatoryTouch) == 200 && Of(CraftAction.Innovation).Percent == 50 && Of(CraftAction.GreatStrides).Percent == 100;
        if (!recorded) Console.WriteLine("坯料加工、改革或阔步的数值变了，游戏里记下的三个品质例子没有核对");
        else {
        // Artisan 作者记录的游戏内数值
        Equal("品质单精度取整", Simulator.QualityGain(s, new CraftState { InnerQuiet = 3, Innovation = 1, Durability = 80 }, CraftAction.PreparatoryTouch), 1676);
        // issue #5：游戏里 1785 加到 4710
        Equal("品质先乘球色再乘内静", Simulator.QualityGain(Spec(298, 300), new CraftState { InnerQuiet = 3, Innovation = 1, GreatStrides = 3, Condition = Condition.Good, Durability = 40 }, CraftAction.PreparatoryTouch), 2925);
        // 本机记录，2026-12-29
        Equal("品质先乘球色再乘内静，内静 4", Simulator.QualityGain(Spec(298, 298), new CraftState { InnerQuiet = 4, Innovation = 1, GreatStrides = 3, Condition = Condition.Good, Durability = 40 }, CraftAction.PreparatoryTouch), 3129);
        }

        var st = Play(s, Simulator.Initial(s), CraftAction.MuscleMemory);
        var opened = s.BaseProgress * ActionInfo.ProgressAt(100, CraftAction.MuscleMemory) / 100;
        Equal("坚信进展", st.Progress, opened);
        Equal("坚信次数", (int)st.MuscleMemory, Turns(CraftAction.MuscleMemory));
        st = Play(s, st, CraftAction.Veneration, CraftAction.Groundwork);
        Equal("坚信+崇敬+坯料制作", st.Progress, opened + s.BaseProgress * ActionInfo.ProgressAt(100, CraftAction.Groundwork) / 100 * (100 + Of(CraftAction.MuscleMemory).Percent + Of(CraftAction.Veneration).Percent) / 100);

        if (Has(CraftAction.StandardTouch, CraftAction.AdvancedTouch))
        {
            st = Play(s, Simulator.Initial(s), CraftAction.BasicTouch, CraftAction.StandardTouch, CraftAction.AdvancedTouch);
            Equal("加工三连制作力", (int)st.CP, 700 - Of(CraftAction.BasicTouch).CP - Of(CraftAction.StandardTouch).ComboCP - Of(CraftAction.AdvancedTouch).ComboCP);
            st = Play(s, Simulator.Initial(s), CraftAction.StandardTouch, CraftAction.AdvancedTouch);
            Equal("单独中级加工不接上级加工", (int)st.CP, 700 - Of(CraftAction.StandardTouch).CP - Of(CraftAction.AdvancedTouch).CP);
        }
        if (Has(CraftAction.AdvancedTouch))
        {
            st = Play(s, Simulator.Initial(s), CraftAction.Observe, CraftAction.AdvancedTouch);
            Equal("观察接上级加工", (int)st.CP, 700 - Of(CraftAction.Observe).CP - Of(CraftAction.AdvancedTouch).ComboCP);
        }
        if (Has(CraftAction.RefinedTouch))
        {
            st = Play(s, Simulator.Initial(s), CraftAction.BasicTouch, CraftAction.RefinedTouch);
            Equal("精炼加工连击内静", (int)st.InnerQuiet, 2 + Of(CraftAction.RefinedTouch).InnerQuiet + Of(CraftAction.RefinedTouch).ComboInnerQuiet);
        }

        st = Play(s, Simulator.Initial(s), CraftAction.TrainedPerfection, CraftAction.Observe, CraftAction.PreparatoryTouch, CraftAction.BasicTouch);
        Equal("绝技免一次耐久", (int)st.Durability, s.MaxDurability - Of(CraftAction.BasicTouch).Durability);
        st = Play(s, Simulator.Initial(s), CraftAction.WasteNot, CraftAction.PreparatoryTouch) with { Condition = Condition.Sturdy };
        Equal("俭约", (int)st.Durability, s.MaxDurability - Simulator.Wasted(Of(CraftAction.PreparatoryTouch).Durability));
        Equal("俭约加结实", Simulator.DurabilityCost(st, CraftAction.BasicTouch), (Simulator.Wasted(Of(CraftAction.BasicTouch).Durability) + 1) / 2);
        st = Play(s, Simulator.Initial(s), CraftAction.BasicTouch, CraftAction.BasicTouch, CraftAction.Manipulation, CraftAction.Observe);
        Equal("掌握", (int)st.Durability, s.MaxDurability - 2 * Of(CraftAction.BasicTouch).Durability + Of(CraftAction.Manipulation).RestoreDurability);
        Equal("首次作业技能不因专家技能失效", Simulator.Check(s, Play(s, Simulator.Initial(s), CraftAction.HeartAndSoul, CraftAction.QuickInnovation), CraftAction.Reflect), ActionError.None);

        st = Play(s, Simulator.Initial(s), CraftAction.HeartAndSoul) with { Condition = Condition.Good };
        Check("高品质时保留专心致志", Simulator.Apply(s, st, CraftAction.PreciseTouch, true, Condition.Normal).HeartAndSoulActive);
        Check("通常时消耗专心致志", !Simulator.Apply(s, st with { Condition = Condition.Normal }, CraftAction.PreciseTouch, true, Condition.Normal).HeartAndSoulActive);
        st = Simulator.Initial(s) with { Progress = 9990, FinalAppraisal = 2 };
        st = Simulator.Apply(s, st, CraftAction.BasicSynthesis, true, Condition.Normal);
        Equal("最终确认", (st.Progress, (int)st.FinalAppraisal), (9999, 0));
        st = Simulator.Initial(s) with { Durability = Of(CraftAction.BasicTouch).Durability, Manipulation = 3 };
        Equal("掌握救不了耐久归零", Simulator.Outcome(s, Simulator.Apply(s, st, CraftAction.BasicTouch, true, Condition.Normal)), CraftOutcome.Broken);
    }

    /// <summary>最少放几个 HQ 素材：和逐个枚举的结果一样，少放一个就不够。</summary>
    private static void Materials(GameData data)
    {
        var rng = new Rng(20261230);
        int seen = 0, short_ = 0, wrong = 0, loose = 0, none = 0;
        foreach (var r in data.Recipes.Values)
        {
            var g = r.Ingredients;
            var max = (int)((long)data.LevelRow(r, 100).Quality * r.QualityFactor / 100);
            var full = CraftFactory.InitialQuality(r, max, [.. g.Select(x => x.Amount)]);
            if (full == 0) { if (CraftFactory.FewestHq(r, max, 1) != null) none++; continue; }
            if (CraftFactory.FewestHq(r, max, full + 1) != null) none++;
            long combos = 1;
            foreach (var x in g) if (x.CanBeHq) combos *= x.Amount + 1;
            foreach (var need in new[] { 1, full, 1 + (int)(rng.NextDouble() * full), 1 + (int)(rng.NextDouble() * full) })
            {
                seen++;
                if (CraftFactory.FewestHq(r, max, need) is not { } plan || CraftFactory.InitialQuality(r, max, plan) < need) { short_++; continue; }
                for (var i = 0; i < g.Length; i++)
                {
                    if (plan[i] == 0) continue;
                    var less = (int[])plan.Clone(); less[i]--;
                    if (CraftFactory.InitialQuality(r, max, less) >= need) { loose++; break; }
                }
                if (combos > 20000) continue;
                // 逐个枚举：个数最少，个数相同时初期品质最低
                var best = (Count: int.MaxValue, Quality: int.MaxValue);
                var now = new int[g.Length];
                for (long k = 0; k < combos; k++)
                {
                    var q = CraftFactory.InitialQuality(r, max, now);
                    if (q >= need && (now.Sum(), q).CompareTo(best) < 0) best = (now.Sum(), q);
                    for (var i = 0; i < g.Length; i++) { if (!g[i].CanBeHq) continue; if (++now[i] <= g[i].Amount) break; now[i] = 0; }
                }
                if (best != (plan.Sum(), CraftFactory.InitialQuality(r, max, plan))) wrong++;
            }
        }
        Check($"最少 HQ 素材 {seen} 组都够用", short_ == 0, $"不够 {short_}");
        Check("最少 HQ 素材：少放一个就不够", loose == 0, $"还能少放 {loose}");
        Check("最少 HQ 素材：和逐个枚举一致", wrong == 0, $"不一致 {wrong}");
        Check("最少 HQ 素材：凑不够时不给", none == 0, $"给了 {none}");
    }

    /// <summary>每个配方在几种等级、每套配装下都能建立，数值合理。</summary>
    private static void AllRecipes(GameData data)
    {
        var sets = Enumerable.Range(0, 8).Select(j => GearSet.Load(data, j)).ToArray();
        var bad = 0; var seen = 0;
        foreach (var r in data.Recipes.Values)
            foreach (var g in sets[r.Job])
            {
                var s = CraftFactory.Create(data, r, g.ToCrafter(), r.Ingredients.Select(i => i.Amount).ToArray());
                seen++;
                var ok = s.MaxProgress > 0 && s.MaxDurability > 0 && s.BaseProgress > 0 && s.BaseQuality > 0 && s.InitialQuality <= s.MaxQuality
                    && s.MinimumQuality <= s.MaxQuality && s.Tiers.Low <= s.MaxQuality && s.Tiers.High <= s.MaxQuality;
                if (!ok && bad++ < 5) Console.WriteLine($"  异常配方 {r.Id} {r.Name} 难度{s.MaxProgress} 品质{s.MaxQuality} 耐久{s.MaxDurability} 最低{s.MinimumQuality} 档位{s.Tiers} 初期{s.InitialQuality}");
            }
        Check($"全部配方 × 配装 {seen} 组可建立", bad == 0, $"异常 {bad}");
    }

    /// <summary>要制作设施的配方：等级够的人和普通配方一样；等级不够的，配方降到自己的等级。</summary>
    private static void Facility(GameData data)
    {
        var all = data.Recipes.Values.Where(r => r.RequiredStatus != 0).ToArray();
        var service = new SolveService(data, new Planner(ValueNet.Load(Path.Combine(data.Directory, "solver", "expert.net"))));
        Check("要制作设施的配方都能求解", all.Length > 0 && all.All(r => service.CanSolve(r.Id) && service.Solve(new SolveRequest { Recipe = r.Id, Level = 50, Craftsmanship = 300, Control = 280, Cp = 300 }).Ok));
        Check("等级够时配方不变", all.All(r => data.LevelRow(r, 100) == data.RecipeLevels[r.RecipeLevel] && data.LevelRow(r, r.RecipeLevel) == data.RecipeLevels[r.RecipeLevel]));
        Check("等级不够时降到自己的等级", all.All(r => Enumerable.Range(1, r.RecipeLevel).All(n => data.LevelRow(r, n).Level == n)));
        Check("别的配方不降级", data.Recipes.Values.Where(r => r.RequiredStatus == 0 && r.MaxAdjustLevel == 0).All(r => data.LevelRow(r, 1) == data.RecipeLevels[r.RecipeLevel]));
    }

    /// <summary>反推属性：给出的够用，开不了工的不算，换上的食药确实更好。</summary>
    private static void StatNeeds(GameData data)
    {
        var planner = new Planner(ValueNet.Load(Path.Combine(data.Directory, "solver", "expert.net")));
        var r = data.Recipes[36988];
        var low = new Stats(5100, 4700, 620);
        StatTrial? Build(Stats s, int least)
        {
            if (s.Craftsmanship < least) return null;
            var made = CraftFactory.Create(data, r, Crafter.FromTotal(s, 100, false));
            CraftSpec With(double good) => made.With(SolveService.WithGoodChance(made.ConditionOdds, good));
            var spec = With(SolveService.UsualGoodChance);
            var goal = spec.Goal(r);
            return new(spec, With(SolveService.RealGoodChance), new Advisor(planner, r, spec, goal), new Advisor(planner, r, spec, goal, depth: 1), Simulator.Initial(spec), goal);
        }
        var news = new List<StatNews>();
        var finder = new StatFinder(s => Build(s, 0), 0.95, news.Add);
        var now = finder.Measure(low);
        for (; now.Rate >= 0.95 && low.Control > 3000; now = finder.Measure(low)) low = new(low.Craftsmanship, low.Control - 200, low.CP - 10);
        Check("现在的属性不够稳", now.Rate < 0.95, $"{now.Rate:P1}");
        var need = finder.Find(StatKind.All, low);
        Check("三项一起加能找到够用的", need.Enough && need.Rate >= 0.95 && need.To.Control > low.Control && need.To.CP > low.CP, $"{need}");
        // 换一批球色也要够：各局的球色如果串在一起，这里会差很多
        int ok = 0; const int games = 400;
        var t = Build(need.To, 0)!;
        for (var i = 0; i < games; i++)
        {
            var rng = new Rng((ulong)i * 7 + 99991);
            var st = t.Start;
            while (!Simulator.IsFinished(t.Real, st) && t.Advisor.Decide(st) is var a && a != CraftAction.None) st = Simulator.Step(t.Real, st, a, ref rng);
            if (Simulator.Outcome(t.Real, st) == CraftOutcome.Completed && st.Quality >= t.Goal) ok++;
        }
        Check("换一批球色复测也够", ok >= games * 0.92, $"{ok}/{games}");
        Check("报告了进度", news.Count > 0 && news.All(n => n.Games > 0 && n.Reached <= n.Games) && news.Any(n => n.Sure));
        Check("开不了工时不算达标", new StatFinder(s => Build(s, 5200), 0.95).Measure(low) == (0, 0));
        var foods = finder.Foods(data.Consumables, low, null, null);
        Check("换食药的结果是真吃得到的数", foods.Count > 0 && foods.All(f => f.Total == StatFinder.Total(low, f.Food, f.Potion) && f.Total != low && f.Enough == f.Rate >= 0.95));
    }

    private static void Fuzz(GameData data)
    {
        var recipes = data.Recipes.Values.OrderBy(r => r.Id).ToArray();
        var sets = Enumerable.Range(0, 8).Select(j => GearSet.Load(data, j)).ToArray();
        long steps = 0; var bad = 0;
        var seen = new long[11];
        ulong Play(int i)
        {
            var rng = new Rng((ulong)i);
            var r = i % 2 == 0 ? recipes[rng.Next(recipes.Length)] : data.Recipes[data.Suite[rng.Next(data.Suite.Count)].Recipe];
            var g = sets[r.Job][rng.Next(sets[r.Job].Count)];
            var s = CraftFactory.Create(data, r, g.ToCrafter(rng.Next(2) == 0, rng.Next(2) == 0) with { Level = 100 - rng.Next(40) });
            var st = Simulator.Initial(s);
            ulong hash = 0;
            Span<CraftAction> usable = stackalloc CraftAction[64];
            while (!Simulator.IsFinished(s, st) && st.Step < 200)
            {
                var n = 0;
                foreach (ref readonly var a in ActionInfo.All) if (Simulator.Check(s, st, a.Action) == ActionError.None) usable[n++] = a.Action;
                if (n == 0) break;
                st = Simulator.Step(s, st, usable[rng.Next(n)], ref rng);
                Interlocked.Increment(ref steps); Interlocked.Increment(ref seen[(int)st.Condition]);
                if (st.CP < 0 || st.CP > s.MaxCP || st.Durability < 0 || st.Durability > s.MaxDurability || st.Quality > s.MaxQuality || st.Progress > s.MaxProgress || st.InnerQuiet > 10)
                    Interlocked.Increment(ref bad);
                hash = hash * 31 + (ulong)st.GetHashCode() + (ulong)st.Quality;
            }
            return hash;
        }
        const int n = 40000;
        var first = new ulong[n];
        Parallel.For(0, n, i => first[i] = Play(i));
        Check($"随机制作 {steps} 步不越界", bad == 0, $"异常 {bad}");
        Check("相同种子结果相同", Enumerable.Range(0, 500).All(i => Play(i) == first[i]));
        Check("十一种制作状态都出现过", seen.All(x => x > 0), string.Join(",", seen));
    }
}
