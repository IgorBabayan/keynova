using System.Text.RegularExpressions;

namespace Keynova.UnitTests.Packaging;

/// <summary>
/// The release rules live in the workflow files, so they are checked here: a release is built only from a pull
/// request from development into release, once it is merged, in a single run; the tests pass before any package is
/// built, and the release is published only when every package is built.
/// </summary>
[TestClass]
public sealed partial class ReleaseWorkflowTests
{
    private static readonly string Workflows = Path.Combine(PackagingTests.RepositoryRoot, ".github", "workflows");

    [TestMethod]
    public void Releases_StartWhenAPullRequestIntoReleaseIsMerged()
    {
        var release = Read("release.yml");

        var trigger = release[release.IndexOf("\non:", StringComparison.Ordinal)..release.IndexOf("\npermissions:", StringComparison.Ordinal)];
        StringAssert.Contains(trigger, "pull_request:");
        StringAssert.Contains(trigger, "branches: [release]");
        StringAssert.Contains(trigger, "types: [closed]", "opening or updating the pull request starts no second run");
        Assert.IsFalse(trigger.Contains("push:", StringComparison.Ordinal), "a push never builds a release");
        Assert.IsFalse(trigger.Contains("workflow_dispatch", StringComparison.Ordinal));

        var check = Jobs(release)["check"];
        StringAssert.Contains(check, "if: github.event.pull_request.merged", "closing without merging skips every job");
        StringAssert.Contains(check, "\"$HEAD_REF\" != \"development\"", "pull requests from other branches fail");
    }

    [TestMethod]
    public void OneRunPerRelease_BuildsTheMergedCommit()
    {
        var release = Read("release.yml");

        StringAssert.Contains(release, "cancel-in-progress: false", "a started release is never cancelled halfway");
        Assert.IsFalse(release.Contains("--draft", StringComparison.Ordinal), "no draft waiting for a second run");
        Assert.IsFalse(release.Contains("keynova-build:", StringComparison.Ordinal));

        foreach (var (name, body) in Jobs(release))
        {
            var checkouts = body.Split("actions/checkout@").Length - 1;
            var merged = body.Split("ref: ${{ github.event.pull_request.merge_commit_sha }}").Length - 1;
            Assert.AreEqual(checkouts, name == "test" ? merged - 1 : merged, $"{name} builds the commit that was merged");
        }

        StringAssert.Contains(Jobs(release)["test"], "ref: ${{ github.event.pull_request.merge_commit_sha }}", "the tests too");
    }

    [TestMethod]
    public void Packages_AreBuiltOnlyAfterTheTestsPass()
    {
        var jobs = Jobs(Read("release.yml"));

        StringAssert.Contains(jobs["test"], "uses: ./.github/workflows/ci.yml");
        var packaging = jobs.Where(j => j.Key.StartsWith("package-", StringComparison.Ordinal)).ToList();
        Assert.AreEqual(2, packaging.Count);
        foreach (var (name, body) in packaging)
        {
            StringAssert.Contains(body, "needs: [check, test]", name);
        }
    }

    [TestMethod]
    public void TheReleaseIsPublishedOnlyWithEveryPackage()
    {
        var jobs = Jobs(Read("release.yml"));

        StringAssert.Contains(jobs["publish"], "needs: [check, package-windows, package-linux]");
        StringAssert.Contains(jobs["publish"], "--target \"$MERGE_SHA\"", "the tag is the merged commit");
        StringAssert.Contains(jobs["publish"], "is already released", "a version is released once");
    }

    [TestMethod]
    public void TheVersion_IsChosenNotRefused()
    {
        // A version that is already released is moved on to the next patch instead of failing the run.
        var check = Jobs(Read("release.yml"))["check"];

        StringAssert.Contains(check, "next-version --version \"$CONFIGURED\" --released \"$RELEASED\"");
        StringAssert.Contains(check, "select(.draft | not)", "a draft left by an unfinished run does not take a version");
        StringAssert.Contains(check, "--paginate", "every release counts, not only the first page");
        Assert.IsFalse(check.Contains("::error::v$VERSION", StringComparison.Ordinal), "the check no longer fails on a released version");
    }

    [TestMethod]
    public void EveryPublish_StampsTheChosenVersion()
    {
        // The app reports its version (About, update check) from the assembly, so it must match the package.
        var release = Read("release.yml");
        var publishes = PublishCommand().Matches(release);

        Assert.AreEqual(2, publishes.Count);
        foreach (Match publish in publishes)
        {
            Assert.IsTrue(publish.Value.Contains("-p:Version=$env:VERSION", StringComparison.Ordinal) || publish.Value.Contains("-p:Version=\"$VERSION\"", StringComparison.Ordinal), publish.Value);
        }
    }

    [TestMethod]
    public void LinuxPackages_AreLinkedWithAnOldGlibc()
    {
        // Linked on the runner, the native program would only start on distributions at least as new as the runner.
        var package = Jobs(Read("release.yml"))["package-linux"];

        StringAssert.Contains(package, "ubuntu:20.04 bash -euc '", "glibc 2.31, as the packages require");
        Assert.AreEqual("2.31", Keynova.Packaging.LinuxPackaging.MinimumGlibc);
    }

    [TestMethod]
    public void TheReleasedBuild_IsStartedBeforeAnythingIsReleased()
    {
        var ci = Read("ci.yml");

        StringAssert.Contains(ci, "run: dotnet publish src/Keynova.Desktop -c Release -o publish\n");
        Assert.AreEqual(2, ci.Split("keynova-bench.dll run --app publish ").Length - 1, "on Windows and on Linux");
        StringAssert.Contains(Jobs(Read("release.yml"))["package-linux"], "grep -h \"Database ready\"");
    }

    [GeneratedRegex(@"dotnet publish [^\n]*")]
    private static partial Regex PublishCommand();

    [TestMethod]
    public void TheTestWorkflowCanBeCalled()
    {
        var ci = Read("ci.yml");

        StringAssert.Contains(ci, "\n  workflow_call:\n    inputs:\n      ref:\n");
        StringAssert.Contains(ci, "ref: ${{ inputs.ref }}", "it tests the commit it is given");
        StringAssert.Contains(ci, "os: [windows-latest, ubuntu-latest]", "on every system a package is built for");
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
