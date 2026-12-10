using Keynova.Application.Commands;
using Keynova.Tests.Shared;

namespace Keynova.UnitTests.Application;

[TestClass]
public sealed class CommandRegistryTests
{
    [TestMethod]
    public void Commands_KeepRegistrationOrderAndAreFoundById()
    {
        var first = new FakeCommand("a.first", "First");
        var second = new FakeCommand("a.second", "Second");
        var registry = new CommandRegistry([first, second]);

        CollectionAssert.AreEqual(new[] { first, second }, registry.Commands.ToArray());
        Assert.AreSame(second, registry.Find("a.second"));
        Assert.IsNull(registry.Find("missing"));
    }

    [TestMethod]
    public void DuplicateIdentifiers_AreRejected()
    {
        var exception = Assert.ThrowsExactly<ArgumentException>(() =>
            new CommandRegistry([new FakeCommand("dup", "One"), new FakeCommand("dup", "Two")]));

        StringAssert.Contains(exception.Message, "dup");
    }

    [TestMethod]
    public void BlankIdentifiers_AreRejected()
    {
        Assert.ThrowsExactly<ArgumentException>(() => new CommandRegistry([new FakeCommand(" ", "Nameless")]));
    }

    [TestMethod]
    public void Lookup_IsCaseSensitive()
    {
        var registry = new CommandRegistry([new FakeCommand("keynova.quit", "Quit")]);

        Assert.IsNull(registry.Find("Keynova.Quit"));
    }
}
