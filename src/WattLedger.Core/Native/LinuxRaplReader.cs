using System.Globalization;
using WattLedger.Core.Models;

namespace WattLedger.Core.Native;

/// <summary>
/// Reads Linux powercap RAPL energy counters when readable without root privileges.
/// Primes baseline counters on the first read and computes average watts from energy
/// deltas on subsequent reads, handling counter wrap-around via max_energy_range_uj.
/// </summary>
public sealed class LinuxRaplReader
{
    private const string RaplPrefix = "intel-rapl:";

    private readonly string _powercapRoot;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _gate = new();
    private readonly Dictionary<string, ulong> _previousCounters = new(StringComparer.Ordinal);
    private DateTimeOffset? _previousTimestamp;

    public LinuxRaplReader(
        string powercapRoot = "/sys/class/powercap",
        Func<DateTimeOffset>? clock = null)
    {
        _powercapRoot = string.IsNullOrWhiteSpace(powercapRoot) ? "/sys/class/powercap" : powercapRoot;
        _clock = clock ?? (static () => DateTimeOffset.Now);
    }

    public RaplSnapshot Read()
    {
        lock (_gate)
        {
            var readings = ReadDomainCounters();
            if (readings.Count == 0)
            {
                return RaplSnapshot.Unavailable;
            }

            var now = _clock();
            if (_previousTimestamp is null)
            {
                StoreBaseline(now, readings);
                return RaplSnapshot.Unavailable;
            }

            var dt = (now - _previousTimestamp.Value).TotalSeconds;
            if (dt <= 0)
            {
                if (dt < 0)
                {
                    StoreBaseline(now, readings);
                }

                return RaplSnapshot.Unavailable;
            }

            double package = 0;
            double cpu = 0;
            double gpu = 0;
            double dram = 0;
            var components = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

            foreach (var reading in readings)
            {
                if (!_previousCounters.TryGetValue(reading.DomainId, out var previousUj))
                {
                    continue;
                }

                var deltaUj = ComputeDeltaMicrojoules(previousUj, reading.EnergyUj, reading.MaxEnergyRangeUj);
                if (deltaUj is not > 0)
                {
                    continue;
                }

                var watts = deltaUj.Value / 1_000_000.0 / dt;
                if (!double.IsFinite(watts) || watts <= 0)
                {
                    continue;
                }

                var componentKey = components.ContainsKey(reading.Name)
                    ? $"{reading.Name} ({reading.DomainId})"
                    : reading.Name;
                components[componentKey] = watts;

                var normalized = reading.Name.Trim().ToLowerInvariant();
                if (normalized.StartsWith("package", StringComparison.Ordinal))
                {
                    package += watts;
                }
                else if (normalized.StartsWith("core", StringComparison.Ordinal) ||
                         string.Equals(normalized, "pp0", StringComparison.Ordinal))
                {
                    cpu += watts;
                }
                else if (normalized.StartsWith("uncore", StringComparison.Ordinal) ||
                         normalized.Contains("gpu", StringComparison.Ordinal) ||
                         normalized.Contains("gfx", StringComparison.Ordinal) ||
                         string.Equals(normalized, "pp1", StringComparison.Ordinal))
                {
                    gpu += watts;
                }
                else if (normalized.StartsWith("dram", StringComparison.Ordinal))
                {
                    dram += watts;
                }
            }

            StoreBaseline(now, readings);

            if (components.Count == 0)
            {
                return RaplSnapshot.Unavailable;
            }

            if (package <= 0)
            {
                package = cpu + gpu + dram;
            }

            var uncore = Math.Max(0.0, package - cpu - gpu - dram);

            return new RaplSnapshot
            {
                Available = true,
                PackageWatts = package > 0 ? package : null,
                CpuWatts = cpu > 0 ? cpu : null,
                GpuWatts = gpu > 0 ? gpu : null,
                DramWatts = dram > 0 ? dram : null,
                UncoreWatts = uncore > 0 ? uncore : null,
                Components = components
            };
        }
    }

    public IReadOnlyDictionary<string, double> ReadRawMilliwatts()
    {
        var snapshot = Read();
        if (!snapshot.Available || snapshot.Components.Count == 0)
        {
            return new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        }

        return snapshot.Components.ToDictionary(
            entry => entry.Key,
            entry => entry.Value * 1000.0,
            StringComparer.OrdinalIgnoreCase);
    }

    private void StoreBaseline(DateTimeOffset timestamp, IReadOnlyList<DomainReading> readings)
    {
        _previousTimestamp = timestamp;
        _previousCounters.Clear();
        foreach (var reading in readings)
        {
            _previousCounters[reading.DomainId] = reading.EnergyUj;
        }
    }

    private List<DomainReading> ReadDomainCounters()
    {
        var results = new List<DomainReading>();
        var domains = DiscoverDomains();
        foreach (var (domainId, directory) in domains.OrderBy(d => d.Key, StringComparer.Ordinal))
        {
            var energyUj = ReadUInt64(directory, "energy_uj");
            if (energyUj is null)
            {
                continue;
            }

            var name = ReadText(directory, "name") ?? domainId;
            var maxRangeUj = ReadUInt64(directory, "max_energy_range_uj");
            results.Add(new DomainReading(domainId, name, energyUj.Value, maxRangeUj));
        }

        return results;
    }

    private Dictionary<string, string> DiscoverDomains()
    {
        var domains = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!Directory.Exists(_powercapRoot))
        {
            return domains;
        }

        try
        {
            foreach (var entry in Directory.EnumerateDirectories(_powercapRoot))
            {
                var name = Path.GetFileName(entry);
                if (name.StartsWith(RaplPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    domains.TryAdd(name, entry);
                    CollectSubdomains(entry, domains);
                }
                else if (string.Equals(name, "intel-rapl", StringComparison.OrdinalIgnoreCase))
                {
                    CollectSubdomains(entry, domains, recurseChildren: true);
                }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        return domains;
    }

    private static void CollectSubdomains(
        string parentDirectory,
        Dictionary<string, string> domains,
        bool recurseChildren = false)
    {
        try
        {
            foreach (var child in Directory.EnumerateDirectories(parentDirectory))
            {
                var childName = Path.GetFileName(child);
                if (!childName.StartsWith(RaplPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                domains.TryAdd(childName, child);
                if (recurseChildren)
                {
                    CollectSubdomains(child, domains, recurseChildren: false);
                }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static double? ComputeDeltaMicrojoules(ulong previousUj, ulong currentUj, ulong? maxRangeUj)
    {
        if (currentUj >= previousUj)
        {
            return currentUj - previousUj;
        }

        if (maxRangeUj is > 0 && previousUj <= maxRangeUj.Value)
        {
            return (double)(maxRangeUj.Value - previousUj) + currentUj;
        }

        return null;
    }

    private static ulong? ReadUInt64(string directory, string fileName)
    {
        var text = ReadText(directory, fileName);
        return ulong.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

    private static string? ReadText(string directory, string fileName)
    {
        try
        {
            var value = File.ReadAllText(Path.Combine(directory, fileName)).Trim();
            return value.Length == 0 ? null : value;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (IOException) { return null; }
    }

    private sealed record DomainReading(
        string DomainId,
        string Name,
        ulong EnergyUj,
        ulong? MaxEnergyRangeUj);
}
