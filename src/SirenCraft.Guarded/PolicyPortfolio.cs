using System.Text.Json;
using SirenCraft.Core;
namespace SirenCraft.Solver;

/// <summary>Opening policy with an optional time-window continuation. The value samples are paired simulator outcomes.
/// No mutable planner, random stream or episode identifier is stored in this model.</summary>
public sealed class PolicyPortfolio
{
    public enum Arm { Baseline, Opportunity, Closing, Deadline }
    public readonly record struct Context(int Timer, int Progress, int Quality, int Work, int Touch, int CP,
        int Durability, bool Specialist, int Miracles)
    {
        public static Context Of(Recipe recipe, CraftSpec s) => new(recipe.MissionSeconds, s.MaxProgress,
            s.MaxQuality, s.BaseProgress, s.BaseQuality, s.MaxCP, s.MaxDurability, s.Specialist, s.MaterialMiracleCharges);
        internal double Load => (1.35 * Progress / Work + Quality / (double)Touch) / (CP + 2.0 * Durability);
        internal int Band => Load < .22 ? 0 : Load < .25 ? 1 : 2;
        internal bool SameDomain(Context x) => Timer == x.Timer && Progress == x.Progress && Quality == x.Quality &&
            Durability == x.Durability && Specialist == x.Specialist && Miracles == x.Miracles;
    }
    public readonly record struct Trial(Context Start, Arm Policy, double Gain, bool Finished);
    public readonly record struct Sample(Context Start, Arm Policy, int N, double Sum, double Squares, int Unsafe);
    public readonly record struct Estimate(Arm Policy, int Support, int Gears, double Effective, double Gain, double Error,
        bool Eligible, double Lower);
    public readonly record struct Decision(Arm Raw, Arm Supported, Arm Selected, Estimate Opportunity, Estimate Closing, Estimate Deadline);
    private readonly Sample[] cells;
    public bool Guarded { get; private init; }
    public bool Conditional { get; private init; }
    private sealed record Model(int Version, bool Guarded, bool Conditional, Sample[] Cells);
    private PolicyPortfolio(Sample[] samples) => cells = samples;
    public static PolicyPortfolio Fit(IEnumerable<Trial> trials, bool guarded = false, bool conditional = false)
    {
        var cells = trials.GroupBy(v => (v.Start, v.Policy)).Select(g =>
            new Sample(g.Key.Start, g.Key.Policy, g.Count(), g.Sum(r => r.Gain),
                g.Sum(r => r.Gain * r.Gain), g.Count(r => !r.Finished))).ToArray();
        return new(cells) { Guarded = guarded, Conditional = conditional };
    }
    public void Save(string path) => File.WriteAllText(path, JsonSerializer.Serialize(new Model(1, Guarded, Conditional, cells)));
    public static PolicyPortfolio Load(string path)
    {
        var model = JsonSerializer.Deserialize<Model>(File.ReadAllText(path)) ?? throw new InvalidDataException();
        if (model.Version != 1 || model.Cells == null) throw new InvalidDataException();
        var samples = model.Cells;
        if (samples.Length > 100000 || samples.Any(x => x.N <= 0 || x.Unsafe < 0 || x.Unsafe > x.N ||
            !Enum.IsDefined(x.Policy) || x.Start.Work <= 0 || x.Start.Touch <= 0 || x.Start.CP <= 0 ||
            Math.Abs(x.Sum) > 100.0 * x.N || x.Squares < 0 || x.Squares > 10000.0 * x.N ||
            x.Sum * x.Sum > x.Squares * x.N + 1e-6) ||
            samples.DistinctBy(x => (x.Start, x.Policy)).Count() != samples.Length) throw new InvalidDataException();
        return new(samples) { Guarded = model.Guarded, Conditional = model.Conditional };
    }

