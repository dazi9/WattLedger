using WattLedger.Core.Models;
using WattLedger.Desktop;

namespace WattLedger.App.Tests;

public sealed class AppEnergyFormatterTests
{
    private static string Identity(string text) => text;

    [Fact]
    public void BuildRows_formats_rapl_cpu_apps_and_unattributed_row()
    {
        var report = new AppEnergyReport
        {
            Basis = AppEnergyBasis.RaplCpu,
            TotalEstimatedWh = 10.0,
            AttributedWh = 6.0,
            UnattributedWh = 4.0,
            UnattributedCpuSeconds = 12.4,
            TotalCpuSeconds = 4604.4,
            DurationSeconds = 3600,
            BatteryOnly = true,
            Apps =
            [
                new AppEnergySummary
                {
                    AppName = "firefox",
                    EstimatedWh = 4.5,
                    AverageWatts = 4.5,
                    SharePercent = 45.0,
                    CpuSeconds = 4320,
                    CpuSharePercent = 93.8,
                    SampleCount = 120,
                    Basis = AppEnergyBasis.RaplCpu
                },
                new AppEnergySummary
                {
                    AppName = "code",
                    EstimatedWh = 1.5,
                    AverageWatts = 1.5,
                    SharePercent = 15.0,
                    CpuSeconds = 272,
                    CpuSharePercent = 5.9,
                    SampleCount = 80,
                    Basis = AppEnergyBasis.RaplCpu
                }
            ]
        };

        var rows = AppEnergyFormatter.BuildRows(report, translate: Identity);

        Assert.Equal(3, rows.Count);
        Assert.Equal(new AppEnergyRowView("firefox", "4.50 Wh", "45.0%", "1h 12m", "4.50 W", false), rows[0]);
        Assert.Equal(new AppEnergyRowView("code", "1.50 Wh", "15.0%", "4m 32s", "1.50 W", false), rows[1]);
        Assert.Equal(new AppEnergyRowView("Unattributed / platform", "4.00 Wh", "40.0%", "12.4s", "4.00 W", true), rows[2]);
    }

    [Fact]
    public void BuildRows_never_shows_fake_wh_for_cpu_activity_only_basis()
    {
        var report = new AppEnergyReport
        {
            Basis = AppEnergyBasis.CpuActivityOnly,
            TotalEstimatedWh = 0,
            AttributedWh = 0,
            UnattributedWh = 0,
            UnattributedCpuSeconds = 0.4,
            TotalCpuSeconds = 100.4,
            DurationSeconds = 600,
            BatteryOnly = false,
            IncludesAcActivityFallback = true,
            Apps =
            [
                new AppEnergySummary
                {
                    AppName = "chrome",
                    EstimatedWh = 0,
                    AverageWatts = 0,
                    SharePercent = 0,
                    CpuSeconds = 100.0,
                    CpuSharePercent = 99.6,
                    SampleCount = 20,
                    Basis = AppEnergyBasis.CpuActivityOnly
                }
            ]
        };

        var rows = AppEnergyFormatter.BuildRows(report, translate: Identity);

        Assert.Equal(2, rows.Count);
        Assert.Equal(new AppEnergyRowView("chrome", "—", "99.6% CPU", "1m 40s", "—", false), rows[0]);
        Assert.Equal(new AppEnergyRowView("Unattributed / platform", "—", "0.4% CPU", "<1s", "—", true), rows[1]);
    }

