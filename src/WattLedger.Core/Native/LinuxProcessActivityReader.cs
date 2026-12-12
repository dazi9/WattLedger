using System.Globalization;
using System.Runtime.InteropServices;
using WattLedger.Core.Models;

namespace WattLedger.Core.Native;

/// <summary>
/// Reads Linux per-process CPU and optional I/O counters from procfs without requiring
/// elevated privileges or reading command-line arguments.
/// </summary>
public sealed class LinuxProcessActivityReader
{
    private const int ScClkTck = 2;
    private static readonly char[] WhitespaceSeparators = [' ', '\t', '\r', '\n'];

    private readonly string _procRoot;
    private readonly double _ticksPerSecond;
    private readonly Func<DateTimeOffset> _clock;

    public LinuxProcessActivityReader(
        string procRoot = "/proc",
        double? ticksPerSecond = null,
        Func<DateTimeOffset>? clock = null)
    {
        _procRoot = string.IsNullOrWhiteSpace(procRoot) ? "/proc" : procRoot;
        var resolvedTicks = ticksPerSecond ?? ResolveClockTicksPerSecond();
        _ticksPerSecond = double.IsFinite(resolvedTicks) && resolvedTicks > 0 ? resolvedTicks : 100.0;
        _clock = clock ?? (static () => DateTimeOffset.Now);
    }