    // Predict the within-seed advantage over the reference policy by a local
    // kernel regression. Cap each equipment profile's influence. Count distinct
    // base stats rather than treating recipe aliases as additional gear.
    private Estimate Predict(Context x, Arm arm)
    {
        double total = 0, sum = 0, squares = 0, denom = 0;
        int support = 0, gears = 0, unsafeCount = 0;
        bool late = Conditional && arm == Arm.Deadline;
        bool familiar = false;
        var parts = new List<(double w, double mean)>();
        static double Sq(double y) => y * y;
        foreach (var row in cells)
        {
            var k = row.Start;
            if (row.Policy != arm || !x.SameDomain(k)) continue;
            double distance = Sq((k.Work - x.Work) / 19.0) + Sq((k.Touch - x.Touch) / 19.0) + Sq((k.CP - x.CP) / 36.0);
            // The terminal decision is evaluated only among trajectories
            // reaching the final time window. Pool peers with identical mechanics
            // and specialist abilities, retain a local out-of-domain check.
            if (distance <= 9) familiar = true;
            if (late) distance = 0;
            if (distance > 9) continue;
            if (late || k.Band == x.Band) { support += row.N; gears++; unsafeCount += row.Unsafe; }
            double w = Math.Exp(-distance / 2) * Math.Min(1, 32.0 / row.N);
            total += w * row.N;
            denom += w * w * row.N;
            sum += w * row.Sum;
            squares += w * row.Squares;
            parts.Add((w * row.N, row.Sum / row.N));
        }
        if (!familiar || total <= 0) return new(arm, 0, 0, 0, 0, 0, false, 0);
        double eff = total * total / denom;
        double mean = sum / total;
        double noise = Math.Max(0, squares / total - mean * mean) / Math.Max(1, eff - 1);
        double between = parts.Sum(v => Sq(v.w * (v.mean - mean) / total)) * parts.Count / Math.Max(1, parts.Count - 1);
        double error = Math.Sqrt(Math.Max(noise, between));
        double gain = mean * eff / (eff + 32);
        // Deterministic baseline, one abstract decision, then an absorbing end
        // state. Unsupported actions retain their baseline mass (zero here).
        bool eligible = support >= 64 && gears >= 3 && eff >= 48 && unsafeCount == 0;
        return new(arm, support, gears, eff, gain, error, eligible, gain - 1.28 * error - .10);
    }
    public Decision Select(Context x)
    {
        var a = Predict(x, Arm.Opportunity);
        var b = Predict(x, Arm.Closing);
        var c = Predict(x, Arm.Deadline);
        Arm Best(bool support, bool conservative)
        {
            double Score(Estimate e) => support && !e.Eligible ? double.NegativeInfinity : conservative ? e.Lower : e.Gain;
            double u = Score(a), v = Score(b), w = Score(c);
            // Conditional late values and whole-craft values have different denominators.
            // Open with the reference before considering a terminal intervention.
            if (Conditional && Math.Max(u, v) <= 0 && w > 0) return Arm.Deadline;
            if (!Conditional && w > Math.Max(0, Math.Max(u, v))) return Arm.Deadline;
            if (Math.Max(u, v) <= 0) return Arm.Baseline;
            return u >= v ? Arm.Opportunity : Arm.Closing;
        }
        return new(Best(false, false), Best(true, false), Best(true, true), a, b, c);
    }

    public HqSession? Prepare(Recipe recipe, CraftSpec spec, Planner planner, SetupPolicy setup, out Arm arm,
        bool useMiracle = false)
    {
        var session = HqSession.PrepareAdaptive(recipe, spec, planner, setup, HqSession.Scoring.Curve, useMiracle);
        arm = Arm.Baseline;
        if (session == null || !spec.Expert || spec.InitialQuality != 0 || !spec.ManipulationUnlocked ||
            spec.SteadyHandCharges != 0 || spec.GoodMultiplier != 1.5f) return session;
        arm = Select(Context.Of(recipe, spec)).Selected;
        if (arm == Arm.Deadline) session.EnableDeadline(Guarded);
        if (arm == Arm.Closing) session.EnableClosingPolicy();
        if (arm == Arm.Opportunity) session.ConfigureOpportunity(true);
        return session;
    }
}
