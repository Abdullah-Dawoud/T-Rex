using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Trex.Core.Sessions;
using Trex.Desktop.Ui;

namespace Trex.Desktop.Pages;

/// <summary>
/// The work up to a message the person sent in the middle of it, then the message itself. What the agent says and does afterwards stands
/// below, so the chat reads in the order things happened.
/// </summary>
internal sealed class LiveMessageView : StackPanel
{
    private readonly TextBlock _waiting = Kit.Text("", "caption", "Text2Brush");
    private readonly LiveMarkdown _reply = new();
    private readonly LiveMessage _message;

    /// <summary>The steps recorded before the message.</summary>
    public StackPanel Steps { get; } = Kit.Column(2);

    public LiveMessageView(LiveMessage message)
    {
        _message = message;
        Spacing = 10;
        var said = Trex.Core.Runtime.Redactor.StripAnsi(message.Said).Trim();
        if (said.Length > 0) { Children.Add(Markdown.View(said)); }
        Children.Add(Steps);
        var words = Kit.Selectable(message.Text, "body");
        words.TextWrapping = TextWrapping.Wrap;
        // The same bubble as any other message of the person: it is one.
        var bubble = new Border { Child = words, Padding = new Thickness(16, 11), CornerRadius = new CornerRadius(18, 18, 5, 18), HorizontalAlignment = HorizontalAlignment.Right };
        bubble.Res(Border.BackgroundProperty, "SurfaceHoverBrush");
        _waiting.HorizontalAlignment = HorizontalAlignment.Right;
        var mine = Kit.Column(4, bubble, _waiting);
        mine.HorizontalAlignment = HorizontalAlignment.Right; mine.MaxWidth = 680; mine.Margin = new Thickness(0, 10);
        AutomationProperties.SetName(mine, "Your message");
        Children.Add(mine);
        AutomationProperties.SetName(_reply, "Reply to your message");
        Children.Add(_reply);
    }

    public void Refresh(bool working, string agent)
    {
        _waiting.Text = working && !_message.Read ? (agent.Length > 0 ? agent : "The agent") + " reads this at its next step" : "";
        _waiting.IsVisible = _waiting.Text.Length > 0;
        _reply.Text = _message.Reply;
        _reply.IsVisible = _message.Reply.Length > 0;
    }
}
