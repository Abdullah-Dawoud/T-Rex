using System.IO.Compression;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Trex.Desktop.Pages;
using Trex.Desktop.Ui;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexSidePanelPolishTests
{
    [Theory]
    [InlineData("مرحبا بك في تي ريكس", true)]
    [InlineData("اعمل إعلان لمخبز (4 ثواني) with FFmpeg", true)]
    [InlineData("Make a video ad", false)]
    [InlineData("Use مرحبا as the title and then render the whole video with FFmpeg", false)]
    [InlineData("12345 !!!", false)]
    public void Right_to_left_is_chosen_by_the_letters_in_the_text(string text, bool expected) => Assert.Equal(expected, RtlText.IsRtl(text));

    [AvaloniaFact]
    public void Arabic_text_blocks_get_right_to_left_flow_larger_type_and_more_line_height_and_English_ones_are_untouched()
    {
        var english = Kit.Text("Hello there", "body");
        var arabic = Kit.Text("مرحبا بك في تي ريكس", "body");
        Assert.NotEqual(FlowDirection.RightToLeft, english.FlowDirection);
        Assert.Equal(FlowDirection.RightToLeft, arabic.FlowDirection);
        Assert.True(arabic.LineHeight >= arabic.FontSize * 1.7);
        // The same block follows its text.
        var block = Kit.Text("Hello", "body"); var size = block.FontSize;
        block.Text = "مرحبا"; Assert.Equal(FlowDirection.RightToLeft, block.FlowDirection); Assert.True(block.FontSize > size);
        block.Text = "Hello again"; Assert.Equal(size, block.FontSize); Assert.NotEqual(FlowDirection.RightToLeft, block.FlowDirection);
    }

    [Fact]
    public void A_Word_file_becomes_formatted_html_with_headings_bold_lists_tables_and_right_to_left_paragraphs()
    {
        var path = Path.Combine(Path.GetTempPath(), "docx-preview-" + Guid.NewGuid().ToString("N") + ".docx");
        const string w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        var xml = $"<w:document xmlns:w=\"{w}\"><w:body>"
            + "<w:p><w:pPr><w:pStyle w:val=\"Heading1\"/></w:pPr><w:r><w:t>Launch plan</w:t></w:r></w:p>"
            + "<w:p><w:r><w:rPr><w:b/></w:rPr><w:t>Bold</w:t></w:r><w:r><w:t xml:space=\"preserve\"> and plain &amp; safe &lt;b&gt;</w:t></w:r></w:p>"
            + "<w:p><w:pPr><w:numPr><w:ilvl w:val=\"0\"/><w:numId w:val=\"1\"/></w:numPr></w:pPr><w:r><w:t>First item</w:t></w:r></w:p>"
            + "<w:p><w:pPr><w:bidi/></w:pPr><w:r><w:t>مرحبا بالعالم</w:t></w:r></w:p>"
            + "<w:tbl><w:tr><w:tc><w:p><w:r><w:t>Cell A</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>Cell B</w:t></w:r></w:p></w:tc></w:tr></w:tbl>"
            + "</w:body></w:document>";
        try
        {
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            using (var writer = new StreamWriter(zip.CreateEntry("word/document.xml").Open())) writer.Write(xml);
            var html = DocumentWebView.DocxToHtml(path);
            Assert.Contains("<h1>Launch plan</h1>", html);
            Assert.Contains("<strong>Bold</strong>", html);
            Assert.Contains("&amp; safe &lt;b&gt;", html);       // text is escaped, never injected
            Assert.Contains("&bull; First item", html);
            Assert.Contains("dir=\"rtl\">مرحبا بالعالم", html);
            Assert.Contains("<td><p>Cell A</p></td>", html);
            Assert.Contains("default-src 'none'", html);          // the page can load nothing from anywhere
            Assert.True(DocumentWebView.UseNativeView ? DocumentWebView.CanRender(path) && DocumentWebView.CanRender("x.PDF") : true); Assert.False(DocumentWebView.CanRender("x.txt"));
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("site/index.html", true)]
    [InlineData("out/ad.mp4", true)]
    [InlineData("art/poster.png", true)]
    [InlineData("models/car.glb", true)]
    [InlineData("notes/readme.txt", false)]
    [InlineData("src/app.cs", false)]
    public void Live_work_that_opens_the_panel_by_itself_is_a_page_an_image_a_video_or_a_3D_model(string path, bool visual) =>
        Assert.Equal(visual, WorkspacePanel.IsVisualArtifact(path));

    [AvaloniaFact]
    public void Middle_click_auto_scroll_applies_only_inside_a_scrollable_area_and_never_inside_a_text_box()
    {
        var content = new StackPanel(); for (var index = 0; index < 100; index++) content.Children.Add(new TextBlock { Text = "row " + index, Height = 30 });
        var viewer = new ScrollViewer { Content = content, Height = 200, Width = 300 };
        var window = new Window { Content = viewer, Width = 300, Height = 200 };
        window.Show(); viewer.UpdateLayout();
        Assert.Same(viewer, MiddleAutoScroll.TargetFor(content.Children[0]));
        var box = new TextBox(); var host = new ScrollViewer { Content = box, Height = 50 };
        Assert.Null(MiddleAutoScroll.TargetFor(box));
        window.Close();
    }

    [Fact]
    public void The_finished_video_is_the_deliverable_even_when_notes_and_frames_are_newer()
    {
        var at = DateTime.UtcNow;
        ArtifactPreviewObservation Seen(string path, int minutes) => new(path, at.AddMinutes(minutes), 1, "x", false);
        Assert.Equal("out/boy_kick_ball.mp4", WorkspacePanel.PrimaryDeliverable([Seen("out/boy_kick_ball.mp4", 0), Seen("shot_plan.md", 5), Seen("frames/frame_0001.png", 6)]));
        Assert.Equal("models/a.glb", WorkspacePanel.PrimaryDeliverable([Seen("notes.md", 0), Seen("models/a.glb", 1), Seen("poster.png", 2)]));
        Assert.Equal("site/index.html", WorkspacePanel.PrimaryDeliverable([Seen("site/index.html", 0), Seen("art/logo.png", 3)]));
        Assert.Equal("art/logo.png", WorkspacePanel.PrimaryDeliverable([Seen("art/frame_0001.png", 9), Seen("art/logo.png", 3)]));
        Assert.Null(WorkspacePanel.PrimaryDeliverable([Seen("shot_plan.md", 0), Seen("src/app.cs", 1)]));
    }

    [AvaloniaFact]
    public void Execution_overview_is_one_table_with_six_columns_a_row_per_agent_and_a_total_row()
    {
        var start = DateTimeOffset.UtcNow.AddMinutes(-3);
        var session = new Trex.Core.Sessions.Session { Mode = "ask", CreatedAt = start, Status = Trex.Core.Sessions.SessionStatus.CompleteWithFallback, Request = "x", Outcome = new() { Reason = "r", Seconds = 100 } };
        session.Runs.Add(new() { RunId = "a", Agent = "OpenCode", Model = "free-model", ModelReported = true, At = start, Seconds = 70, Purpose = "Build", Outcome = "Failed", Usage = new() { InputTokens = 10, OutputTokens = 5 } });
        session.Runs.Add(new() { RunId = "b", Agent = "Antigravity", Model = "gem", ModelReported = true, At = start.AddSeconds(70), Seconds = 25, Purpose = "Validate", Outcome = "Ok", Usage = new() { InputTokens = 20, OutputTokens = 5 } });
        var body = TaskContributionView.Build(session);
        var texts = Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(body).OfType<TextBlock>().Select(item => item.Text ?? "").ToArray();
        foreach (var heading in new[] { "Agent / Provider", "Model", "Status", "Elapsed Time", "Tokens", "Orchestration / Queue", "Execution overview", "Total" })
            Assert.Contains(heading, texts);
        Assert.Contains("OpenCode", texts); Assert.Contains("Antigravity", texts); Assert.Contains("free-model", texts);
        var table = Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(body).OfType<StackPanel>().Single(panel => panel.Name == "ExecutionOverviewTable");
        Assert.Equal(4, table.Children.Count); // header, two agents, total
        // No floating metric cards: nothing in the overview is a rounded card.
        Assert.DoesNotContain(Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(body).OfType<Border>(), border => border.CornerRadius.TopLeft >= 8);
    }

    [AvaloniaFact]
    public void The_control_bridge_offers_exactly_the_tools_agents_are_allowed_to_call_and_only_safe_addresses_open()
    {
        var core = new Trex.Core.TrexCore(Trex.Core.Platform.PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-control-ui-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Trex.Desktop.Workspace(core, null);
        var main = new Trex.Desktop.MainWindow(workspace);
        try
        {
            Assert.Equal(Trex.Core.Connections.TrexControlBridge.KnownTools.Order(), main.ControlBridge.ToolNames.Order());
            Assert.Same(main.ControlBridge, core.ControlBridge);
            Assert.Equal("https://youtube.com/", TrexControlHost.ParseWeb("youtube.com").AbsoluteUri);
            Assert.Equal("http://localhost:5173/", TrexControlHost.ParseWeb("http://localhost:5173").AbsoluteUri);
            Assert.Throws<ArgumentException>(() => TrexControlHost.ParseWeb("file:///C:/Windows/win.ini"));
            Assert.Throws<ArgumentException>(() => TrexControlHost.ParseWeb("http://example.com"));
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [Fact]
    public void Usage_windows_read_the_same_for_every_provider()
    {
        Assert.Equal("5-hour rolling window", Trex.Core.Agents.UsageWindowText.Describe("5-hour"));
        Assert.Equal(2, Trex.Core.Agents.UsageWindowText.Level(93));
    }
}
