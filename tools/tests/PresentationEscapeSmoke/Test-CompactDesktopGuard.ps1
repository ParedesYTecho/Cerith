# Run from PowerShell 7 on Windows. Compiles the exact guard only; no WinUI,
# windows, input, desktop switching, or Cerith profile access.
# -VerifyInactiveDesktop also allocates and closes a disposable, never-selected desktop.
param([switch]$VerifyInactiveDesktop)
$ErrorActionPreference = 'Stop'
$guard = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'CompactDesktopGuard.cs') -Raw
$probe = @"
public static class CompactDesktopGuardTest
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern nint CreateDesktopW(string name, nint device, nint devmode, uint flags, uint access, nint security);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetThreadDesktop(nint desktop);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool CloseDesktop(nint desktop);

    public static int Run(bool nativePositive)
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
        passed++;
        if (!nativePositive) return passed;
        const string variable = "CERITH_COMPACT_QA_DESKTOP";
        string name = "Cerith-CompactQA-" + Guid.NewGuid().ToString("N");
        // No DESKTOP_SWITCHDESKTOP access. A fresh worker thread attaches to the
        // new desktop; no one selects it for input or creates a window.
        nint desk = CreateDesktopW(name, 0, 0, 0, 1 | 2 | 128, 0);
        if (desk == 0) throw new System.ComponentModel.Win32Exception();
        try
        {
            Environment.SetEnvironmentVariable(variable, name);
            if (CompactDesktopGuard.CanRun()) throw new InvalidOperationException("Origin thread admitted");
            Exception? error = null;
            var worker = new System.Threading.Thread(() =>
            {
                try
                {
                    if (!SetThreadDesktop(desk)) throw new System.ComponentModel.Win32Exception();
                    if (!CompactDesktopGuard.CanRun()) throw new InvalidOperationException("Private desktop rejected");
                }
                catch (Exception ex) { error = ex; }
            });
            worker.Start();
            worker.Join();
            if (error is not null) throw error;
            return passed + 2;
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null);
            if (!CloseDesktop(desk)) throw new System.ComponentModel.Win32Exception();
        }
    }
}
"@
Add-Type -TypeDefinition ($guard + [Environment]::NewLine + $probe)
Write-Output ("PASS " + [Cerith.WidgetHost.CompactDesktopGuardTest]::Run($VerifyInactiveDesktop.IsPresent) + " guard checks; no UI started.")
