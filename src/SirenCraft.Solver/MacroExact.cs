using System.Runtime.CompilerServices;
using SirenCraft.Core;

namespace SirenCraft.Solver;

/// <summary>
/// 算宏的精确搜索：用 <see cref="MacroBound"/> 算每个局面最多还能到多少，够不到手上这条的就扔。
/// 按剩下的资源分层，花得一样多的才放在一起比，不然还没花耐久的总占便宜。每层最多留 width 个；
/// 一次都没扔过够得到的，就证明手上这条是最好的。不用估值网络。
/// </summary>
public sealed class MacroExact(CraftSpec s, CraftState start, bool black, MacroBound bound)
{
    private struct Item
    {
        public Spot At; public MacroSolver.Low Low; public ulong Key; public int Parent; public CraftAction Action; public float Seconds, Top;
    }

    /// <summary>一个技能在某种增益下的效果，提前算好，展开时直接查。</summary>
    /// <param name="Progress">平常、有坚信、耐久不够、有坚信又耐久不够时各加多少进展</param>
    private readonly record struct Act(CraftAction Action, int To, short CP, byte Durability, (int Usual, int Muscle, int Short, int Both) Progress, int Quality, int Poor, int Excellent, float Seconds, bool Free, bool Heart);

    private readonly Act[][] _acts = Table(s);

    private static Act[][] Table(CraftSpec s)
    {
        var all = new Act[MacroBound.Shapes][];
        for (var shape = 0; shape < all.Length; shape++)
        {
            // 进展给得很低、耐久给得很高，免得一下就做完或做坏，后面的效果都没了
            var st = MacroBound.Unpack(shape) with { Progress = -1_000_000, Durability = 1000, CP = 5000, Step = 2, HeartAndSoulReady = true, QuickInnovationLeft = 1, TrainedPerfectionReady = true };
            var list = new List<Act>();
            foreach (var a in Usable)
            {
                var opening = a is CraftAction.MuscleMemory or CraftAction.Reflect;
                var heart = a is CraftAction.PreciseTouch or CraftAction.IntensiveSynthesis;
                // 起手技能只在什么增益都没有时用得上
                if (opening && shape != 0) continue;
                var was = st with { Step = (short)(opening ? 1 : 2), HeartAndSoulActive = heart, HeartAndSoulReady = !heart };
                if (!MacroSolver.Certain(s, was, a)) continue;
                var to = Simulator.Apply(s, was, a, true, Condition.Normal);
                int Gain(bool muscle, bool less) => Simulator.ProgressGain(s, was with { MuscleMemory = (byte)(muscle ? 1 : 0), Durability = (short)(less ? 5 : 1000) }, a);
                int Touch(Condition c) => Simulator.QualityGain(s, was with { Condition = c }, a);
                list.Add(new(a, MacroBound.Shape(to), (short)Simulator.CPCost(was, a), ActionInfo.Of(a).Durability, (Gain(false, false), Gain(true, false), Gain(false, true), Gain(true, true)), Touch(Condition.Normal), Touch(Condition.Poor), Touch(Condition.Excellent), ActionInfo.Of(a).Seconds, !Simulator.ChangesCondition(s, a), heart));
            }
            all[shape] = [.. list];
        }
        return all;
    }

