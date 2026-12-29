using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using SirenCraft.Core;
using SirenCraft.Solver;

namespace SirenCraft.Plugin;

/// <summary>复盘上一局，或者看一局演示。</summary>
public sealed class ReviewWindow : Window
{
    private readonly LiveCraft _live;
    private readonly SolveService _service;
    private readonly EnginePanel _panel;
    private Demo? _demo;
    private bool _expanded = true;
    private SolveReply? _suggestion;

    public ReviewWindow(LiveCraft live, SolveService service, EnginePanel panel) : base("SirenCraft 复盘###SirenCraftReview", ImGuiWindowFlags.AlwaysAutoResize) => (_live, _service, _panel) = (live, service, panel);

    public void Review() => (_demo, IsOpen) = (null, true);
    public void Demonstrate() => (_demo, IsOpen, _suggestion) = (new(_service), true, null);

    public override void PreDraw() => WindowName = $"SirenCraft {L.T("Review")}###SirenCraftReview";

    public override void OnClose() => _demo = null;

    /// <summary>推进演示。只在模拟器里算，不碰游戏，也不写记录。</summary>
    public void Tick() => _demo?.Tick();

    public override void Draw()
    {
        Journal.Page();
        var demo = _demo?.Live;
        var game = _demo?.Live.Game ?? (_demo == null ? _live.Game : null);
        if (game == null) { ImGui.TextUnformatted(_demo != null ? L.T("Busy") : L.T("NoHistory")); return; }
        ImGui.TextUnformatted((_demo != null ? L.T("Simulation") + " · " : "") + L.Item(game.Recipe));
        var playing = demo?.Spec != null && !Simulator.IsFinished(demo.Spec, demo.State);
        if (playing) Journal.Rule(Journal.Width);
        if (playing && demo != null)
        {
            if (demo.Advice != null) _suggestion = demo.Advice;
            if (_suggestion is { } a && a.Step == demo.State.Step) Journal.Recommendation(_panel, demo, a);
            else Journal.Waiting(demo);
            if (_expanded) _panel.Draw(game, demo, 6);
            if (Journal.Footer(_expanded)) _expanded = !_expanded;
            return;
        }
        ImGui.TextDisabled(game.Outcome switch
        {
            CraftOutcome.InProgress => L.F("Step", game.Steps.Count + 1),
            CraftOutcome.Completed => L.F("Completed", game.Steps.Count, game.Quality, game.Spec.MaxQuality),
            _ => L.F("Broken", game.Steps.Count),
        });
        _panel.Draw(game, null, 60);
    }
}

/// <summary>用模拟器自动演一局，给人看界面长什么样。</summary>
internal sealed class Demo
{
    private const int ActionMs = 900, PauseMs = 500;
    private readonly SolveRequest _who;
    private readonly CraftSpec _spec;
    private readonly long _from = Environment.TickCount64;
    private Rng _rng = new((ulong)Environment.TickCount64);
    private CraftState _state, _next;
    private long _until, _idleFrom;
    private bool _busy, _done;
    private static int _turn;

    public LiveCraft Live { get; }

    public Demo(SolveService service)
    {
        // 每次换一种：必要品质、收藏品、只求 HQ
        var suite = service.Data.Suite.Select(x => service.Data.Recipes[x.Recipe]).Where(r => service.CanSolve(r.Id)).ToArray();
        Recipe?[] kinds = [suite.FirstOrDefault(r => r.Collectable && r.RequiredQuality == 0), suite.FirstOrDefault(r => r.RequiredQuality > 0), suite.FirstOrDefault(r => r.CanHq && !r.Collectable && r.RequiredQuality == 0)];
        var recipe = (kinds[_turn++ % kinds.Length] ?? suite[0]).Id;
        _who = new() { Recipe = recipe, Craftsmanship = 5300, Control = 5100, Cp = 600, Specialist = false };
        _spec = service.Prepare(_who).Item2;
        Live = new(service) { Analyse = true };
        _state = Simulator.Initial(_spec);
        _idleFrom = _from;
    }

    public void Tick()
    {
        if (_done) return;
        var now = Environment.TickCount64;
        if (_busy && now >= _until) (_busy, _state, _idleFrom) = (false, _next, now);
        Live.Update(new(_who, CraftTracker.Visible(_state), (_spec.MaxProgress, _spec.MaxQuality, _spec.MaxDurability), _busy, 99, true, null, now));
        if (Simulator.IsFinished(_spec, _state) && now - _idleFrom > PauseMs) { Live.Update(null); _done = true; return; }
        if (_busy || now - _idleFrom < PauseMs || Live.Advice is not { Ok: true } advice || Simulator.IsFinished(_spec, _state)) return;
        // 偶尔故意不照提示，看看失误怎么标
        var a = _rng.NextDouble() < 0.08 && advice.Options.Length > 1 ? advice.Options[^1].Action : advice.Action;
        if (Simulator.Check(_spec, _state, a) != ActionError.None) a = advice.Action;
        _next = Simulator.Step(_spec, _state, a, ref _rng);
        (_busy, _until) = (true, now + ActionMs);
    }
}
