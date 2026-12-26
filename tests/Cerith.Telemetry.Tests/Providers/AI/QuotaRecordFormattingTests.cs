#nullable enable

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json;
using Cerith.TelemetryService;
using Cerith.TelemetryService.Providers.AI.ArkAgentPlan;
using Cerith.TelemetryService.Providers.AI.GitHubCopilot;
using Cerith.TelemetryService.Providers.AI.Kiro;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Telemetry.Tests.Providers.AI;

[TestClass]
public sealed class QuotaRecordFormattingTests
{
    private const string Canary = "CANARY_61B2";

    [TestMethod]
    public void LocalCredentialsAndAccountFailuresDoNotPrintPrivateFields()
    {
        var codex = new CodexAuthIdentity(Canary, Canary, Canary, Canary);
        var cursor = new CursorAuthIdentity(Canary, Canary, Canary);
        AssertRedacted(codex);
        AssertRedacted(cursor);
        var go = new OpenCodeGoCredential(Canary, Canary);
        var command = new Cerith.TelemetryService.Providers.AI.CommandCode.CommandCodeCredential(Canary, Canary, Canary);
        Assert.IsFalse($"{go} {OpenCodeGoAuthRead.Ready(go, Canary)} {command} {command.Identity}".Contains(Canary, StringComparison.Ordinal));
        var failure = new CopilotQuotaAcquisitionException("request_failed", stableAccountKey: Canary);
        Assert.IsFalse($"{CodexAuthRead.Ready(codex)} {CursorAuthRead.Ready(cursor)} {failure}".Contains(Canary, StringComparison.Ordinal));
    }

    [TestMethod]
    public void OpenCodeDoesNotFormatAnIdentifierBeforeLabelValidation()
    {
        var type = typeof(Cerith.TelemetryService.Providers.AI.OpenCode.OpenCodeActivityReader).GetNestedType("IdentifierRead", BindingFlags.NonPublic)!;
        var valid = Enum.Parse(type.GetProperty("Status")!.PropertyType, "Valid");
        AssertRedacted(Activator.CreateInstance(type, valid, Canary)!);
    }

    [TestMethod]
    public void ArkCodingIdentityDoesNotFormatPrincipalFields() =>
        AssertRedacted(new ArkCodingPlanIdentity(Canary, "sso", Canary, Canary, Canary, false, Canary));

    [TestMethod]
    public void ArkCodingFailureDoesNotFormatOwnerFingerprint() =>
        AssertRedacted(ArkCodingPlanQuotaReading.Failure("schema_invalid", Canary));

    [TestMethod]
    public void ArkAgentIdentityDoesNotFormatViewerFields() =>
        AssertRedacted(new ArkAgentPlanIdentity("sso", false, Canary, Canary, Canary, Canary, Canary));

    [TestMethod]
    public void ArkAgentReadingDoesNotFormatNestedViewerOrTier() =>
        AssertRedacted(new ArkAgentPlanReading(
            new ArkAgentPlanIdentity("sso", false, Canary, Canary, Canary, Canary, Canary),
            [], IsSubscribed: true, Tier: Canary));

    [TestMethod]
    public void CopilotReadingDoesNotFormatStableAccountKey() =>
        AssertRedacted(new CopilotQuotaReading(Canary, false, new Dictionary<string, CopilotQuotaBucket>()));

    [TestMethod]
    public void KiroResponseDoesNotFormatNestedJson()
    {
        var type = typeof(KiroAcpUsageClient).GetNestedType("AcpResponse", BindingFlags.NonPublic);
        Assert.IsNotNull(type);
        var result = JsonSerializer.SerializeToElement(new { account = new { id = Canary } });
        StringAssert.Contains(result.ToString(), Canary);
        var response = Activator.CreateInstance(type, false, result, false);
        Assert.IsNotNull(response);
        AssertRedacted(response);
    }

    private sealed record Diagnostic(object Detail);

    private static void AssertRedacted(object value)
    {
        StringAssert.Contains(new Diagnostic(Canary).ToString(), Canary);
        var typeName = value.GetType().Name;
        Assert.AreEqual(new Diagnostic(typeName).ToString(), new Diagnostic(value).ToString());
        Assert.AreEqual(typeName, value.ToString());
    }
}