    /// <summary>用一个技能；用不了返回 false。规则和 <see cref="Simulator"/> 一样，只是查表，自测里逐步对过。</summary>
    private bool Step(in Spot st, in Act a, bool first, out Spot to)
    {
        to = st;
        if (st.CP < a.CP || a.Heart && !st.HeartActive) return false;
        switch (a.Action)
        {
            case CraftAction.MuscleMemory or CraftAction.Reflect when !first:
            case CraftAction.PrudentTouch or CraftAction.PrudentSynthesis when st.WasteNot > 0:
            case CraftAction.TrainedPerfection when !st.PerfectReady:
            case CraftAction.HeartAndSoul when !st.HeartReady:
            case CraftAction.QuickInnovation when st.Quick == 0:
                return false;
        }
        int cost = a.Durability == 0 || st.PerfectActive ? 0 : st.WasteNot > 0 ? Simulator.Wasted(a.Durability) : a.Durability;
        to.Shape = a.To;
        to.CP -= a.CP;
        to.Durability = (short)Math.Max(0, st.Durability - cost);
        if (a.Durability > 0) to.PerfectActive = false;
        if (a.Heart) to.HeartActive = false;
        if (a.Progress.Usual > 0)
        {
            var less = st.Durability < cost;
            to.Progress = Math.Min(s.MaxProgress, st.Progress + (st.Muscle > 0 ? less ? a.Progress.Both : a.Progress.Muscle : less ? a.Progress.Short : a.Progress.Usual));
            to.Muscle = 0;
        }
        if (to.Progress >= s.MaxProgress || to.Durability <= 0) return true;
        if (!a.Free)
        {
            if (st.Manipulation > 0 && a.Action != CraftAction.Manipulation) to.Durability = (short)Math.Min(s.MaxDurability, to.Durability + ActionInfo.Of(CraftAction.Manipulation).RestoreDurability);
            if (to.WasteNot > 0) to.WasteNot--;
            if (to.Manipulation > 0) to.Manipulation--;
            if (to.Muscle > 0) to.Muscle--;
        }
        switch (a.Action)
        {
            case CraftAction.WasteNot or CraftAction.WasteNot2: to.WasteNot = ActionInfo.TurnsAt(s.Level, a.Action); break;
            case CraftAction.Manipulation: to.Manipulation = ActionInfo.TurnsAt(s.Level, a.Action); break;
            case CraftAction.MuscleMemory: to.Muscle = ActionInfo.TurnsAt(s.Level, a.Action); break;
            case CraftAction.MastersMend or CraftAction.ImmaculateMend: to.Durability = (short)Math.Min(s.MaxDurability, to.Durability + ActionInfo.Of(a.Action).RestoreDurability); break;
            case CraftAction.TrainedPerfection: to.PerfectReady = false; to.PerfectActive = true; break;
            case CraftAction.HeartAndSoul: to.HeartReady = false; to.HeartActive = true; break;
            case CraftAction.QuickInnovation: to.Quick--; break;
        }
        return true;
    }

    private MacroSolver.Low After(in MacroSolver.Low low, in Act a)
    {
        if (a.Free) return low;
        int Plus(int quality, int gain) => quality == MacroSolver.Low.Never ? quality : Math.Min(s.MaxQuality, quality + gain);
        var normal = Plus(low.Normal, a.Quality);
        return black ? new(Math.Min(normal, Plus(low.Poor, a.Poor)), normal, Plus(low.Excellent, a.Excellent)) : new(normal, MacroSolver.Low.Never, MacroSolver.Low.Never);
    }

    /// <summary>按查表的规则走一遍，给自测和 <see cref="Simulator"/> 对。走不通返回 null。</summary>
    public (int Progress, int Durability, int CP, MacroSolver.Low Low)? Replay(IReadOnlyList<CraftAction> actions)
    {
        var (at, low) = (Spot.Of(start), new MacroSolver.Low(start.Quality, MacroSolver.Low.Never, MacroSolver.Low.Never));
        for (var i = 0; i < actions.Count; i++)
        {
            var k = Array.FindIndex(_acts[at.Shape], x => x.Action == actions[i]);
            if (k < 0 || !Step(at, _acts[at.Shape][k], i == 0 && start.Step == 1, out var to)) return null;
            low = After(low, _acts[at.Shape][k]); at = to;
        }
        return (at.Progress, at.Durability, at.CP, low);
    }

    /// <summary>上一轮有没有扔掉过还够得到的局面；没有就说明结果已经是最好的。</summary>
    public bool Complete { get; private set; }

    private static readonly CraftAction[] Usable = [.. ActionInfo.All.ToArray().Where(a => !a.Has(ActionTraits.Mission) && !a.Has(ActionTraits.Free) || a.Action is CraftAction.HeartAndSoul or CraftAction.QuickInnovation).Select(a => a.Action).Where(a => a is not (CraftAction.TricksOfTheTrade or CraftAction.TrainedEye))];

