using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace MFAAvalonia.Helper;

/// <summary>
/// 商店页统计只读数据层（P-174 壳侧）：读取 config/resource_stats/shop_pages-&lt;account&gt;.jsonl。
/// 每页取 ts 最近的一条，只做展示；不写文件、不触发任务、不改 agent 侧数据。
/// 单行 JSON 坏 / 必需字段缺失 / ts 解析失败：跳过该行并计入 <see cref="ShopPageStatsSnapshot.SkippedLines"/>，
/// 任何解析异常都不向 UI 抛出，统计页照常渲染。
/// </summary>
public static class ShopPageStatsStore
{
    public const string FilePrefix = "shop_pages-";
    public const string FileExtension = ".jsonl";
    public const string DefaultAccount = "default";

    /// <summary>已知商店页；列表顺序即界面行序，未登记的页面排在后面按名称排序。</summary>
    public static readonly string[] KnownPages =
    {
        "限时贸易所", "罕见星尘区", "异星灰域", "镜像竞技", "角斗场"
    };

    /// <summary>按账号拼数据文件路径；账号为空时用 default，与资源统计 CSV 导出的缺省一致。</summary>
    public static string FilePath(string directoryPath, string? account)
    {
        var effective = string.IsNullOrWhiteSpace(account) ? DefaultAccount : account.Trim();
        return Path.Combine(directoryPath, FilePrefix + effective + FileExtension);
    }

    /// <summary>读取一个账号的商店页记录。文件不存在 / 读不到时返回空快照（FileMissing=true），不抛异常。</summary>
    public static ShopPageStatsSnapshot Load(string directoryPath, string? account)
    {
        var snapshot = new ShopPageStatsSnapshot();
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            snapshot.FileMissing = true;
            return snapshot;
        }

        var path = FilePath(directoryPath, account);
        string[] lines;
        try
        {
            if (!File.Exists(path))
            {
                snapshot.FileMissing = true;
                return snapshot;
            }

            lines = File.ReadAllLines(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // 统计是只读旁路：数据文件读不到按「暂无」展示，不打断界面。
            snapshot.FileMissing = true;
            return snapshot;
        }

        var byPage = new Dictionary<string, ShopPageReading>(StringComparer.Ordinal);
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;

            if (!TryParseLine(line, out var reading))
            {
                snapshot.SkippedLines++;
                continue;
            }

            // 同一页多次进店：保留 ts 最近的一条；时间相同以后写入的为准。
            if (!byPage.TryGetValue(reading.Page, out var existing) ||
                reading.CollectedAt >= existing.CollectedAt)
            {
                byPage[reading.Page] = reading;
            }
        }

        foreach (var reading in byPage.Values
                     .OrderBy(item => KnownPageOrder(item.Page))
                     .ThenBy(item => item.Page, StringComparer.Ordinal))
        {
            snapshot.Pages.Add(reading);
        }

