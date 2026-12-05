using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MFAAvalonia.Helper.Updater;

public sealed class InPlaceUpdateMirrorClient
{
    public static readonly IReadOnlyList<string> DefaultMirrorPrefixes =
    [
        "https://ghfast.top/",
        "https://gh-proxy.com/",
    ];

    private const long MaxManifestBytes = 2 * 1024 * 1024;
    private readonly HttpClient _http;
    private readonly TimeSpan _manifestTimeout;
    private readonly TimeSpan _downloadIdleTimeout;

    public InPlaceUpdateMirrorClient(
        HttpClient httpClient,
        TimeSpan? manifestTimeout = null,
        TimeSpan? downloadIdleTimeout = null)
    {
        _http = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _manifestTimeout = manifestTimeout ?? TimeSpan.FromSeconds(15);
        _downloadIdleTimeout = downloadIdleTimeout ?? TimeSpan.FromSeconds(30);
    }

    public static IReadOnlyList<string> BuildCandidateUrls(
        string assetUrl,
        string? customMirrorPrefix,
        IReadOnlyList<string>? mirrorPrefixes = null)
    {
        if (string.IsNullOrWhiteSpace(assetUrl))
            throw new ArgumentException("assetUrl 不能为空。", nameof(assetUrl));

        var trimmedAsset = assetUrl.Trim();
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddUnique(string url)
        {
            if (!string.IsNullOrWhiteSpace(url) && seen.Add(url))
                result.Add(url);
        }

        var isGitHub = IsGitHubAssetUrl(trimmedAsset);
        var trimmedCustom = customMirrorPrefix?.Trim();

        if (!isGitHub)
        {
            if (!string.IsNullOrEmpty(trimmedCustom))
            {
                if (trimmedCustom.Contains("{url}", StringComparison.Ordinal))
                {
                    AddUnique(ExpandMirrorPrefix(trimmedCustom, trimmedAsset));
                }
                else if (trimmedCustom.StartsWith("http://127.0.0.1", StringComparison.OrdinalIgnoreCase)
                    || trimmedCustom.StartsWith("http://localhost", StringComparison.OrdinalIgnoreCase))
                {
                    AddUnique(ExpandMirrorPrefix(trimmedCustom, trimmedAsset));
                }
            }
            AddUnique(trimmedAsset);
            return result;
        }

        if (!string.IsNullOrEmpty(trimmedCustom))
            AddUnique(ExpandMirrorPrefix(trimmedCustom, trimmedAsset));

        AddUnique(trimmedAsset);

        var builtins = mirrorPrefixes ?? DefaultMirrorPrefixes;
        foreach (var prefix in builtins)
        {
            if (string.IsNullOrWhiteSpace(prefix))
                continue;
            AddUnique(ExpandMirrorPrefix(prefix.Trim(), trimmedAsset));
        }

        return result;
    }

