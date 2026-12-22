#nullable enable

using System.Collections.Generic;
using Cerith.WidgetHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Integration.Tests;

[TestClass]
public sealed class WidgetLaunchGateTests
{
    [TestMethod]
    [DataRow(true, false, false, "", false, false)]
    [DataRow(true, false, true, "", false, false)]
    [DataRow(true, true, false, "claim,signal", false, true)]
    [DataRow(true, true, true, "claim", true, true)]
    [DataRow(false, false, false, "claim,signal", false, false)]
    [DataRow(false, true, true, "claim", true, false)]
    public void MissingSecondaryCannotTakeTheClaimOrSignalTheRunningWindow(bool requestSecondary,
        bool hasSecondary, bool canClaim, string expectedActions, bool opensWindow, bool selectedSecondary)
    {
        var monitorReads = 0;
        var actions = new List<string>();
        var monitor = new object();
        var result = WidgetLaunchGate.TryStart(requestSecondary,
            () => { monitorReads++; return hasSecondary ? monitor : null; },
            () => { actions.Add("claim"); return canClaim; }, () => actions.Add("signal"), out var selected);
        Assert.AreEqual(requestSecondary ? 1 : 0, monitorReads);
        Assert.AreEqual(expectedActions, string.Join(",", actions));
        Assert.AreEqual(opensWindow, result);
        Assert.AreSame(selectedSecondary ? monitor : null, selected);
    }
}
