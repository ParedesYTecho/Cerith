#nullable enable

using System;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Telemetry.Tests.Providers.AI.StatusLineSetup;

[TestClass]
public sealed class StatusLineSetupPlannerTests
{
    private static readonly SetupContext Claude = new(new(2, 1, 243),
        TrustedInteractiveWindows: true, Unmanaged: true, StandardSourcesEnabled: true,
        CustomizationsAllowed: true, CompleteScopeEvidence: true, VerifiedReceiver: true);
    private static readonly SetupContext Agy = Claude with { VerifiedVersion = new(1, 5, 29) };
    private const string Free = """{"user":{},"project":{},"local":{},"session":{}}""";
    private const string Profile = """{"profile":{}}""";

    private static SetupPlan Inspect(string json, SetupContext? context = null, Client client = Client.ClaudeCode) =>
        StatusLineSetupPlanner.Preview(client, context ?? Claude, Encoding.UTF8.GetBytes(json));

    [TestMethod]
    public void EmptyKnownScopesDescribeOnlyTheMatchingReceiver()
    {
        var claude = Inspect(Free);
        var agy = Inspect(Profile, Agy, Client.AntigravityCli);
        Assert.AreEqual(new SetupPlan(Decision.PreviewOnly, new("user", "claude-callback", null)), claude);
        Assert.AreEqual(new SetupPlan(Decision.PreviewOnly, new("profile", "antigravity-callback", true)), agy);
        foreach (var target in new[] { claude.Proposed!, agy.Proposed! })
        {
            Assert.AreEqual("statusLine", target.Key);
            Assert.AreEqual("command", target.Type);
            Assert.AreEqual("Cerith.TelemetryService.exe", target.ImageName);
            Assert.AreEqual("--statusline", target.Switch);
        }
    }

    [TestMethod]
    public void IncompleteOrRestrictedContextNeverReturnsATarget()
    {
        foreach (var context in new[]
        {
            default(SetupContext), Claude with { VerifiedVersion = null },
            Claude with { Unmanaged = false }, Claude with { TrustedInteractiveWindows = false },
            Claude with { CompleteScopeEvidence = false }, Claude with { StandardSourcesEnabled = false },
            Claude with { CustomizationsAllowed = false }, Claude with { VerifiedReceiver = false }
        })
        {
            Assert.IsNull(Inspect(Free, context).Proposed);
            var agy = context with { VerifiedVersion = context.VerifiedVersion is null ? null : Agy.VerifiedVersion };
            Assert.IsNull(Inspect(Profile, agy, Client.AntigravityCli).Proposed);
        }
    }

    [TestMethod]
    public void UnsupportedClientOrUnqualifiedBuildCannotBorrowAnotherPlan()
    {
        Assert.AreEqual(Decision.Unsupported, Inspect(Free, client: (Client)99).Decision);
        foreach (var version in new[] { new Version(2, 1, 242), new Version(2, 1, 243, 1), new Version(2, 2, 0), Agy.VerifiedVersion })
            Assert.AreEqual(Decision.Unsupported, Inspect(Free, Claude with { VerifiedVersion = version }).Decision);
        foreach (var version in new[] { new Version(1, 5, 28), new Version(1, 6, 0), Claude.VerifiedVersion })
            Assert.AreEqual(Decision.Unsupported, Inspect(Profile, Agy with { VerifiedVersion = version }, Client.AntigravityCli).Decision);
    }

    [TestMethod]
    [DataRow("user")]
    [DataRow("project")]
    [DataRow("local")]
    [DataRow("session")]
    [DataRow("profile")]
    public void AnyValueOwnsTheSlotEvenWhenDisabledOrAlreadyOurs(string scope)
    {
        var agy = scope == "profile";
        foreach (var value in new[] { "null", "false", "{}", """{"enabled":false,"command":"CANARY"}""",
            """{"command":"Cerith.TelemetryService.exe --statusline claude-callback"}""" })
        {
            var json = (agy ? Profile : Free).Replace($"\"{scope}\":{{}}", $"\"{scope}\":{{\"st\\u0061tusLine\":{value}}}");
            var result = agy ? Inspect(json, Agy, Client.AntigravityCli) : Inspect(json);
            Assert.AreEqual(new SetupPlan(Decision.Occupied), result);
            Assert.DoesNotContain("CANARY", result.ToString());
        }
    }

    [TestMethod]
    public void RestrictionsOverrideAnOtherwiseEmptyInventory()
    {
        foreach (var field in new[] { "disableAllHooks", "allowManagedHooksOnly" })
            Assert.AreEqual(new SetupPlan(Decision.Restricted),
                Inspect(Free.Replace("\"local\":{}", $"\"local\":{{\"{field}\":true}}")));
        Assert.AreEqual(Decision.PreviewOnly,
            Inspect(Free.Replace("\"project\":{}", "\"project\":{\"disableAllHooks\":false}")).Decision);
    }

    [TestMethod]
    [DataRow("""{}""")]
    [DataRow("""[]""")]
    [DataRow("""{"user":{},"local":{},"project":{},"managed":{}}""")]
    [DataRow("""{"user":{},"local":{},"project":{},"session":{"safeMode":true}}""")]
    [DataRow("""{"user":{},"local":{},"project":{}}""")]
    [DataRow("""{"user":{},"local":{},"project":{},"session":{},"managed":{}}""")]
    [DataRow("""{"user":{},"local":{},"project":{},"session":{},"user":{}}""")]
    [DataRow("""{"user":{},"local":{},"project":{},"\u0075ser":{},"session":{}}""")]
    [DataRow("""{"user":{"statusline":{}},"local":{},"project":{},"session":{}}""")]
    [DataRow("""{"user":{"disableAllHooks":null},"local":{},"project":{},"session":{}}""")]
    [DataRow("""{"user":{"disableAllHooks":true,"disableAllHooks":false},"local":{},"project":{},"session":{}}""")]
    [DataRow("""{"user":{"command":"CANARY"},"local":{},"project":{},"session":{}}""")]
    [DataRow("""{"user":{},"local":{},"project":{},"session":null}""")]
    [DataRow("""{"user":{},"local":{},"project":{},"session":{},}""")]
    [DataRow("""{"user":{},"local":{},"project":{},"session":{"\ud800":1}}""")]
    [DataRow("""{"profile":{}}""")]
    public void MissingUnknownMalformedOrAmbiguousScopeIsNotFree(string json)
    {
        Assert.AreEqual(new SetupPlan(Decision.InvalidFragments), Inspect(json));
    }

    [TestMethod]
    public void RejectsOversizeDepthAndInvalidEncodingAndDoesNotInterpretOtherSettings()
    {
        var invalid = new SetupPlan(Decision.InvalidFragments);
        Assert.AreEqual(invalid, Inspect(Free.PadRight(8193)));
        Assert.AreEqual(invalid, Inspect(Free.Replace("\"user\":{}", "\"user\":{\"statusLine\":[[[[[[[[]]]]]]]] }")));
        Assert.AreEqual(invalid, StatusLineSetupPlanner.Preview(Client.ClaudeCode, Claude, new byte[] { 0xff }));
        Assert.AreEqual(invalid, Inspect(Free, Agy, Client.AntigravityCli));
        Assert.AreEqual(invalid, Inspect("""{"profile":{"title":{"command":"CANARY"}}}""", Agy, Client.AntigravityCli));
        Assert.AreEqual(invalid, Inspect("""{"profile":{"disableAllHooks":false}}""", Agy, Client.AntigravityCli));
    }
}
