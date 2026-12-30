using SirenCraft.Core;
using static SirenCraft.Core.CraftAction;
namespace SirenCraft.Solver;

public sealed partial class HqSession
{
    private bool convert;
    private readonly Dictionary<(CraftState, int, int), double> conversionValues = new();
    public int Conversions { get; private set; }
    public int PriceChanges { get; private set; }

    // Discount speed less when the time budget covers both the predicted
    // continuation and an extra repair cycle. Require an independently safe
    // replacement and a non-trivial gain after undoing the speed discount.
    private CraftAction PriceSlack(CraftState x, CraftAction proposal, Planner search)
    {
        if (options.Count < 2 || x.CP < 70 || x.Quality >= spec.MaxQuality || !float.IsFinite(remaining))
            return proposal;
        int i = options.FindIndex(c => c.Action == proposal);
        if (i < 0 || remaining < options[i].Seconds * 1.5 + 35) return proposal;
        double Score(Choice c) => Math.Min(1, c.Value / Math.Pow(search.Net.TimeFactor, c.Seconds / ValueNet.TimeStep));
        double value = Score(options[i]) + .002;
        CraftAction pick = proposal;
        foreach (var c in options)
        {
            if (c.Seconds * 1.5 + 35 > remaining || c.Action == proposal) continue;
            double score = Score(c);
            if (score > value && Allowed(x, c.Action)) (pick, value) = (c.Action, score);
        }
        if (pick != proposal) PriceChanges++;
        return pick;
    }

    public void EnableConversion()
    {
        if (turns != 0) throw new InvalidOperationException("Configure before starting");
        convert = spec.Expert;
    }

    // Compare spending Inner Quiet now with preserving it for another condition.
    // This restricted DP never assumes a lucky orb, a successful gamble or a repair.
    // It prices waiting in CP, buff ticks and integer animation time. Every leaf
    // must retain a certain synthesis under Normal, or it is rejected.
    private CraftAction ConvertQuality(CraftState x, CraftAction proposal)
    {
        bool expires = (x.GreatStrides == 1 || x.Innovation == 1 || x.Condition == Condition.Good)
            && x.Durability <= 25 && x.CP <= 58 && x.Manipulation <= 1;
        if (proposal != ByregotsBlessing && !expires || x.InnerQuiet < 4 || x.Quality >= spec.MaxQuality ||
            x.FinalAppraisal != 0 || x.CP > 125 || spec.MaxProgress - x.Progress > 1.8 * spec.BaseProgress ||
            proposal == None || !Allowed(x, proposal)) return proposal;
        int ms = (int)Math.Clamp(Math.Floor(1000d * remaining), 0, 120000);
        conversionValues.Clear();
        double best = Cash(x, ms);
        if (best < 0) return proposal;
        var pick = ByregotsBlessing;
        var prior = proposal == ByregotsBlessing ? best : Continuation(x, proposal, ms);
        if (prior >= 100 || prior < 0) return proposal;
        foreach (var a in Setups)
        {
            double value = WaitValue(x, a, ms, 3);
            if (value > best) (best, pick) = (value, a);
        }
        if (best < prior + 1 || !Allowed(x, pick)) return proposal;
        Conversions++;
        return pick;
    }

    // Price the incumbent with the same finishing test. When a touch
    // consumes the last durability for Blessing it can still yield HQ itself.
    private double Continuation(CraftState x, CraftAction a, int ms)
    {
        if (Setups.Contains(a)) return WaitValue(x, a, ms, 3);
        if (!ActionInfo.Of(a).Has(ActionTraits.Quality)) return -1;
        ms -= CostMs(a);
        double p = Simulator.SuccessRate(x, a), expected = 0;
        var odds = Simulator.NextConditionOdds(spec, x, a);
        for (int j = 0; j < (p < 1 ? 2 : 1); j++)
        {
            var y = Simulator.Apply(spec, x, a, j == 0, Condition.Normal);
            for (int i = 0; i < odds.Length; i++)
            {
                if (odds[i] <= 0) continue;
                y.Condition = (Condition)i;
                double value = Reward(y.Quality);
                if (!Simulator.IsFinished(spec, y))
                    value = Math.Max(value, Cash(y, ms));
                expected += (j == 0 ? p : 1 - p) * odds[i] * value;
            }
        }
        return expected;
    }

    private static readonly CraftAction[] Setups = [GreatStrides,Innovation,QuickInnovation,
        Observe,CarefulObservation,TricksOfTheTrade];

    private int CostMs(CraftAction a) => (int)(1000 * ActionInfo.Of(a).Seconds) + stepMarginMs;
    private double Cash(CraftState x, int ms)
    {
        if (ms < CostMs(ByregotsBlessing) + CostMs(BasicSynthesis) ||
            Simulator.Check(spec, x, ByregotsBlessing) != ActionError.None) return -1;
        var y = Simulator.Apply(spec, x, ByregotsBlessing, true, Condition.Normal);
        if (y.Durability <= 0 || y.FinalAppraisal != 0) return -1;
        int need = spec.MaxProgress - y.Progress;
        if (Simulator.ProgressGain(spec, y, BasicSynthesis) < need &&
            (Simulator.Check(spec, y, CarefulSynthesis) != ActionError.None ||
             Simulator.ProgressGain(spec, y, CarefulSynthesis) < need)) return -1;
        return Reward(y.Quality);
    }

    private double WaitValue(CraftState x, CraftAction a, int ms, int depth)
    {
        if (a == GreatStrides && x.GreatStrides > 0 ||
            a is Innovation or QuickInnovation && x.Innovation > 0 ||
            Simulator.Check(spec, x, a) != ActionError.None) return -1;
        ms -= CostMs(a);
        if (ms < CostMs(ByregotsBlessing) + CostMs(BasicSynthesis)) return -1;
        var odds = Simulator.NextConditionOdds(spec, x, a);
        var y = Simulator.Apply(spec, x, a, true, Condition.Normal);
        double mean = 0, worst = 101;
        for (int i = 0; i < odds.Length; i++)
        {
            if (odds[i] <= 0) continue;
            y.Condition = (Condition)i;
            var key = (y, ms, depth);
            if (!conversionValues.TryGetValue(key, out double v))
            {
                v = Cash(y, ms);
                if (depth > 1)
                    foreach (var next in Setups) v = Math.Max(v, WaitValue(y, next, ms, depth - 1));
                conversionValues[key] = v;
            }
            if (v < 0) return -1;
            mean += odds[i] * v;
            worst = Math.Min(worst, v);
        }
        return .9 * mean + .1 * worst;
    }
}