    public async Task<ManifestFetchResult> FetchManifestAsync(
        string manifestUrl,
        string? customMirrorPrefix = null,
        IReadOnlyList<string>? mirrorPrefixes = null,
        CancellationToken cancellationToken = default)
    {
        var candidates = BuildCandidateUrls(manifestUrl, customMirrorPrefix, mirrorPrefixes);
        var attempts = new List<MirrorAttempt>(candidates.Count);

        foreach (var url in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(_manifestTimeout);

            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
                req.Headers.TryAddWithoutValidation("User-Agent", "MaaCrossCoreX-InPlaceUpdater/1.0");

                using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    attempts.Add(new MirrorAttempt(url, false, $"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}"));
                    continue;
                }

                if (resp.Content.Headers.ContentLength > MaxManifestBytes)
                {
                    attempts.Add(new MirrorAttempt(url, false, $"响应体过大（{resp.Content.Headers.ContentLength} 字节）"));
                    continue;
                }

                var rawText = await resp.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
                if (rawText.Length > MaxManifestBytes)
                {
                    attempts.Add(new MirrorAttempt(url, false, "清单内容超过 2MB 限制"));
                    continue;
                }

                var trimmed = rawText.TrimStart();
                if (trimmed.StartsWith('<'))
                {
                    attempts.Add(new MirrorAttempt(url, false, "返回 HTML 页面而非 JSON 清单"));
                    continue;
                }

                UpdateManifest? manifest;
                try
                {
                    manifest = JsonSerializer.Deserialize<UpdateManifest>(rawText, InPlaceUpdateJson.Options);
                }
                catch (JsonException ex)
                {
                    attempts.Add(new MirrorAttempt(url, false, $"JSON 解析失败：{ex.Message}"));
                    continue;
                }

                var validationError = ValidateManifest(manifest);
                if (validationError != null)
                {
                    attempts.Add(new MirrorAttempt(url, false, validationError));
                    continue;
                }

                attempts.Add(new MirrorAttempt(url, true, "OK"));
                return new ManifestFetchResult(manifest!, url, attempts);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                attempts.Add(new MirrorAttempt(url, false, $"请求超时（{_manifestTimeout.TotalSeconds:0}s）"));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                attempts.Add(new MirrorAttempt(url, false, ex.Message));
            }
        }

        throw new InvalidOperationException(FormatFailureSummary("拉取更新清单失败", attempts));
    }

    public async Task<VerifiedDownloadResult> DownloadVerifiedAssetAsync(
        string assetUrl,
        string destinationPath,
        string expectedSha256,
        long? expectedSize = null,
        string? customMirrorPrefix = null,
        IReadOnlyList<string>? mirrorPrefixes = null,
        IProgress<UpdateProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!InPlaceUpdatePlanner.IsValidSha256Hex(expectedSha256))
            throw new ArgumentException($"无效的预期 SHA-256：{expectedSha256}", nameof(expectedSha256));

        var normalizedExpected = expectedSha256.Trim().ToLowerInvariant();
        var fullDest = Path.GetFullPath(destinationPath);
        var destDir = Path.GetDirectoryName(fullDest);
        if (!string.IsNullOrEmpty(destDir))
            Directory.CreateDirectory(destDir);

        var candidates = BuildCandidateUrls(assetUrl, customMirrorPrefix, mirrorPrefixes);
        var attempts = new List<MirrorAttempt>(candidates.Count);

        for (var idx = 0; idx < candidates.Count; idx++)
        {
            var url = candidates[idx];
            cancellationToken.ThrowIfCancellationRequested();

            var partPath = $"{fullDest}.{Guid.NewGuid():N}.part";
            try
            {
                progress?.Report(new UpdateProgress(0, $"正在从源 {idx + 1}/{candidates.Count} 下载…"));

                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation("User-Agent", "MaaCrossCoreX-InPlaceUpdater/1.0");

                using var headCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                headCts.CancelAfter(_manifestTimeout);

                using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, headCts.Token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    attempts.Add(new MirrorAttempt(url, false, $"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}"));
                    continue;
                }

                var totalBytes = resp.Content.Headers.ContentLength ?? (expectedSize > 0 ? expectedSize : null);
                long downloadedBytes = 0;

                await using (var remoteStream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
                await using (var fileStream = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                {
                    await DownloadStreamCopier.CopyAsync(
                        remoteStream,
                        fileStream,
                        expectedLength: resp.Content.Headers.ContentLength,
                        idleTimeout: _downloadIdleTimeout,
                        reportProgress: written =>
                        {
                            downloadedBytes = written;
                            if (totalBytes.HasValue && totalBytes.Value > 0)
                            {
                                var pct = Math.Clamp((double)written / totalBytes.Value * 100.0, 0, 100);
                                progress?.Report(new UpdateProgress(pct, $"已下载 {written / 1024.0 / 1024.0:0.0} / {totalBytes.Value / 1024.0 / 1024.0:0.0} MB"));
                            }
                            else
                            {
                                progress?.Report(new UpdateProgress(0, $"已下载 {written / 1024.0 / 1024.0:0.0} MB"));
                            }
                        },
                        cancellationToken: cancellationToken).ConfigureAwait(false);
                }

                if (expectedSize.HasValue && expectedSize.Value > 0 && downloadedBytes != expectedSize.Value)
                {
                    TryDelete(partPath);
                    attempts.Add(new MirrorAttempt(url, false, $"SHA-256/大小校验失败：大小不符（预期 {expectedSize.Value}，实际 {downloadedBytes}）"));
                    continue;
                }

                progress?.Report(new UpdateProgress(100, "正在校验 SHA-256 完整性…"));
                var actualSha256 = await ComputeFileSha256Async(partPath, cancellationToken).ConfigureAwait(false);
                if (!actualSha256.Equals(normalizedExpected, StringComparison.OrdinalIgnoreCase))
                {
                    TryDelete(partPath);
                    attempts.Add(new MirrorAttempt(url, false, $"SHA-256 mismatch（预期 {normalizedExpected[..12]}…，实际 {actualSha256[..12]}…）"));
                    continue;
                }

                File.Move(partPath, fullDest, overwrite: true);
                attempts.Add(new MirrorAttempt(url, true, "OK"));
                return new VerifiedDownloadResult(fullDest, downloadedBytes, actualSha256, url, attempts);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                TryDelete(partPath);
                attempts.Add(new MirrorAttempt(url, false, $"连接超时（{_manifestTimeout.TotalSeconds:0}s）"));
            }
            catch (OperationCanceledException)
            {
                TryDelete(partPath);
                throw;
            }
            catch (Exception ex)
            {
                TryDelete(partPath);
                attempts.Add(new MirrorAttempt(url, false, ex.Message));
            }
        }

        throw new InvalidOperationException(FormatFailureSummary("所有下载源均失败或未通过 SHA-256 校验", attempts));
    }

    private static string? ValidateManifest(UpdateManifest? manifest)
    {
        if (manifest == null)
            return "清单内容为空";
        if (manifest.SchemaVersion != 1)
            return $"不支持的 schema_version: {manifest.SchemaVersion}";
        if (string.IsNullOrWhiteSpace(manifest.Version))
            return "清单缺少 version 字段";
        if (manifest.FullPackage == null)
            return "清单缺少 full_package 字段";
        if (string.IsNullOrWhiteSpace(manifest.FullPackage.Url))
            return "清单 full_package.url 为空";
        if (!InPlaceUpdatePlanner.IsValidSha256Hex(manifest.FullPackage.Sha256))
            return "清单 full_package.sha256 不是合法 64 位十六进制哈希";
        return null;
    }

    private static bool IsGitHubAssetUrl(string url) =>
        url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)
        || url.StartsWith("https://objects.githubusercontent.com/", StringComparison.OrdinalIgnoreCase);

    private static string ExpandMirrorPrefix(string prefix, string assetUrl)
    {
        if (prefix.Contains("{url}", StringComparison.Ordinal))
            return prefix.Replace("{url}", assetUrl, StringComparison.Ordinal);

        return prefix.TrimEnd('/') + "/" + assetUrl;
    }

    private static async Task<string> ComputeFileSha256Async(string filePath, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static string FormatFailureSummary(string title, IReadOnlyList<MirrorAttempt> attempts)
    {
        var sb = new StringBuilder();
        sb.Append(title).Append("：");
        for (var i = 0; i < attempts.Count; i++)
        {
            if (i > 0) sb.Append(" | ");
            sb.Append('[').Append(i + 1).Append("] ").Append(attempts[i].Url).Append(" -> ").Append(attempts[i].Reason);
        }
        return sb.ToString();
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Ignore cleanup failure.
        }
    }
}
