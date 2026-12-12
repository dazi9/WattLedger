using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Data.Sqlite;
using WattLedger.Core.Engine;
using WattLedger.Core.Models;
using WattLedger.Core.Reporting;
using WattLedger.Desktop;

namespace WattLedger.Linux.Tests;

public sealed class AppEnergyUiTests
{
    [AvaloniaFact]
    public async Task Apps_tab_renders_estimated_rows_and_relocalizes_without_resetting_chart()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"wattledger-app-energy-ui-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var preference = new LanguagePreference(Path.Combine(directory, "preferences.json"));
        var original = AppText.CurrentLanguage;
        using var service = new WattLedgerService(Path.Combine(directory, "ledger.sqlite"));
        service.Database.Initialize();
        MainWindow? window = null;
        try
        {
            AppText.Initialize(preference);
            AppText.SetLanguage(AppLanguage.English);

            window = new MainWindow(service, startInTray: false, shutdown: () => { }, monitorTrayHost: false);
            window.Height = 1050;
            window.Show();
            await window.ReportRefreshTask.WaitAsync(TestContext.Current.CancellationToken);

            var chart = window.GetVisualDescendants().OfType<PowerChart>().Single();
            var first = new DateTimeOffset(2026, 10, 27, 10, 0, 0, TimeSpan.FromHours(8));
            chart.Samples = Enumerable.Range(0, 361)
                .Select(index => new PowerPoint(first.AddSeconds(index * 10), 8 + 4 * Math.Sin(index / 20d), 70))
                .ToArray();
            chart.Zoom(.5);
            chart.SelectRange(first.AddMinutes(50), first.AddMinutes(52));
            var visibleRange = chart.VisibleRange;
            var selectionStart = chart.Selection!.Start;

            var report = new DayReport
            {
                Date = DateOnly.FromDateTime(DateTime.Today),
                DischargeWh = 8.0,
                ActiveSeconds = 3600,
                AppEnergy = new AppEnergyReport
                {
                    Basis = AppEnergyBasis.RaplCpu,
                    TotalEstimatedWh = 8.0,
                    AttributedWh = 5.0,
                    UnattributedWh = 3.0,
                    UnattributedCpuSeconds = 18.5,
                    TotalCpuSeconds = 618.5,
                    DurationSeconds = 3600,
                    BatteryOnly = true,
                    Apps =
                    [
                        new AppEnergySummary
                        {
                            AppName = "firefox",
                            EstimatedWh = 3.5,
                            AverageWatts = 3.5,
                            SharePercent = 43.75,
                            CpuSeconds = 420,
                            CpuSharePercent = 67.9,
                            SampleCount = 100,
                            Basis = AppEnergyBasis.RaplCpu
                        },
                        new AppEnergySummary
                        {
                            AppName = "code",
                            EstimatedWh = 1.5,
                            AverageWatts = 1.5,
                            SharePercent = 18.75,
                            CpuSeconds = 180,
                            CpuSharePercent = 29.1,
                            SampleCount = 60,
                            Basis = AppEnergyBasis.RaplCpu
                        }
                    ]
                }
            };

            window.ApplyReport(report);
            Dispatcher.UIThread.RunJobs();

            var controls = window.GetLogicalDescendants().ToArray();
            var sessionsTab = Assert.Single(controls.OfType<Button>(), b => b.Name == "SessionsTabButton");
            var appsTab = Assert.Single(controls.OfType<Button>(), b => b.Name == "AppsTabButton");
            var sessionsScroll = Assert.Single(controls.OfType<ScrollViewer>(), s => s.Name == "SessionsLedgerScroll");
            var appsPanel = Assert.Single(controls.OfType<StackPanel>(), p => p.Name == "AppsEnergyPanel");
            var caption = Assert.Single(controls.OfType<TextBlock>(), t => t.Name == "AppEnergyCaption");
            var countBadge = Assert.Single(controls.OfType<TextBlock>(), t => t.Name == "AppEnergyCount");

            Assert.True(sessionsScroll.IsVisible);
            Assert.False(appsPanel.IsVisible);
            Assert.Equal("Today's ledger", sessionsTab.Content);
            Assert.Equal("Apps (estimated)", appsTab.Content);

            appsTab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.False(sessionsScroll.IsVisible);
            Assert.True(appsPanel.IsVisible);
            Assert.Contains("RAPL PP0", caption.Text);
            Assert.Equal("2 apps · estimated", countBadge.Text);

            var appTextsEn = appsPanel.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToArray();
            Assert.Contains("APP", appTextsEn);
            Assert.Contains("EST. ENERGY", appTextsEn);
            Assert.Contains("SHARE", appTextsEn);
            Assert.Contains("CPU TIME", appTextsEn);
            Assert.Contains("EST. AVG W", appTextsEn);
            Assert.Contains("firefox", appTextsEn);
            Assert.Contains("3.50 Wh", appTextsEn);
            Assert.Contains("code", appTextsEn);
            Assert.Contains("1.50 Wh", appTextsEn);
            Assert.Contains("Unattributed / platform", appTextsEn);
            Assert.Contains("3.00 Wh", appTextsEn);

            AppText.SetLanguage(AppLanguage.SimplifiedChinese);
            Dispatcher.UIThread.RunJobs();

            Assert.True(appsPanel.IsVisible);
            Assert.False(sessionsScroll.IsVisible);
            Assert.Equal("今日账本", sessionsTab.Content);
            Assert.Equal("应用能耗（估算）", appsTab.Content);
            Assert.Contains("RAPL PP0", caption.Text);
            Assert.Contains("未归因", caption.Text);
            Assert.Equal("2 个应用 · 估算", countBadge.Text);

            var appTextsZh = appsPanel.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToArray();
            Assert.Contains("应用", appTextsZh);
            Assert.Contains("估算能量", appTextsZh);
            Assert.Contains("占比", appTextsZh);
            Assert.Contains("CPU 时间", appTextsZh);
            Assert.Contains("估算平均功率", appTextsZh);
            Assert.Contains("firefox", appTextsZh);
            Assert.Contains("未归因 / 平台", appTextsZh);
            Assert.DoesNotContain("Unattributed / platform", appTextsZh);

            Assert.Equal(visibleRange, chart.VisibleRange);
            Assert.Equal(selectionStart, chart.Selection!.Start);
            Assert.False(chart.IsFollowingLive);

            AppText.SetLanguage(AppLanguage.English);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal("Today's ledger", sessionsTab.Content);
            Assert.Equal("Apps (estimated)", appsTab.Content);
            Assert.Contains("Estimated from CPU package (RAPL PP0)", caption.Text);
            Assert.Equal("2 apps · estimated", countBadge.Text);

            var appTextsBackEn = appsPanel.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToArray();
            Assert.Contains("Unattributed / platform", appTextsBackEn);
            Assert.DoesNotContain("未归因 / 平台", appTextsBackEn);
            Assert.Equal(visibleRange, chart.VisibleRange);
            Assert.Equal(selectionStart, chart.Selection!.Start);

            sessionsTab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.True(sessionsScroll.IsVisible);
            Assert.False(appsPanel.IsVisible);
        }
        finally
        {
            AppText.SetLanguage(original);
            Dispatcher.UIThread.RunJobs();
            if (window is not null)
            {
                await window.DisposeAsync();
                window.Hide();
            }

            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task Empty_app_energy_report_shows_clean_empty_state()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"wattledger-app-energy-empty-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var preference = new LanguagePreference(Path.Combine(directory, "preferences.json"));
        var original = AppText.CurrentLanguage;
        using var service = new WattLedgerService(Path.Combine(directory, "ledger.sqlite"));
        service.Database.Initialize();
        MainWindow? window = null;
        try
        {
            AppText.Initialize(preference);
            AppText.SetLanguage(AppLanguage.English);

            window = new MainWindow(service, startInTray: false, shutdown: () => { }, monitorTrayHost: false);
            window.Show();
            await window.ReportRefreshTask.WaitAsync(TestContext.Current.CancellationToken);

            window.ApplyReport(new DayReport
            {
                Date = DateOnly.FromDateTime(DateTime.Today),
                AppEnergy = AppEnergyReport.Empty
            });
            Dispatcher.UIThread.RunJobs();

            var controls = window.GetLogicalDescendants().ToArray();
            var appsTab = Assert.Single(controls.OfType<Button>(), b => b.Name == "AppsTabButton");
            var appsPanel = Assert.Single(controls.OfType<StackPanel>(), p => p.Name == "AppsEnergyPanel");
            var caption = Assert.Single(controls.OfType<TextBlock>(), t => t.Name == "AppEnergyCaption");
            var countBadge = Assert.Single(controls.OfType<TextBlock>(), t => t.Name == "AppEnergyCount");

            appsTab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.True(appsPanel.IsVisible);
            Assert.Equal("No app data yet", countBadge.Text);
            Assert.Equal("No per-app activity recorded today yet. Leave WattLedger sampling to collect estimates.", caption.Text);
            var emptyText = Assert.Single(appsPanel.GetLogicalDescendants().OfType<TextBlock>(), t => t.Name == "AppEnergyEmptyState");
            Assert.Equal("Per-app estimates appear as WattLedger records CPU activity.", emptyText.Text);

            AppText.SetLanguage(AppLanguage.SimplifiedChinese);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal("尚无应用数据", countBadge.Text);
            Assert.Equal("今天尚未记录到按应用统计的活动。保持 WattLedger 采样以收集估算数据。", caption.Text);
            var emptyTextZh = Assert.Single(appsPanel.GetLogicalDescendants().OfType<TextBlock>(), t => t.Name == "AppEnergyEmptyState");
            Assert.Equal("WattLedger 记录 CPU 活动后，此处将显示应用能耗估算。", emptyTextZh.Text);
        }
        finally
        {
            AppText.SetLanguage(original);
            Dispatcher.UIThread.RunJobs();
            if (window is not null)
            {
                await window.DisposeAsync();
                window.Hide();
            }

            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }
}
