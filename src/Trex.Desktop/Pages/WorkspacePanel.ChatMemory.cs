using Avalonia.Controls;
using Trex.Core.Sessions;
using Trex.Desktop.Ui;

namespace Trex.Desktop.Pages;

/// <summary>
/// Everything the side panel shows belongs to the chat it was used in: the browser tabs, the terminal tabs, the file in Preview and the
/// surface that was selected. Going to another chat puts that chat's own panel on screen; coming back puts everything back as it was.
/// The tabs themselves are kept (not rebuilt from addresses), so a terminal keeps running and a page keeps its place.
/// </summary>
public sealed partial class WorkspacePanel
{
    private sealed class ChatPanel
    {
        public List<TabItem> Browser = [], Terminal = [];
        public TabItem? BrowserSelected, TerminalSelected;
        public Dictionary<string, ObservedTerminalTab> AgentTerminals = new();
        public WorkspaceSurface Surface = WorkspaceSurface.Activity;
        public List<string> PreviewTabs = [];
        public string? File, ReadPath;
        public bool Geometry, Manual, Pinned;
    }

    private readonly Dictionary<string, ChatPanel> _chatPanels = new(StringComparer.Ordinal);
    private string _chatRoot = "";

    /// <summary>Remembers the panel of the chat being left. Returns what to do once the new chat is known, or null when the panel stays as it is.</summary>
    private Action? SwitchChatPanel()
    {
        // The Spino side has one panel of its own, so its pages never mix with the T-Rex chat that is open behind it.
        var root = SpinoSide ? "spino" : _workspace.ConversationRootId;
        if (root == _chatRoot) return null;
        var previous = _chatRoot;
        _chatRoot = root;
        if (previous.Length > 0)
            _chatPanels[previous] = new ChatPanel
            {
                Browser = [.. _browserItems], BrowserSelected = _browserTabs.SelectedItem as TabItem,
                Terminal = [.. _terminalItems.Skip(1).Where(item => item != _spinoTerminal)], TerminalSelected = _terminalTabs.SelectedItem as TabItem,
                AgentTerminals = new(_agentTerminals), Surface = _selected, PreviewTabs = [.. _recentPreviewFiles],
                File = _selectedFile, ReadPath = _previewReadPath, Geometry = _previewIsGeometryConversion,
                Manual = _manualPreview, Pinned = _pinnedVersion,
            };
        // A new chat started from nothing keeps the panel the person had open: it is that chat's first state.
        if (previous.Length == 0 && root.Length > 0 && !_chatPanels.ContainsKey(root)) return null;
        var state = root.Length > 0 && _chatPanels.TryGetValue(root, out var saved) ? saved : new ChatPanel();
        return () => Restore(state);
    }

    private bool SpinoSide { get; set; }

    private TabItem? _spinoTerminal;

    /// <summary>Spino ran its first command: its Terminal tab is there from now on, in front on Spino's side. The panel doesn't open for it.</summary>
    private void ShowSpinoTerminal()
    {
        if (_spinoTerminal is not null || !SpinoHost.Terminal.Used) return;
        _spinoTerminal = new TabItem { Header = Kit.Text("Spino", "small"), Content = new SpinoTerminalTab(SpinoHost.Terminal, SpinoHost.StopCommands) };
        var selected = _terminalTabs.SelectedItem as TabItem;
        _terminalItems.Insert(1, _spinoTerminal);
        Reset(_terminalTabs, _terminalItems, SpinoSide ? _spinoTerminal : selected);
        BuildStrip();
    }

    /// <summary>Puts the panel of the other side on screen (T-Rex's open chat, or Spino).</summary>
    internal void ShowSide(bool spino)
    {
        if (SpinoSide == spino) return;
        SpinoSide = spino;
        SwitchChatPanel()?.Invoke();
    }

    private void Restore(ChatPanel state)
    {
        _browserItems.Clear(); _browserItems.AddRange(state.Browser);
        Reset(_browserTabs, _browserItems, state.BrowserSelected);
        if (_terminalItems.Count > 1) _terminalItems.RemoveRange(1, _terminalItems.Count - 1);
        if (_spinoTerminal is not null) _terminalItems.Add(_spinoTerminal);
        _terminalItems.AddRange(state.Terminal);
        Reset(_terminalTabs, _terminalItems, state.TerminalSelected ?? (SpinoSide ? _spinoTerminal : null) ?? _terminalItems[0]);
        _agentTerminals.Clear();
        foreach (var pair in state.AgentTerminals) _agentTerminals[pair.Key] = pair.Value;
        // The file tabs of Preview are this chat's own too.
        _recentPreviewFiles.Clear(); _recentPreviewFiles.AddRange(state.PreviewTabs);
        ShowPreview(state.File, state.ReadPath, state.Geometry);
        _manualPreview = state.Manual; _pinnedVersion = state.Pinned;
        _previewUsed = state.File is not null;
        var surface = _surfaces.ContainsKey(state.Surface) ? state.Surface : WorkspaceSurface.Activity;
        _selected = surface;
        BuildStrip();
        Select(surface);
    }
}
