using Keynova.Application.Instance;

namespace Keynova.UnitTests.Instance;

[TestClass]
public sealed class CommandLineTests
{
    private static InstanceRequest Parse(params string[] args)
    {
        Assert.IsTrue(CommandLine.TryParse(args, out var request, out var error), error);
        return request;
    }

    private static string ParseError(params string[] args)
    {
        Assert.IsFalse(CommandLine.TryParse(args, out _, out var error));
        return error!;
    }

    [TestMethod]
    public void NoArguments_MeansStart()
    {
        Assert.AreEqual(InstanceRequest.Start, Parse());
    }

    [TestMethod]
    [DataRow("--toggle", InstanceAction.Toggle)]
    [DataRow("--show", InstanceAction.Show)]
    [DataRow("--hide", InstanceAction.Hide)]
    [DataRow("--settings", InstanceAction.Settings)]
    [DataRow("--reindex", InstanceAction.Reindex)]
    [DataRow("--quit", InstanceAction.Quit)]
    [DataRow("--help", InstanceAction.Help)]
    [DataRow("-h", InstanceAction.Help)]
    [DataRow("/?", InstanceAction.Help)]
    [DataRow("--TOGGLE", InstanceAction.Toggle)]
    public void Options_MapToActions(string option, InstanceAction action)
    {
        Assert.AreEqual(new InstanceRequest(action), Parse(option));
    }

    [TestMethod]
    public void Run_TakesAnApplicationIdentifier()
    {
        Assert.AreEqual(new InstanceRequest(InstanceAction.Run, "win:programs/firefox.lnk"), Parse("--run", "win:programs/firefox.lnk"));
        Assert.AreEqual(new InstanceRequest(InstanceAction.Run, "JetBrains Rider"), Parse("--run", "  JetBrains Rider "));
    }

    [TestMethod]
    public void Command_TakesACommandIdentifier()
    {
        Assert.AreEqual(new InstanceRequest(InstanceAction.Command, "keynova.reindex"), Parse("--command", "keynova.reindex"));
    }

    [TestMethod]
    public void UnknownOptions_AreRejected()
    {
        StringAssert.Contains(ParseError("--frobnicate"), "--frobnicate");
        StringAssert.Contains(ParseError("toggle"), "toggle");
    }

    [TestMethod]
    public void MissingIdentifiers_AreRejected()
    {
        StringAssert.Contains(ParseError("--run"), "--run needs an identifier");
        StringAssert.Contains(ParseError("--command", " "), "--command needs an identifier");
        StringAssert.Contains(ParseError("--run", "--toggle"), "--run needs an identifier");
    }

    [TestMethod]
    public void ExtraArguments_AreRejected()
    {
        StringAssert.Contains(ParseError("--toggle", "now"), "now");
        StringAssert.Contains(ParseError("--run", "a", "b"), "b");
    }

    [TestMethod]
    public void Usage_ListsEveryOption()
    {
        foreach (var option in new[] { "--toggle", "--show", "--hide", "--settings", "--reindex", "--quit", "--run", "--command", "--help" })
        {
            StringAssert.Contains(CommandLine.Usage, option);
        }
    }
}
