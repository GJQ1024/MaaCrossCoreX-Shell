using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MFAAvalonia.Helper.Updater;

public sealed class InPlaceUpdater
{
    public const string DefaultManifestUrl =
        "https://github.com/GJQ1024/MaaCrossCoreX/releases/latest/download/update-manifest.json";

    private readonly string _installRoot;
    private readonly string _manifestUrl;
    private readonly InPlaceUpdateMirrorClient _mirrorClient;
    private readonly string? _fallbackLocalVersion;

    public InPlaceUpdater(
        string installRoot,
        string? manifestUrl = null,
        HttpClient? httpClient = null,
        string? fallbackLocalVersion = null,
        TimeSpan? manifestTimeout = null,
        TimeSpan? downloadIdleTimeout = null)
    {
        if (string.IsNullOrWhiteSpace(installRoot))
            throw new ArgumentException("installRoot 不能为空。", nameof(installRoot));

        _installRoot = Path.GetFullPath(installRoot);
        _manifestUrl = string.IsNullOrWhiteSpace(manifestUrl) ? DefaultManifestUrl : manifestUrl.Trim();
        _fallbackLocalVersion = fallbackLocalVersion;
        _mirrorClient = new InPlaceUpdateMirrorClient(
            httpClient ?? new HttpClient(),
            manifestTimeout,
            downloadIdleTimeout);
    }

    public string InstallRoot => _installRoot;
    public string ManifestUrl => _manifestUrl;

    public string GetLocalUnifiedVersion() =>
        InPlaceUpdatePlanner.ReadLocalUnifiedVersion(_installRoot, _fallbackLocalVersion);

    public static RecoveryResult RecoverPendingUpdate(string installRoot) =>
        InPlaceUpdatePlanner.RecoverPendingUpdate(installRoot);

    public static UpdateCompletedReceipt? TryReadCompletedReceipt(string installRoot, bool consume = false)
    {
        if (string.IsNullOrWhiteSpace(installRoot))
            return null;

        var path = Path.Combine(Path.GetFullPath(installRoot), "temp", "update-completed.json");
        if (!File.Exists(path))
            return null;

        try
        {
            var receipt = JsonSerializer.Deserialize<UpdateCompletedReceipt>(
                File.ReadAllText(path, Encoding.UTF8),
                InPlaceUpdateJson.Options);
            if (consume)
            {
                try { File.Delete(path); } catch { /* ignore */ }
            }
            return receipt;
        }
        catch
        {
            return null;
        }
    }

    public static UpdateFailedReceipt? TryReadFailedReceipt(string installRoot, bool consume = false)
    {
        if (string.IsNullOrWhiteSpace(installRoot))
            return null;

        var path = Path.Combine(Path.GetFullPath(installRoot), "temp", "update-failed.json");
        if (!File.Exists(path))
            return null;

        try
        {
            var receipt = JsonSerializer.Deserialize<UpdateFailedReceipt>(
                File.ReadAllText(path, Encoding.UTF8),
                InPlaceUpdateJson.Options);
            if (consume)
            {
                try { File.Delete(path); } catch { /* ignore */ }
            }
            return receipt;
        }
        catch
        {
            return null;
        }
    }

    public static UpdateCompletedReceipt? TryReadCompletedReceiptFromDirectory(string tempDirectory, bool consume = false)
    {
        if (string.IsNullOrWhiteSpace(tempDirectory))
            return null;

        var path = Path.Combine(Path.GetFullPath(tempDirectory), "update-completed.json");
        if (!File.Exists(path))
            return null;

        try
        {
            var receipt = JsonSerializer.Deserialize<UpdateCompletedReceipt>(
                File.ReadAllText(path, Encoding.UTF8),
                InPlaceUpdateJson.Options);
            if (consume)
            {
                try { File.Delete(path); } catch { /* ignore */ }
            }
            return receipt;
        }
        catch
        {
            if (consume)
            {
                try { File.Delete(path); } catch { /* ignore */ }
            }
            return null;
        }
    }

    public static UpdateFailedReceipt? TryReadFailedReceiptFromDirectory(string tempDirectory, bool consume = false)
    {
        if (string.IsNullOrWhiteSpace(tempDirectory))
            return null;

        var path = Path.Combine(Path.GetFullPath(tempDirectory), "update-failed.json");
        if (!File.Exists(path))
            return null;

        try
        {
            var receipt = JsonSerializer.Deserialize<UpdateFailedReceipt>(
                File.ReadAllText(path, Encoding.UTF8),
                InPlaceUpdateJson.Options);
            if (consume)
            {
                try { File.Delete(path); } catch { /* ignore */ }
            }
            return receipt;
        }
        catch
        {
            if (consume)
            {
                try { File.Delete(path); } catch { /* ignore */ }
            }
            return null;
        }
    }

