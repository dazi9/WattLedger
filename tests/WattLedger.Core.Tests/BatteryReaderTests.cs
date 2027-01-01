using WattLedger.Core.Native;

namespace WattLedger.Core.Tests;

public sealed class BatteryReaderTests
{
    [Fact]
    public void Total_capacity_requires_every_enumerated_pack_to_report_a_value()
    {
        Assert.Null(BatteryReader.TotalCapacity([], 0));
        Assert.Null(BatteryReader.TotalCapacity([20_000, null], 2));
        Assert.Null(BatteryReader.TotalCapacity([20_000], 2));
        Assert.Null(BatteryReader.TotalCapacity([20_000, -1], 2));
    }

    [Fact]
    public void Total_capacity_treats_zero_remaining_energy_as_a_real_reading()
    {
        Assert.Equal(0L, BatteryReader.TotalCapacity([0], 1));
        Assert.Equal(20_000L, BatteryReader.TotalCapacity([0, 20_000], 2));
        Assert.Equal(40_000L, BatteryReader.TotalCapacity([20_000, 20_000], 2));
    }
}
