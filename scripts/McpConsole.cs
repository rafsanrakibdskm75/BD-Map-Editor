using Godot;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

// AI / MCP Console: auto-opens (activates) when an AI client connects
// to the MCP bridge, live-logs every tool call (time, command, args
// summary, ok/error, duration), connect/disconnect events, with
// Clean (clear), Pause, Autoscroll and Copy buttons + connected
// client count. Window > AI Console toggles it manually too.
public partial class Main
{
    Panel _mcpConsolePanel;
    RichTextLabel _mcpConsoleText;
    Label _mcpConsoleStatus;
    CheckBox _mcpConsolePause, _mcpConsoleScroll;
    OptionButton _mcpPermOpt;
    readonly List<string> _mcpLogLines = new();
    readonly ConcurrentQueue<string> _mcpLogQueue = new();
    volatile int _mcpClientCount;
    bool _mcpConsoleDirty;

    void InitMcpConsole(Control root)
    {
        _mcpConsolePanel = MakePanel(new Rect2(230, 524, 1100, 336));
        _mcpConsolePanel.Visible = false;
        root.AddChild(_mcpConsolePanel);
        MakeHeader("AI / MCP CONSOLE - AI ki kaj korche live log",
            new Vector2(14, 8), _mcpConsolePanel);
        _mcpConsoleStatus = MakeLabel("MCP: waiting for AI client...",
            new Vector2(470, 10), _mcpConsolePanel, 12);
        _mcpConsoleStatus.AddThemeColorOverride("font_color", UiAccent);
        _mcpConsoleText = new RichTextLabel
        {
            Position = new Vector2(14, 40),
            Size = new Vector2(1072, 208),
            ScrollActive = true,
            SelectionEnabled = true,
            FocusMode = Control.FocusModeEnum.All,
        };
        _mcpConsoleText.AddThemeFontSizeOverride("normal_font_size", 12);
        _mcpConsolePanel.AddChild(_mcpConsoleText);
        MakeButton("Clean", new Vector2(14, 256), _mcpConsolePanel,
            ClearMcpConsole, "Log clean / clear koro");
        MakeButton("Copy Log", new Vector2(90, 256), _mcpConsolePanel, () =>
        {
            DisplayServer.ClipboardSet(string.Join("\n", _mcpLogLines));
            SetStatus($"MCP console log copied ({_mcpLogLines.Count} lines).");
        }, "Puro log clipboard-e copy");
        _mcpConsolePause = new CheckBox
            { Text = "Pause", Position = new Vector2(190, 258) };
        _mcpConsolePanel.AddChild(_mcpConsolePause);
        _mcpConsoleScroll = new CheckBox
            { Text = "Autoscroll", Position = new Vector2(280, 258), ButtonPressed = true };
        _mcpConsolePanel.AddChild(_mcpConsoleScroll);
        MakeButton("Close", new Vector2(1010, 292), _mcpConsolePanel,
            () => _mcpConsolePanel.Visible = false);
        // AI permission system: ReadOnly / Edit (default) / Full.
        MakeLabel("AI Permission:", new Vector2(14, 296), _mcpConsolePanel, 13);
        _mcpPermOpt = new OptionButton { Position = new Vector2(122, 292) };
        foreach (var level in new[] { "ReadOnly", "Edit", "Full" })
            _mcpPermOpt.AddItem(level);
        _mcpPermOpt.Selected = _mcpPermission switch
            { "ReadOnly" => 0, "Full" => 2, _ => 1 };
        _mcpPermOpt.ItemSelected += i =>
            SetMcpPermission(_mcpPermOpt.GetItemText((int)i));
        _mcpConsolePanel.AddChild(_mcpPermOpt);
        var permHint = MakeLabel(
            "ReadOnly=AI shudhu dekhbe | Edit=create/modify, delete/overwrite confirm lagbe | " +
            "Full=sob parbe. Bind: 127.0.0.1 only. Audit: user://mcp_audit.log",
            new Vector2(230, 296), _mcpConsolePanel, 11);
        permHint.Size = new Vector2(700, 34);
        permHint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        McpLog("console ready - AI connect hole ekhane live log dekhabe.");
    }

