using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Runs;
using Sts2Headless;

namespace AlphaDefectBridge;

[ModInitializer("Initialize")]
public static class Entry
{
    private static readonly System.Net.Http.HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static readonly ConcurrentQueue<Action> Queue = new();
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private static string _directory = "";
    private static string _message = "启动后默认暂停。请进入铁甲单人对局。";
    private static string _scene = "等待游戏";
    private static string _lastKey = "", _lastExecutedKey = "", _recommendedKey = "";
    private static long _decisionId, _epoch;
    private static int _steps, _stepBudget;
    private static bool _auto, _recommend, _hasRun;
    private static ulong _lastPoll, _stableSince, _lastExecute;
    private static Task<PolicyReply>? _pending;
    private static string _pendingKey = "";
    private static long _pendingEpoch;
    private static string _pendingId = "";
    private static PolicyReply? _reply;
    private static CanvasLayer? _layer;
    private static PanelContainer? _panel;
    private static Label? _statusLabel, _recommendLabel;
    private static Button? _autoButton;
    private static string _snapshot = "{}";
    private static string _lastError = "";

    public static void Initialize()
    {
        try
        {
            _directory = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)!;
            BridgeObservation.Initialize(Path.Combine(_directory, "vocab.txt"), new Harmony("local.alphadefect.observation"));
            var tree = (SceneTree)Engine.GetMainLoop();
            tree.Root.WindowInput += OnWindowInput;
            tree.Connect(SceneTree.SignalName.ProcessFrame, Callable.From(Tick));
            LocalApi.Start(() => Volatile.Read(ref _snapshot), command => Queue.Enqueue(() => Control(command)), Log);
            Log("Initialized: Ironclad format 28; controls F8/F9/F10; paused.");
        }
        catch (Exception ex) { Log("INITIALIZE FAILED: " + ex); GD.PrintErr(ex); }
    }

    private static void OnWindowInput(InputEvent input)
    {
        if (input is not InputEventKey { Pressed: true, Echo: false } key) return;
        var code = key.Keycode != Key.None ? key.Keycode : key.PhysicalKeycode;
        switch (code)
        {
            case Key.F8: Control("toggle"); break;
            case Key.F9: Control("step"); break;
            case Key.F10: Control("pause"); break;
        }
    }

    internal static void Log(string message)
    {
        GD.Print("[AlphaDefect] " + message);
        try { File.AppendAllText(Path.Combine(_directory, "bridge.log"), DateTimeOffset.Now.ToString("O") + " " + message + "\n"); }
        catch { }
    }

    public static void Control(string command)
    {
        switch (command)
        {
            case "auto":
                _epoch++; _auto = true; _stepBudget = 0; _recommend = false;
                _message = "自动模式：遇到可操作局面后连续决策。";
                break;
            case "toggle":
                Control(_auto ? "pause" : "auto"); return;
            case "pause":
                _epoch++; _auto = false; _stepBudget = 0; _recommend = false;
                _message = "已暂停，可手动操作；正在结算的动作会正常完成。";
                break;
            case "step":
                _epoch++; _auto = false; _stepBudget = 1; _recommend = false;
                if (Time.GetTicksMsec() - _lastExecute > 1500) _lastExecutedKey = "";
                _message = "单步：执行一次决策后暂停。";
                break;
            case "recommend":
                _epoch++; _auto = false; _stepBudget = 0; _recommend = true;
                _message = "正在计算建议，不执行动作。";
                break;
            default: return;
        }
        _lastError = "";
        Log("Control: " + command);
        Publish();
    }

    private static void Tick()
    {
        try
        {
            while (Queue.TryDequeue(out var action)) action();
            EnsurePanel();
            var now = Time.GetTicksMsec();
            if (now - _lastPoll < 200) return;
            _lastPoll = now;
            Poll(now);
            Publish();
        }
        catch (Exception ex) { Fail("读取局面失败", ex); Publish(); }
    }

    private static void Poll(ulong now)
    {
        bool activeRun = RunManager.Instance.IsInProgress;
        var currentState = RunManager.Instance.DebugOnlyGetState();
        if (_hasRun && (!activeRun || currentState?.IsGameOver == true))
        {
            if (_auto || _stepBudget > 0 || _recommend) Control("pause");
            _hasRun = false;
        }
        if (activeRun && currentState?.IsGameOver == false) _hasRun = true;
        if (!LiveDecisions.TryCapture(out var decision, out var stateKey, out var status))
        {
            _scene = status;
            _lastKey = "";
            _recommendedKey = "";
            _reply = null;
            // Observe background failures even while the scene is transitioning.
            if (_pending?.IsCompleted == true) { _ = _pending.Exception; _pending = null; }
            return;
        }
        _scene = status;
        if (stateKey != _lastKey)
        {
            _lastKey = stateKey;
            _stableSince = now;
            _decisionId++;
            _reply = null;
            _recommendedKey = "";
        }
        if (_pending?.IsCompleted == true)
        {
            var pending = _pending; _pending = null;
            if (_pendingKey != stateKey || _pendingEpoch != _epoch || _pendingId != _decisionId.ToString())
            {
                _ = pending.Exception; // stale results never execute
            }
            else if (pending.IsFaulted || pending.IsCanceled)
            {
                Fail("模型服务未就绪，请运行启动脚本", pending.Exception?.GetBaseException());
                return;
            }
            else
            {
                _reply = pending.Result;
                if (_reply.Decision_id != _decisionId.ToString() || _reply.Action < 0 || _reply.Action >= decision.Choices.Count)
                {
                    Fail("模型返回的动作与局面不匹配", null); return;
                }
                _recommendedKey = stateKey;
                _recommend = false;
                _message = $"建议：{decision.Choices[_reply.Action].Label}（{_reply.Latency_ms:F0} ms）";
            }
        }
        if (now - _stableSince < 250 || now - _lastExecute < 450) return;
        if ((_auto || _stepBudget > 0) && stateKey == _lastExecutedKey && now - _lastExecute > 8000)
        {
            Fail("操作后局面未变化，已暂停。可手动操作或按下一步重试。", null);
            return;
        }
        if (_reply != null && _recommendedKey == stateKey && (_auto || _stepBudget > 0) && stateKey != _lastExecutedKey)
        {
            var chosen = decision.Choices[_reply.Action];
            _lastExecutedKey = stateKey;
            _lastExecute = now;
            _steps++;
            if (_stepBudget > 0) _stepBudget--;
            _message = $"已执行 #{_steps}：{chosen.Label}";
            Log($"Execute {_steps} decision={_decisionId} kind={decision.Kind} action={_reply.Action}: {chosen.Label}");
            // Choice callbacks run on the game thread. They may await a nested card selection;
            // subsequent selection decisions must remain usable while that task is pending.
            var task = chosen.Run();
            _ = task.ContinueWith(t => { if (t.IsFaulted) Queue.Enqueue(() => Fail("操作失败，已暂停", t.Exception?.GetBaseException())); }, TaskScheduler.Default);
            _reply = null;
            _recommendedKey = "";
            return;
        }
        if (_pending != null || (!_auto && _stepBudget == 0 && !_recommend) || stateKey == _lastExecutedKey) return;
        if (LiveDecisions.NavigationOnly)
        {
            if (decision.Choices.Count != 1) { Fail("界面导航的候选不唯一", null); return; }
            _reply = new PolicyReply { Action = 0, Decision_id = _decisionId.ToString() };
            _recommendedKey = stateKey;
            _recommend = false;
            _message = "界面操作：" + decision.Choices[0].Label;
            return;
        }
        var state = RunManager.Instance.DebugOnlyGetState() ?? throw new InvalidOperationException("No active run state");
        var bytes = BridgeObservation.Encode(state, decision, _steps);
        _pendingKey = stateKey;
        _pendingEpoch = _epoch;
        _pendingId = _decisionId.ToString();
        _pending = Infer(bytes, _decisionId.ToString());
        _message = "模型计算中…";
    }

    private static async Task<PolicyReply> Infer(byte[] bytes, string id)
    {
        using var content = new StringContent(JsonSerializer.Serialize(new {
            character = "IRONCLAD", decision_id = id, frame = Convert.ToBase64String(bytes)
        }), System.Text.Encoding.UTF8, "application/json");
        using var response = await Client.PostAsync("http://127.0.0.1:18740/infer", content).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException(text);
        return JsonSerializer.Deserialize<PolicyReply>(text, JsonOptions) ?? throw new InvalidDataException("Empty model response");
    }

    private static void Fail(string message, Exception? ex)
    {
        var detail = message + (ex == null ? "" : ": " + ex.Message);
        if (_lastError != detail) Log(detail + (ex == null ? "" : "\n" + ex));
        _lastError = detail;
        _epoch++; _auto = false; _stepBudget = 0; _recommend = false;
        _reply = null; _recommendedKey = "";
        _message = detail;
    }

    private static void EnsurePanel()
    {
        if (_layer != null && GodotObject.IsInstanceValid(_layer)) return;
        var tree = (SceneTree)Engine.GetMainLoop();
        _layer = new CanvasLayer { Name = "AlphaDefectControls", Layer = 100 };
        tree.Root.AddChild(_layer);
        _panel = new PanelContainer { Position = new Vector2(12, 74), CustomMinimumSize = new Vector2(365, 0) };
        _panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat {
            BgColor = new Color(0.035f, 0.055f, 0.08f, 0.94f), BorderColor = new Color(0.3f, 0.65f, 0.7f),
            BorderWidthLeft = 1, BorderWidthRight = 1, BorderWidthTop = 1, BorderWidthBottom = 1,
            CornerRadiusTopLeft = 8, CornerRadiusTopRight = 8, CornerRadiusBottomLeft = 8, CornerRadiusBottomRight = 8,
            ContentMarginLeft = 12, ContentMarginRight = 12, ContentMarginTop = 10, ContentMarginBottom = 10
        });
        var font = new SystemFont { FontNames = new[] { "Microsoft YaHei", "Segoe UI" } };
        _panel.Theme = new Theme { DefaultFont = font, DefaultFontSize = 16 };
        _layer.AddChild(_panel);
        var box = new VBoxContainer(); _panel.AddChild(box);
        var header = new HBoxContainer(); box.AddChild(header);
        var title = new Label { Text = "AlphaDefect · 铁甲", SizeFlagsHorizontal = Godot.Control.SizeFlags.ExpandFill };
        title.AddThemeColorOverride("font_color", new Color(0.5f, 0.9f, 0.95f)); header.AddChild(title);
        var collapse = new Button { Text = "−", TooltipText = "折叠／展开" }; header.AddChild(collapse);
        var content = new VBoxContainer(); box.AddChild(content);
        collapse.Pressed += () => { content.Visible = !content.Visible; collapse.Text = content.Visible ? "−" : "+"; };
        _statusLabel = new Label { Text = "已暂停", AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(340, 44) };
        content.AddChild(_statusLabel);
        var row = new HBoxContainer(); content.AddChild(row);
        _autoButton = Button(row, "自动 F8", "toggle");
        Button(row, "下一步 F9", "step"); Button(row, "暂停 F10", "pause");
        Button(content, "只看建议", "recommend");
        _recommendLabel = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(340, 60) };
        content.AddChild(_recommendLabel);
        content.AddChild(new Label { Text = "本地模型 · 单步执行一次决策 · 启动默认暂停", Modulate = new Color(0.65f, 0.7f, 0.75f) });
        Publish();
    }

    private static Button Button(Node parent, string text, string command)
    {
        var b = new Button { Text = text, SizeFlagsHorizontal = Godot.Control.SizeFlags.ExpandFill };
        b.Pressed += () => Control(command); parent.AddChild(b); return b;
    }

    private static void Publish()
    {
        var mode = _auto ? "自动运行" : _stepBudget > 0 ? "等待单步" : "已暂停";
        if (_statusLabel != null && GodotObject.IsInstanceValid(_statusLabel))
        {
            _statusLabel.Text = $"{mode} · {_scene}\n已执行 {_steps} 次决策";
            _recommendLabel!.Text = _message;
            _autoButton!.Text = _auto ? "暂停 F8" : "自动 F8";
        }
        Volatile.Write(ref _snapshot, JsonSerializer.Serialize(new {
            version = "0.1.0", mode, auto = _auto, step_budget = _stepBudget, steps = _steps,
            scene = _scene, message = _message, error = _lastError, decision_id = _decisionId,
            state_key = _lastKey, last_executed_key = _lastExecutedKey, inference_pending = _pending != null,
            recommendation = _reply, game_version = "v0.114.0", character = "IRONCLAD", obs_format = 28
        }));
    }

    private sealed class PolicyReply
    {
        public PolicyReply() { }
        public string Decision_id { get; set; } = "";
        public int Action { get; set; }
        public double Latency_ms { get; set; }
        public JsonElement? Ranking { get; set; }
    }
}
