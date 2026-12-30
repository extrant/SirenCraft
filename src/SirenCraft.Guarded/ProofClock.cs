using System.Diagnostics;
namespace SirenCraft.Solver;

internal sealed class ProofExpired : Exception { }

// One clock belongs to one foreground session. Throw past recursive
// callers so an incomplete branch cannot be memoized as impossible.
internal sealed class ProofClock
{
    internal long Until;
    int work;
    private int quantum;
    int limit;
    internal int Cuts { get; private set; }
    internal int Watchdogs { get; private set; }
    internal int Work => work;
    internal bool Expired { get; private set; }
    internal void Allocate(int nodes, int floor)
    {
        if (Until == 0 || limit <= 0) return;
        // Never extend the timer or the initial work ceiling.
        limit = Math.Min(limit, nodes);
        quantum = Math.Min(quantum, Math.Min(limit, floor));
    }
    internal void Reset(long until, int minWork, int nodes = 0)
    {
        work = 0;
        limit = nodes;
        quantum = minWork;
        Until = until;
        Expired = false;
    }
    internal void Check()
    {
        if (Until == 0) return;
        if (limit > 0 && work >= limit) { Cuts++; Expired = true; throw new ProofExpired(); }
        if ((work++ & 31) != 0 || work < quantum) return;
        if (Stopwatch.GetTimestamp() >= Until) { Watchdogs++; Expired = true; throw new ProofExpired(); }
    }
}
