using System.Text;
using FleetMate.Core.Services.Repos;
using Microsoft.Win32;
using Xunit;

namespace FleetMate.Tests;

/// <summary>
/// Insights reads the remote's main history, not whatever HEAD or the local
/// main branch points at, against a throwaway repository and registry.
/// Preferences go to a throwaway registry key, so the person's own choices
/// are never touched.
/// </summary>
public class RepoInsightsHistoryTests
{
    [Fact]
    public void InsightsReadsOriginMainWhenHeadAndLocalMainAreStale()
    {
        {
            var key = $@"SOFTWARE\FleetMate.Tests.{Guid.NewGuid():N}";
            var parent = Path.Combine(Path.GetTempPath(), "fleetmate-insights-" + Guid.NewGuid().ToString("N"));
            try {
                RepoWorkspacePreferences.KeyPathOverride = key;
                var root = Path.Combine(parent, "repo");
                Directory.CreateDirectory(root);
                var copy = new GitWorkingCopy(root);
                foreach (var args in new[] {
                    new[] { "init", "-q", "-b", "main" }, new[] { "config", "user.email", "dev@example.com" },
                    new[] { "config", "user.name", "Dev" }, new[] { "config", "commit.gpgsign", "false" },
                    new[] { "config", "core.autocrlf", "false" },
                    new[] { "remote", "add", "origin", "https://github.com/example-org/example-repo.git" }
                }) Pump(copy.GitAsync(args));
                copy.WriteFile("old.txt", "old\n"u8.ToArray());
                Pump(copy.CommitAsync("Old history", null, new HashSet<string>(), allowProtected: true));
                var oldTask = copy.GitAsync(new[] { "rev-parse", "HEAD" });
                Pump(oldTask);
                var old = oldTask.Result.StandardOutput.Trim();
                copy.WriteFile("remote.txt", "one\ntwo\nthree\nfour\n"u8.ToArray());
                Pump(copy.CommitAsync("New remote history", null, new HashSet<string>(), allowProtected: true));
                Pump(copy.GitAsync(new[] { "update-ref", RepoInsightsModel.HistoryReference, "HEAD" }));
                Pump(copy.GitAsync(new[] { "checkout", "-b", "feature/stale", old }));
                Pump(copy.GitAsync(new[] { "update-ref", "refs/heads/main", old }));
                Pump(copy.GitAsync(new[] { "branch", "origin/main", old }));
                var manager = new RepoManager(new RepoRegistryStore(Path.Combine(parent, "registry", "repos.json")));
                Pump(manager.LinkAsync(root));
                var record = Assert.Single(manager.Records());
                var model = new RepoInsightsModel { Scope = RepoInsightsModel.InsightsScope.Repository, Period = RepoInsightsModel.InsightsPeriod.All };
                Pump(model.LoadAsync(manager, record, new[] { record }));
                Assert.Equal(2, model.Report!.Total.Commits);
                Assert.Equal(5, model.Report.Total.Added);
                Assert.Equal(2, model.Report.Timeline.Sum(p => p.Commits));
                Assert.Equal(5, model.Report.Timeline.Sum(p => p.Added));
                Assert.Contains(model.Report.Files, f => f.Path == "remote.txt");
                var headTask = manager.StatsAsync(record, null);
                Pump(headTask);
                Assert.Equal(1, headTask.Result.Total.Commits);
                var emptyTask = manager.StatsSummaryAsync(new[] { record }, DateTimeOffset.UtcNow.AddDays(1),
                    until: DateTimeOffset.UtcNow.AddDays(2), reference: RepoInsightsModel.HistoryReference);
                Pump(emptyTask);
                Assert.Null(Assert.Single(emptyTask.Result.Rows).LastCommit);
                model.Scope = RepoInsightsModel.InsightsScope.All;
                Pump(model.LoadAsync(manager, record, new[] { record }));
                Assert.Equal(2, model.Summary!.Combined.Total.Commits);
                Pump(copy.GitAsync(new[] { "update-ref", "-d", RepoInsightsModel.HistoryReference }));
                model.Scope = RepoInsightsModel.InsightsScope.Repository;
                Pump(model.LoadAsync(manager, record, new[] { record }));
                Assert.Null(model.Report);
                Assert.Contains("origin/main", model.Error);
                model.Scope = RepoInsightsModel.InsightsScope.All;
                Pump(model.LoadAsync(manager, record, new[] { record }));
                Assert.Equal(0, model.Summary!.Combined.Total.Commits);
                Assert.Contains("origin/main", Assert.Single(model.Summary.Rows).Error);
                Assert.Null(Assert.Single(model.Summary.Rows).LastCommit);
            }
            finally {
                RepoWorkspacePreferences.KeyPathOverride = null;
                Registry.CurrentUser.DeleteSubKeyTree(key, throwOnMissingSubKey: false);
                if (Directory.Exists(parent)) {
                    foreach (var file in Directory.EnumerateFiles(parent, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
                    Directory.Delete(parent, true);
                }
            }
        }
    }

    private static void Pump(Task task) => task.GetAwaiter().GetResult();
}
