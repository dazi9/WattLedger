namespace WattLedger.Core.Models;

public sealed record ProcessActivitySample
{
    public int ProcessId { get; init; }
    public long StartTimeTicks { get; init; }
    public string ProcessName { get; init; } = string.Empty;
    public double CpuSeconds { get; init; }
    public long? IoReadBytes { get; init; }
    public long? IoWriteBytes { get; init; }
}

public sealed record SystemProcessActivitySnapshot
{
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.Now;
    public double SystemActiveCpuSeconds { get; init; }
    public double SystemTotalCpuSeconds { get; init; }
    public bool IsAvailable { get; init; }
    public IReadOnlyList<ProcessActivitySample> Processes { get; init; } = Array.Empty<ProcessActivitySample>();

    public static SystemProcessActivitySnapshot Unavailable => new() { IsAvailable = false };
}
