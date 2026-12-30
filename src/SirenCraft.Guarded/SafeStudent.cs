using SirenCraft.Core;
namespace SirenCraft.Solver;

// Dimensionless features, no raw recipe identifiers, stats, seed or elapsed wall time.
public sealed class SafeStudent
{
    internal static int[] Features(CraftSpec s, CraftState x) => [
        (int)x.Condition, x.InnerQuiet,x.CP/12,x.Durability,x.Veneration,x.Innovation,
        x.GreatStrides,x.Manipulation,x.WasteNot,x.Expedience,x.MuscleMemory,x.FinalAppraisal,
        x.TrainedPerfectionReady?2:x.TrainedPerfectionActive?1:0,
        x.HeartAndSoulReady?2:x.HeartAndSoulActive?1:0,x.QuickInnovationLeft,x.CarefulObservationLeft,
        x.MaterialMiracleLeft,x.MaterialMiracleMs/2500,
        (s.MaxProgress-x.Progress)*10/s.BaseProgress,(s.MaxQuality-x.Quality)/s.BaseQuality,
        x.Quality*20/s.MaxQuality,(int)x.Combo,x.Step==1?1:0,
        x.Condition==Condition.Good?1:0,x.Condition==Condition.Pliant?1:0,
        x.Condition==Condition.Primed?1:0,x.Condition==Condition.Sturdy?1:0,
        x.Condition==Condition.GoodOmen?1:0,x.Condition==Condition.Malleable?1:0,
        x.Durability+x.Manipulation*5,x.CP<24?x.CP:24];

    private readonly int[][] nodes;
    private SafeStudent(int[][] tree) => nodes = tree;

    public static SafeStudent Load(string file)
    {
        var lines = File.ReadAllLines(file);
        if (lines.Length < 2 || lines.Length > 4096 || lines[0] != "SC-CART-1") throw new InvalidDataException();
        var tree = lines.Skip(1).Select(l => l.Split(' ').Select(int.Parse).ToArray()).ToArray();
        for (int i = 0; i < tree.Length; i++)
        {
            var t = tree[i];
            if (t.Length != 7 || t[0] is < -1 or >= 31 ||
               t[0] >= 0 && (t[2] <= i || t[3] <= i || t[2] >= tree.Length || t[3] >= tree.Length) ||
               t[4] is <= 0 or > 255 || !Enum.IsDefined((CraftAction)t[4]) ||
               t[5] < 1 || t[6] < t[5]) throw new InvalidDataException();
        }
        return new(tree);
    }

    internal CraftAction Predict(CraftSpec spec, CraftState state)
    {
        var features = Features(spec, state);
        var t = nodes[0];
        while (t[0] >= 0) t = nodes[features[t[0]] <= t[1] ? t[2] : t[3]];
        return t[6] >= 24 && t[5] * 100L >= 98L * t[6] ? (CraftAction)t[4] : CraftAction.None;
    }
}