    public SystemProcessActivitySnapshot Read()
    {
        var timestamp = _clock();
        if (!TryReadSystemCpu(out var activeSeconds, out var totalSeconds))
        {
            return new SystemProcessActivitySnapshot
            {
                Timestamp = timestamp,
                IsAvailable = false
            };
        }

        var processes = new List<ProcessActivitySample>();
        try
        {
            foreach (var directory in Directory.EnumerateDirectories(_procRoot))
            {
                var dirName = Path.GetFileName(directory);
                if (!IsAllAsciiDigits(dirName) ||
                    !int.TryParse(dirName, NumberStyles.None, CultureInfo.InvariantCulture, out var pid) ||
                    pid <= 0)
                {
                    continue;
                }

                if (TryReadProcess(directory, pid, out var sample))
                {
                    processes.Add(sample);
                }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        return new SystemProcessActivitySnapshot
        {
            Timestamp = timestamp,
            SystemActiveCpuSeconds = activeSeconds,
            SystemTotalCpuSeconds = totalSeconds,
            IsAvailable = true,
            Processes = processes
        };
    }

    private bool TryReadSystemCpu(out double activeSeconds, out double totalSeconds)
    {
        activeSeconds = 0;
        totalSeconds = 0;

        try
        {
            var statPath = Path.Combine(_procRoot, "stat");
            foreach (var line in File.ReadLines(statPath))
            {
                if (!line.StartsWith("cpu ", StringComparison.Ordinal) &&
                    !line.StartsWith("cpu\t", StringComparison.Ordinal))
                {
                    continue;
                }

                var tokens = line.Split(WhitespaceSeparators, StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length < 5 || !string.Equals(tokens[0], "cpu", StringComparison.Ordinal))
                {
                    return false;
                }

                if (!TryParseUInt64(tokens[1], out var user) ||
                    !TryParseUInt64(tokens[2], out var nice) ||
                    !TryParseUInt64(tokens[3], out var system) ||
                    !TryParseUInt64(tokens[4], out var idle))
                {
                    return false;
                }

                ulong iowait = 0;
                ulong irq = 0;
                ulong softirq = 0;
                ulong steal = 0;

                if (tokens.Length > 5 && !TryParseUInt64(tokens[5], out iowait)) return false;
                if (tokens.Length > 6 && !TryParseUInt64(tokens[6], out irq)) return false;
                if (tokens.Length > 7 && !TryParseUInt64(tokens[7], out softirq)) return false;
                if (tokens.Length > 8 && !TryParseUInt64(tokens[8], out steal)) return false;

                var activeTicks = (double)user + nice + system + irq + softirq + steal;
                var totalTicks = activeTicks + idle + iowait;
                activeSeconds = activeTicks / _ticksPerSecond;
                totalSeconds = totalTicks / _ticksPerSecond;
                return true;
            }
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (UnauthorizedAccessException) { }
        catch (IOException) { }

        return false;
    }

    private bool TryReadProcess(string pidDirectory, int pid, out ProcessActivitySample sample)
    {
        sample = default!;

        try
        {
            var statText = File.ReadAllText(Path.Combine(pidDirectory, "stat"));
            var openParen = statText.IndexOf('(');
            var closeParen = statText.LastIndexOf(')');
            if (openParen < 0 || closeParen <= openParen)
            {
                return false;
            }

            var rawName = statText.Substring(openParen + 1, closeParen - openParen - 1);
            var processName = NormalizeProcessName(rawName);
            if (string.IsNullOrEmpty(processName))
            {
                processName = ReadCommFallback(pidDirectory);
            }

            if (string.IsNullOrEmpty(processName))
            {
                return false;
            }

            var remainder = statText.Substring(closeParen + 1);
            var fields = remainder.Split(WhitespaceSeparators, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length <= 19)
            {
                return false;
            }

            if (!TryParseUInt64(fields[11], out var utime) ||
                !TryParseUInt64(fields[12], out var stime) ||
                !long.TryParse(fields[19], NumberStyles.Integer, CultureInfo.InvariantCulture, out var startTimeTicks) ||
                startTimeTicks < 0)
            {
                return false;
            }

            var cpuSeconds = ((double)utime + stime) / _ticksPerSecond;
            var (ioReadBytes, ioWriteBytes) = TryReadIo(pidDirectory);

            sample = new ProcessActivitySample
            {
                ProcessId = pid,
                StartTimeTicks = startTimeTicks,
                ProcessName = processName,
                CpuSeconds = cpuSeconds,
                IoReadBytes = ioReadBytes,
                IoWriteBytes = ioWriteBytes
            };
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (IOException) { return false; }
    }

    private static string ReadCommFallback(string pidDirectory)
    {
        try
        {
            var comm = File.ReadAllText(Path.Combine(pidDirectory, "comm"));
            return NormalizeProcessName(comm);
        }
        catch (FileNotFoundException) { return string.Empty; }
        catch (DirectoryNotFoundException) { return string.Empty; }
        catch (UnauthorizedAccessException) { return string.Empty; }
        catch (IOException) { return string.Empty; }
    }

    private static (long? ReadBytes, long? WriteBytes) TryReadIo(string pidDirectory)
    {
        long? readBytes = null;
        long? writeBytes = null;

        try
        {
            var ioPath = Path.Combine(pidDirectory, "io");
            foreach (var line in File.ReadLines(ioPath))
            {
                if (line.StartsWith("read_bytes:", StringComparison.Ordinal))
                {
                    if (long.TryParse(
                            line.AsSpan("read_bytes:".Length).Trim(),
                            NumberStyles.Integer,
                            CultureInfo.InvariantCulture,
                            out var value) && value >= 0)
                    {
                        readBytes = value;
                    }
                }
                else if (line.StartsWith("write_bytes:", StringComparison.Ordinal))
                {
                    if (long.TryParse(
                            line.AsSpan("write_bytes:".Length).Trim(),
                            NumberStyles.Integer,
                            CultureInfo.InvariantCulture,
                            out var value) && value >= 0)
                    {
                        writeBytes = value;
                    }
                }
            }
        }
        catch (UnauthorizedAccessException) { }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (IOException) { }

        return (readBytes, writeBytes);
    }

    private static string NormalizeProcessName(string rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return string.Empty;
        }

        return rawName.Replace('\r', ' ').Replace('\n', ' ').Replace('\0', ' ').Trim();
    }

    private static bool IsAllAsciiDigits(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        foreach (var ch in value)
        {
            if (ch is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryParseUInt64(string text, out ulong value) =>
        ulong.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    private static double ResolveClockTicksPerSecond()
    {
        if (!OperatingSystem.IsLinux())
        {
            return 100.0;
        }

        try
        {
            var ticks = (long)Sysconf(ScClkTck);
            return ticks > 0 ? ticks : 100.0;
        }
        catch
        {
            return 100.0;
        }
    }

    [DllImport("libc", EntryPoint = "sysconf")]
    private static extern nint Sysconf(int name);
}