    void ToggleMcpConsole()
    {
        if (_mcpConsolePanel == null) return;
        _mcpConsolePanel.Visible = !_mcpConsolePanel.Visible;
        if (_mcpConsolePanel.Visible) RefreshMcpConsole();
    }

    // Thread-safe: socket threads enqueue, main thread drains in _Process.
    void McpLog(string line)
    {
        _mcpLogQueue.Enqueue($"[{DateTime.Now:HH:mm:ss}] {line}");
    }

    void McpClientConnected(string remote)
    {
        int n = System.Threading.Interlocked.Increment(ref _mcpClientCount);
        McpLog($"AI CONNECTED from {remote} (clients: {n}) - console active.");
        _mcpLogQueue.Enqueue("\u0001SHOW"); // sentinel: auto-open panel
    }

    void McpClientDisconnected(string remote)
    {
        int n = Math.Max(0,
            System.Threading.Interlocked.Decrement(ref _mcpClientCount));
        McpLog($"AI DISCONNECTED {remote} (clients: {n}).");
    }

    void ClearMcpConsole()
    {
        _mcpLogLines.Clear();
        while (_mcpLogQueue.TryDequeue(out _)) { }
        RefreshMcpConsole();
        SetStatus("MCP console clean kora hoyeche.");
    }

    void RefreshMcpConsole()
    {
        if (_mcpConsoleText == null) return;
        _mcpConsoleText.Text = string.Join("\n", _mcpLogLines);
        if (_mcpConsoleScroll != null && _mcpConsoleScroll.ButtonPressed)
            _mcpConsoleText.ScrollToLine(
                Math.Max(0, _mcpConsoleText.GetLineCount() - 1));
        if (_mcpConsoleStatus != null)
            _mcpConsoleStatus.Text = _mcpListening
                ? $"MCP ● 127.0.0.1:{McpPort}  clients: {_mcpClientCount}  lines: {_mcpLogLines.Count}"
                : "MCP ○ bridge off";
        if (_mcpPermOpt != null)
            _mcpPermOpt.Selected = _mcpPermission switch
                { "ReadOnly" => 0, "Full" => 2, _ => 1 };
        _mcpConsoleDirty = false;
    }

    // Called every frame from _Process (main thread).
    void TickMcpConsole()
    {
        bool changed = false;
        while (_mcpLogQueue.TryDequeue(out var line))
        {
            if (line == "\u0001SHOW")
            {
                if (_mcpConsolePanel != null) _mcpConsolePanel.Visible = true;
                changed = true;
                continue;
            }
            _mcpLogLines.Add(line);
            if (_mcpLogLines.Count > 600)
                _mcpLogLines.RemoveRange(0, _mcpLogLines.Count - 600);
            changed = true;
        }
        if (changed && (_mcpConsolePause == null || !_mcpConsolePause.ButtonPressed))
            RefreshMcpConsole();
        else if (changed)
            _mcpConsoleDirty = true;
        else if (_mcpConsoleDirty && _mcpConsolePause != null
                 && !_mcpConsolePause.ButtonPressed)
            RefreshMcpConsole();
    }

    static string McpArgsSummary(string json)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var root = doc.RootElement;
            var p = McpParams(root);
            var parts = new List<string>();
            foreach (var prop in p.EnumerateObject().Take(6))
            {
                string v = prop.Value.ValueKind switch
                {
                    System.Text.Json.JsonValueKind.String =>
                        "\"" + prop.Value.GetString() + "\"",
                    System.Text.Json.JsonValueKind.Array =>
                        $"[{prop.Value.GetArrayLength()} items]",
                    System.Text.Json.JsonValueKind.Object => "{...}",
                    _ => prop.Value.GetRawText(),
                };
                if (v.Length > 42) v = v[..42] + "...";
                parts.Add($"{prop.Name}={v}");
            }
            return parts.Count == 0 ? "" : " " + string.Join(", ", parts);
        }
        catch { return ""; }
    }

    static string McpCommandName(string json)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var root = doc.RootElement;
            string cmd = PStr(root, "command");
            if (cmd == "") cmd = PStr(root, "cmd");
            if (cmd == "") cmd = PStr(root, "method");
            return cmd == "" ? "(unknown)" : cmd;
        }
        catch { return "(bad json)"; }
    }
}
