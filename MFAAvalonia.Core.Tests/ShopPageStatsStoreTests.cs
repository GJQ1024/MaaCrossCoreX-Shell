using System;
using System.IO;
using System.Linq;
using MFAAvalonia.Helper;
using Xunit;

namespace MFAAvalonia.Core.Tests;

/// <summary>
/// P-174 壳侧：商店页读数只读解析回归。
/// 覆盖：正常五页 / currencies 为空 / refresh.source=unavailable / 坏行跳过并计数 / 文件不存在 / 账号隔离。
/// </summary>
public class ShopPageStatsStoreTests : IDisposable
{
    private readonly string _directory;

    public ShopPageStatsStoreTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "p174-shop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, true);
        }
        catch
        {
            // 临时目录清理失败不影响断言结果。
        }
    }

    private static string Record(
        string page,
        string ts,
        string currencies,
        string? nextAt,
        string source,
        string? statsMissing = null,
        string? currencyMissing = null)
    {
        var missing = statsMissing is null ? string.Empty : $",\"stats_missing\":{statsMissing}";
        var next = nextAt is null ? "null" : $"\"{nextAt}\"";
        var currency = currencyMissing is null ? "null" : $"\"{currencyMissing}\"";
        return $"{{\"schema\":1,\"ts\":\"{ts}\",\"account\":\"default\",\"task\":\"ShopPurchase\"," +
               $"\"page\":\"{page}\",\"currencies\":{currencies},\"currency_missing\":{currency}," +
               $"\"refresh\":{{\"raw\":\"刷新剩余时间：01:56:20\",\"seconds\":7000," +
               $"\"next_at\":{next},\"source\":\"{source}\",\"box\":[257,669,228,23]}}{missing}}}";
    }

    private string WriteFile(string account, params string[] lines)
    {
        var path = ShopPageStatsStore.FilePath(_directory, account);
        File.WriteAllLines(path, lines);
        return path;
    }

    [Fact]
    public void Load_FiveKnownPages_KeepsLatestPerPageAndCanonicalOrder()
    {
        WriteFile("default",
            Record("限时贸易所", "2026-11-24T17:00:00", "[{\"index\":0,\"value\":111}]", "2026-11-24T18:00:00", "game"),
            Record("角斗场", "2026-11-24T17:59:38", "[{\"index\":0,\"value\":200}]", null, "unavailable", "[\"refresh_unreadable\"]"),
            Record("镜像竞技", "2026-11-24T17:59:37", "[{\"index\":0,\"value\":1394}]", null, "estimate"),
            Record("异星灰域", "2026-11-24T17:59:36", "[{\"index\":0,\"value\":10}]", "2026-11-30T03:00:00", "cache"),
            Record("罕见星尘区", "2026-11-24T17:59:35", "[{\"index\":0,\"value\":2720}]", "2026-11-24T18:10:00", "game"),
            Record("限时贸易所", "2026-11-24T17:59:34", "[{\"index\":0,\"value\":503757}]", "2026-11-24T18:10:00", "game"));

        var snapshot = ShopPageStatsStore.Load(_directory, "default");

        Assert.False(snapshot.FileMissing);
        Assert.Equal(0, snapshot.SkippedLines);
        Assert.Equal(new[] { "限时贸易所", "罕见星尘区", "异星灰域", "镜像竞技", "角斗场" },
            snapshot.Pages.Select(page => page.Page).ToArray());

        var trade = snapshot.Pages[0];
        Assert.Equal(new DateTime(2026, 11, 24, 17, 59, 34), trade.CollectedAt);
        Assert.Equal("2026-11-24 17:59", ShopPageStatsStore.FormatCollectedAt(trade.CollectedAt));
        Assert.Equal("#0=503757", ShopPageStatsStore.FormatCurrencies(trade.Currencies));
        Assert.Equal("2026-11-24 18:10 · 游戏倒计时", ShopPageStatsStore.FormatRefresh(trade.Refresh));

        Assert.Equal("#0=2720", ShopPageStatsStore.FormatCurrencies(snapshot.Pages[1].Currencies));
        Assert.Equal("#0=10", ShopPageStatsStore.FormatCurrencies(snapshot.Pages[2].Currencies));
        Assert.Equal("2026-11-30 03:00 · 本地记录", ShopPageStatsStore.FormatRefresh(snapshot.Pages[2].Refresh));
        Assert.Equal("#0=200", ShopPageStatsStore.FormatCurrencies(snapshot.Pages[4].Currencies));
    }

    [Fact]
    public void Load_EmptyCurrencies_RendersMissingInsteadOfZero()
    {
        WriteFile("default",
            Record("限时贸易所", "2026-11-24T18:00:00", "[]", "2026-11-24T18:10:00", "game",
                "[\"no_currency_text\"]", "no_currency_text"));

        var snapshot = ShopPageStatsStore.Load(_directory, "default");

        var page = Assert.Single(snapshot.Pages);
        Assert.Empty(page.Currencies);
        Assert.Equal("未读到", ShopPageStatsStore.FormatCurrencies(page.Currencies));
        Assert.Equal("no_currency_text", ShopPageStatsStore.FormatMissing(page));
        Assert.Equal("no_currency_text", page.CurrencyMissing);
    }

    [Fact]
    public void FormatRefresh_UnavailableSource_NeverShowsATime()
    {
        WriteFile("default",
            Record("角斗场", "2026-11-24T18:00:00", "[{\"index\":0,\"value\":200}]", null, "unavailable",
                "[\"refresh_unreadable\"]"));

        var page = Assert.Single(ShopPageStatsStore.Load(_directory, "default").Pages);

        Assert.Equal("unavailable", page.Refresh.Source);
        Assert.Null(page.Refresh.NextAt);
        Assert.Equal("未读到", ShopPageStatsStore.FormatRefresh(page.Refresh));
        Assert.DoesNotContain("18:", ShopPageStatsStore.FormatRefresh(page.Refresh));
        Assert.Contains("refresh_unreadable", page.Missing);
        Assert.Equal("refresh_unreadable", ShopPageStatsStore.FormatMissing(page));
    }

    [Fact]
    public void FormatRefresh_SourceLabelsAreExplicit()
    {
        Assert.Equal("2026-11-24 18:10 · 游戏倒计时",
            ShopPageStatsStore.FormatRefresh(new ShopRefreshReading
            {
                Source = "game", NextAt = new DateTime(2026, 11, 24, 18, 10, 0)
            }));
        Assert.Equal("2026-11-24 18:10 · 本地记录",
            ShopPageStatsStore.FormatRefresh(new ShopRefreshReading
            {
                Source = "cache", NextAt = new DateTime(2026, 11, 24, 18, 10, 0)
            }));
        Assert.Equal("2026-11-24 18:10 · 推算",
            ShopPageStatsStore.FormatRefresh(new ShopRefreshReading
            {
                Source = "estimate", NextAt = new DateTime(2026, 11, 24, 18, 10, 0)
            }));
    }

    [Fact]
    public void Load_BadLines_AreSkippedAndCounted()
    {
        WriteFile("default",
            Record("限时贸易所", "2026-11-24T18:00:00", "[{\"index\":0,\"value\":503757}]", "2026-11-24T18:10:00", "game"),
            "{ not json",
            "{\"page\":\"角斗场\",\"ts\":\"2026-11-24T18:01:00\"}",
            "{\"page\":\"角斗场\",\"ts\":\"不是时间\",\"currencies\":[]}",
            string.Empty);

        var snapshot = ShopPageStatsStore.Load(_directory, "default");

        // 3 条坏行（JSON 坏 / 缺 currencies / ts 解析失败）；空行不算坏行。
        Assert.Equal(3, snapshot.SkippedLines);
        var page = Assert.Single(snapshot.Pages);
        Assert.Equal("限时贸易所", page.Page);
    }

    [Fact]
    public void Load_MissingFile_IsEmptyAndDoesNotThrow()
    {
        var snapshot = ShopPageStatsStore.Load(_directory, "default");

        Assert.True(snapshot.FileMissing);
        Assert.Empty(snapshot.Pages);
        Assert.False(snapshot.HasData);
        Assert.Equal(0, snapshot.SkippedLines);
    }

    [Fact]
    public void Load_AccountSwitch_ReadsOnlyThatAccountFile()
    {
        WriteFile("default", Record("限时贸易所", "2026-11-24T18:00:00", "[{\"index\":0,\"value\":503757}]", "2026-11-24T18:10:00", "game"));
        WriteFile("acc2", Record("角斗场", "2026-11-24T18:05:00", "[{\"index\":0,\"value\":200}]", null, "unavailable"));

        var fallback = ShopPageStatsStore.Load(_directory, null);
        var second = ShopPageStatsStore.Load(_directory, "acc2");

        Assert.Equal("限时贸易所", Assert.Single(fallback.Pages).Page);
        Assert.Equal("角斗场", Assert.Single(second.Pages).Page);
    }

    [Fact]
    public void Load_UnknownPage_SortsAfterKnownPages()
    {
        WriteFile("default",
            Record("芯片合成页", "2026-11-24T18:00:00", "[{\"index\":0,\"value\":27},{\"index\":1,\"value\":7079}]", "2026-11-24T18:10:00", "game"),
            Record("限时贸易所", "2026-11-24T18:00:01", "[{\"index\":0,\"value\":503757}]", "2026-11-24T18:10:00", "game"));

        var snapshot = ShopPageStatsStore.Load(_directory, "default");

        Assert.Equal(new[] { "限时贸易所", "芯片合成页" }, snapshot.Pages.Select(page => page.Page).ToArray());
        Assert.Equal("#0=27，#1=7079", ShopPageStatsStore.FormatCurrencies(snapshot.Pages[1].Currencies));
    }
}