    // 局面放好就不动，各层只记编号，排序和去重都不用搬它
    // 分块存，不够就加一块，免得扩容时新旧两份同时占内存
    private const int Block = 4096;
    private Item[][] _blocks = new Item[64][];
    private int _used, _room;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ref Item At(int id) => ref _blocks[id >> 12][id & Block - 1];
    private readonly Stack<int> _free = new();
    // 去重用的散列表：每个格子串着同一组的编号
    private int[] _heads = new int[256], _links = new int[Block];

    private void Grow()
    {
        var k = _room / Block;
        if (k == _blocks.Length) Array.Resize(ref _blocks, k * 2);
        _blocks[k] = new Item[Block]; _room += Block;
    }

    private sealed class Layer
    {
        /// <summary>前半是名次（小的在前），后半是编号</summary>
        public ulong[] Order = new ulong[64];
        public int Count;
        /// <summary>已经留满时最差的名次，不比它好就不用放进来</summary>
        public ulong Gate = ulong.MaxValue;
    }

    /// <param name="goal">到这么多就够，多了不算</param>
    /// <param name="best">手上已有的品质，要比它高才算；没有就给 -1</param>
    /// <param name="width">每层留多少个局面</param>
    /// <param name="tell">花掉了百分之几的资源，又看了多少个局面</param>
    public CraftAction[]? Sweep(int goal, int best, int width, int most, Action<int, long>? tell = null)
    {
        Complete = true; _used = 0; _free.Clear();
        long seen = 0;
        var full = bound.Budget(Spot.Of(start));
        var layers = new Layer?[full + 1];
        var spare = new Stack<Layer>();
        var past = new List<(int Parent, CraftAction Action, byte Steps)>();
        (int Parent, CraftAction Action, float Seconds)? hit = null;
        Put(full, new() { At = Spot.Of(start), Low = new(start.Quality, MacroSolver.Low.Never, MacroSolver.Low.Never), Parent = -1, Top = float.MaxValue }, 0);
        for (var b = full; b >= 0; b--)
        {
            // 修满耐久可能一点资源都不损失，会落回同一层，所以同一层要反复清空
            while (layers[b] is { } layer)
            {
                layers[b] = null;
                Thin(layer);
                for (var i = 0; i < layer.Count; i++)
                {
                    var from = At((int)(uint)layer.Order[i]);
                    _free.Push((int)(uint)layer.Order[i]);
                    var steps = from.Parent < 0 ? 0 : past[from.Parent].Steps + 1;
                    if (from.Top <= best || steps >= most - 1) continue;
                    var me = past.Count;
                    past.Add((from.Parent, from.Action, (byte)steps));
                    var acts = _acts[from.At.Shape];
                    for (var k = 0; k < acts.Length; k++)
                    {
                        ref readonly var a = ref acts[k];
                        if (!Step(from.At, a, steps == 0 && start.Step == 1, out var to)) continue;
                        var low = After(from.Low, a);
                        var seconds = from.Seconds + a.Seconds;
                        if (to.Progress >= s.MaxProgress || to.Durability <= 0)
                        {
                            if (to.Progress < s.MaxProgress) continue;
                            var q = Math.Min(goal, low.Min);
                            if (q > best || q == best && hit is { } h && seconds < h.Seconds) { best = q; hit = (me, a.Action, seconds); }
                            continue;
                        }
                        seen++;
                        var top = bound.Most(to, low.Normal, low.Excellent, low.Poor);
                        if (Math.Min(goal, top) <= best) continue;
                        // 上限高的在前，一样就用时短的在前
                        var rank = (ulong)Math.Clamp((1 << 20) - top, 0, (1 << 20) - 1) << 12 | (uint)Math.Min(4095, (int)(seconds * 4));
                        Put(Math.Min(b, bound.Budget(to)), new() { At = to, Low = low, Key = to.Key, Parent = me, Action = a.Action, Seconds = seconds, Top = Math.Min(goal, top) }, rank);
                    }
                }
                layer.Count = 0; layer.Gate = ulong.MaxValue; spare.Push(layer);
                tell?.Invoke((full - b) * 100 / Math.Max(1, full), seen); seen = 0;
            }
        }
        if (hit is not { } f) return null;
        var path = new List<CraftAction> { f.Action };
        for (var p = f.Parent; past[p].Parent >= 0; p = past[p].Parent) path.Add(past[p].Action);
        path.Reverse();
        return [.. path];

        void Put(int at, in Item item, ulong rank)
        {
            var layer = layers[at] ??= spare.TryPop(out var old) ? old : new();
            if (rank >= layer.Gate) { Complete = false; return; }
            if (!_free.TryPop(out var id)) { id = _used++; if (id == _room) Grow(); }
            At(id) = item;
            if (layer.Count == layer.Order.Length) Array.Resize(ref layer.Order, layer.Count * 2);
            layer.Order[layer.Count++] = rank << 32 | (uint)id;
            if (layer.Count >= width * 3) Thin(layer);
        }

        // 排好名次，去掉处处不如别人的，留前 width 个
        void Thin(Layer layer)
        {
            Array.Sort(layer.Order, 0, layer.Count);
            var size = 256;
            while (size < width * 2) size *= 2;
            if (_heads.Length < size) _heads = new int[size];
            Array.Fill(_heads, -1, 0, size);
            if (_links.Length < _room) _links = new int[_room];
            var kept = 0;
            for (var i = 0; i < layer.Count; i++)
            {
                var id = (int)(uint)layer.Order[i];
                ref readonly var x = ref At(id);
                if (x.Top <= best || kept == width)
                {
                    if (x.Top > best) { Complete = false; layer.Gate = Math.Min(layer.Gate, layer.Order[kept - 1] >> 32); }
                    _free.Push(id); continue;
                }
                ref var head = ref _heads[(int)(x.Key * 0x9E3779B97F4A7C15 >> 40) & size - 1];
                var beaten = false;
                for (var k = head; k >= 0 && !beaten; k = _links[k]) { ref readonly var y = ref At(k); beaten = y.Key == x.Key && Covers(y, x); }
                if (beaten) { _free.Push(id); continue; }
                _links[id] = head; head = id;
                layer.Order[kept++] = layer.Order[i];
            }
            layer.Count = kept;
        }
    }