    [Fact]
    public void BuildRows_caps_apps_at_maxApps_and_handles_zero_duration()
    {
        var apps = Enumerable.Range(1, 5).Select(index => new AppEnergySummary
        {
            AppName = $"app-{index}",
            EstimatedWh = 1.0,
            AverageWatts = 2.0,
            SharePercent = 16.0,
            CpuSeconds = index * 10.0,
            CpuSharePercent = 20.0,
            SampleCount = 5,
            Basis = AppEnergyBasis.BatteryCpuShare
        }).ToArray();

        var report = new AppEnergyReport
        {
            Basis = AppEnergyBasis.BatteryCpuShare,
            TotalEstimatedWh = 6.0,
            AttributedWh = 5.0,
            UnattributedWh = 1.0,
            UnattributedCpuSeconds = 0,
            TotalCpuSeconds = 150,
            DurationSeconds = 0,
            BatteryOnly = true,
            Apps = apps
        };

        var rows = AppEnergyFormatter.BuildRows(report, maxApps: 2, translate: Identity);

        Assert.Equal(3, rows.Count);
        Assert.Equal("app-1", rows[0].AppName);
        Assert.Equal("app-2", rows[1].AppName);
        Assert.True(rows[2].IsUnattributed);
        Assert.Equal("—", rows[2].CpuTimeText);
        Assert.All(rows, row => Assert.Equal("—", row.AverageWattsText));
    }

    [Fact]
    public void BuildRows_returns_empty_for_empty_report()
    {
        Assert.Empty(AppEnergyFormatter.BuildRows(AppEnergyReport.Empty, translate: Identity));
    }

    [Theory]
    [InlineData(0, "—")]
    [InlineData(-5, "—")]
    [InlineData(double.NaN, "—")]
    [InlineData(double.PositiveInfinity, "—")]
    [InlineData(0.25, "<1s")]
    [InlineData(1.0, "1.0s")]
    [InlineData(12.4, "12.4s")]
    [InlineData(59.96, "1m 0s")]
    [InlineData(272, "4m 32s")]
    [InlineData(4320, "1h 12m")]
    public void FormatCpuDuration_formats_compact_durations(double seconds, string expected)
    {
        Assert.Equal(expected, AppEnergyFormatter.FormatCpuDuration(seconds));
    }

    [Fact]
    public void FormatBasisCaption_handles_all_bases_and_ac_fallback()
    {
        var raplBattery = new AppEnergyReport
        {
            Basis = AppEnergyBasis.RaplCpu,
            TotalEstimatedWh = 2.0,
            UnattributedWh = 0.5,
            BatteryOnly = true,
            IncludesAcActivityFallback = false
        };
        var raplAcFallback = raplBattery with { BatteryOnly = false, IncludesAcActivityFallback = true };
        var batteryShare = new AppEnergyReport
        {
            Basis = AppEnergyBasis.BatteryCpuShare,
            TotalEstimatedWh = 3.0,
            UnattributedWh = 0.3,
            BatteryOnly = true
        };
        var cpuOnly = new AppEnergyReport
        {
            Basis = AppEnergyBasis.CpuActivityOnly,
            UnattributedCpuSeconds = 10.0,
            TotalCpuSeconds = 10.0,
            BatteryOnly = false,
            IncludesAcActivityFallback = true
        };
        var mixed = new AppEnergyReport
        {
            Basis = AppEnergyBasis.Mixed,
            TotalEstimatedWh = 4.0,
            UnattributedWh = 1.0
        };

        var raplCaption = AppEnergyFormatter.FormatBasisCaption(raplBattery, Identity);
        Assert.Contains("RAPL PP0", raplCaption);
        Assert.DoesNotContain("AC CPU package estimates", raplCaption);

        var raplAcCaption = AppEnergyFormatter.FormatBasisCaption(raplAcFallback, Identity);
        Assert.Contains("RAPL PP0", raplAcCaption);
        Assert.Contains("No battery discharge today yet; showing AC CPU package estimates.", raplAcCaption);

        Assert.Contains("RAPL unavailable", AppEnergyFormatter.FormatBasisCaption(batteryShare, Identity));
        Assert.Contains("watt-hours unavailable", AppEnergyFormatter.FormatBasisCaption(cpuOnly, Identity));
        Assert.Contains("mixed RAPL CPU and battery CPU-share", AppEnergyFormatter.FormatBasisCaption(mixed, Identity));
        Assert.Contains("No per-app activity recorded today yet.", AppEnergyFormatter.FormatBasisCaption(AppEnergyReport.Empty, Identity));
        Assert.Contains("No per-app activity recorded today yet.", AppEnergyFormatter.FormatBasisCaption(new AppEnergyReport { Basis = AppEnergyBasis.None }, Identity));
    }

