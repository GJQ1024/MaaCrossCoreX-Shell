using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MFAAvalonia.Helper.Updater;

public static class InPlaceUpdatePlanner
{
    public const string PurchaseWhitelistRelPath = "config/purchase_whitelist.json";
    public const string PatchMetaRelPath = "patch-meta.json";

    private static readonly Regex SemVerPattern = new(
        @"^(?<major>\d+)\.(?<minor>\d+)(?:\.(?<patch>\d+))?(?:\.(?<build>\d+))?(?:-(?<pre>[0-9A-Za-z.-]+))?(?:\+[0-9A-Za-z.-]+)?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly HashSet<string> Tier1ExactPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        "config/config.json",
        "config/device_identity.json",
        "config/maa_option.json",
        "task_memory.json",
        "jdc_state.json",
    };

    private static readonly string[] Tier1DirectoryPrefixes =
    [
        "config/instances/",
        "config/resource_stats/",
        "config/task_memory/",
        "config/job_next/",
        "logs/",
        "debug/",
        "backup/",
        "temp/",
        "screenshots/",
        "sandbox/",
    ];

    private static readonly string[] Tier1ConfigFilePrefixes =
    [
        "config/alien_shop_week_",
        "config/chip_synth_filter_",
        "config/limited_trade_",
    ];

    private static readonly string[] RestartDirectoryPrefixes =
    [
        "libs/",
        "runtimes/",
        "MaaAgentBinary/",
        "python/",
    ];

    private static readonly string[] RestartExtensions =
    [
        ".exe",
        ".dll",
        ".pyd",
        ".so",
        ".dylib",
    ];

    public static string NormalizeVersion(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
            return string.Empty;

        var trimmed = version.Trim();
        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
            trimmed = trimmed[1..].Trim();

        return trimmed;
    }

    public static bool TryCompareVersion(string? left, string? right, out int comparison)
    {
        comparison = 0;
        if (!TryParseVersion(left, out var l) || !TryParseVersion(right, out var r))
            return false;

        comparison = l.CompareTo(r);
        return true;
    }