    private static bool Covers(in Item a, in Item b)
        => a.At.CP >= b.At.CP && a.At.Durability >= b.At.Durability && a.At.Progress >= b.At.Progress && a.Low.Normal >= b.Low.Normal && a.Low.Excellent >= b.Low.Excellent && a.Low.Poor >= b.Low.Poor && a.Seconds <= b.Seconds;
}

/// <summary>算宏用的精简局面。内静、改革、阔步、崇敬和连击合成一个编号 <see cref="Shape"/>。品质另外记。</summary>
public struct Spot
{
    public int Shape, Progress;
    public short CP, Durability;
    public byte WasteNot, Manipulation, Muscle, Quick;
    public bool PerfectReady, PerfectActive, HeartReady, HeartActive;

    /// <summary>增益完全一样的才放在一起比。</summary>
    public readonly ulong Key => (uint)Shape | (ulong)WasteNot << 16 | (ulong)Manipulation << 20 | (ulong)Muscle << 24 | (ulong)Quick << 28
        | (PerfectReady ? 1ul << 30 : 0) | (PerfectActive ? 1ul << 31 : 0) | (HeartReady ? 1ul << 32 : 0) | (HeartActive ? 1ul << 33 : 0);

    public static Spot Of(in CraftState st) => new()
    {
        Shape = MacroBound.Shape(st), Progress = st.Progress, CP = st.CP, Durability = st.Durability, WasteNot = st.WasteNot, Manipulation = st.Manipulation, Muscle = st.MuscleMemory, Quick = st.QuickInnovationLeft,
        PerfectReady = st.TrainedPerfectionReady, PerfectActive = st.TrainedPerfectionActive, HeartReady = st.HeartAndSoulReady, HeartActive = st.HeartAndSoulActive,
    };
}