    [Fact]
    public void FormatCountBadge_reflects_counts_basis_and_empty_state()
    {
        Assert.Equal("No app data yet", AppEnergyFormatter.FormatCountBadge(AppEnergyReport.Empty, Identity));

        var singleEstimated = new AppEnergyReport
        {
            Basis = AppEnergyBasis.RaplCpu,
            TotalEstimatedWh = 1.2,
            Apps = [new AppEnergySummary { AppName = "firefox", EstimatedWh = 1.0, CpuSeconds = 30, Basis = AppEnergyBasis.RaplCpu }]
        };
        Assert.Equal("1 app · estimated", AppEnergyFormatter.FormatCountBadge(singleEstimated, Identity));

        var multiEstimated = singleEstimated with
        {
            Apps =
            [
                new AppEnergySummary { AppName = "firefox", EstimatedWh = 0.7, CpuSeconds = 20, Basis = AppEnergyBasis.RaplCpu },
                new AppEnergySummary { AppName = "code", EstimatedWh = 0.3, CpuSeconds = 10, Basis = AppEnergyBasis.RaplCpu }
            ]
        };
        Assert.Equal("2 apps · estimated", AppEnergyFormatter.FormatCountBadge(multiEstimated, Identity));

        var cpuOnly = new AppEnergyReport
        {
            Basis = AppEnergyBasis.CpuActivityOnly,
            TotalEstimatedWh = 0,
            TotalCpuSeconds = 50,
            Apps =
            [
                new AppEnergySummary { AppName = "firefox", CpuSeconds = 30, CpuSharePercent = 60, Basis = AppEnergyBasis.CpuActivityOnly },
                new AppEnergySummary { AppName = "code", CpuSeconds = 20, CpuSharePercent = 40, Basis = AppEnergyBasis.CpuActivityOnly }
            ]
        };
        Assert.Equal("2 apps · CPU activity", AppEnergyFormatter.FormatCountBadge(cpuOnly, Identity));

        var platformOnly = new AppEnergyReport
        {
            Basis = AppEnergyBasis.RaplCpu,
            TotalEstimatedWh = 1.5,
            UnattributedWh = 1.5
        };
        Assert.Equal("Platform only · estimated", AppEnergyFormatter.FormatCountBadge(platformOnly, Identity));
    }

    [Fact]
    public void Formatter_translates_to_simplified_chinese_via_AppText()
    {
        var directory = Directory.CreateTempSubdirectory("wattledger-app-energy-lang-");
        var preference = new LanguagePreference(Path.Combine(directory.FullName, "preferences.json"));
        var original = AppText.CurrentLanguage;
        try
        {
            AppText.Initialize(preference);
            AppText.SetLanguage(AppLanguage.SimplifiedChinese);

            var report = new AppEnergyReport
            {
                Basis = AppEnergyBasis.RaplCpu,
                TotalEstimatedWh = 5.0,
                AttributedWh = 3.0,
                UnattributedWh = 2.0,
                DurationSeconds = 3600,
                Apps =
                [
                    new AppEnergySummary { AppName = "firefox", EstimatedWh = 2.0, AverageWatts = 2.0, SharePercent = 40.0, CpuSeconds = 120, Basis = AppEnergyBasis.RaplCpu },
                    new AppEnergySummary { AppName = "code", EstimatedWh = 1.0, AverageWatts = 1.0, SharePercent = 20.0, CpuSeconds = 60, Basis = AppEnergyBasis.RaplCpu }
                ]
            };

            var rows = AppEnergyFormatter.BuildRows(report);
            Assert.Equal("未归因 / 平台", rows[^1].AppName);
            Assert.Equal("2 个应用 · 估算", AppEnergyFormatter.FormatCountBadge(report));
            var caption = AppEnergyFormatter.FormatBasisCaption(report);
            Assert.Contains("RAPL PP0", caption);
            Assert.Contains("未归因", caption);
        }
        finally
        {
            AppText.SetLanguage(original);
            directory.Delete(recursive: true);
        }
    }
}
