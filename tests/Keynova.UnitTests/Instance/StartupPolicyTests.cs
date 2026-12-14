using Keynova.Application.Instance;
using Keynova.Presentation;

namespace Keynova.UnitTests.Instance;

[TestClass]
public sealed class StartupPolicyTests
{
    [TestMethod]
    [DataRow(InstanceAction.Start, false, true)]
    [DataRow(InstanceAction.Start, true, false)]
    [DataRow(InstanceAction.Reindex, false, true)]
    [DataRow(InstanceAction.Show, true, true)]
    [DataRow(InstanceAction.Toggle, true, true)]
    [DataRow(InstanceAction.Hide, false, false)]
    [DataRow(InstanceAction.Run, false, false)]
    [DataRow(InstanceAction.Command, false, false)]
    public void ColdStart_ShowsTheLauncherOnlyWhenAppropriate(InstanceAction action, bool startHidden, bool expected)
    {
        Assert.AreEqual(expected, StartupPolicy.ShowsLauncher(new InstanceRequest(action, "x"), startHidden));
    }

    [TestMethod]
    public void OnlyWorkRequests_NeedHandlingAfterStartup()
    {
        var needing = Enum.GetValues<InstanceAction>().Where(a => StartupPolicy.NeedsHandling(new InstanceRequest(a))).ToArray();

        CollectionAssert.AreEquivalent(new[] { InstanceAction.Run, InstanceAction.Command, InstanceAction.Settings }, needing);
    }

    [TestMethod]
    public void AdminHelper_StartsOnlyWithTheSettingOn()
    {
        // The helper quits with Keynova, so each Keynova starts it again.
        Assert.IsTrue(StartupPolicy.StartsAdminHelper(true));
        Assert.IsFalse(StartupPolicy.StartsAdminHelper(false));
    }
}
