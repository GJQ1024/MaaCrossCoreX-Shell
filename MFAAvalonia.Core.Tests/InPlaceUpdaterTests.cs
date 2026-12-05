using MFAAvalonia.Helper.Updater;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace MFAAvalonia.Core.Tests;

public class InPlaceUpdaterTests : IDisposable
{
    private readonly string _tempRoot;

    public InPlaceUpdaterTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "mccx-inplace-tests-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
            // Ignore cleanup errors on Windows.
        }
    }

    private string CreateSubDir(string name)
    {
        var dir = Path.Combine(_tempRoot, name);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string Sha256Hex(byte[] data) =>
        Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    private static string Sha256Hex(string utf8Text) =>
        Sha256Hex(Encoding.UTF8.GetBytes(utf8Text));

    private static void WriteFile(string root, string relPath, string content)
    {
        var full = Path.Combine(root, relPath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static byte[] CreateZipBytes(Dictionary<string, string> entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var entry = zip.CreateEntry(name);
                using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                writer.Write(content);
            }
        }
        return ms.ToArray();
    }

    #region Version & Asset Selection

    [Theory]
    [InlineData("v1.0.9", "1.0.9")]
    [InlineData("V1.0.10-rc.1", "1.0.10-rc.1")]
    [InlineData("  1.2.3  ", "1.2.3")]
    public void NormalizeVersion_StripsLeadingVAndWhitespace(string input, string expected)
    {
        Assert.Equal(expected, InPlaceUpdatePlanner.NormalizeVersion(input));
    }

    [Theory]
    [InlineData("1.0.9", "1.0.10", -1)]
    [InlineData("v1.0.10-rc.1", "1.0.10", -1)]
    [InlineData("1.0.10-rc.1", "1.0.10-rc.2", -1)]
    [InlineData("v1.0.10", "1.0.10", 0)]
    [InlineData("1.0.11", "1.0.10", 1)]
    [InlineData("1.0.10.1", "1.0.10", 1)]
    public void TryCompareVersion_HandlesSemVerAndPrerelease(string left, string right, int expectedSign)
    {
        Assert.True(InPlaceUpdatePlanner.TryCompareVersion(left, right, out var cmp));
        Assert.Equal(expectedSign, Math.Sign(cmp));
    }

    [Fact]
    public void ReadLocalUnifiedVersion_PrefersInterfaceJsonAndFallsBackToAssembly()
    {
        var install = CreateSubDir("ver_install");
        Assert.Equal("2.14.0", InPlaceUpdatePlanner.ReadLocalUnifiedVersion(install, "v2.14.0"));

        WriteFile(install, "interface.json", """{"version": "v1.0.9", "name": "MCCX"}""");
        Assert.Equal("1.0.9", InPlaceUpdatePlanner.ReadLocalUnifiedVersion(install, "2.14.0"));
    }

    [Fact]
    public void SelectUpgradeAsset_PicksMatchingPatchOrFallsBackToFull()
    {
        var patchHash = Sha256Hex("patch");
        var fullHash = Sha256Hex("full");
        var manifest = new UpdateManifest
        {
            SchemaVersion = 1,
            Version = "1.0.10",
            FullPackage = new PackageAssetInfo
            {
                Name = "MaaCrossCoreX-win-x64-v1.0.10.zip",
                Url = "https://github.com/GJQ1024/MaaCrossCoreX/releases/download/v1.0.10/MaaCrossCoreX-win-x64-v1.0.10.zip",
                Size = 280_000_000,
                Sha256 = fullHash,
                ApplyMode = "restart",
                TouchesPython = true,
            },
            Patches =
            [
                new PatchAssetInfo
                {
                    FromVersion = "v1.0.9",
                    Name = "MaaCrossCoreX-patch-v1.0.9-to-v1.0.10.zip",
                    Url = "https://github.com/GJQ1024/MaaCrossCoreX/releases/download/v1.0.10/MaaCrossCoreX-patch-v1.0.9-to-v1.0.10.zip",
                    Size = 5_000_000,
                    Sha256 = patchHash,
                    ApplyMode = "hot",
                    TouchesPython = false,
                    DeletedPaths = ["resource/old.json"],
                }
            ],
        };

        var from109 = InPlaceUpdatePlanner.SelectUpgradeAsset(manifest, "1.0.9");
        Assert.Equal(UpgradeSelectionStatus.UpdateAvailable, from109.Status);
        Assert.NotNull(from109.SelectedAsset);
        Assert.Equal(UpdateAssetKind.Patch, from109.SelectedAsset.Kind);
        Assert.Equal(UpdateApplyMode.Hot, from109.SelectedAsset.ApplyMode);
        Assert.False(from109.SelectedAsset.TouchesPython);
        Assert.Equal(["resource/old.json"], from109.SelectedAsset.DeletedPaths);

        var from107 = InPlaceUpdatePlanner.SelectUpgradeAsset(manifest, "1.0.7");
        Assert.Equal(UpgradeSelectionStatus.UpdateAvailable, from107.Status);
        Assert.Equal(UpdateAssetKind.FullPackage, from107.SelectedAsset!.Kind);
        Assert.Equal(UpdateApplyMode.Restart, from107.SelectedAsset.ApplyMode);
        Assert.True(from107.SelectedAsset.TouchesPython);

        var same = InPlaceUpdatePlanner.SelectUpgradeAsset(manifest, "v1.0.10");
        Assert.Equal(UpgradeSelectionStatus.UpToDate, same.Status);
        Assert.Null(same.SelectedAsset);

        var forced = InPlaceUpdatePlanner.SelectUpgradeAsset(manifest, "v1.0.10", force: true);
        Assert.Equal(UpgradeSelectionStatus.UpdateAvailable, forced.Status);
        Assert.Equal(UpdateAssetKind.FullPackage, forced.SelectedAsset!.Kind);
    }

    [Fact]
    public void ClassifyApplyMode_DetectsBinaryAndPythonChanges()
    {
        Assert.Equal(UpdateApplyMode.Hot, InPlaceUpdatePlanner.ClassifyApplyMode(["resource/base/pipeline/a.json", "agent/main.py", "interface.json"]));
        Assert.Equal(UpdateApplyMode.Restart, InPlaceUpdatePlanner.ClassifyApplyMode(["resource/a.json", "MaaCrossCoreX.exe"]));
        Assert.Equal(UpdateApplyMode.Restart, InPlaceUpdatePlanner.ClassifyApplyMode(["libs/MFAAvalonia.Core.dll"]));
        Assert.Equal(UpdateApplyMode.Restart, InPlaceUpdatePlanner.ClassifyApplyMode(["runtimes/win-x64/native/MaaFramework.dll"]));
        Assert.Equal(UpdateApplyMode.Restart, InPlaceUpdatePlanner.ClassifyApplyMode(["MaaAgentBinary/x.bin"]));
        Assert.Equal(UpdateApplyMode.Restart, InPlaceUpdatePlanner.ClassifyApplyMode(["python/Lib/site-packages/foo.py"]));

        Assert.False(InPlaceUpdatePlanner.TouchesPython(["agent/main.py", "tools/updater_apply.py"]));
        Assert.True(InPlaceUpdatePlanner.TouchesPython(["python/python312.dll"]));
    }

    #endregion

    #region Mirror URL Building, Failover & SHA-256 Gate

    [Fact]
    public void BuildCandidateUrls_OrdersCustomDirectAndBuiltinsForGitHub()
    {
        var ghUrl = "https://github.com/GJQ1024/MaaCrossCoreX/releases/latest/download/update-manifest.json";
        var candidates = InPlaceUpdateMirrorClient.BuildCandidateUrls(
            ghUrl,
            "https://my-mirror.example.com/",
            ["https://ghfast.top/", "https://gh-proxy.com/"]);

        Assert.Equal(
            [
                "https://my-mirror.example.com/" + ghUrl,
                ghUrl,
                "https://ghfast.top/" + ghUrl,
                "https://gh-proxy.com/" + ghUrl,
            ],
            candidates);

        var templateCandidates = InPlaceUpdateMirrorClient.BuildCandidateUrls(
            ghUrl,
            "https://proxy.example.com/fetch?target={url}",
            ["https://ghfast.top/"]);

        Assert.Equal("https://proxy.example.com/fetch?target=" + ghUrl, templateCandidates[0]);
    }

    [Fact]
    public void BuildCandidateUrls_DoesNotWrapLocalhostWithPublicMirrors()
    {
        var localUrl = "http://127.0.0.1:18080/update-manifest.json";
        var plain = InPlaceUpdateMirrorClient.BuildCandidateUrls(localUrl, null);
        Assert.Equal([localUrl], plain);

        var withLocalMirror = InPlaceUpdateMirrorClient.BuildCandidateUrls(localUrl, "http://127.0.0.1:18080/bad-mirror/");
        Assert.Equal(["http://127.0.0.1:18080/bad-mirror/" + localUrl, localUrl], withLocalMirror);
    }

    [Fact]
    public async Task FetchManifestAsync_RejectsHtmlErrorPageAndFailsOverToGoodMirror()
    {
        var fullHash = Sha256Hex("valid-full-zip");
        var validManifestJson = JsonSerializer.Serialize(new UpdateManifest
        {
            SchemaVersion = 1,
            Version = "1.0.10",
            FullPackage = new PackageAssetInfo
            {
                Name = "full.zip",
                Url = "https://github.com/GJQ1024/MaaCrossCoreX/releases/download/v1.0.10/full.zip",
                Size = 14,
                Sha256 = fullHash,
            },
        }, InPlaceUpdateJson.Options);

        var handler = new StubHttpMessageHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.StartsWith("https://bad-mirror.test/", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("<html><body>502 Bad Gateway</body></html>", Encoding.UTF8, "text/html")
                };
            }
            if (url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.BadGateway);
            }
            if (url.StartsWith("https://good-mirror.test/", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(validManifestJson, Encoding.UTF8, "application/json")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var http = new HttpClient(handler);
        var client = new InPlaceUpdateMirrorClient(http);

        var result = await client.FetchManifestAsync(
            "https://github.com/GJQ1024/MaaCrossCoreX/releases/latest/download/update-manifest.json",
            customMirrorPrefix: "https://bad-mirror.test/",
            mirrorPrefixes: ["https://good-mirror.test/"],
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("1.0.10", result.Manifest.Version);
        Assert.StartsWith("https://good-mirror.test/", result.SourceUrl);
        Assert.Equal(3, result.Attempts.Count);
        Assert.False(result.Attempts[0].Success);
        Assert.False(result.Attempts[1].Success);
        Assert.True(result.Attempts[2].Success);
    }

    [Fact]
    public async Task DownloadVerifiedAssetAsync_RejectsTamperedPayloadBySha256AndFailsOverToGoodMirror()
    {
        var goodPayload = Encoding.UTF8.GetBytes("authentic-zip-bytes-1234567890");
        var goodSha = Sha256Hex(goodPayload);
        var badPayload = Encoding.UTF8.GetBytes("<html>poisoned-mirror-response</html>");

        var handler = new StubHttpMessageHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.StartsWith("https://poisoned.test/", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(badPayload)
                };
            }
            if (url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }
            if (url.StartsWith("https://clean.test/", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(goodPayload)
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var http = new HttpClient(handler);
        var client = new InPlaceUpdateMirrorClient(http);
        var destPath = Path.Combine(CreateSubDir("dl"), "patch.zip");

        var reported = new List<UpdateProgress>();
        var progress = new Progress<UpdateProgress>(p => reported.Add(p));

        var result = await client.DownloadVerifiedAssetAsync(
            "https://github.com/GJQ1024/MaaCrossCoreX/releases/download/v1.0.10/patch.zip",
            destPath,
            expectedSha256: goodSha,
            expectedSize: goodPayload.Length,
            customMirrorPrefix: "https://poisoned.test/",
            mirrorPrefixes: ["https://clean.test/"],
            progress: progress,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(destPath, result.FilePath);
        Assert.Equal(goodSha, result.Sha256);
        Assert.Equal(goodPayload, await File.ReadAllBytesAsync(destPath, TestContext.Current.CancellationToken));
        Assert.Equal(3, result.Attempts.Count);
        Assert.Contains("SHA-256", result.Attempts[0].Reason, StringComparison.OrdinalIgnoreCase);
        Assert.True(result.Attempts[2].Success);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(destPath)!, "*.part"));
    }

    #endregion

    #region 3-Tier Config Protection & Hot Apply / Rollback / Recovery

    [Fact]
    public void ClassifyConfigAction_EnforcesAllThreeTiersAndPathSafety()
    {
        var install = CreateSubDir("cfg_tiers");
        WriteFile(install, "config/config.json", """{"user":true}""");
        WriteFile(install, "config/arena_settings.json", """{"custom":1}""");
        WriteFile(install, "appsettings.json", """{"custom":true}""");

        string[] tier1Paths =
        [
            "config/config.json",
            "config/device_identity.json",
            "config/maa_option.json",
            "config/instances/default.json",
            "config/resource_stats/stats.json",
            "config/task_memory/mem.json",
            "task_memory.json",
            "jdc_state.json",
            "config/job_next/state.json",
            "config/alien_shop_week_2026w49.json",
            "config/chip_synth_filter_1.json",
            "config/limited_trade_1.json",
            "logs/app.log",
            "debug/shot.png",
            "backup/old.zip",
            "temp/foo.tmp",
            "screenshots/1.png",
            "sandbox/test.txt",
            "appsettings.json",
        ];
        foreach (var p in tier1Paths)
        {
            Assert.Equal(ConfigPreservationAction.Skip, InPlaceUpdatePlanner.ClassifyConfigAction(p, install, []));
            Assert.True(InPlaceUpdatePlanner.IsProtectedFromDeletion(p));
        }

        File.Delete(Path.Combine(install, "appsettings.json"));
        Assert.Equal(ConfigPreservationAction.WriteNew, InPlaceUpdatePlanner.ClassifyConfigAction("appsettings.json", install, []));

        Assert.Equal(ConfigPreservationAction.Skip, InPlaceUpdatePlanner.ClassifyConfigAction("config/arena_settings.json", install, []));
        Assert.Equal(ConfigPreservationAction.WriteNew, InPlaceUpdatePlanner.ClassifyConfigAction("config/chip_target.json", install, []));
        Assert.True(InPlaceUpdatePlanner.IsProtectedFromDeletion("config/arena_settings.json"));

        var officialLf = "{\"items\":[\"A\"]}\n";
        var officialHash = Sha256Hex(officialLf);
        var officialBomCrlfBytes = new byte[] { 0xEF, 0xBB, 0xBF }
            .Concat(Encoding.UTF8.GetBytes("{\"items\":[\"A\"]}\r\n"))
            .ToArray();

        Assert.Equal(ConfigPreservationAction.Overwrite,
            InPlaceUpdatePlanner.ClassifyConfigAction("config/purchase_whitelist.json", install, [officialHash]));

        File.WriteAllBytes(Path.Combine(install, "config", "purchase_whitelist.json"), officialBomCrlfBytes);
        Assert.Equal(ConfigPreservationAction.Overwrite,
            InPlaceUpdatePlanner.ClassifyConfigAction("config/purchase_whitelist.json", install, [officialHash]));

        WriteFile(install, "config/purchase_whitelist.json", "{\"items\":[\"A\",\"MY_CUSTOM\"]}\n");
        Assert.Equal(ConfigPreservationAction.WriteSidecarNew,
            InPlaceUpdatePlanner.ClassifyConfigAction("config/purchase_whitelist.json", install, [officialHash]));

        Assert.Equal(ConfigPreservationAction.IgnoreMetadata,
            InPlaceUpdatePlanner.ClassifyConfigAction("patch-meta.json", install, []));

        Assert.Throws<InvalidOperationException>(() => InPlaceUpdatePlanner.ClassifyConfigAction("../escape.txt", install, []));
        Assert.Throws<InvalidOperationException>(() => InPlaceUpdatePlanner.ClassifyConfigAction("/etc/passwd", install, []));
    }

    [Fact]
    public void ApplyStageHot_UpdatesFilesProtectsConfigsAndWritesReceipt()
    {
        var install = CreateSubDir("hot_install");
        var stage = CreateSubDir("hot_stage");
        var backup = Path.Combine(install, "temp", "inplace_backup");

        WriteFile(install, "interface.json", """{"version":"1.0.9"}""");
        WriteFile(install, "resource/obsolete.json", "old");
        WriteFile(install, "config/config.json", """{"token":"SECRET_USER_CONFIG"}""");
        WriteFile(install, "config/arena_settings.json", """{"rank":1}""");
        WriteFile(install, "config/purchase_whitelist.json", """{"custom":true}""");

        WriteFile(stage, "interface.json", """{"version":"1.0.10"}""");
        WriteFile(stage, "agent/new_action.py", "print('ok')");
        WriteFile(stage, "config/config.json", """{"token":"DEFAULT_EMPTY"}""");
        WriteFile(stage, "config/arena_settings.json", """{"rank":999}""");
        WriteFile(stage, "config/chip_target.json", """{"default_chip":true}""");
        WriteFile(stage, "config/purchase_whitelist.json", """{"official":"v2"}""");
        WriteFile(stage, "patch-meta.json", """{"meta":true}""");

        var result = InPlaceUpdatePlanner.ApplyStageHot(
            install,
            stage,
            backup,
            deletedPaths: ["resource/obsolete.json", "config/config.json"],
            officialWhitelistHashes: [Sha256Hex("""{"official":"v1"}""")],
            targetVersion: "1.0.10");

        Assert.Equal("""{"version":"1.0.10"}""", File.ReadAllText(Path.Combine(install, "interface.json")));
        Assert.Equal("print('ok')", File.ReadAllText(Path.Combine(install, "agent", "new_action.py")));
        Assert.False(File.Exists(Path.Combine(install, "resource", "obsolete.json")));
        Assert.Equal("""{"token":"SECRET_USER_CONFIG"}""", File.ReadAllText(Path.Combine(install, "config", "config.json")));
        Assert.Equal("""{"rank":1}""", File.ReadAllText(Path.Combine(install, "config", "arena_settings.json")));
        Assert.Equal("""{"default_chip":true}""", File.ReadAllText(Path.Combine(install, "config", "chip_target.json")));
        Assert.Equal("""{"custom":true}""", File.ReadAllText(Path.Combine(install, "config", "purchase_whitelist.json")));
        Assert.Equal("""{"official":"v2"}""", File.ReadAllText(Path.Combine(install, "config", "purchase_whitelist.json.new")));
        Assert.True(result.WhitelistSavedAsNew);
        Assert.False(File.Exists(Path.Combine(install, "patch-meta.json")));
        Assert.Equal(1, result.DeletedCount);
        Assert.False(Directory.Exists(stage));
        Assert.False(Directory.Exists(backup));

        var receiptPath = Path.Combine(install, "temp", "update-completed.json");
        Assert.True(File.Exists(receiptPath));
        var receipt = JsonSerializer.Deserialize<UpdateCompletedReceipt>(File.ReadAllText(receiptPath), InPlaceUpdateJson.Options);
        Assert.NotNull(receipt);
        Assert.Equal("1.0.10", receipt.TargetVersion);
        Assert.True(receipt.WhitelistSavedAsNew);
    }

    [Fact]
    public void ApplyStageHot_RollsBackCompletelyOnMidFlightFailure()
    {
        var install = CreateSubDir("rollback_install");
        var stage = CreateSubDir("rollback_stage");
        var backup = Path.Combine(install, "temp", "inplace_backup");

        WriteFile(install, "a_existing.txt", "original-a");
        WriteFile(install, "b_existing.txt", "original-b");

        WriteFile(stage, "a_existing.txt", "new-a");
        WriteFile(stage, "b_existing.txt", "new-b");
        WriteFile(stage, "c_newfile.txt", "new-c");

        Assert.Throws<IOException>(() => InPlaceUpdatePlanner.ApplyStageHot(
            install,
            stage,
            backup,
            deletedPaths: null,
            officialWhitelistHashes: null,
            targetVersion: "1.0.10",
            beforeApplyFileHook: rel =>
            {
                if (rel == "c_newfile.txt")
                    throw new IOException("Simulated disk write failure");
            }));

        Assert.Equal("original-a", File.ReadAllText(Path.Combine(install, "a_existing.txt")));
        Assert.Equal("original-b", File.ReadAllText(Path.Combine(install, "b_existing.txt")));
        Assert.False(File.Exists(Path.Combine(install, "c_newfile.txt")));
    }

    [Fact]
    public void RecoverPendingUpdate_RestoresFromBackupWhenInterruptedWithoutCompletedReceipt()
    {
        var install = CreateSubDir("recover_install");
        var stage = Path.Combine(install, "temp", "inplace_stage");
        var backup = Path.Combine(install, "temp", "inplace_backup");

        WriteFile(install, "interface.json", """{"version":"corrupt-half-applied"}""");
        WriteFile(stage, "interface.json", """{"version":"1.0.10"}""");
        WriteFile(backup, "overwritten/interface.json", """{"version":"1.0.9"}""");
        WriteFile(backup, "deleted/resource/kept.json", "restored-content");

        var plan = new PendingUpdatePlan
        {
            SchemaVersion = 1,
            InstallRoot = install,
            StageDir = stage,
            BackupDir = backup,
            TargetVersion = "1.0.10",
            WaitPid = 99999,
            WaitTimeoutSec = 45,
        };
        WriteFile(install, "temp/pending-update.json", JsonSerializer.Serialize(plan, InPlaceUpdateJson.Options));

        var outcome = InPlaceUpdatePlanner.RecoverPendingUpdate(install);
        Assert.True(outcome.Recovered);
        Assert.Equal(2, outcome.RestoredCount);
        Assert.Equal("""{"version":"1.0.9"}""", File.ReadAllText(Path.Combine(install, "interface.json")));
        Assert.Equal("restored-content", File.ReadAllText(Path.Combine(install, "resource", "kept.json")));
        Assert.False(File.Exists(Path.Combine(install, "temp", "pending-update.json")));
        Assert.False(Directory.Exists(stage));
        Assert.False(Directory.Exists(backup));
        Assert.True(File.Exists(Path.Combine(install, "temp", "update-failed.json")));
    }

    #endregion

    #region Orchestrator & Restart Handoff Contract

    [Fact]
    public async Task InPlaceUpdater_DownloadStageAndPrepareRestartHandoff_MatchesCrossLanguageContract()
    {
        var install = CreateSubDir("handoff_install");
        var tempBase = CreateSubDir("handoff_temp");
        WriteFile(install, "interface.json", """{"version":"1.0.9"}""");
        WriteFile(install, "python/python.exe", "fake-python-exe");
        WriteFile(install, "python/Lib/site.py", "fake-site");
        WriteFile(install, "tools/updater_apply.py", "print('apply')");

        var zipBytes = CreateZipBytes(new Dictionary<string, string>
        {
            ["interface.json"] = """{"version":"1.0.10"}""",
            ["MaaCrossCoreX.exe"] = "new-exe-bytes",
            ["tools/updater_apply.py"] = "print('apply-v2')",
        });
        var zipSha = Sha256Hex(zipBytes);

        var manifest = new UpdateManifest
        {
            SchemaVersion = 1,
            Version = "1.0.10",
            FullPackage = new PackageAssetInfo
            {
                Name = "MaaCrossCoreX-win-x64-v1.0.10.zip",
                Url = "http://127.0.0.1:19999/full.zip",
                Size = zipBytes.Length,
                Sha256 = zipSha,
                ApplyMode = "restart",
                TouchesPython = true,
            },
            ConfigPolicy = new ConfigPolicyInfo
            {
                OfficialWhitelistHashes = ["abc123"],
            },
        };
        var manifestJson = JsonSerializer.Serialize(manifest, InPlaceUpdateJson.Options);

        var handler = new StubHttpMessageHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.EndsWith("update-manifest.json", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(manifestJson, Encoding.UTF8, "application/json") };
            if (url.EndsWith("full.zip", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var http = new HttpClient(handler);
        var updater = new InPlaceUpdater(install, "http://127.0.0.1:19999/update-manifest.json", http);

        var check = await updater.CheckAsync(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, check.Status);
        Assert.Equal("1.0.9", check.LocalVersion);
        Assert.Equal("1.0.10", check.RemoteVersion);
        Assert.Equal(UpdateApplyMode.Restart, check.ApplyMode);

        var staged = await updater.DownloadAndStageAsync(check.SelectedAsset!, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(3, staged.ExtractedFileCount);
        Assert.True(File.Exists(Path.Combine(staged.StageDir, "MaaCrossCoreX.exe")));

        var handoffWithPy = updater.PrepareRestartHandoff(
            staged,
            check.Manifest!,
            check.SelectedAsset!,
            waitPid: 12345,
            restartExe: Path.Combine(install, "MaaCrossCoreX.exe"),
            restartArgs: ["--minimized"],
            tempBaseDir: tempBase);

        Assert.True(File.Exists(handoffWithPy.PendingPlanPath));
        Assert.True(File.Exists(handoffWithPy.ApplierScriptPath));
        Assert.Contains("apply-v2", File.ReadAllText(handoffWithPy.ApplierScriptPath));
        Assert.NotNull(handoffWithPy.Plan.TempPythonRoot);
        Assert.True(File.Exists(handoffWithPy.PythonExecutable));
        Assert.StartsWith(tempBase, handoffWithPy.PythonExecutable, StringComparison.OrdinalIgnoreCase);

        using var doc = JsonDocument.Parse(File.ReadAllText(handoffWithPy.PendingPlanPath));
        var root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("schema_version").GetInt32());
        Assert.Equal(install, root.GetProperty("install_root").GetString());
        Assert.Equal(staged.StageDir, root.GetProperty("stage_dir").GetString());
        Assert.Equal(staged.BackupDir, root.GetProperty("backup_dir").GetString());
        Assert.Equal("1.0.10", root.GetProperty("target_version").GetString());
        Assert.Equal(12345, root.GetProperty("wait_pid").GetInt32());
        Assert.Equal(45, root.GetProperty("wait_timeout_sec").GetInt32());
        Assert.Equal(Path.Combine(install, "MaaCrossCoreX.exe"), root.GetProperty("restart_exe").GetString());
        Assert.Equal("--minimized", root.GetProperty("restart_args")[0].GetString());
        Assert.Equal("abc123", root.GetProperty("official_whitelist_hashes")[0].GetString());
        Assert.Equal(handoffWithPy.Plan.TempPythonRoot, root.GetProperty("temp_python_root").GetString());

        var noPyAsset = check.SelectedAsset! with { TouchesPython = false };
        var handoffNoPy = updater.PrepareRestartHandoff(
            staged,
            check.Manifest!,
            noPyAsset,
            waitPid: 12345,
            tempBaseDir: tempBase);

        Assert.Null(handoffNoPy.Plan.TempPythonRoot);
        Assert.Equal(Path.Combine(install, "python", "python.exe"), handoffNoPy.PythonExecutable);
    }

    #endregion

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(responder(request));
        }
    }
}