    public static string ReadLocalUnifiedVersion(string installRoot, string? fallbackVersion = null)
    {
        if (!string.IsNullOrWhiteSpace(installRoot))
        {
            var interfacePath = Path.Combine(installRoot, "interface.json");
            if (File.Exists(interfacePath))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(interfacePath, Encoding.UTF8));
                    if (doc.RootElement.ValueKind == JsonValueKind.Object
                        && doc.RootElement.TryGetProperty("version", out var verProp)
                        && verProp.ValueKind == JsonValueKind.String)
                    {
                        var normalized = NormalizeVersion(verProp.GetString());
                        if (!string.IsNullOrEmpty(normalized))
                            return normalized;
                    }
                }
                catch
                {
                    // Fall back to assembly version if interface.json is unreadable.
                }
            }
        }

        return NormalizeVersion(fallbackVersion);
    }

    public static UpgradeSelectionResult SelectUpgradeAsset(
        UpdateManifest manifest,
        string localVersion,
        bool force = false)
    {
        ArgumentNullException.ThrowIfNull(manifest);

        var normLocal = NormalizeVersion(localVersion);
        var normRemote = NormalizeVersion(manifest.Version);

        if (manifest.SchemaVersion != 1 || string.IsNullOrEmpty(normRemote))
        {
            return new UpgradeSelectionResult(
                UpgradeSelectionStatus.InvalidManifest,
                normLocal,
                normRemote,
                null,
                "更新清单 schema_version 或 version 无效。");
        }

        if (!force && !string.IsNullOrEmpty(normLocal)
            && TryCompareVersion(normRemote, normLocal, out var cmp)
            && cmp <= 0)
        {
            return new UpgradeSelectionResult(
                UpgradeSelectionStatus.UpToDate,
                normLocal,
                normRemote,
                null,
                $"当前已是最新版本（{normLocal}）。");
        }

        var full = manifest.FullPackage;
        PatchAssetInfo? matchedPatch = null;
        if (!string.IsNullOrEmpty(normLocal) && manifest.Patches is { Count: > 0 })
        {
            matchedPatch = manifest.Patches.FirstOrDefault(p =>
                NormalizeVersion(p.FromVersion).Equals(normLocal, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(p.Url)
                && IsValidSha256Hex(p.Sha256));
        }

        if (matchedPatch != null)
        {
            // Prefer patch unless full package is explicitly smaller and valid.
            var usePatch = full == null
                || full.Size <= 0
                || matchedPatch.Size <= 0
                || matchedPatch.Size <= full.Size;

            if (usePatch)
            {
                var applyMode = ParseApplyMode(matchedPatch.ApplyMode, UpdateApplyMode.Restart);
                var deleted = matchedPatch.DeletedPaths ?? [];
                var asset = new SelectedUpgradeAsset(
                    UpdateAssetKind.Patch,
                    matchedPatch.Name,
                    matchedPatch.Url,
                    matchedPatch.Size,
                    matchedPatch.Sha256.Trim().ToLowerInvariant(),
                    applyMode,
                    matchedPatch.TouchesPython,
                    deleted,
                    NormalizeVersion(matchedPatch.FromVersion));

                return new UpgradeSelectionResult(
                    UpgradeSelectionStatus.UpdateAvailable,
                    normLocal,
                    normRemote,
                    asset,
                    $"发现新版本 {normRemote}（增量包：{matchedPatch.Name}）。");
            }
        }

        if (full == null || string.IsNullOrWhiteSpace(full.Url) || !IsValidSha256Hex(full.Sha256))
        {
            return new UpgradeSelectionResult(
                UpgradeSelectionStatus.InvalidManifest,
                normLocal,
                normRemote,
                null,
                "更新清单缺少有效的完整包（full_package）信息。");
        }

        var fullAsset = new SelectedUpgradeAsset(
            UpdateAssetKind.FullPackage,
            full.Name,
            full.Url,
            full.Size,
            full.Sha256.Trim().ToLowerInvariant(),
            ParseApplyMode(full.ApplyMode, UpdateApplyMode.Restart),
            full.TouchesPython,
            Array.Empty<string>());

        return new UpgradeSelectionResult(
            UpgradeSelectionStatus.UpdateAvailable,
            normLocal,
            normRemote,
            fullAsset,
            $"发现新版本 {normRemote}（完整包：{full.Name}）。");
    }

    public static UpdateApplyMode ParseApplyMode(string? mode, UpdateApplyMode defaultMode = UpdateApplyMode.Restart)
    {
        if (string.Equals(mode?.Trim(), "hot", StringComparison.OrdinalIgnoreCase))
            return UpdateApplyMode.Hot;
        if (string.Equals(mode?.Trim(), "restart", StringComparison.OrdinalIgnoreCase))
            return UpdateApplyMode.Restart;
        return defaultMode;
    }

    public static UpdateApplyMode ClassifyApplyMode(IEnumerable<string> changedOrDeletedPaths)
    {
        ArgumentNullException.ThrowIfNull(changedOrDeletedPaths);
        foreach (var rawPath in changedOrDeletedPaths)
        {
            var rel = NormalizeRelativePosixPath(rawPath);
            if (RestartDirectoryPrefixes.Any(prefix => rel.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                return UpdateApplyMode.Restart;

            var ext = Path.GetExtension(rel);
            if (RestartExtensions.Any(e => e.Equals(ext, StringComparison.OrdinalIgnoreCase)))
                return UpdateApplyMode.Restart;
        }
        return UpdateApplyMode.Hot;
    }

    public static bool TouchesPython(IEnumerable<string> changedOrDeletedPaths)
    {
        ArgumentNullException.ThrowIfNull(changedOrDeletedPaths);
        foreach (var rawPath in changedOrDeletedPaths)
        {
            var rel = NormalizeRelativePosixPath(rawPath);
            if (rel.StartsWith("python/", StringComparison.OrdinalIgnoreCase)
                || rel.Equals("python", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static string NormalizeRelativePosixPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException("更新路径不能为空。");

        var normalized = path.Replace('\\', '/').Trim();
        while (normalized.StartsWith("./", StringComparison.Ordinal))
            normalized = normalized[2..];

        if (string.IsNullOrEmpty(normalized)
            || normalized.StartsWith('/')
            || Path.IsPathRooted(normalized)
            || (normalized.Length >= 2 && normalized[1] == ':'))
        {
            throw new InvalidOperationException($"拒绝绝对路径：{path}");
        }

        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || segments.Any(s => s is "." or ".."))
            throw new InvalidOperationException($"拒绝非法相对路径：{path}");

        return string.Join('/', segments);
    }

    public static string ResolveSafeChildPath(string rootDir, string relPosixPath)
    {
        var safeRel = NormalizeRelativePosixPath(relPosixPath);
        var fullRoot = Path.GetFullPath(rootDir);
        var combined = Path.GetFullPath(Path.Combine(fullRoot, safeRel.Replace('/', Path.DirectorySeparatorChar)));
        var rootWithSep = fullRoot.EndsWith(Path.DirectorySeparatorChar)
            ? fullRoot
            : fullRoot + Path.DirectorySeparatorChar;

        if (!combined.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"路径越界被拒绝：{relPosixPath}");

        return combined;
    }

    public static bool IsTier1Protected(string relPosixPath)
    {
        var rel = NormalizeRelativePosixPath(relPosixPath);
        if (Tier1ExactPaths.Contains(rel))
            return true;

        foreach (var prefix in Tier1DirectoryPrefixes)
        {
            if (rel.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        foreach (var filePrefix in Tier1ConfigFilePrefixes)
        {
            if (rel.StartsWith(filePrefix, StringComparison.OrdinalIgnoreCase)
                && rel.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    public static bool IsProtectedFromDeletion(string relPosixPath)
    {
        var rel = NormalizeRelativePosixPath(relPosixPath);
        if (IsTier1Protected(rel))
            return true;
        if (rel.Equals("appsettings.json", StringComparison.OrdinalIgnoreCase))
            return true;
        if (rel.StartsWith("config/", StringComparison.OrdinalIgnoreCase))
            return true;
        return false;
    }

    public static ConfigPreservationAction ClassifyConfigAction(
        string relPosixPath,
        string installRoot,
        IReadOnlyCollection<string>? officialWhitelistHashes)
    {
        var rel = NormalizeRelativePosixPath(relPosixPath);

        if (rel.Equals(PatchMetaRelPath, StringComparison.OrdinalIgnoreCase))
            return ConfigPreservationAction.IgnoreMetadata;

        var destPath = ResolveSafeChildPath(installRoot, rel);
        var destExists = File.Exists(destPath);

        if (IsTier1Protected(rel))
            return ConfigPreservationAction.Skip;

        if (rel.Equals("appsettings.json", StringComparison.OrdinalIgnoreCase))
            return destExists ? ConfigPreservationAction.Skip : ConfigPreservationAction.WriteNew;

        if (rel.Equals(PurchaseWhitelistRelPath, StringComparison.OrdinalIgnoreCase))
        {
            if (!destExists)
                return ConfigPreservationAction.Overwrite;

            if (officialWhitelistHashes != null && officialWhitelistHashes.Count > 0)
            {
                var (rawHash, normHash) = ComputeRawAndNormalizedSha256(destPath);
                foreach (var official in officialWhitelistHashes)
                {
                    if (string.IsNullOrWhiteSpace(official))
                        continue;
                    var trimmed = official.Trim();
                    if (trimmed.Equals(rawHash, StringComparison.OrdinalIgnoreCase)
                        || trimmed.Equals(normHash, StringComparison.OrdinalIgnoreCase))
                    {
                        return ConfigPreservationAction.Overwrite;
                    }
                }
            }

            return ConfigPreservationAction.WriteSidecarNew;
        }

        if (rel.StartsWith("config/", StringComparison.OrdinalIgnoreCase))
            return destExists ? ConfigPreservationAction.Skip : ConfigPreservationAction.WriteNew;

        return destExists ? ConfigPreservationAction.Overwrite : ConfigPreservationAction.WriteNew;
    }

    public static (string RawSha256, string NormalizedSha256) ComputeRawAndNormalizedSha256(string filePath)
    {
        var bytes = File.ReadAllBytes(filePath);
        return ComputeRawAndNormalizedSha256(bytes);
    }

    public static (string RawSha256, string NormalizedSha256) ComputeRawAndNormalizedSha256(byte[] bytes)
    {
        var raw = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        using var ms = new MemoryStream(bytes.Length - start);
        for (var i = start; i < bytes.Length; i++)
        {
            if (bytes[i] == (byte)'\r' && i + 1 < bytes.Length && bytes[i + 1] == (byte)'\n')
                continue;
            ms.WriteByte(bytes[i]);
        }
        var norm = Convert.ToHexString(SHA256.HashData(ms.ToArray())).ToLowerInvariant();
        return (raw, norm);
    }

    public static bool IsValidSha256Hex(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;
        var s = value.Trim();
        if (s.Length != 64)
            return false;
        foreach (var c in s)
        {
            var isHex = (c >= '0' && c <= '9')
                || (c >= 'a' && c <= 'f')
                || (c >= 'A' && c <= 'F');
            if (!isHex)
                return false;
        }
        return true;
    }

    public static HotApplyResult ApplyStageHot(
        string installRoot,
        string stageDir,
        string backupDir,
        IReadOnlyList<string>? deletedPaths = null,
        IReadOnlyCollection<string>? officialWhitelistHashes = null,
        string? targetVersion = null,
        Action<string>? beforeApplyFileHook = null)
    {
        if (string.IsNullOrWhiteSpace(installRoot))
            throw new ArgumentException("installRoot 不能为空。", nameof(installRoot));
        if (!Directory.Exists(stageDir))
            throw new DirectoryNotFoundException($"升级暂存目录不存在：{stageDir}");

        var fullInstall = Path.GetFullPath(installRoot);
        var fullStage = Path.GetFullPath(stageDir);
        var fullBackup = Path.GetFullPath(backupDir);
        var overwrittenBackupRoot = Path.Combine(fullBackup, "overwritten");
        var deletedBackupRoot = Path.Combine(fullBackup, "deleted");

        TryDeleteDirectory(fullBackup);
        Directory.CreateDirectory(overwrittenBackupRoot);
        Directory.CreateDirectory(deletedBackupRoot);

        var createdFiles = new List<string>();
        var backedUpOverwritten = new List<(string RelPath, string BackupPath, string DestPath)>();
        var backedUpDeleted = new List<(string RelPath, string BackupPath, string DestPath)>();

        var updatedCount = 0;
        var deletedCount = 0;
        var skippedCount = 0;
        var whitelistSavedAsNew = false;

        try
        {
            var stagedFiles = Directory.EnumerateFiles(fullStage, "*", SearchOption.AllDirectories)
                .Select(fullPath =>
                {
                    var rel = Path.GetRelativePath(fullStage, fullPath);
                    return (FullPath: fullPath, RelPosix: NormalizeRelativePosixPath(rel));
                })
                .OrderBy(item => item.RelPosix, StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var (srcPath, relPosix) in stagedFiles)
            {
                var action = ClassifyConfigAction(relPosix, fullInstall, officialWhitelistHashes);
                if (action is ConfigPreservationAction.Skip or ConfigPreservationAction.IgnoreMetadata)
                {
                    skippedCount++;
                    continue;
                }

                var targetRel = action == ConfigPreservationAction.WriteSidecarNew
                    ? relPosix + ".new"
                    : relPosix;
                var destPath = ResolveSafeChildPath(fullInstall, targetRel);

                beforeApplyFileHook?.Invoke(targetRel);

                var destExisted = File.Exists(destPath);
                if (destExisted)
                {
                    var backupPath = ResolveSafeChildPath(overwrittenBackupRoot, targetRel);
                    Directory.CreateDirectory(Path.GetDirectoryName(backupPath)!);
                    File.Copy(destPath, backupPath, overwrite: true);
                    backedUpOverwritten.Add((targetRel, backupPath, destPath));
                }

                CopyViaTempAndReplace(srcPath, destPath);

                if (!destExisted)
                    createdFiles.Add(destPath);

                if (action == ConfigPreservationAction.WriteSidecarNew)
                    whitelistSavedAsNew = true;

                updatedCount++;
            }

            if (deletedPaths != null)
            {
                foreach (var rawDel in deletedPaths)
                {
                    if (string.IsNullOrWhiteSpace(rawDel))
                        continue;

                    var relDel = NormalizeRelativePosixPath(rawDel);
                    if (IsProtectedFromDeletion(relDel))
                    {
                        skippedCount++;
                        continue;
                    }

                    var destPath = ResolveSafeChildPath(fullInstall, relDel);
                    if (!File.Exists(destPath))
                        continue;

                    beforeApplyFileHook?.Invoke(relDel);

                    var backupPath = ResolveSafeChildPath(deletedBackupRoot, relDel);
                    Directory.CreateDirectory(Path.GetDirectoryName(backupPath)!);
                    File.Copy(destPath, backupPath, overwrite: true);
                    backedUpDeleted.Add((relDel, backupPath, destPath));

                    ClearReadOnlyIfPresent(destPath);
                    File.Delete(destPath);
                    deletedCount++;
                }
            }
        }
        catch
        {
            RollbackHotApply(createdFiles, backedUpOverwritten, backedUpDeleted);
            throw;
        }

        var receiptPath = Path.Combine(fullInstall, "temp", "update-completed.json");
        var receipt = new UpdateCompletedReceipt
        {
            SchemaVersion = 1,
            TargetVersion = NormalizeVersion(targetVersion),
            CompletedAt = DateTimeOffset.UtcNow.ToString("O"),
            UpdatedCount = updatedCount,
            DeletedCount = deletedCount,
            WhitelistSavedAsNew = whitelistSavedAsNew,
        };
        WriteJsonAtomically(receiptPath, receipt);

        TryDeleteDirectory(fullStage);
        TryDeleteDirectory(fullBackup);

        return new HotApplyResult(updatedCount, deletedCount, skippedCount, whitelistSavedAsNew, receiptPath);
    }

    public static RecoveryResult RecoverPendingUpdate(string installRoot)
    {
        if (string.IsNullOrWhiteSpace(installRoot) || !Directory.Exists(installRoot))
            return new RecoveryResult(false, 0, "安装目录不存在，无需恢复。");

        var fullInstall = Path.GetFullPath(installRoot);
        var tempDir = Path.Combine(fullInstall, "temp");
        var pendingPath = Path.Combine(tempDir, "pending-update.json");
        if (!File.Exists(pendingPath))
            return new RecoveryResult(false, 0, "无待恢复的更新事务。");

        var completedPath = Path.Combine(tempDir, "update-completed.json");
        PendingUpdatePlan? plan = null;
        try
        {
            plan = JsonSerializer.Deserialize<PendingUpdatePlan>(File.ReadAllText(pendingPath, Encoding.UTF8), InPlaceUpdateJson.Options);
        }
        catch
        {
            // Corrupted pending-update.json; clean up safely below.
        }

        if (File.Exists(completedPath))
        {
            TryDeleteFile(pendingPath);
            if (!string.IsNullOrWhiteSpace(plan?.StageDir)) TryDeleteDirectory(plan.StageDir);
            if (!string.IsNullOrWhiteSpace(plan?.BackupDir)) TryDeleteDirectory(plan.BackupDir);
            return new RecoveryResult(false, 0, "检测到已完成的更新事务，已清理残留元数据。");
        }

        var backupDir = !string.IsNullOrWhiteSpace(plan?.BackupDir)
            ? plan.BackupDir
            : Path.Combine(tempDir, "inplace_backup");
        var stageDir = !string.IsNullOrWhiteSpace(plan?.StageDir)
            ? plan.StageDir
            : Path.Combine(tempDir, "inplace_stage");

        var restoredCount = 0;
        if (Directory.Exists(backupDir))
        {
            restoredCount += RestoreBackupSubtree(Path.Combine(backupDir, "overwritten"), fullInstall);
            restoredCount += RestoreBackupSubtree(Path.Combine(backupDir, "deleted"), fullInstall);
        }

        TryDeleteFile(pendingPath);
        TryDeleteDirectory(stageDir);
        TryDeleteDirectory(backupDir);

        var failedPath = Path.Combine(tempDir, "update-failed.json");
        var failedReceipt = new UpdateFailedReceipt
        {
            SchemaVersion = 1,
            Stage = "startup-recovery",
            Error = $"检测到上次跨进程更新中断，已自动恢复 {restoredCount} 个文件并清理残留目录。",
        };
        WriteJsonAtomically(failedPath, failedReceipt);

        return new RecoveryResult(true, restoredCount, failedReceipt.Error);
    }

    private static int RestoreBackupSubtree(string backupSubtreeRoot, string installRoot)
    {
        if (!Directory.Exists(backupSubtreeRoot))
            return 0;

        var count = 0;
        foreach (var backupFile in Directory.EnumerateFiles(backupSubtreeRoot, "*", SearchOption.AllDirectories))
        {
            var rel = NormalizeRelativePosixPath(Path.GetRelativePath(backupSubtreeRoot, backupFile));
            var destPath = ResolveSafeChildPath(installRoot, rel);
            CopyViaTempAndReplace(backupFile, destPath);
            count++;
        }
        return count;
    }

    private static void RollbackHotApply(
        List<string> createdFiles,
        List<(string RelPath, string BackupPath, string DestPath)> backedUpOverwritten,
        List<(string RelPath, string BackupPath, string DestPath)> backedUpDeleted)
    {
        for (var i = createdFiles.Count - 1; i >= 0; i--)
            TryDeleteFile(createdFiles[i]);

        for (var i = backedUpOverwritten.Count - 1; i >= 0; i--)
        {
            var item = backedUpOverwritten[i];
            if (File.Exists(item.BackupPath))
                CopyViaTempAndReplace(item.BackupPath, item.DestPath);
        }

        for (var i = backedUpDeleted.Count - 1; i >= 0; i--)
        {
            var item = backedUpDeleted[i];
            if (File.Exists(item.BackupPath))
                CopyViaTempAndReplace(item.BackupPath, item.DestPath);
        }
    }

    private static void CopyViaTempAndReplace(string sourcePath, string destPath)
    {
        var destDir = Path.GetDirectoryName(destPath);
        if (!string.IsNullOrEmpty(destDir))
            Directory.CreateDirectory(destDir);

        var tempPath = $"{destPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(sourcePath, tempPath, overwrite: true);
            ClearReadOnlyIfPresent(destPath);
            File.Move(tempPath, destPath, overwrite: true);
        }
        finally
        {
            TryDeleteFile(tempPath);
        }
    }

    internal static void WriteJsonAtomically<T>(string path, T value)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var json = JsonSerializer.Serialize(value, InPlaceUpdateJson.Options);
        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            ClearReadOnlyIfPresent(path);
            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            TryDeleteFile(tempPath);
        }
    }

    private static void ClearReadOnlyIfPresent(string path)
    {
        try
        {
            if (!File.Exists(path))
                return;
            var attrs = File.GetAttributes(path);
            if ((attrs & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
        }
        catch
        {
            // Let the subsequent file op report any real permission issue.
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                ClearReadOnlyIfPresent(path);
                File.Delete(path);
            }
        }
        catch
        {
            // Ignore cleanup failure.
        }
    }

    internal static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Ignore cleanup failure.
        }
    }

    private static bool TryParseVersion(string? raw, out ParsedSemVer parsed)
    {
        parsed = default;
        var norm = NormalizeVersion(raw);
        if (string.IsNullOrEmpty(norm))
            return false;

        var m = SemVerPattern.Match(norm);
        if (!m.Success)
            return false;

        var major = int.Parse(m.Groups["major"].Value, CultureInfo.InvariantCulture);
        var minor = int.Parse(m.Groups["minor"].Value, CultureInfo.InvariantCulture);
        var patch = m.Groups["patch"].Success ? int.Parse(m.Groups["patch"].Value, CultureInfo.InvariantCulture) : 0;
        var build = m.Groups["build"].Success ? int.Parse(m.Groups["build"].Value, CultureInfo.InvariantCulture) : 0;
        var pre = m.Groups["pre"].Success
            ? m.Groups["pre"].Value.Split('.', StringSplitOptions.RemoveEmptyEntries)
            : Array.Empty<string>();

        parsed = new ParsedSemVer(major, minor, patch, build, pre);
        return true;
    }

    private readonly record struct ParsedSemVer(
        int Major,
        int Minor,
        int Patch,
        int Build,
        string[] Prerelease) : IComparable<ParsedSemVer>
    {
        public int CompareTo(ParsedSemVer other)
        {
            var c = Major.CompareTo(other.Major);
            if (c != 0) return c;
            c = Minor.CompareTo(other.Minor);
            if (c != 0) return c;
            c = Patch.CompareTo(other.Patch);
            if (c != 0) return c;
            c = Build.CompareTo(other.Build);
            if (c != 0) return c;

            var leftPre = Prerelease.Length > 0;
            var rightPre = other.Prerelease.Length > 0;
            if (!leftPre && !rightPre) return 0;
            if (!leftPre) return 1;
            if (!rightPre) return -1;

            var len = Math.Min(Prerelease.Length, other.Prerelease.Length);
            for (var i = 0; i < len; i++)
            {
                var a = Prerelease[i];
                var b = other.Prerelease[i];
                var aNum = int.TryParse(a, NumberStyles.None, CultureInfo.InvariantCulture, out var ai);
                var bNum = int.TryParse(b, NumberStyles.None, CultureInfo.InvariantCulture, out var bi);
                if (aNum && bNum)
                {
                    c = ai.CompareTo(bi);
                    if (c != 0) return c;
                }
                else if (aNum != bNum)
                {
                    return aNum ? -1 : 1;
                }
                else
                {
                    c = string.CompareOrdinal(a, b);
                    if (c != 0) return c;
                }
            }
            return Prerelease.Length.CompareTo(other.Prerelease.Length);
        }
    }
}
