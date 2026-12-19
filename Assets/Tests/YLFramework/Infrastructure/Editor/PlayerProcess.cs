using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.ExceptionServices;

namespace YLFramework.Testing.Editor
{
    /// <summary>运行一次独立 Player，先保留原始回执，再由调用方验证各模块的协议。</summary>
    public static class PlayerProcess
    {
        public static (int ProcessId, string ReportPath, int ExitCode) Run(ProcessStartInfo start, string output,
            string resultOption, string evidencePrefix, int round, bool graphics = false, string logPrefix = null,
            int timeoutMilliseconds = 90000, bool windowed = false)
        {
            if (timeoutMilliseconds <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(timeoutMilliseconds));
            }

            RequireUnlinkedPath(start.WorkingDirectory);
            RequireUnlinkedPath(output);
            string report = NewPath(start.WorkingDirectory, "result", round, ".json");
            string log = NewPath(start.WorkingDirectory, "player", round, ".log");
            string archivedReport = NewPath(output, evidencePrefix, round, ".json");
            string archivedLog = NewPath(output, logPrefix ?? evidencePrefix, round, ".log");
            start.UseShellExecute = false;
            start.CreateNoWindow = true;
            if (windowed && !graphics)
            {
                throw new ArgumentException("A windowed Player requires graphics.", nameof(graphics));
            }
            string mode = windowed ? "-screen-fullscreen 0 -screen-width 1280 -screen-height 720" :
                graphics ? "-batchmode" : "-batchmode -nographics";
            start.Arguments = $"{start.Arguments} {mode} {resultOption} \"{report}\" -logFile \"{log}\"".TrimStart();

            var failures = new List<Exception>();
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Player did not start.");
            try
            {
                if (!process.WaitForExit(timeoutMilliseconds))
                {
                    try
                    {
                        process.Kill();
                    }
                    catch (InvalidOperationException) when (process.HasExited)
                    {
                        // 截止后进程先于 Kill 退出，仍按超时处理。
                    }
                    if (!process.WaitForExit(10000))
                    {
                        throw new TimeoutException("Player timed out and did not terminate after cleanup.");
                    }
                    throw new TimeoutException("Player timed out. A forced exit is not a pass.");
                }
                if (process.ExitCode != 0)
                {
                    failures.Add(new InvalidOperationException($"Player returned exit code {process.ExitCode}. See {archivedLog}."));
                }
                else if (!File.Exists(report))
                {
                    failures.Add(new FileNotFoundException("Player did not write its report.", report));
                }
            }
            catch (Exception error)
            {
                failures.Add(error);
            }

            // 两份证据独立归档。退出异常排在首位，单个异常保留原类型和调用栈。
            Archive(report, archivedReport, failures);
            Archive(log, archivedLog, failures);
            if (failures.Count > 1)
            {
                throw new AggregateException("Player execution or evidence archiving failed.", failures);
            }
            if (failures.Count == 1)
            {
                ExceptionDispatchInfo.Capture(failures[0]).Throw();
            }
            if (!File.Exists(archivedReport))
            {
                throw new FileNotFoundException("Player report was not archived.", archivedReport);
            }
            return (process.Id, archivedReport, process.ExitCode);
        }

        internal static void RequireUnlinkedPath(string path)
        {
            for (string current = Path.GetFullPath(path); current != null; current = Path.GetDirectoryName(current))
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new IOException("Linked testing paths are refused: " + current);
                }
            }
        }

        private static string NewPath(string directory, string prefix, int round, string extension)
        {
            if (string.IsNullOrEmpty(prefix) || Path.GetFileName(prefix) != prefix)
            {
                throw new ArgumentException("Expected an artifact name without a directory.", nameof(prefix));
            }
            string path = Path.Combine(directory, $"{prefix}-{round}{extension}");
            if (File.Exists(path) || Directory.Exists(path))
            {
                throw new IOException("Player evidence already exists: " + path);
            }
            return path;
        }

        private static void Archive(string source, string destination, List<Exception> failures)
        {
            try
            {
                if (File.Exists(source))
                {
                    RequireUnlinkedPath(source);
                    RequireUnlinkedPath(Path.GetDirectoryName(destination));
                    File.Copy(source, destination, false);
                }
            }
            catch (Exception error)
            {
                failures.Add(error);
            }
        }

        /// <summary>计时只用于诊断，调用方单独标记缺失的记录。</summary>
        public static bool TryAppendTiming(string root, Func<string> serialize)
        {
            try
            {
                string path = Path.Combine(root, "player-timings.jsonl");
                RequireUnlinkedPath(root);
                if (File.Exists(path))
                {
                    RequireUnlinkedPath(path);
                }
                File.AppendAllText(path, serialize() + Environment.NewLine);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
