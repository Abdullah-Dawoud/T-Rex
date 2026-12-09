using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The engine stored "You declined: file changes were not allowed." on a run the person ended by pressing Deny, and the Home result card drew
/// the plan's own sentence instead: the refusal was in the record and on no surface. The card draws it first now, for both the finished-work
/// card and the chat answer, and a run the person stopped still says nothing about a decline.
/// </summary>
public sealed class DeclinedResultCardTests
{
    [AvaloniaFact]
    public void The_home_result_card_draws_the_refusal_sentence_for_a_denied_run_in_both_modes_and_not_for_a_stop()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-declined-card-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        core.Settings.Notifications.Enabled = false;
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace) { Width = 1280, Height = 900 };
        try
        {
            main.Show();
            string Shown()
            {
                var blocks = main.GetVisualDescendants().OfType<TextBlock>().ToList();
                var words = blocks.Select(block => block.Text ?? string.Join("", block.Inlines?.OfType<Run>().Select(run => run.Text) ?? []));
                return string.Join("\n", words);
            }

            foreach (var mode in new[] { "build", "chat" })
            {
                var denied = new Session
                {
                    Request = "Create r35.txt", Title = "Create r35.txt", Status = SessionStatus.Cancelled,
                    EndedByDenial = true, Mode = mode, Projectless = true,
                    Outcome = new Outcome { Headline = "Create r35.txt." },
                };
                Assert.True(core.Sessions.Save(denied));
                var saved = core.Sessions.Load(denied.Id);
                Assert.NotNull(saved);
                Assert.True(saved!.EndedByDenial);
                // The record carries the sentence, and the card's own headline text is the plan sentence: the refusal can only come from the card.
                Assert.NotEqual(RunOutcomeWords.DeclinedHeadline, saved.Outcome!.Headline);

                workspace.ShowSession(saved);
                main.Navigate("home");
                Dispatcher.UIThread.RunJobs();
                main.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                Assert.Contains(RunOutcomeWords.DeclinedHeadline, Shown());
            }

            var stopped = new Session
            {
                Request = "Create r36.txt", Title = "Create r36.txt", Status = SessionStatus.Cancelled,
                Mode = "build", Projectless = true,
                Outcome = new Outcome { Headline = "Create r36.txt." },
            };
            Assert.True(core.Sessions.Save(stopped));
            var stoppedSaved = core.Sessions.Load(stopped.Id);
            Assert.NotNull(stoppedSaved);
            workspace.ShowSession(stoppedSaved!);
            main.Navigate("home");
            Dispatcher.UIThread.RunJobs();
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var afterStop = Shown();
            Assert.Contains("Create r36.txt.", afterStop);
            Assert.DoesNotContain(RunOutcomeWords.DeclinedHeadline, afterStop);
        }
        finally
        {
            main.Close();
            workspace.Shutdown();
        }
    }
}
