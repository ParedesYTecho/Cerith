# Run from PowerShell 7 on Windows. Compiles the exact guard only; no WinUI,
# windows, input, desktop creation/switching, or Cerith profile access.
$ErrorActionPreference = 'Stop'
$guard = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'CompactDesktopGuard.cs') -Raw
$probe = @"
public static class CompactDesktopGuardTest
{
    public static int Run()
    {
        const string qa = "Cerith-CompactQA-12345678123412341234123456789abc";
        int passed = 0;
        void Check(bool expect, string? param, string? thread, string? input)
        {
            if (CompactDesktopGuard.Matches(param, thread, input) != expect)
                throw new InvalidOperationException("Desktop guard case " + (passed + 1));
            passed++;
        }
        Check(true, qa, qa, "Default");
        Check(true, qa, qa.ToUpperInvariant(), "Default");
        Check(false, qa, qa, qa);
        Check(false, qa, qa.ToUpperInvariant(), qa);
        Check(false, qa, "Default", "Winlogon");
        Check(false, "Default", "Default", "Winlogon");
        Check(false, qa, null, "Default");
        Check(false, qa, qa, null);
        Check(false, qa, qa, "");
        Check(false, null, qa, "Default");
        Check(false, qa, qa.Replace("abc","def"), "Default");
        Check(false, qa + "0", qa + "0", "Default");
        Check(false, qa.Replace("abc","xyz"), qa.Replace("abc","xyz"), "Default");
        Check(false, "Else-" + qa, "Else-" + qa, "Default");
        // Exercise the real read-only Win32 probe, with no supplied desktop identity.
        if (Environment.GetEnvironmentVariable("CERITH_COMPACT_QA_DESKTOP") != null)
            throw new InvalidOperationException("Run the guard test without a configured QA desktop");
        if (CompactDesktopGuard.CanRun())
            throw new InvalidOperationException("Native probe unexpectedly allowed this process");
        return passed + 1;
    }
}
"@
Add-Type -TypeDefinition ($guard + [Environment]::NewLine + $probe)
Write-Output ("PASS " + [Cerith.WidgetHost.CompactDesktopGuardTest]::Run() + " guard checks; no UI started.")
