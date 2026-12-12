using System.ComponentModel;
using System.Diagnostics;
using WattLedger.Core.Models;

namespace WattLedger.Core.Native;

/// <summary>
/// Reads Windows system CPU time via GetSystemTimes and accessible per-process CPU
/// counters without requiring elevated privileges.
/// </summary>
public sealed class WindowsProcessActivityReader
{
    private const double FileTimeTicksPerSecond = 10_000_000.0;

    private readonly Func<DateTimeOffset> _clock;

    public WindowsProcessActivityReader(Func<DateTimeOffset>? clock = null)
    {
        _clock = clock ?? (static () => DateTimeOffset.Now);
    }

    public SystemProcessActivitySnapshot Read()
    {
        var timestamp = _clock();
        if (!OperatingSystem.IsWindows())
        {
            return new SystemProcessActivitySnapshot
            {
                Timestamp = timestamp,
                IsAvailable = false
            };
        }

        if (!NativeMethods.GetSystemTimes(out var idleTime, out var kernelTime, out var userTime))
        {
            return new SystemProcessActivitySnapshot
            {
                Timestamp = timestamp,
                IsAvailable = false
            };
        }

        var idle = idleTime.ToUInt64();
        var kernel = kernelTime.ToUInt64();
        var user = userTime.ToUInt64();
        var activeTicks = kernel >= idle ? (kernel - idle) + user : user;
        var totalTicks = kernel + user;
        var activeSeconds = activeTicks / FileTimeTicksPerSecond;
        var totalSeconds = totalTicks / FileTimeTicksPerSecond;

        Process[] allProcesses;
        try
        {
            allProcesses = Process.GetProcesses();
        }
        catch
        {
            return new SystemProcessActivitySnapshot
            {
                Timestamp = timestamp,
                IsAvailable = false
            };
        }

        var samples = new List<ProcessActivitySample>(allProcesses.Length);
        try
        {
            foreach (var process in allProcesses)
            {
                try
                {
                    var pid = process.Id;
                    if (pid is 0 or 4)
                    {
                        continue;
                    }

                    var name = process.ProcessName?.Trim();
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        continue;
                    }

                    var cpuSeconds = process.TotalProcessorTime.TotalSeconds;
                    if (cpuSeconds < 0 || !double.IsFinite(cpuSeconds))
                    {
                        continue;
                    }

                    var startTimeTicks = process.StartTime.ToUniversalTime().Ticks;
                    samples.Add(new ProcessActivitySample
                    {
                        ProcessId = pid,
                        StartTimeTicks = startTimeTicks,
                        ProcessName = name,
                        CpuSeconds = cpuSeconds
                    });
                }
                catch (Win32Exception) { }
                catch (InvalidOperationException) { }
                catch (NotSupportedException) { }
            }
        }
        finally
        {
            foreach (var process in allProcesses)
            {
                process.Dispose();
            }
        }

        return new SystemProcessActivitySnapshot
        {
            Timestamp = timestamp,
            SystemActiveCpuSeconds = activeSeconds,
            SystemTotalCpuSeconds = totalSeconds,
            IsAvailable = true,
            Processes = samples
        };
    }
}