    public async Task<UpdateCheckOutcome> CheckAsync(
        string? customMirrorPrefix = null,
        IReadOnlyList<string>? mirrorPrefixes = null,
        bool force = false,
        string? manifestUrlOverride = null,
        CancellationToken cancellationToken = default)
    {
        var localVersion = GetLocalUnifiedVersion();
        var targetManifestUrl = string.IsNullOrWhiteSpace(manifestUrlOverride) ? _manifestUrl : manifestUrlOverride.Trim();

        try
        {
            var fetched = await _mirrorClient.FetchManifestAsync(
                targetManifestUrl,
                customMirrorPrefix,
                mirrorPrefixes,
                cancellationToken).ConfigureAwait(false);

            var selection = InPlaceUpdatePlanner.SelectUpgradeAsset(fetched.Manifest, localVersion, force);
            return selection.Status switch
            {
                UpgradeSelectionStatus.UpToDate => new UpdateCheckOutcome(
                    UpdateCheckStatus.UpToDate,
                    selection.LocalVersion,
                    selection.RemoteVersion,
                    fetched.Manifest,
                    null,
                    UpdateApplyMode.Hot,
                    selection.Message,
                    fetched.SourceUrl,
                    fetched.Attempts),

                UpgradeSelectionStatus.UpdateAvailable => new UpdateCheckOutcome(
                    UpdateCheckStatus.UpdateAvailable,
                    selection.LocalVersion,
                    selection.RemoteVersion,
                    fetched.Manifest,
                    selection.SelectedAsset,
                    selection.SelectedAsset!.ApplyMode,
                    selection.Message,
                    fetched.SourceUrl,
                    fetched.Attempts),

                _ => new UpdateCheckOutcome(
                    UpdateCheckStatus.Unavailable,
                    selection.LocalVersion,
                    selection.RemoteVersion,
                    fetched.Manifest,
                    null,
                    UpdateApplyMode.Restart,
                    selection.Message,
                    fetched.SourceUrl,
                    fetched.Attempts),
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new UpdateCheckOutcome(
                UpdateCheckStatus.Error,
                localVersion,
                string.Empty,
                null,
                null,
                UpdateApplyMode.Restart,
                ex.Message);
        }
    }

    public async Task<StagedUpdateResult> DownloadAndStageAsync(
        SelectedUpgradeAsset asset,
        string? customMirrorPrefix = null,
        IReadOnlyList<string>? mirrorPrefixes = null,
        IProgress<UpdateProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(asset);

        var tempDir = Path.Combine(_installRoot, "temp");
        var stageDir = Path.Combine(tempDir, "inplace_stage");
        var backupDir = Path.Combine(tempDir, "inplace_backup");
        var zipFileName = string.IsNullOrWhiteSpace(asset.Name) ? "update-package.zip" : Path.GetFileName(asset.Name);
        var zipPath = Path.Combine(tempDir, zipFileName);

        Directory.CreateDirectory(tempDir);
        InPlaceUpdatePlanner.TryDeleteDirectory(stageDir);
        Directory.CreateDirectory(stageDir);

        var downloaded = await _mirrorClient.DownloadVerifiedAssetAsync(
            asset.Url,
            zipPath,
            asset.Sha256,
            asset.Size > 0 ? asset.Size : null,
            customMirrorPrefix,
            mirrorPrefixes,
            progress,
            cancellationToken).ConfigureAwait(false);

        progress?.Report(new UpdateProgress(100, "正在安全解压更新包…"));
        var extractedCount = ExtractZipSafely(downloaded.FilePath, stageDir, cancellationToken);

        return new StagedUpdateResult(downloaded.FilePath, stageDir, backupDir, extractedCount, downloaded.SourceUrl);
    }

    public HotApplyResult ExecuteHotApply(
        StagedUpdateResult staged,
        UpdateManifest manifest,
        SelectedUpgradeAsset asset,
        Action<string>? beforeApplyFileHook = null)
    {
        ArgumentNullException.ThrowIfNull(staged);
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(asset);

        return InPlaceUpdatePlanner.ApplyStageHot(
            _installRoot,
            staged.StageDir,
            staged.BackupDir,
            deletedPaths: asset.DeletedPaths,
            officialWhitelistHashes: manifest.ConfigPolicy?.OfficialWhitelistHashes,
            targetVersion: manifest.Version,
            beforeApplyFileHook: beforeApplyFileHook);
    }

    public PreparedRestartHandoff PrepareRestartHandoff(
        StagedUpdateResult staged,
        UpdateManifest manifest,
        SelectedUpgradeAsset asset,
        int waitPid,
        string? restartExe = null,
        IReadOnlyList<string>? restartArgs = null,
        int waitTimeoutSec = 45,
        string? tempBaseDir = null)
    {
        ArgumentNullException.ThrowIfNull(staged);
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(asset);

        var baseTemp = string.IsNullOrWhiteSpace(tempBaseDir) ? Path.GetTempPath() : Path.GetFullPath(tempBaseDir);
        var shortGuid = Guid.NewGuid().ToString("N")[..8];
        var workRoot = Path.Combine(baseTemp, $"mccx-updater-{shortGuid}");
        Directory.CreateDirectory(workRoot);

        // Always copy updater_apply.py to an isolated temp location so it cannot lock or overwrite itself.
        var stagedScript = Path.Combine(staged.StageDir, "tools", "updater_apply.py");
        var localScript = Path.Combine(_installRoot, "tools", "updater_apply.py");
        var sourceScript = File.Exists(stagedScript)
            ? stagedScript
            : File.Exists(localScript)
                ? localScript
                : throw new FileNotFoundException("未找到跨进程更新脚本 tools/updater_apply.py。", localScript);

        var isolatedScriptPath = Path.Combine(workRoot, "updater_apply.py");
        File.Copy(sourceScript, isolatedScriptPath, overwrite: true);

        var installPythonDir = Path.Combine(_installRoot, "python");
        var installPythonExe = Path.Combine(installPythonDir, "python.exe");
        if (!File.Exists(installPythonExe))
            throw new FileNotFoundException($"未找到内嵌 Python 解释器：{installPythonExe}", installPythonExe);

        string pythonExecutable;
        string? tempPythonRoot = null;
        if (asset.TouchesPython)
        {
            tempPythonRoot = Path.Combine(workRoot, "python");
            CopyDirectoryRecursive(installPythonDir, tempPythonRoot);
            pythonExecutable = Path.Combine(tempPythonRoot, "python.exe");
        }
        else
        {
            pythonExecutable = installPythonExe;
        }

        var plan = new PendingUpdatePlan
        {
            SchemaVersion = 1,
            InstallRoot = _installRoot,
            StageDir = staged.StageDir,
            BackupDir = staged.BackupDir,
            TargetVersion = InPlaceUpdatePlanner.NormalizeVersion(manifest.Version),
            WaitPid = waitPid,
            WaitTimeoutSec = waitTimeoutSec > 0 ? waitTimeoutSec : 45,
            RestartExe = restartExe,
            RestartArgs = restartArgs != null ? new List<string>(restartArgs) : [],
            DeletedPaths = asset.DeletedPaths != null ? new List<string>(asset.DeletedPaths) : [],
            OfficialWhitelistHashes = manifest.ConfigPolicy?.OfficialWhitelistHashes != null
                ? new List<string>(manifest.ConfigPolicy.OfficialWhitelistHashes)
                : [],
            TempPythonRoot = tempPythonRoot,
        };

        var pendingPath = Path.Combine(_installRoot, "temp", "pending-update.json");
        InPlaceUpdatePlanner.WriteJsonAtomically(pendingPath, plan);

        return new PreparedRestartHandoff(plan, pendingPath, pythonExecutable, isolatedScriptPath, workRoot);
    }

    public static Process LaunchExternalApplier(PreparedRestartHandoff handoff)
    {
        ArgumentNullException.ThrowIfNull(handoff);

        var psi = new ProcessStartInfo
        {
            FileName = handoff.PythonExecutable,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(handoff.ApplierScriptPath) ?? Path.GetTempPath(),
        };
        psi.ArgumentList.Add(handoff.ApplierScriptPath);
        psi.ArgumentList.Add("--plan");
        psi.ArgumentList.Add(handoff.PendingPlanPath);

        return Process.Start(psi)
            ?? throw new InvalidOperationException("拉起外部更新器进程失败。");
    }

    public static int ExtractZipSafely(string zipPath, string destinationDir, CancellationToken cancellationToken = default)
    {
        var fullDest = Path.GetFullPath(destinationDir);
        Directory.CreateDirectory(fullDest);

        var count = 0;
        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Skip directory entries.
            if (string.IsNullOrEmpty(entry.Name) && (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\')))
                continue;

            var relPosix = InPlaceUpdatePlanner.NormalizeRelativePosixPath(entry.FullName);
            var targetPath = InPlaceUpdatePlanner.ResolveSafeChildPath(fullDest, relPosix);
            var targetDir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(targetDir))
                Directory.CreateDirectory(targetDir);

            entry.ExtractToFile(targetPath, overwrite: true);
            count++;
        }
        return count;
    }

    private static void CopyDirectoryRecursive(string sourceDir, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(sourceDir, file);
            var dest = Path.Combine(destinationDir, rel);
            var destDir = Path.GetDirectoryName(dest);
            if (!string.IsNullOrEmpty(destDir))
                Directory.CreateDirectory(destDir);
            File.Copy(file, dest, overwrite: true);
        }
    }
}
