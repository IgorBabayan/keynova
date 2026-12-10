using System.Text.RegularExpressions;

namespace Keynova.UnitTests.Packaging;

/// <summary>
/// The release rules live in the workflow files, so they are checked here: a release is built only from a pull
/// request from development into release, the tests pass before any package is built, and only merging publishes.
/// </summary>
[TestClass]
public sealed partial class ReleaseWorkflowTests
{
    private static readonly string Workflows = Path.Combine(PackagingTests.RepositoryRoot, ".github", "workflows");

    [TestMethod]
    public void Releases_StartFromPullRequestsIntoRelease()
    {
        var release = Read("release.yml");

        var trigger = release[release.IndexOf("\non:", StringComparison.Ordinal)..release.IndexOf("\npermissions:", StringComparison.Ordinal)];
        StringAssert.Contains(trigger, "pull_request:");
        StringAssert.Contains(trigger, "branches: [release]");
        Assert.IsFalse(trigger.Contains("push:", StringComparison.Ordinal), "a push never builds a release");
        Assert.IsFalse(trigger.Contains("workflow_dispatch", StringComparison.Ordinal));

        var check = Jobs(release)["check"];
        StringAssert.Contains(check, "\"$HEAD_REF\" != \"development\"", "pull requests from other branches fail");
    }

    [TestMethod]
    public void Packages_AreBuiltOnlyAfterTheTestsPass()
    {
        var jobs = Jobs(Read("release.yml"));

        StringAssert.Contains(jobs["test"], "uses: ./.github/workflows/ci.yml");
        var packaging = jobs.Where(j => j.Key.StartsWith("package-", StringComparison.Ordinal)).ToList();
        Assert.AreEqual(3, packaging.Count);
        foreach (var (name, body) in packaging)
        {
            StringAssert.Contains(body, "needs: [check, test]", name);
        }

        StringAssert.Contains(jobs["draft"], "needs: [check, package-windows, package-linux, package-macos]");
        StringAssert.Contains(jobs["draft"], "--draft");
    }

    [TestMethod]
    public void OnlyMergingPublishes()
    {
        var jobs = Jobs(Read("release.yml"));

        foreach (var (name, body) in jobs.Where(j => j.Key != "publish"))
        {
            Assert.IsFalse(body.Contains("--draft=false", StringComparison.Ordinal), name);
        }

        StringAssert.Contains(jobs["publish"], "github.event.pull_request.merged");
        StringAssert.Contains(jobs["publish"], "keynova-build: $HEAD_SHA", "only a draft built from the merged commit is published");
        StringAssert.Contains(jobs["draft"], "keynova-build: $HEAD_SHA");
    }

    [TestMethod]
    public void TheTestWorkflowCanBeCalled()
    {
        var ci = Read("ci.yml");

        StringAssert.Contains(ci, "\n  workflow_call:\n");
        StringAssert.Contains(ci, "branches-ignore: [release]", "release pull requests are tested once, by the release workflow");
        Assert.IsFalse(Jobs(ci).Keys.Any(k => k.StartsWith("publish", StringComparison.Ordinal)), "packaging belongs to the release workflow");
    }

    // A Windows checkout may turn the line endings into CRLF.
    [TestMethod]
    public void Actions_RunOnNode24()
    {
        // GitHub forces Node 20 actions onto Node 24 with a deprecation warning on every run; these majors are the first on Node 24.
        var minimum = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["actions/checkout"] = 5,
            ["actions/setup-dotnet"] = 5,
            ["actions/upload-artifact"] = 6,
            ["actions/download-artifact"] = 7,
        };

        var seen = 0;
        foreach (var file in Directory.EnumerateFiles(Workflows, "*.yml"))
        {
            foreach (Match use in ActionUse().Matches(File.ReadAllText(file)))
            {
                var action = use.Groups["action"].Value;
                Assert.IsTrue(minimum.TryGetValue(action, out var major), $"{Path.GetFileName(file)}: {action} is not checked for its Node version");
                Assert.IsGreaterThanOrEqualTo(major, int.Parse(use.Groups["major"].Value, System.Globalization.CultureInfo.InvariantCulture), $"{Path.GetFileName(file)}: {action}@v{use.Groups["major"].Value} runs on Node 20");
                seen++;
            }
        }

        Assert.IsGreaterThan(0, seen);
    }

    [GeneratedRegex(@"uses:\s*(?<action>actions/[\w.-]+)@v(?<major>\d+)")]
    private static partial Regex ActionUse();

    private static string Read(string workflow) => File.ReadAllText(Path.Combine(Workflows, workflow)).ReplaceLineEndings("\n");

    private static Dictionary<string, string> Jobs(string workflow)
    {
        var jobs = workflow[(workflow.IndexOf("\njobs:\n", StringComparison.Ordinal) + 7)..];
        var starts = JobHeader().Matches(jobs).ToList();
        return starts.Select((match, i) => (match.Groups[1].Value, jobs[match.Index..(i + 1 < starts.Count ? starts[i + 1].Index : jobs.Length)]))
            .ToDictionary(j => j.Item1, j => j.Item2);
    }

    [GeneratedRegex(@"^  ([a-z][a-z0-9-]*):\s*$", RegexOptions.Multiline)]
    private static partial Regex JobHeader();
}
