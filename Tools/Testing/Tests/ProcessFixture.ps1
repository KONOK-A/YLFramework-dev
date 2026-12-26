#requires -Version 7.6
#requires -PSEdition Core
param(
    [ValidateSet('Exit', 'Wait', 'Tree', 'Orphan', 'Desktop', 'NestedDesktop')][string] $Mode = 'Exit',
    [int] $ExitCode = 0,
    [int] $DelayMilliseconds = 60000,
    [string] $ChildIdentity,
    [string] $Marker,
    [switch] $BatchMode
)

$ErrorActionPreference = 'Stop'
[Console]::Out.WriteLine('stdout-marker')
[Console]::Error.WriteLine('stderr-marker')
if ($Mode -in 'Desktop', 'NestedDesktop') {
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

public static class DesktopProbe
{
    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetThreadDesktop(uint threadId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetUserObjectInformation(IntPtr desktop, int index, StringBuilder text, int length, out int needed);

    public static string ReadName()
    {
        const int Name = 2;
        var text = new StringBuilder(256);
        if (!GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), Name, text, text.Capacity * 2, out _))
        {
            throw new Win32Exception();
        }
        return text.ToString();
    }
}
'@
    $observation = @{
        pid = $PID
        desktop = [DesktopProbe]::ReadName()
        marker = $Marker
        workingDirectory = [Environment]::CurrentDirectory
        inheritedFixture = $env:YL_TEST_DESKTOP_FIXTURE -ceq 'fixture-only'
    }
    if ($Mode -eq 'Desktop') {
        $nested = [Diagnostics.ProcessStartInfo]::new([Environment]::ProcessPath)
        $nested.UseShellExecute = $false
        $nested.CreateNoWindow = $true
        $nested.WorkingDirectory = [Environment]::CurrentDirectory
        foreach ($item in @('-NoLogo', '-NoProfile', '-NonInteractive', '-File', $PSCommandPath,
            '-Mode', 'NestedDesktop', '-ChildIdentity', ($ChildIdentity + '.nested'))) {
            $nested.ArgumentList.Add($item)
        }
        $child = [Diagnostics.Process]::Start($nested)
        try {
            if (-not $child.WaitForExit(10000) -or $child.ExitCode) { throw 'Nested desktop probe failed.' }
        } finally { $child.Dispose() }
    }
    [IO.File]::WriteAllText($ChildIdentity, ($observation | ConvertTo-Json))
}
if ($Mode -eq 'Wait') {
    if ($ChildIdentity) {
        $current = [Diagnostics.Process]::GetCurrentProcess()
        try {
            $identity = @{ pid = $PID; startUtc = $current.StartTime.ToUniversalTime().ToString('o') }
            [IO.File]::WriteAllText($ChildIdentity, ($identity | ConvertTo-Json))
        } finally { $current.Dispose() }
    }
    [Threading.Thread]::Sleep($DelayMilliseconds)
}
if ($Mode -in @('Tree', 'Orphan')) {
    $start = [Diagnostics.ProcessStartInfo]::new([Environment]::ProcessPath)
    $start.UseShellExecute = $false
    $start.WorkingDirectory = $PSScriptRoot
    foreach ($argument in @('-NoLogo', '-NoProfile', '-NonInteractive', '-File', $PSCommandPath,
        '-Mode', 'Wait', '-ChildIdentity', $ChildIdentity, '-DelayMilliseconds', [string]$DelayMilliseconds)) { $start.ArgumentList.Add($argument) }
    $child = [Diagnostics.Process]::Start($start)
    try {
        $clock = [Diagnostics.Stopwatch]::StartNew()
        while (-not [IO.File]::Exists($ChildIdentity) -and $clock.ElapsedMilliseconds -lt 10000) {
            [Threading.Thread]::Sleep(20)
        }
        if (-not [IO.File]::Exists($ChildIdentity)) { throw 'Descendant identity was not published.' }
        if ($Mode -eq 'Tree') { $child.WaitForExit() }
    } finally { $child.Dispose() }
}
exit $ExitCode
