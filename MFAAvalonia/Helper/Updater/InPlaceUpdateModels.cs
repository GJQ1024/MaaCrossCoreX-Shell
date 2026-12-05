using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MFAAvalonia.Helper.Updater;

public static class InPlaceUpdateJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}

public sealed class UpdateManifest
{
    [JsonPropertyName("schema_version")]
    public int SchemaVersion { get; set; }

    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;

    [JsonPropertyName("published_at")]
    public string? PublishedAt { get; set; }

    [JsonPropertyName("notes_summary")]
    public string? NotesSummary { get; set; }

    [JsonPropertyName("repo")]
    public string? Repo { get; set; }

    [JsonPropertyName("release_tag")]
    public string? ReleaseTag { get; set; }

    [JsonPropertyName("full_package")]
    public PackageAssetInfo? FullPackage { get; set; }

    [JsonPropertyName("patches")]
    public List<PatchAssetInfo> Patches { get; set; } = [];

    [JsonPropertyName("config_policy")]
    public ConfigPolicyInfo? ConfigPolicy { get; set; }
}

public sealed class PackageAssetInfo
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("url")]
    public string Url { get; set; } = string.Empty;

    [JsonPropertyName("size")]
    public long Size { get; set; }

    [JsonPropertyName("sha256")]
    public string Sha256 { get; set; } = string.Empty;

    [JsonPropertyName("apply_mode")]
    public string ApplyMode { get; set; } = "restart";

    [JsonPropertyName("touches_python")]
    public bool TouchesPython { get; set; } = true;
}

public sealed class PatchAssetInfo
{
    [JsonPropertyName("from_version")]
    public string FromVersion { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("url")]
    public string Url { get; set; } = string.Empty;

    [JsonPropertyName("size")]
    public long Size { get; set; }

    [JsonPropertyName("sha256")]
    public string Sha256 { get; set; } = string.Empty;

    [JsonPropertyName("apply_mode")]
    public string ApplyMode { get; set; } = "restart";

    [JsonPropertyName("touches_python")]
    public bool TouchesPython { get; set; }

    [JsonPropertyName("deleted_paths")]
    public List<string> DeletedPaths { get; set; } = [];
}

public sealed class ConfigPolicyInfo
{
    [JsonPropertyName("official_whitelist_hashes")]
    public List<string> OfficialWhitelistHashes { get; set; } = [];
}

public sealed class PendingUpdatePlan
{
    [JsonPropertyName("schema_version")]
    public int SchemaVersion { get; set; } = 1;

    [JsonPropertyName("install_root")]
    public string InstallRoot { get; set; } = string.Empty;

    [JsonPropertyName("stage_dir")]
    public string StageDir { get; set; } = string.Empty;

    [JsonPropertyName("backup_dir")]
    public string BackupDir { get; set; } = string.Empty;

    [JsonPropertyName("target_version")]
    public string TargetVersion { get; set; } = string.Empty;

    [JsonPropertyName("wait_pid")]
    public int WaitPid { get; set; }

    [JsonPropertyName("wait_timeout_sec")]
    public int WaitTimeoutSec { get; set; } = 45;

    [JsonPropertyName("restart_exe")]
    public string? RestartExe { get; set; }

    [JsonPropertyName("restart_args")]
    public List<string> RestartArgs { get; set; } = [];

    [JsonPropertyName("deleted_paths")]
    public List<string> DeletedPaths { get; set; } = [];

    [JsonPropertyName("official_whitelist_hashes")]
    public List<string> OfficialWhitelistHashes { get; set; } = [];

    [JsonPropertyName("temp_python_root")]
    public string? TempPythonRoot { get; set; }
}

public sealed class UpdateCompletedReceipt
{
    [JsonPropertyName("schema_version")]
    public int SchemaVersion { get; set; } = 1;

    [JsonPropertyName("target_version")]
    public string TargetVersion { get; set; } = string.Empty;

    [JsonPropertyName("completed_at")]
    public string CompletedAt { get; set; } = string.Empty;

    [JsonPropertyName("updated_count")]
    public int UpdatedCount { get; set; }

    [JsonPropertyName("deleted_count")]
    public int DeletedCount { get; set; }

    [JsonPropertyName("whitelist_saved_as_new")]
    public bool WhitelistSavedAsNew { get; set; }
}

public sealed class UpdateFailedReceipt
{
    [JsonPropertyName("schema_version")]
    public int SchemaVersion { get; set; } = 1;

    [JsonPropertyName("stage")]
    public string Stage { get; set; } = string.Empty;

    [JsonPropertyName("error")]
    public string Error { get; set; } = string.Empty;
}

public enum UpdateAssetKind
{
    Patch,
    FullPackage,
}

public enum UpdateApplyMode
{
    Hot,
    Restart,
}

public enum UpgradeSelectionStatus
{
    UpToDate,
    UpdateAvailable,
    InvalidManifest,
}

public sealed record SelectedUpgradeAsset(
    UpdateAssetKind Kind,
    string Name,
    string Url,
    long Size,
    string Sha256,
    UpdateApplyMode ApplyMode,
    bool TouchesPython,
    IReadOnlyList<string> DeletedPaths,
    string? FromVersion = null);

public sealed record UpgradeSelectionResult(
    UpgradeSelectionStatus Status,
    string LocalVersion,
    string RemoteVersion,
    SelectedUpgradeAsset? SelectedAsset,
    string Message);

public enum ConfigPreservationAction
{
    Overwrite,
    WriteNew,
    WriteSidecarNew,
    Skip,
    IgnoreMetadata,
}

public sealed record HotApplyResult(
    int UpdatedCount,
    int DeletedCount,
    int SkippedCount,
    bool WhitelistSavedAsNew,
    string ReceiptPath);

public sealed record RecoveryResult(
    bool Recovered,
    int RestoredCount,
    string Message);

public enum UpdateCheckStatus
{
    UpToDate,
    UpdateAvailable,
    Unavailable,
    Error,
}

public sealed record UpdateCheckOutcome(
    UpdateCheckStatus Status,
    string LocalVersion,
    string RemoteVersion,
    UpdateManifest? Manifest,
    SelectedUpgradeAsset? SelectedAsset,
    UpdateApplyMode ApplyMode,
    string Message,
    string? ManifestSourceUrl = null,
    IReadOnlyList<MirrorAttempt>? Attempts = null);

public sealed record MirrorAttempt(
    string Url,
    bool Success,
    string Reason);

public sealed record ManifestFetchResult(
    UpdateManifest Manifest,
    string SourceUrl,
    IReadOnlyList<MirrorAttempt> Attempts);

public sealed record VerifiedDownloadResult(
    string FilePath,
    long Bytes,
    string Sha256,
    string SourceUrl,
    IReadOnlyList<MirrorAttempt> Attempts);

public sealed record UpdateProgress(
    double Percent,
    string Status);

public sealed record StagedUpdateResult(
    string ZipPath,
    string StageDir,
    string BackupDir,
    int ExtractedFileCount,
    string SourceUrl);

public sealed record PreparedRestartHandoff(
    PendingUpdatePlan Plan,
    string PendingPlanPath,
    string PythonExecutable,
    string ApplierScriptPath,
    string? TempWorkRoot);
