using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using SirenCraft.Solver;

namespace SirenCraft.Plugin;

/// <summary>入口：每帧读一次制作状态，交给 <see cref="LiveCraft"/>，再把建议显示出来、发给其他插件。</summary>
public sealed class Plugin : IDalamudPlugin
{
    private const string Command = "/sirencraft";

    private readonly IDalamudPluginInterface _pi;
    private readonly IFramework _framework;
    private readonly ICommandManager _commands;
    private readonly IPluginLog _log;
    private readonly Settings _settings;
    private readonly Dalamud.Interface.ManagedFontAtlas.IFontHandle _font;
    private readonly CommandInfo _command;
    private readonly SolveService _service;
    private readonly GameReader _reader;
    private readonly LiveCraft _live;
    private readonly AutoPilot _auto = new();
    private bool _autoUsed;
    private readonly Recorder _recorder;
    private readonly Hotbars _hotbars;
    private readonly Ipc _ipc;
    private readonly WindowSystem _windows = new("SirenCraft");
    private readonly SettingsWindow _settingsWindow;
    private readonly RecordsWindow _records;
    private readonly ReviewWindow _review;
    private long _quietUntil;

    public Plugin(IDalamudPluginInterface pi, IFramework framework, ICommandManager commands, IPluginLog log, IGameGui gui, ICondition condition, IObjectTable objects, IPlayerState player, IUnlockState unlocks, IDataManager excel, ITextureProvider textures)
    {
        (_pi, _framework, _commands, _log) = (pi, framework, commands, log);
        _settings = pi.GetPluginConfig() as Settings ?? new();
        _service = SolveService.Load(Path.Combine(pi.AssemblyLocation.DirectoryName!, "data"));
        _font = L.Init(excel, _service.Data, _settings.Language, pi.UiBuilder.FontAtlas);
        Journal.Sheet = textures.GetFromManifestResource(typeof(Plugin).Assembly, "SirenCraft.Plugin.Assets.paper.jpg");
        Journal.NightSheet = textures.GetFromManifestResource(typeof(Plugin).Assembly, "SirenCraft.Plugin.Assets.paper-night.jpg");
        Journal.Night = _settings.Night;
        _reader = new(gui, condition, objects, player, unlocks, excel, _service.Data, _settings);
        _live = new(_service);
        _recorder = new(Path.Combine(pi.GetPluginConfigDirectory(), "records"), log);
        _recorder.Load(_service.Data);
        _hotbars = new(gui, _service.Data);
        _command = new CommandInfo((_, what) => Open(what.Trim())) { HelpMessage = L.T("Help") };

        var panel = new EnginePanel(textures, excel, _service.Data);
        _review = new(_live, _service, panel);
        _records = new(_recorder, _service.Data);
        _settingsWindow = new(_settings, _recorder, _auto, _review, _records, Save);
        _windows.AddWindow(_records);
        _windows.AddWindow(new HintWindow(_live, _settings, gui, panel, _auto, Save));
        _windows.AddWindow(_review);
        _windows.AddWindow(new PrepareWindow(_reader, _settings, gui));
        _windows.AddWindow(_settingsWindow);
        _ipc = new(pi, _service);

        _live.AdviceChanged += _ipc.Publish;
        _live.Ended += outcome => { if (_settings.KeepRecords) _recorder.Save(_service.Data, _live, outcome, _autoUsed); _autoUsed = false; };
        pi.UiBuilder.Draw += Draw;
        pi.UiBuilder.OpenConfigUi += OpenSettings;
        pi.UiBuilder.OpenMainUi += OpenSettings;
        commands.AddHandler(Command, _command);
        framework.Update += Tick;
    }

    private void Tick(IFramework _)
    {
        if (Environment.TickCount64 < _quietUntil) return;
        try
        {
            _live.Analyse = _settings.ShowEngine;
            _live.Update(_reader.Read());
            _review.Tick();
            if (_settings.AutoPress) PressNext();
        }
        catch (Exception e)
        {
            // 游戏更新后读取方式可能失效：停一会儿再试，不要每帧刷日志
            _quietUntil = Environment.TickCount64 + 10_000;
            _log.Error(e, "读取制作状态失败，10 秒后重试");
        }
    }

    private void PressNext()
    {
        uint Id(Core.CraftAction a) => _service.Data.ActionId(a, _live.Recipe!.Job);
        _auto.IntervalMs = _settings.IntervalMs;
        var next = _auto.Next(_live, Environment.TickCount64, a => GameReader.Usable(Id(a)));
        if (next == Core.CraftAction.None) return;
        _autoUsed = true;
        GameReader.Press(Id(next));
    }

    private void Draw()
    {
        using (new Journal.Theme())
        using (_font.Push()) _windows.Draw();
        if (_settings.HighlightHotbar && _live.Advice is { Ok: true } a) _hotbars.Highlight(a.Action);
    }

    private void Save()
    {
        _command.HelpMessage = L.T("Help");
        _pi.SavePluginConfig(_settings);
    }

    private void Open(string what)
    {
        if (what.StartsWith("lang ", StringComparison.OrdinalIgnoreCase))
        {
            var index = Array.IndexOf(L.Codes, what[5..].Trim().ToLowerInvariant());
            if (index >= 0)
            {
                L.Select(index);
                _settings.Language = index;
                Save();
            }
            _settingsWindow.IsOpen = true;
        }
        else if (what is "夜间" or "night" or "日间" or "day")
        {
            _settings.Night = Journal.Night = what is "夜间" or "night";
            Save();
        }
        else if (what is "记录" or "records") _records.Open();
        else if (what is "演示" or "demo") _review.Demonstrate();
        else if (what is "复盘" or "review") _review.Review();
        else _settingsWindow.Toggle();
    }

    private void OpenSettings() => _settingsWindow.IsOpen = true;

    public void Dispose()
    {
        _framework.Update -= Tick;
        _commands.RemoveHandler(Command);
        _pi.UiBuilder.Draw -= Draw;
        _pi.UiBuilder.OpenConfigUi -= OpenSettings;
        _pi.UiBuilder.OpenMainUi -= OpenSettings;
        _windows.RemoveAllWindows();
        Journal.Display.Dispose();
        _font.Dispose();
        _ipc.Dispose();
    }
}
