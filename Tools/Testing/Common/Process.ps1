#requires -Version 7.6
#requires -PSEdition Core
. (Join-Path $PSScriptRoot 'Workspace.ps1')

function Initialize-YLTestProcessJob {
    if ('YLTesting.ProcessJob' -as [type]) { return }
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace YLTesting
{
    public sealed class ProcessJob : IDisposable
    {
        private readonly SafeFileHandle _handle;

        public ProcessJob()
        {
            _handle = CreateJobObject(IntPtr.Zero, null);
            if (_handle.IsInvalid) { throw new Win32Exception(Marshal.GetLastWin32Error()); }
            var limits = new ExtendedLimits { Basic = new BasicLimits { Flags = 0x2000 } };
            if (!SetInformationJobObject(_handle, 9, ref limits, (uint)Marshal.SizeOf<ExtendedLimits>()))
            {
                var error = new Win32Exception(Marshal.GetLastWin32Error());
                _handle.Dispose();
                throw error;
            }
        }

        public void Assign(Process process)
        {
            if (!AssignProcessToJobObject(_handle, process.SafeHandle))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }
        }

        public uint ActiveProcesses
        {
            get
            {
                if (!QueryInformationJobObject(_handle, 1, out Accounting data, (uint)Marshal.SizeOf<Accounting>(), out _))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                }
                return data.ActiveProcesses;
            }
        }

        public int? GetOnlyMemberId()
        {
            const int ProcessIdList = 3;
            const int MoreData = 234;
            const int HeaderSize = 2 * sizeof(uint);
            int size = HeaderSize + IntPtr.Size;
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (!QueryJobProcessIds(_handle, ProcessIdList, buffer, (uint)size, out _))
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error == MoreData)
                    {
                        return null;
                    }

                    throw new Win32Exception(error);
                }

                if (Marshal.ReadInt32(buffer) != 1 || Marshal.ReadInt32(buffer, sizeof(uint)) != 1)
                {
                    return null;
                }

                return checked((int)Marshal.ReadIntPtr(buffer, HeaderSize).ToInt64());
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        public bool ContainsProcess(SafeProcessHandle process)
        {
            if (!IsProcessInJob(process, _handle, out bool isMember))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            return isMember;
        }

        public static string GetImagePath(SafeProcessHandle process)
        {
            var path = new StringBuilder(32768);
            uint length = (uint)path.Capacity;
            if (!QueryFullProcessImageName(process, 0, path, ref length))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            return path.ToString();
        }

        public static bool IsSameFile(string firstPath, string secondPath)
        {
            if (string.Equals(firstPath, secondPath, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // Microsoft Store 登记的路径可能与包所在卷中的实际路径不同。
            var first = ReadFileIdentity(firstPath);
            var second = ReadFileIdentity(secondPath);
            return first.VolumeSerialNumber == second.VolumeSerialNumber &&
                first.FileIdLow == second.FileIdLow && first.FileIdHigh == second.FileIdHigh;
        }

        private static FileIdentity ReadFileIdentity(string path)
        {
            const int FileIdInfo = 18;
            using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (!GetFileInformationByHandleEx(file, FileIdInfo, out FileIdentity identity, (uint)Marshal.SizeOf<FileIdentity>()))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            return identity;
        }

        public bool TryTerminateOnlyMember(Process process)
        {
            var handle = process.SafeHandle;
            if (!ContainsProcess(handle) || GetOnlyMemberId() != process.Id)
            {
                return false;
            }

            if (!TerminateProcess(handle, 1))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            return true;
        }

        public void Terminate()
        {
            if (!TerminateJobObject(_handle, 1)) { throw new Win32Exception(Marshal.GetLastWin32Error()); }
        }

        private IntPtr _desktop;

        public void CreateDesktop(string name)
        {
            const uint DesktopCreateWindow = 0x0002;
            _desktop = CreateDesktopW(name, IntPtr.Zero, IntPtr.Zero, 0, DesktopCreateWindow, IntPtr.Zero);
            if (_desktop == IntPtr.Zero)
            {
                throw new Win32Exception();
            }
        }

        // 在已加入 Job 的短命 pwsh 中执行。沿用调用方准备的环境和 .NET 已转义的参数，不复制环境表。
        public static void LaunchOnDesktop(string desktop, string executable)
        {
            if (Console.ReadLine() != "start")
            {
                throw new InvalidOperationException("Missing desktop launch request.");
            }

            string boundary = " " + desktop + " ";
            string command = Environment.CommandLine;
            int offset = command.IndexOf(boundary, StringComparison.Ordinal);
            if (offset < 0)
            {
                throw new InvalidOperationException("Missing desktop argument boundary.");
            }

            const uint UseStdHandles = 0x100;
            const uint Suspended = 0x4;
            const uint NoWindow = 0x08000000;
            var start = new StartupInfo
            {
                Size = Marshal.SizeOf<StartupInfo>(),
                Desktop = desktop,
                Flags = UseStdHandles,
                Input = GetStdHandle(-10),
                Output = GetStdHandle(-11),
                Error = GetStdHandle(-12)
            };
            var arguments = new StringBuilder(command.Substring(offset + boundary.Length));
            if (!CreateProcessW(executable, arguments, IntPtr.Zero, IntPtr.Zero, true, Suspended | NoWindow,
                IntPtr.Zero, null, ref start, out var info))
            {
                throw new Win32Exception();
            }

            using var process = new SafeProcessHandle(info.Process, true);
            using var thread = new SafeWaitHandle(info.Thread, true);
            // 父进程拿到实际目标的句柄后再运行，避免快速退出丢失 PID 或输出抢在交接前到达。
            Console.WriteLine(info.ProcessId);
            if (Console.ReadLine() != "resume")
            {
                throw new InvalidOperationException("Missing desktop launch acknowledgement.");
            }
            if (ResumeThread(thread) == uint.MaxValue)
            {
                throw new Win32Exception();
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct StartupInfo
        {
            public int Size;
            public IntPtr Reserved;
            public string Desktop;
            public IntPtr Title;
            public int X, Y, Width, Height, Columns, Rows, Fill;
            public uint Flags;
            public short Show, ReservedLength;
            public IntPtr ReservedData, Input, Output, Error;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessInfo
        {
            public IntPtr Process, Thread;
            public int ProcessId, ThreadId;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateDesktopW(string name, IntPtr device, IntPtr mode, uint flags, uint access, IntPtr security);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool CloseDesktop(IntPtr desktop);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcessW(string executable, StringBuilder command, IntPtr processSecurity,
            IntPtr threadSecurity, bool inherit, uint flags, IntPtr environment, string directory,
            ref StartupInfo startup, out ProcessInfo process);
        [DllImport("kernel32.dll")]
        private static extern IntPtr GetStdHandle(int name);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint ResumeThread(SafeWaitHandle thread);

        public void Dispose()
        {
            _handle.Dispose();
            if (_desktop != IntPtr.Zero)
            {
                var desktop = _desktop;
                _desktop = IntPtr.Zero;
                if (!CloseDesktop(desktop))
                {
                    throw new Win32Exception();
                }
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct BasicLimits
        {
            public long ProcessTime, JobTime;
            public uint Flags;
            public UIntPtr MinimumWorkingSet, MaximumWorkingSet;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass, SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct IoCounters
        {
            public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct ExtendedLimits
        {
            public BasicLimits Basic;
            public IoCounters Io;
            public UIntPtr ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct Accounting
        {
            public long UserTime, KernelTime, PeriodUserTime, PeriodKernelTime;
            public uint PageFaults, TotalProcesses, ActiveProcesses, TerminatedProcesses;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FileIdentity
        {
            public ulong VolumeSerialNumber;
            public ulong FileIdLow;
            public ulong FileIdHigh;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string name);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(SafeFileHandle job, int kind, ref ExtendedLimits data, uint length);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool QueryInformationJobObject(SafeFileHandle job, int kind, out Accounting data, uint length, out uint returned);
        [DllImport("kernel32.dll", EntryPoint = "QueryInformationJobObject", SetLastError = true)]
        private static extern bool QueryJobProcessIds(SafeFileHandle job, int kind, IntPtr data, uint length, out uint returned);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool IsProcessInJob(SafeProcessHandle process, SafeFileHandle job, out bool result);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder path, ref uint length);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int informationClass, out FileIdentity identity, uint size);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateProcess(SafeProcessHandle process, uint exitCode);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateJobObject(SafeFileHandle job, uint exitCode);
    }
}
'@
}

function Stop-YLOwnedUnityHub {
    param([YLTesting.ProcessJob] $Job, [Diagnostics.Process] $Editor)

    $hub = $null
    $cleanup = [ordered]@{ terminationRequested = $false; exited = $false; jobEmpty = $false; error = $null }
    try {
        $memberId = $Job.GetOnlyMemberId()
        if ($null -eq $memberId) { return $null }
        $hub = [Diagnostics.Process]::GetProcessById($memberId)
        $handle = $hub.SafeHandle
        if (-not $Job.ContainsProcess($handle)) { return $null }
        $imagePath = [YLTesting.ProcessJob]::GetImagePath($handle)
        if ([IO.Path]::GetFileName($imagePath) -ine 'Unity Hub.exe') { return $null }

        $startedUtc = $hub.StartTime.ToUniversalTime()
        $editorExitUtc = $Editor.ExitTime.ToUniversalTime()
        if ($startedUtc -lt $Editor.StartTime.ToUniversalTime() -or $startedUtc -gt $editorExitUtc) { return $null }
        $identity = Get-CimInstance -ClassName Win32_Process -Filter "ProcessId = $memberId" `
            -Property ParentProcessId, CreationDate -ErrorAction Stop
        if ($null -eq $identity -or $identity.ParentProcessId -ne $Editor.Id -or $null -eq $identity.CreationDate -or
            [Math]::Abs(($identity.CreationDate.ToUniversalTime() - $startedUtc).Ticks) -ge [TimeSpan]::TicksPerMillisecond) { return $null }

        $package = Get-AppxPackage -Name 'UnityTechnologies.UnityHub' -ErrorAction Stop | Where-Object {
            $_.PackageFamilyName -ceq 'UnityTechnologies.UnityHub_2vrhnee42bhxm' -and $_.InstallLocation -and
            [YLTesting.ProcessJob]::IsSameFile([IO.Path]::Combine($_.InstallLocation, 'app', 'Unity Hub.exe'), $imagePath)
        } | Select-Object -First 1
        if ($null -eq $package) { return $null }

        $cleanup['pid'] = $hub.Id
        $cleanup['parentPid'] = $Editor.Id
        $cleanup['startUtc'] = $startedUtc.ToString('o')
        $cleanup['editorExitUtc'] = $editorExitUtc.ToString('o')
        $cleanup['executablePath'] = $imagePath
        $cleanup['registeredExecutablePath'] = [IO.Path]::Combine($package.InstallLocation, 'app', 'Unity Hub.exe')
        $cleanup['packageFamilyName'] = $package.PackageFamilyName
        if (-not $Job.TryTerminateOnlyMember($hub)) { return $cleanup }
        $cleanup['terminationRequested'] = $true
        $cleanup['exited'] = $hub.WaitForExit(2000)
        if (-not $cleanup['exited']) { return $cleanup }

        # Allow the terminated Hub to leave the job only while it is still the sole member.
        $clock = [Diagnostics.Stopwatch]::StartNew()
        while ($Job.ActiveProcesses -ne 0 -and $clock.ElapsedMilliseconds -lt 2000) {
            $currentId = $Job.GetOnlyMemberId()
            if ($currentId -ne $memberId) {
                if ($null -ne $currentId -or $Job.ActiveProcesses -ne 0) { return $cleanup }
                break
            }
            [Threading.Thread]::Sleep(25)
        }
        $cleanup['jobEmpty'] = $Job.ActiveProcesses -eq 0
        return $cleanup
    } catch {
        $cleanup['error'] = $_.Exception.Message
        return $cleanup
    } finally {
        if ($null -ne $hub) { $hub.Dispose() }
    }
}

function Start-YLDesktopProcess {
    param(
        [YLTesting.ProcessJob] $Job, [Diagnostics.Process] $Launcher, [string] $Desktop,
        [Threading.CancellationToken] $CancellationToken, [long] $TimeoutMilliseconds,
        [Diagnostics.Stopwatch] $Clock, [IO.Stream] $ErrorLog, [Collections.Generic.List[Threading.Tasks.Task]] $Copies
    )

    $Job.CreateDesktop($Desktop)
    $start = $Launcher.StartInfo
    $target = $start.FileName
    $arguments = @($start.ArgumentList)
    $noWindow = $start.CreateNoWindow
    $command = '$ErrorActionPreference = "Stop"; . $args[0]; Initialize-YLTestProcessJob; [YLTesting.ProcessJob]::LaunchOnDesktop($args[1], $args[2])'
    try {
        $start.FileName = Join-Path $PSHOME 'pwsh.exe'
        $start.CreateNoWindow = $true
        $start.RedirectStandardInput = $true
        $start.ArgumentList.Clear()
        foreach ($part in @('-NoLogo', '-NoProfile', '-NonInteractive', '-CommandWithArgs', $command,
                (Join-Path $PSScriptRoot 'Process.ps1'), $Desktop, $target) + $arguments) {
            $start.ArgumentList.Add($part)
        }
        if (-not $Launcher.Start()) { throw 'Could not start the desktop launcher.' }
    } finally {
        $start.FileName = $target
        $start.CreateNoWindow = $noWindow
        $start.RedirectStandardInput = $false
        $start.ArgumentList.Clear()
        foreach ($part in $arguments) { $start.ArgumentList.Add($part) }
    }

    $child = $null
    try {
        $Job.Assign($Launcher)
        $Copies.Add($Launcher.StandardError.BaseStream.CopyToAsync($ErrorLog))
        $Launcher.StandardInput.WriteLine('start')
        $line = $Launcher.StandardOutput.ReadLineAsync()
        $remaining = [int][Math]::Max(0L, $TimeoutMilliseconds - $Clock.ElapsedMilliseconds)
        if (-not $line.Wait($remaining, $CancellationToken)) { throw [TimeoutException]::new('Isolated desktop startup timed out.') }
        if ($line.Result -notmatch '^[1-9][0-9]*$') { throw 'Failed to create the isolated target process. See stderr.' }
        $child = [Diagnostics.Process]::GetProcessById([int]$line.Result)
        if (-not $Job.ContainsProcess($child.SafeHandle)) { throw 'The isolated process is not in its job.' }
        $CancellationToken.ThrowIfCancellationRequested()
        $Launcher.StandardInput.WriteLine('resume')
        $Launcher.StandardInput.Close()
        $remaining = [int][Math]::Max(0L, $TimeoutMilliseconds - $Clock.ElapsedMilliseconds)
        if (-not $Launcher.WaitForExitAsync($CancellationToken).Wait($remaining, $CancellationToken)) {
            throw [TimeoutException]::new('Isolated desktop handoff timed out.')
        }
        if ($Launcher.ExitCode -ne 0) { throw 'Failed to resume the isolated process. See stderr.' }
        return $child
    } catch {
        if ($null -ne $child) { $child.Dispose() }
        if (-not $Launcher.HasExited) { $Launcher.Kill() }
        throw
    }
}

function Invoke-YLTestProcess {
    <#
    Returns process facts, never artifact/test acceptance. Only newly started processes are managed.
    ArgumentList is not persisted. Stdout/stderr may contain child diagnostics; callers must not pass secrets.
    Unity and opted-in probes run on a private Windows desktop. A noninteractive launcher enters the job
    before it starts the actual target. Non-Unity tools retain their normal launch and job assignment.
    WMI/breakaway launchers are unsupported. No desktop failure falls back to the interactive desktop.
    Process.Start itself is synchronous. Timeout/cancellation bound observation, not a blocked OS start call.
    Missing terminal evidence means ObserverLost, even if an earlier receipt or artifact looks successful.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][Diagnostics.ProcessStartInfo] $StartInfo,
        [Parameter(Mandatory)][string] $Log,
        [Parameter(Mandatory)][ValidateRange(1, 2147483647)][int] $TimeoutMilliseconds,
        [ValidateRange(0, 60000)][int] $DescendantGraceMilliseconds = 2000,
        [Threading.CancellationToken] $CancellationToken = [Threading.CancellationToken]::None,
        [scriptblock] $KillWhen,
        [switch] $CleanupOwnedUnityHub,
        [scriptblock] $OnPoll,
        [switch] $IsolateDesktop
    )
    Set-StrictMode -Version 3.0
    $ErrorActionPreference = 'Stop'
    if (-not $IsWindows) { throw 'Owned test processes require Windows.' }
    $Log = Get-YLTestPath $Log
    $exe = Get-YLTestPath -Path $StartInfo.FileName -ReadOnly
    if ($CleanupOwnedUnityHub -and ([IO.Path]::GetFileName($exe) -ine 'Unity.exe' -or '-batchmode' -iin $StartInfo.ArgumentList)) {
        throw 'Owned Unity Hub cleanup requires a graphical Unity Editor invocation.'
    }
    $null = Get-YLTestPath $StartInfo.WorkingDirectory
    if ($StartInfo.UseShellExecute -or $StartInfo.Arguments.Length -ne 0 -or $StartInfo.RedirectStandardInput) {
        throw 'Use ArgumentList, an explicit working directory and no shell or redirected stdin.'
    }
    if (-not [IO.Directory]::Exists([IO.Path]::GetDirectoryName($Log))) { throw 'The process log parent must exist.' }
    foreach ($path in @($Log, ($Log + '.stderr.log'), ($Log + '.identity.json'), ($Log + '.started.json'), ($Log + '.exit.json'))) {
        $null = Get-YLTestPath $path
        if ([IO.Path]::Exists($path)) { throw "Preserve existing process evidence: $path" }
    }
    Initialize-YLTestProcessJob
    $StartInfo.RedirectStandardOutput = $true
    $StartInfo.RedirectStandardError = $true
    $process = [Diagnostics.Process]::new()
    $process.StartInfo = $StartInfo
    $streams = $process
    $isolated = $IsolateDesktop -or [IO.Path]::GetFileName($exe) -ieq 'Unity.exe' -or
        '-batchmode' -iin $StartInfo.ArgumentList -or
        [IO.File]::Exists([IO.Path]::Combine([IO.Path]::GetDirectoryName($exe), 'UnityPlayer.dll'))
    $record = [Collections.Generic.Dictionary[string, object]]::new([StringComparer]::Ordinal)
    $initial = @{
        schemaVersion = 1; purpose = 'YLTesting.Process'; invocationId = [Guid]::NewGuid().ToString('N')
        observerPid = $PID; pid = $null; exe = $exe; log = $Log; timeoutMilliseconds = $TimeoutMilliseconds
        requestedUtc = [DateTime]::UtcNow.ToString('o'); startUtc = $null; endUtc = $null
        status = 'NotStarted'; observedExit = $false; exitCode = $null; timedOut = $false; cancelled = $false
        forcedCleanup = $false; observerError = $null; cleanupError = $null
        isolatedDesktop = [bool]$isolated
        jobAssigned = $false; activeProcesses = $null; streamsDrained = $false
    }
    foreach ($entry in $initial.GetEnumerator()) { $record.Add($entry.Key, $entry.Value) }
    if ($null -ne $KillWhen) { $record['killObservation'] = $null }
    if ($CleanupOwnedUnityHub) {
        $record['activeProcessesAtGrace'] = $null
        $record['ownedUnityHubCleanup'] = $null
    }
    $job = $null
    $stdout = $null
    $stderr = $null
    $tasks = [Collections.Generic.List[Threading.Tasks.Task]]::new()
    $started = $false
    $startAttempted = $false
    $identityWritten = $false
    $killFacts = $null
    $jsonOptions = [Text.Json.JsonSerializerOptions]::new()
    $jsonOptions.WriteIndented = $true
    try {
        Write-YLTestJson -Path ($Log + '.identity.json') -Value $record
        $identityWritten = $true
        $CancellationToken.ThrowIfCancellationRequested()
        $job = [YLTesting.ProcessJob]::new()
        $stdout = [IO.File]::Open($Log, 'CreateNew', 'Write', 'Read')
        $stderr = [IO.File]::Open($Log + '.stderr.log', 'CreateNew', 'Write', 'Read')
        $clock = [Diagnostics.Stopwatch]::StartNew()
        $startAttempted = $true
        if ($isolated) {
            $process = Start-YLDesktopProcess -Job $job -Launcher $streams -Desktop ('YLTest-' + $record['invocationId']) `
                -CancellationToken $CancellationToken -TimeoutMilliseconds $TimeoutMilliseconds `
                -Clock $clock -ErrorLog $stderr -Copies $tasks
            $started = $true
            $record['jobAssigned'] = $true
        } else {
            $started = $process.Start()
            if (-not $started) { throw 'Process.Start did not create a child.' }
        }
        $handle = $process.SafeHandle
        if ($handle.IsInvalid -or $handle.IsClosed) { throw 'The original child process handle is unavailable.' }
        $record['pid'] = $process.Id
        $record['startUtc'] = $process.StartTime.ToUniversalTime().ToString('o')
        $record['status'] = 'Running'
        if (-not $isolated) {
            $job.Assign($process)
            $record['jobAssigned'] = $true
            $tasks.Add($streams.StandardError.BaseStream.CopyToAsync($stderr))
        }
        $tasks.Add($streams.StandardOutput.BaseStream.CopyToAsync($stdout))
        Write-YLTestJson -Path ($Log + '.started.json') -Value $record
        # Windows 可能先返回退出码，进程句柄发出退出信号后才能读取可靠的退出时间。
        if ($null -ne $OnPoll) {
            $observer = $PSCmdlet
            $mayPublish = {
                -not $CancellationToken.IsCancellationRequested -and -not $observer.Stopping -and
                    $clock.ElapsedMilliseconds -lt $TimeoutMilliseconds
            }.GetNewClosure()
        }
        while (-not $process.WaitForExit(0)) {
            $CancellationToken.ThrowIfCancellationRequested()
            if ($null -ne $OnPoll -and (& $mayPublish)) {
                $null = & $OnPoll $mayPublish
                $CancellationToken.ThrowIfCancellationRequested()
            }
            if ($null -ne $KillWhen) {
                # The callback observes a fixture signal. Only this controller owns the original process handle.
                $observation = & $KillWhen $process.Id
                if ($null -ne $observation) {
                    if ($process.HasExited) { throw 'Child exited before its observed kill point could be exercised.' }
                    $killFacts = $observation
                    $document = [Text.Json.JsonDocument]::Parse((ConvertTo-Json -InputObject $observation -Depth 8 -Compress))
                    try { $record['killObservation'] = $document.RootElement.Clone() }
                    finally { $document.Dispose() }
                    # The killed process can take longer to exit under build load. Keep the original handle and the observation deadline.
                    $killDeadline = [Math]::Min([long]$TimeoutMilliseconds,
                        $clock.ElapsedMilliseconds + [Math]::Max(5000, $DescendantGraceMilliseconds))
                    $process.Kill()
                    while (-not $process.HasExited) {
                        $CancellationToken.ThrowIfCancellationRequested()
                        $killRemaining = $killDeadline - $clock.ElapsedMilliseconds
                        if ($killRemaining -le 0) { throw 'Observed test kill did not terminate the direct child.' }
                        $null = $process.WaitForExit([int][Math]::Min(100, $killRemaining))
                    }
                    $record['status'] = 'ObservationKill'
                    break
                }
            }
            $remaining = [long]$TimeoutMilliseconds - $clock.ElapsedMilliseconds
            if ($remaining -le 0) {
                $record['status'] = 'TimedOut'
                $record['timedOut'] = $true
                break
            }
            $null = $process.WaitForExit([int][Math]::Min(100, $remaining))
        }
        $CancellationToken.ThrowIfCancellationRequested()
        if ($record['status'] -ceq 'Running') {
            $record['exitCode'] = $process.ExitCode
            $record['observedExit'] = $true
            $duration = $process.ExitTime.ToUniversalTime() - $process.StartTime.ToUniversalTime()
            if ($duration -lt [TimeSpan]::Zero) { throw 'The process exit timestamp precedes startup.' }
            if ($duration.TotalMilliseconds -gt $TimeoutMilliseconds) {
                $record['status'] = 'TimedOut'
                $record['timedOut'] = $true
            } else { $record['status'] = if ($process.ExitCode -eq 0) { 'Exited' } else { 'NonZeroExit' } }
        }
    } catch [TimeoutException] {
        if ($started -or -not $isolated) {
            $record['status'] = 'ObserverError'
            $record['observerError'] = $_.Exception.Message
        } else {
            $record['status'] = 'TimedOut'
            $record['timedOut'] = $true
            $record['forcedCleanup'] = $true
        }
    } catch [OperationCanceledException] {
        $record['status'] = 'Cancelled'
        $record['cancelled'] = $true
    } catch [Management.Automation.PipelineStoppedException] {
        $record['status'] = 'Cancelled'
        $record['cancelled'] = $true
    } catch {
        $record['status'] = if ($startAttempted -and -not $started) { 'StartFailed' } else { 'ObserverError' }
        $record['observerError'] = $_.Exception.Message
    } finally {
        # Finalization uses .NET directly so a stopped PowerShell pipeline can still release its owned children.
        if ($record['status'] -ceq 'Running' -or $CancellationToken.IsCancellationRequested -or $PSCmdlet.Stopping) {
            $record['status'] = 'Cancelled'
            $record['cancelled'] = $true
        }
        if ($started) {
            try {
                $hubCleanupCompleted = $false
                if ($process.HasExited -and $record['jobAssigned'] -and $record['status'] -cin @('Exited', 'NonZeroExit', 'ObservationKill')) {
                    $grace = [Diagnostics.Stopwatch]::StartNew()
                    while ($job.ActiveProcesses -ne 0 -and $grace.ElapsedMilliseconds -lt $DescendantGraceMilliseconds) {
                        [Threading.Thread]::Sleep(25)
                    }
                    $remainingAtGrace = $job.ActiveProcesses
                    if ($CleanupOwnedUnityHub) { $record['activeProcessesAtGrace'] = $remainingAtGrace }
                    if ($remainingAtGrace -ne 0) {
                        $editorExitedNormally = $record['status'] -ceq 'Exited'
                        $record['status'] = 'DescendantsAlive'
                        if ($CleanupOwnedUnityHub -and $editorExitedNormally -and $remainingAtGrace -eq 1 -and
                            -not $CancellationToken.IsCancellationRequested) {
                            $hubCleanup = Stop-YLOwnedUnityHub -Job $job -Editor $process
                            $record['ownedUnityHubCleanup'] = $hubCleanup
                            if ($null -ne $hubCleanup -and $hubCleanup.terminationRequested) {
                                $record['forcedCleanup'] = $true
                                $hubCleanupCompleted = $hubCleanup.exited -and $hubCleanup.jobEmpty
                            }
                        }
                    }
                }
                if (-not $process.HasExited -or ($record['jobAssigned'] -and $job.ActiveProcesses -ne 0)) {
                    $hubCleanupCompleted = $false
                    $record['forcedCleanup'] = $true
                    if ($record['jobAssigned']) { $job.Terminate() }
                    else { $process.Kill($true) }
                    $null = $process.WaitForExit(5000)
                }
                if ($record['jobAssigned']) {
                    if ($hubCleanupCompleted -and $job.ActiveProcesses -ne 0) { $hubCleanupCompleted = $false }
                    $cleanup = [Diagnostics.Stopwatch]::StartNew()
                    while ($job.ActiveProcesses -ne 0 -and $cleanup.ElapsedMilliseconds -lt 5000) { [Threading.Thread]::Sleep(25) }
                    $record['activeProcesses'] = $job.ActiveProcesses
                    if ($record['activeProcesses'] -ne 0) { throw 'Job descendants are still alive after bounded cleanup.' }
                }
                if ($process.HasExited) {
                    $record['observedExit'] = $true
                    $record['exitCode'] = $process.ExitCode
                    if ($hubCleanupCompleted) { $record['status'] = 'ExitedWithOwnedHubCleanup' }
                } else { throw 'The direct child has no observed terminal state.' }
            } catch { $record['cleanupError'] = $_.Exception.Message }
        }
        if ($null -ne $job) {
            try { $job.Dispose() }
            catch { $record['cleanupError'] = [string]$record['cleanupError'] + $_.Exception.Message }
        }
        try {
            if ($tasks.Count -ne 0) {
                $record['streamsDrained'] = [Threading.Tasks.Task]::WaitAll($tasks.ToArray(), 5000)
                if (-not $record['streamsDrained']) { throw 'Output streams did not drain within the cleanup deadline.' }
            }
        } catch { $record['observerError'] = [string]$record['observerError'] + $_.Exception.Message }
        try {
            if ($null -ne $stdout) { $stdout.Dispose() }
            if ($null -ne $stderr) { $stderr.Dispose() }
            $process.Dispose()
            if ($streams -ne $process) { $streams.Dispose() }
        } catch { $record['cleanupError'] = [string]$record['cleanupError'] + $_.Exception.Message }
        if ($CancellationToken.IsCancellationRequested -or $PSCmdlet.Stopping) {
            $record['status'] = 'Cancelled'
            $record['cancelled'] = $true
        }
        $record['endUtc'] = [DateTime]::UtcNow.ToString('o')
        if ($identityWritten) {
            try {
                $terminal = $Log + '.exit.json'
                for ($cursor = $terminal; $cursor; $cursor = [IO.Path]::GetDirectoryName($cursor)) {
                    if ([IO.Path]::Exists($cursor) -and ([IO.File]::GetAttributes($cursor) -band [IO.FileAttributes]::ReparsePoint)) {
                        throw 'A linked terminal evidence path is refused.'
                    }
                }
                $bytes = [Text.UTF8Encoding]::new($false).GetBytes([Text.Json.JsonSerializer]::Serialize($record, $record.GetType(), $jsonOptions))
                $stream = [IO.File]::Open($terminal, 'CreateNew', 'Write', 'None')
                try { $stream.Write($bytes, 0, $bytes.Length); $stream.Flush($true) }
                finally { $stream.Dispose() }
            } catch {
                $record['status'] = 'ObserverError'
                $record['observerError'] = [string]$record['observerError'] + ' Terminal persistence failed: ' + $_.Exception.Message
            }
        }
    }
    $facts = @{}
    foreach ($entry in $record.GetEnumerator()) { $facts[$entry.Key] = $entry.Value }
    if ($null -ne $KillWhen) { $facts['killObservation'] = $killFacts }
    return [pscustomobject]$facts
}

function Read-YLTestProcessResult {
    param([Parameter(Mandatory)][string] $Log)
    $Log = Get-YLTestPath $Log
    $identity = Get-YLTestPath ($Log + '.identity.json')
    $terminal = Get-YLTestPath ($Log + '.exit.json')
    if (-not [IO.File]::Exists($identity) -or -not [IO.File]::Exists($terminal)) {
        return [pscustomobject]@{ status = 'ObserverLost'; observedExit = $false; exitCode = $null; log = $Log }
    }
    $before = [IO.File]::ReadAllText($identity) | ConvertFrom-Json -AsHashtable -DateKind String
    $after = [IO.File]::ReadAllText($terminal) | ConvertFrom-Json -AsHashtable -DateKind String
    if ($before['purpose'] -cne 'YLTesting.Process' -or $after['purpose'] -cne 'YLTesting.Process' -or
        $after['schemaVersion'] -ne 1 -or $before['invocationId'] -cne $after['invocationId'] -or
        $after['log'] -ine $Log -or $after['status'] -cnotin @('Exited', 'ExitedWithOwnedHubCleanup', 'NonZeroExit', 'TimedOut', 'Cancelled', 'StartFailed', 'ObserverError', 'DescendantsAlive', 'ObservationKill')) {
        throw 'Process evidence identity or terminal state is invalid.'
    }
    return [pscustomobject]$after
}
