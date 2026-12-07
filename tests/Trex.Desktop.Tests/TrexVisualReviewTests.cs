using System.Diagnostics;
using System.Text.Json;
using Trex.Core;
using Trex.Core.Agents;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexVisualReviewTests
{
    private const string MixedTitle = "التحقق من نتائج المشروع · Review changed source files and regression evidence";
    private const string MixedPath = @"C:\Review\مشروع المدفوعات\CurrentRelease\SourceOfTruth\LongDirectoryName\ConnectionPermissions.cs";

    [AvaloniaFact]
    public void Actual_home_graph_and_usage_render_in_theme_width_and_text_scale_matrix()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        var output = Environment.GetEnvironmentVariable("TREX_EXPERIENCE_VISUAL_OUTPUT") ?? Path.Combine(directory!.FullName, ".tmp", "trex-daily-visual-review");
        Directory.CreateDirectory(output);
        var timings = new List<object>();
        var benchmarks = new List<object>();
        var observations = new List<object>();
        var graphOverlaps = new List<object>();
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-visual-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace) { Height = 1000 };
        var runtime = new RuntimeActivityView(main);
        var runtimeHost = new Window { Height = 1000, Content = runtime };
        var originalTheme = Application.Current!.RequestedThemeVariant;
        var session = VisualFixture();
        var fixtureGroups = ActivityProjection.Build(RuntimeEvents.Snapshot(session));
        Assert.Contains(fixtureGroups, group => group.Category == "Inspecting project files" && group.Events.Count == 6);
        Assert.Contains(fixtureGroups, group => group.Category == "Workflow context" && group.Events.Count == 3);
        workspace.ShowSession(session);
        main.Navigate("home");
        main.Show();
        runtimeHost.Show();
        try
        {
            foreach (var scale in new[] { 1.25, 1.5 })
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark, App.HighContrast })
            foreach (var width in new[] { 720, 1280, 1920 })
            {
                App.ApplyTextScale(scale);
                Application.Current.RequestedThemeVariant = theme;
                main.Width = width;
                runtimeHost.Width = width;
                Capture(main, "home", width, theme, scale);
                foreach (var tab in new[] { "Graph", "Usage" })
                {
                    runtimeHost.Content = runtime; runtime.SetTab(tab);
                    runtimeHost.UpdateLayout();
                    if (tab == "Graph")
                    {
                        Capture(runtimeHost, "graph-overview", width, theme, scale);
                        runtimeHost.Content = RuntimeGraph.Build(RuntimeEvents.Snapshot(session), workspace.SelectRuntimeEvent, "", overview: false);
                    }
                    Capture(runtimeHost, tab.ToLowerInvariant(), width, theme, scale);
                    if (tab == "Graph" && width == 720 && scale == 1.5)
                    {
                        var fit = runtimeHost.GetVisualDescendants().OfType<Button>()
                            .Single(button => AutomationProperties.GetName(button) == "Fit atlas");
                        fit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Capture(runtimeHost, "graph-fit", width, theme, scale);
                    }
                }
                if (width == 720 && scale == 1.5)
                {
                    runtimeHost.Content = runtime; runtime.SetTab("Activity");
                    foreach (var (name, id) in new[] { ("activity-rich", "fixture-command-complete"), ("activity-group", "fixture-file-2"), ("activity-sparse", "fixture-sparse") })
                    {
                        workspace.SelectRuntimeEvent(id);
                        Capture(runtimeHost, name, width, theme, scale);
                    }
                    workspace.SelectRuntimeEvent("");
                }
            }


            foreach (var count in new[] { 1000, 10000 })
            {
                var sample = new Session { Status = SessionStatus.Unverified, Title = "Synthetic append benchmark" };
                var timer = Stopwatch.StartNew();
                for (var index = 0; index < count; index++) RuntimeEvents.Append(sample, new()
                {
                    Kind = index % 10 == 0 ? RuntimeEventKind.AgentStarted : RuntimeEventKind.FileRead,
                    Source = RuntimeEventSource.Synthetic, Agent = "Fixture", RunId = "run-" + index / 10,
                    ParentId = index % 10 == 0 ? "" : "parent", Title = "Inspect fixture " + index,
                    Detail = "Synthetic bounded public event; no provider executed.",
                });
                var appendMs = timer.Elapsed.TotalMilliseconds;
                timer.Restart();
                var snapshot = RuntimeEvents.Snapshot(sample);
                var projection = ActivityProjection.Build(snapshot).ToArray();
                var projectionMs = timer.Elapsed.TotalMilliseconds;
                timer.Restart();
                var graph = RuntimeGraph.Build(snapshot, _ => { }, "");
                runtimeHost.Width = 720;
                runtimeHost.Content = graph;
                runtimeHost.InvalidateMeasure();
                runtimeHost.UpdateLayout();
                var graphMs = timer.Elapsed.TotalMilliseconds;
                benchmarks.Add(new { submittedEvents = count, retainedEvents = snapshot.Length, sample.DroppedEvents, appendMs, snapshotAndProjectionMs = projectionMs, projectedRows = projection.Length, graphBuildAndLayoutMs = graphMs, graphNodeLimit = 60 });
                Assert.Equal(Math.Min(count, RuntimeEvents.MaximumEvents), snapshot.Length);
            }
            Assert.Empty(graphOverlaps);
        }
        finally
        {
            var report = new
            {
                mode = "Avalonia headless with Skia rendering; synthetic fixture only; no native desktop interaction or provider/model calls",
                measurement = "Single-process local samples; elapsed wall clock, not statistical performance guarantees. Layout excludes PNG encoding; append includes redaction and bounded retention. Projection measures ActivityProjection.Build over retained events, not a live 10,000-row UI. Graph benchmark builds at most 60 grouped nodes attached to a styled 720px headless window.",
                framework = Environment.Version.ToString(), processorCount = Environment.ProcessorCount,
                imageHeight = 1000, screenshots = timings.Count, timings, benchmarks, horizontalTextObservations = observations, graphOverlapObservations = graphOverlaps,
            };
            File.WriteAllText(Path.Combine(output, "story-headless-review-metrics.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
            runtimeHost.Close(); main.Close(); workspace.Shutdown();
            Application.Current.RequestedThemeVariant = originalTheme;
            App.ApplyTextScale(1);
        }

        void Capture(Window host, string surface, int width, ThemeVariant theme, double scale)
        {
            var timer = Stopwatch.StartNew();
            host.InvalidateMeasure();
            host.UpdateLayout();
            var layoutMs = timer.Elapsed.TotalMilliseconds;
            using var bitmap = host.CaptureRenderedFrame();
            VisualAssert.Rendered(host, bitmap, surface);
            var file = $"story-{surface}-{theme.Key}-{width}-{(int)(scale * 100)}.png";
            bitmap.Save(Path.Combine(output, file), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            timings.Add(new { surface, width, theme = theme.Key.ToString(), textScale = scale, layoutMs, file });
            // Graph panning and deliberately trimmed controls can exceed their viewport by design.
            if (surface.StartsWith("graph", StringComparison.Ordinal))
            {
                var nodes = host.GetVisualDescendants().OfType<Button>()
                    .Where(node => node.IsVisible && node.Bounds.Width > 0 && (node.Tag is string || node.Classes.Contains("card") || node.Classes.Contains("link") || node.Classes.Contains("subtle")))
                    .OrderBy(node => node.TranslatePoint(default, host)!.Value.Y).ToArray();
                Assert.NotEmpty(nodes);
                for (var index = 0; index < nodes.Length; index++)
                for (var other = index + 1; other < nodes.Length; other++)
                {
                    var previous = new Rect(nodes[index].TranslatePoint(default, host)!.Value,
                        nodes[index].TranslatePoint(new Point(nodes[index].Bounds.Width, nodes[index].Bounds.Height), host)!.Value);
                    var next = new Rect(nodes[other].TranslatePoint(default, host)!.Value,
                        nodes[other].TranslatePoint(new Point(nodes[other].Bounds.Width, nodes[other].Bounds.Height), host)!.Value);
                    if (previous.Intersects(next)) graphOverlaps.Add(new { file, previousBottom = previous.Bottom, nextTop = next.Top });
                }
                foreach (var node in nodes)
                foreach (var label in node.GetVisualDescendants().OfType<TextBlock>())
                    Assert.True(label.DesiredSize.Height <= label.Bounds.Height + 1, $"Graph text clipped in {file}: {label.Text}");
                return;
            }
            foreach (var label in host.GetVisualDescendants().OfType<TextBlock>().Where(label => label.IsVisible && label.Bounds.Width > 0))
            {
                var location = label.TranslatePoint(default, host);
                if (location is not { } point || point.Y < 0 || point.Y >= host.Height) continue;
                if (point.X < -1 || point.X + label.Bounds.Width > host.Width + 1)
                    observations.Add(new { file, text = label.Text, x = point.X, right = point.X + label.Bounds.Width, viewport = host.Width });
            }
        }
    }

    private static Session VisualFixture()
    {
        var session = new Session
        {
            Title = "Synthetic visual review · مراجعة مرئية", Project = "Visual fixture", Status = SessionStatus.Unverified,
            Request = MixedTitle + "\nInspect " + MixedPath + ". Keep existing permissions. Synthetic review only; no AI ran.",
            Team = "Software Engineering · فريق مراجعة المشروع", Agents = ["Fixture engineer", "Fixture reviewer"],
        };
        void Add(string id, RuntimeEventKind kind, string title, string detail = "", string path = "", string nativeId = "", int? exitCode = null) =>
            RuntimeEvents.Append(session, new()
            {
                Id = id, Kind = kind, Source = RuntimeEventSource.Synthetic, Agent = "Fixture engineer", Provider = "Synthetic provider", Model = "Fixture model",
                RunId = "fixture-run", TaskId = "fixture-task", ParentId = kind == RuntimeEventKind.AgentStarted ? "" : "fixture-agent",
                Title = title, Detail = detail, Path = path, NativeId = nativeId, ExitCode = exitCode,
            });
        Add("fixture-request", RuntimeEventKind.RequestStarted, MixedTitle, "Synthetic fixture; no request was submitted.");
        Add("fixture-plan", RuntimeEventKind.PlanCreated, "Inspect source, implement bounded change, validate and review", "Responsibilities describe planned work; no active agents were launched.");
        Add("fixture-agent", RuntimeEventKind.AgentStarted, "Fixture engineer started · لم يتم تشغيل مزود", "Synthetic lifecycle for visual review only.");
        Add("fixture-memory-1", RuntimeEventKind.MemoryRead, "Architecture decisions selected · قرارات البنية", "Selected local fixture notes; no context was sent to a provider.");
        Add("fixture-memory-2", RuntimeEventKind.MemoryRead, "Recent regression and handoff selected", "Current source remains authoritative.");
        for (var index = 0; index < 6; index++)
            Add("fixture-file-" + index, RuntimeEventKind.FileRead, "Inspect payment source · مراجعة المصدر " + index,
                "Fixture file inspection; no real file was read.", MixedPath.Replace("ConnectionPermissions.cs", "ConnectionPermissions" + index + ".cs"));
        foreach (var (id, title) in new[] { ("docs", "Context7 documentation context supplied"), ("review", "Code review workflow context supplied"), ("verify", "Verification workflow context supplied") })
            Add("fixture-skill-" + id, RuntimeEventKind.SkillUsed, title, "Context supplied in this synthetic fixture; tool execution is not inferred.");
        Add("fixture-command-start", RuntimeEventKind.CommandStarted, "dotnet test --no-restore · تحقق محلي", "Synthetic command preview; no shell command ran.\nWorking directory: " + MixedPath, nativeId: "fixture-command");
        Add("fixture-command-output", RuntimeEventKind.CommandOutput, "Fixture command output", "Synthetic output: checking six source files.\nSynthetic output: 18 checks passed.\nNo tests actually ran.", nativeId: "fixture-command");
        Add("fixture-command-complete", RuntimeEventKind.CommandCompleted, "Fixture command finished", "Synthetic example only; result is not real verification.", nativeId: "fixture-command", exitCode: 0);
        Add("fixture-test-start", RuntimeEventKind.TestStarted, "Checking connection permission behavior", "Synthetic test phase.", nativeId: "fixture-tests");
        Add("fixture-test-complete", RuntimeEventKind.TestCompleted, "Fixture test result: 18 passed", "Synthetic counts for presentation only; no test process ran.", nativeId: "fixture-tests", exitCode: 0);
        Add("fixture-review", RuntimeEventKind.ReviewStarted, "Reviewing source and validation evidence", "Synthetic review; no independent agent was invoked.");
        Add("fixture-error", RuntimeEventKind.Error, "صلاحية الاتصال مطلوبة · Connection permission not granted", "Action blocked in synthetic example. Existing permissions remain unchanged.");
        RuntimeEvents.Append(session, new() { Id = "fixture-sparse", Kind = RuntimeEventKind.ReviewFinding, Source = RuntimeEventSource.Synthetic, Title = "Review pending · المراجعة معلقة" });
        Add("fixture-finish", RuntimeEventKind.AgentCompleted, "Fixture work stopped with unverified outcomes", "No live provider ran; synthetic evidence does not certify completion.");
        RuntimeEvents.Append(session, new()
        {
            Kind = RuntimeEventKind.UsageUpdated, Source = RuntimeEventSource.Synthetic, Agent = "Fixture engineer", Provider = "Synthetic provider", Model = "Fixture model",
            Title = "Synthetic usage values; no tokens billed", Seconds = 4.5,
            Usage = new UsageReport { InputTokens = 1234, OutputTokens = 567, CachedInputTokens = 234, ContextTokens = 512, ContextLimit = 8192, RequestCount = 1, IsPartialAggregate = true, Source = "Synthetic fixture" },
        });
        return session;
    }
}