        return snapshot;
    }

    /// <summary>读数行：多个按 index 升序用中文逗号连接；空列表显示「未读到」。</summary>
    public static string FormatCurrencies(IReadOnlyList<ShopCurrencyReading>? currencies)
    {
        if (currencies is null || currencies.Count == 0)
            return "未读到";

        return string.Join("，", currencies
            .OrderBy(item => item.Index)
            .ThenBy(item => item.Value)
            .Select(item => $"#{item.Index}={item.Value}"));
    }

    /// <summary>刷新来源标签。未知来源原样显示，不猜成已知来源。</summary>
    public static string SourceLabel(string? source) => (source ?? string.Empty).ToLowerInvariant() switch
    {
        "game" => "游戏倒计时",
        "cache" => "本地记录",
        "estimate" => "推算",
        "unavailable" => "未读到",
        _ => string.IsNullOrWhiteSpace(source) ? "未读到" : source!
    };

    /// <summary>
    /// 下次刷新：unavailable 或缺少 next_at 一律「未读到」，绝不把推算/缓存/缺失当读到的时间显示。
    /// </summary>
    public static string FormatRefresh(ShopRefreshReading? refresh)
    {
        if (refresh is null || refresh.NextAt is null)
            return "未读到";
        if (string.Equals(refresh.Source, "unavailable", StringComparison.OrdinalIgnoreCase))
            return "未读到";

        return refresh.NextAt.Value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) +
               " · " + SourceLabel(refresh.Source);
    }

    public static string FormatCollectedAt(DateTime collectedAt) =>
        collectedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    public static string FormatMissing(ShopPageReading reading)
    {
        if (reading.Missing.Count == 0)
            return string.Empty;
        return string.Join("，", reading.Missing);
    }

    private static int KnownPageOrder(string page)
    {
        var index = Array.IndexOf(KnownPages, page);
        return index >= 0 ? index : int.MaxValue;
    }

    private static bool TryParseLine(string line, out ShopPageReading reading)
    {
        reading = null!;
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return false;

            var page = ReadString(root, "page")?.Trim();
            if (string.IsNullOrEmpty(page))
                return false;

            if (!TryParseTimestamp(ReadString(root, "ts"), out var collectedAt))
                return false;

            if (!root.TryGetProperty("currencies", out var currenciesElement) ||
                currenciesElement.ValueKind != JsonValueKind.Array)
                return false;

            var currencies = new List<ShopCurrencyReading>();
            foreach (var element in currenciesElement.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object)
                    return false;
                if (!element.TryGetProperty("value", out var valueElement) ||
                    valueElement.ValueKind != JsonValueKind.Number ||
                    !valueElement.TryGetInt32(out var value))
                    return false;

                var index = element.TryGetProperty("index", out var indexElement) &&
                            indexElement.ValueKind == JsonValueKind.Number &&
                            indexElement.TryGetInt32(out var parsedIndex)
                    ? parsedIndex
                    : currencies.Count;
                currencies.Add(new ShopCurrencyReading(index, value));
            }

            var refresh = new ShopRefreshReading();
            if (root.TryGetProperty("refresh", out var refreshElement))
            {
                if (refreshElement.ValueKind != JsonValueKind.Object)
                    return false;

                var source = ReadString(refreshElement, "source");
                var nextAtText = ReadString(refreshElement, "next_at");
                var sourceText = (source ?? string.Empty).Trim();
                if (sourceText.Length == 0)
                    sourceText = "unavailable";
                sourceText = sourceText.ToLowerInvariant();

                refresh = new ShopRefreshReading
                {
                    Source = sourceText,
                    NextAtText = nextAtText,
                    NextAt = TryParseTimestamp(nextAtText, out var nextAt) ? nextAt : null,
                    Raw = ReadString(refreshElement, "raw"),
                    Seconds = ReadInt32(refreshElement, "seconds")
                };
            }

            string? currencyMissing = null;
            if (root.TryGetProperty("currency_missing", out var currencyMissingElement) &&
                currencyMissingElement.ValueKind != JsonValueKind.Null)
            {
                if (currencyMissingElement.ValueKind != JsonValueKind.String)
                    return false;
                currencyMissing = currencyMissingElement.GetString();
            }

            var missing = new List<string>();
            if (root.TryGetProperty("stats_missing", out var missingElement))
            {
                if (missingElement.ValueKind != JsonValueKind.Array)
                    return false;

                foreach (var element in missingElement.EnumerateArray())
                {
                    if (element.ValueKind != JsonValueKind.String)
                        continue;
                    AddMissing(missing, element.GetString());
                }
            }

            // 读数为空时至少留一条可解释的缺失提示（agent 侧正常会写 currency_missing）。
            if (currencies.Count == 0)
                AddMissing(missing, currencyMissing ?? "no_currency_text");

            // refresh 缺失按 unavailable 渲染；这里补上提示，避免界面看起来「没有异常」。
            if (string.Equals(refresh.Source, "unavailable", StringComparison.OrdinalIgnoreCase))
                AddMissing(missing, "refresh_unreadable");

            reading = new ShopPageReading
            {
                Page = page,
                CollectedAt = collectedAt,
                Currencies = currencies,
                CurrencyMissing = currencyMissing,
                Refresh = refresh,
                Missing = missing
            };
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            // JsonDocument 在极端输入上的防御：仍按坏行处理。
            return false;
        }
    }

    private static void AddMissing(ICollection<string> missing, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return;
        if (!missing.Contains(value!, StringComparer.Ordinal))
            missing.Add(value!);
    }

    private static bool TryParseTimestamp(string? text, out DateTime value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(text))
            return false;
        return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
    }

    private static string? ReadString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? ReadInt32(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value))
            return null;
        if (value.ValueKind == JsonValueKind.Null)
            return null;
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : null;
    }
}

public sealed class ShopPageStatsSnapshot
{
    /// <summary>每页一条，按 <see cref="ShopPageStatsStore.KnownPages"/> 顺序排。空表示没有可用记录。</summary>
    public List<ShopPageReading> Pages { get; } = new();

    /// <summary>被跳过的坏行数（含 JSON 坏、必需字段缺失、ts 解析失败）。</summary>
    public int SkippedLines { get; set; }

    /// <summary>数据文件不存在或读不到（界面显示「暂无商店统计数据」）。</summary>
    public bool FileMissing { get; set; }

    public bool HasData => Pages.Count > 0;
}

public sealed class ShopPageReading
{
    public string Page { get; init; } = string.Empty;
    public DateTime CollectedAt { get; init; }
    public IReadOnlyList<ShopCurrencyReading> Currencies { get; init; } = Array.Empty<ShopCurrencyReading>();
    public string? CurrencyMissing { get; init; }
    public ShopRefreshReading Refresh { get; init; } = new();
    public IReadOnlyList<string> Missing { get; init; } = Array.Empty<string>();
}

public sealed class ShopCurrencyReading(int index, int value)
{
    public int Index { get; } = index;
    public int Value { get; } = value;
}

public sealed class ShopRefreshReading
{
    public string Source { get; init; } = "unavailable";
    public DateTime? NextAt { get; init; }
    public string? NextAtText { get; init; }
    public string? Raw { get; init; }
    public int? Seconds { get; init; }
}
