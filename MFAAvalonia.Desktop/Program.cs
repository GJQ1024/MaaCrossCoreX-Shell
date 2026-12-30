using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using MaaFramework.Binding;
using MFAAvalonia;
using MFAAvalonia.Extensions.MaaFW;
using MFAAvalonia.Helper;
using MFAAvalonia.ViewModels.Windows;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MFAAvalonia.Desktop;

sealed class Program
{
    /// <summary>
    /// 主窗口关闭后的强制退出超时时间（毫秒）
    /// </summary>
    private const int ForceExitTimeoutMs = 5000;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int MessageBox(IntPtr hWnd, string lpText, string lpCaption, uint uType);

    [STAThread]
    public static int Main(string[] args)
    {
        // 隐藏的离线参数导出开关，必须在 AppPaths / Avalonia 初始化前解析。
        TaskParamDump.TryParseArguments(args);

        var waitArgumentIndex = Array.FindIndex(args, argument => argument.StartsWith("--wait-for-process-exit=", StringComparison.Ordinal));
        if (waitArgumentIndex >= 0)
        {
            var pidText = args[waitArgumentIndex]["--wait-for-process-exit=".Length..];
            args = args.Where((_, index) => index != waitArgumentIndex).ToArray();
            if (int.TryParse(pidText, out var processId))
            {
                try
                {
                    using var previousProcess = Process.GetProcessById(processId);
                    previousProcess.WaitForExit();
                }
                catch (ArgumentException)
                {
                    // The previous process already exited.
                }
            }
        }

        // 快速识别参数：用于更新时判断该可执行文件是否为 MaaCrossCoreX
        if (args.Length > 0 && args[0] == "--identify")
        {
            Console.Write("MaaCrossCoreX");
            return 0;
        }

        if (args.Length > 0 && args[0] == "--headless-inplace-update")
        {
            return RunHeadlessInPlaceUpdate();
        }

        if (AppRuntime.IsHelpRequested(args))
        {
            Console.Write(AppRuntime.GetHelpText(Environment.ProcessPath));
            return 0;
        }

        try
        {
            var executablePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "MaaCrossCoreX.exe");
            var instanceKey = AppRuntime.CreateInstanceKey(executablePath);
            if (TaskParamDump.IsRequested)
                instanceKey += "-paramdump";
            AppRuntime.Initialize(args, instanceKey);
            TelemetryService.InitializeBootstrapFromInterface(AppContext.BaseDirectory);

            if (!TaskParamDump.IsRequested && !AppRuntime.IsNewInstance && AppRuntime.TryForwardLaunchCommand())
            {
                AppRuntime.ReleaseMutex();
                return 0;
            }

            if (!TaskParamDump.IsRequested && !AppRuntime.IsNewInstance)
                _ = AppRuntime.TryRecoverUnresponsiveInstance();

            CheckSkiaAvailability();

            if (IsRunningInTemp())
            {
                App.IsTempDirMode = true;
            }

            LoggerHelper.InitializeLogger();
            Directory.SetCurrentDirectory(AppContext.BaseDirectory);
            PendingUpdateDeletionHelper.ProcessPendingDirectories();
            try
            {
                var recovery = MFAAvalonia.Helper.Updater.InPlaceUpdater.RecoverPendingUpdate(AppContext.BaseDirectory);
                if (recovery.Recovered)
                {
                    LoggerHelper.Warning($"启动恢复已完成未竟的原地升级回滚：{recovery.Message}");
                }
            }
            catch (Exception ex)
            {
                LoggerHelper.Error($"启动检查未完成原地升级计划失败：{ex.Message}", ex);
            }

            // 当前实例选中的控制器声明了 permission_required（如 PC 客户端 Win32）且本进程未提权时，
            // 在创建主窗口前自动请求 UAC 并以管理员身份重启；取消 UAC 不阻断启动，开始任务前还会再检查一次。
            if (!TaskParamDump.IsRequested
                && AppRuntime.IsNewInstance
                && OperatingSystem.IsWindows()
                && !AdminHelper.IsRunningAsAdministrator()
                && AdminElevationPolicy.CurrentControllerRequiresAdministrator(AppContext.BaseDirectory, AppRuntime.RequestedInstance))
            {
                LoggerHelper.Info("当前实例的控制器需要管理员权限，正在以管理员身份重启");
                if (AdminHelper.RestartAsAdministrator())
                {
                    AppRuntime.ReleaseMutex();
                    return 0;
                }
                LoggerHelper.Warning("自动以管理员身份重启未成功，继续以当前权限启动");
            }
#if DEBUG
            // Debug must load freshly built managed assemblies from the output root.
            // Falling back to libs can silently run stale Markdown/UI binaries.
            PrivatePathHelper.SetupNativeLibraryResolver(enableManagedLibraryResolver: false);
#else
            PrivatePathHelper.CleanupDuplicateLibraries(AppContext.BaseDirectory, AppContext.GetData("SubdirectoriesToProbe") as string);
            PrivatePathHelper.SetupNativeLibraryResolver();
#endif

            List<string> resultDirectories = new();

            string baseDirectory = AppContext.BaseDirectory;

            string runtimesPath = Path.Combine(baseDirectory, "runtimes");

            if (!Directory.Exists(runtimesPath))
            {
                try
                {
                    LoggerHelper.Warning("runtimes文件夹不存在");
                }
                catch
                {
                }
            }
            else
            {
                var maaFiles = Directory.EnumerateFiles(
                    runtimesPath,
                    "*MaaFramework*",
                    SearchOption.AllDirectories
                );

                foreach (var filePath in maaFiles)
                {
                    var fileDirectory = Path.GetDirectoryName(filePath) ?? string.Empty;
                    if (!resultDirectories.Contains(fileDirectory) && fileDirectory.Contains(VersionChecker.GetNormalizedArchitecture()))
                    {
                        resultDirectories.Add(fileDirectory);
                    }
                }
                try
                {
                    LoggerHelper.Info($"检测到 MaaFramework 运行时目录：数量={resultDirectories.Count}，路径=[{string.Join(", ", resultDirectories)}]");
                }
                catch
                {
                }
                NativeBindingContext.AppendNativeLibrarySearchPaths(resultDirectories);
            }

            try
            {
                LoggerHelper.Info($"启动参数：数量={AppRuntime.Args.Count}，内容=[{string.Join(", ", AppRuntime.Args)}]");
                LoggerHelper.Info($"程序版本：{RootViewModel.Version}");
                LoggerHelper.Info($".NET 运行时：{RuntimeInformation.FrameworkDescription}");
            }
            catch
            {
            }

            // 启动强制退出监控线程
            // 当主窗口关闭后，如果进程在指定时间内没有正常退出，则强制终止
            StartForceExitWatchdog();

            var lifetimeExitCode = BuildAvaloniaApp()
                .StartWithClassicDesktopLifetime(args, ShutdownMode.OnMainWindowClose);

            // 主窗口已关闭，通知监控线程开始计时
            SignalMainWindowClosed();

            // P-132：headless 自启被设备门禁拒绝时，RootView 已在关闭前把请求的退出码记到 AppRuntime。
            // 其余情况沿用 Avalonia 生命周期返回码，保持原有语义（不改变任何失败路径的判定）。
            var requestedExitCode = AppRuntime.RequestedExitCode;
            if (requestedExitCode.HasValue)
            {
                try
                {
                    Console.Out.WriteLine($"命令行自启结束：退出码={requestedExitCode.Value}");
                    Console.Out.Flush();
                }
                catch
                {
                    // 控制台不可写时不影响退出码
                }

                return requestedExitCode.Value;
            }

            return lifetimeExitCode;
        }
        catch (Exception e)
        {
            try
            {
                Console.Error.WriteLine($"启动失败，总异常捕获：{e}");
            }
            catch
            {
            }

            // 使用 App类的统一错误处理方法（确保只显示一次）
            // 该方法内部会 Environment.Exit；这里的 return 只是保证 int Main 不会把异常吞成 0。
            App.ShowStartupErrorAndExit(e, "程序启动");
            return AppRuntime.RequestedExitCode ?? 1;
        }
    }

    /// <summary>
    /// 用于通知监控线程主窗口已关闭的事件
    /// </summary>
    private static readonly ManualResetEventSlim MainWindowClosedEvent = new(false);

    /// <summary>
    /// 启动强制退出监控线程
    /// </summary>
    private static void StartForceExitWatchdog()
    {
        var watchdogThread = new Thread(() =>
        {
            try
            {
                // 等待主窗口关闭信号
                MainWindowClosedEvent.Wait();

                // 主窗口已关闭，开始计时
                // 等待指定时间，如果进程还没退出则强制终止
                Thread.Sleep(ForceExitTimeoutMs);

                // 如果代码执行到这里，说明进程在超时时间内没有正常退出
                try
                {
                    LoggerHelper.Warning($"进程在主窗口关闭后 {ForceExitTimeoutMs}ms 内未能正常退出，强制终止进程");
                }
                catch
                {
                    // 忽略日志错误
                }

                // 强制终止当前进程（沿用门禁请求的退出码，避免强制退出把 3 覆盖成 0）
                Environment.Exit(AppRuntime.RequestedExitCode ?? 0);
            }
            catch
            {
                // 忽略监控线程中的任何异常
            }
        })
        {
            Name = "ForceExitWatchdog",
            IsBackground = true, // 设置为后台线程，这样如果主线程正常退出，此线程也会自动终止
            Priority = ThreadPriority.BelowNormal
        };

        watchdogThread.Start();
    }

    /// <summary>
    /// 通知监控线程主窗口已关闭
    /// </summary>
    private static void SignalMainWindowClosed()
    {
        MainWindowClosedEvent.Set();
    }

    private static void CheckSkiaAvailability()
    {
        try
        {
            // 尝试访问 SkiaSharp 类型以触发潜在的 DllNotFoundException
            // Accessing static property might trigger type initializer
            var test = SkiaSharp.SKImageInfo.Empty;
        }
        catch (Exception e)
        {
            try
            {
                LoggerHelper.Error($"SkiaSharp 依赖检测失败：{e.Message}", e);
                if (OperatingSystem.IsWindows())
                {
                    MessageBox(IntPtr.Zero,
                        $"启动检测失败：无法加载 SkiaSharp 图形库组件。\n通常是因为缺少 Visual C++ 运行库或文件缺失。\n\n详细错误: {e.Message}\n{e.InnerException?.Message}",
                        "MFA - 严重错误",
                        0x10); // MB_ICONERROR
                }
                else
                {
                    Console.Error.WriteLine("Critical Error: SkiaSharp dependency missing.");
                    Console.Error.WriteLine(e);
                }
            }
            catch
            {
                // Ignore errors during error reporting
            }
            Environment.Exit(1);
        }
    }

    private static int RunHeadlessInPlaceUpdate()
    {
        try
        {
            AppPaths.Initialize();
            var rec = MFAAvalonia.Helper.Updater.InPlaceUpdater.RecoverPendingUpdate(AppPaths.InstallRoot);
            var manifestUrl = Environment.GetEnvironmentVariable("MCCX_UPDATE_MANIFEST_URL");
            if (string.IsNullOrWhiteSpace(manifestUrl))
            {
                Console.Error.WriteLine("Missing required environment variable: MCCX_UPDATE_MANIFEST_URL");
                return 2;
            }

            var customMirror = Environment.GetEnvironmentVariable("MCCX_CUSTOM_MIRROR_PREFIX");
            var updater = new MFAAvalonia.Helper.Updater.InPlaceUpdater(AppPaths.InstallRoot, manifestUrl);
            var check = updater.CheckAsync(customMirror).GetAwaiter().GetResult();

            if (check.Status != MFAAvalonia.Helper.Updater.UpdateCheckStatus.UpdateAvailable
                || check.Manifest == null
                || check.SelectedAsset == null)
            {
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
                {
                    status = check.Status.ToString(),
                    local = check.LocalVersion,
                    remote = check.RemoteVersion,
                    message = check.Message,
                    recovered = rec.Recovered,
                }));
                return check.Status == MFAAvalonia.Helper.Updater.UpdateCheckStatus.UpToDate ? 0 : 2;
            }

            var staged = updater.DownloadAndStageAsync(check.SelectedAsset, customMirror).GetAwaiter().GetResult();
            if (check.ApplyMode == MFAAvalonia.Helper.Updater.UpdateApplyMode.Hot)
            {
                var hot = updater.ExecuteHotApply(staged, check.Manifest, check.SelectedAsset);
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
                {
                    status = "hot_applied",
                    target = check.RemoteVersion,
                    updated = hot.UpdatedCount,
                    deleted = hot.DeletedCount,
                    whitelistSavedAsNew = hot.WhitelistSavedAsNew,
                }));
                return 0;
            }

            var exePath = Environment.ProcessPath ?? Path.Combine(AppPaths.InstallRoot, "MaaCrossCoreX.exe");
            var handoff = updater.PrepareRestartHandoff(
                staged,
                check.Manifest,
                check.SelectedAsset,
                waitPid: Environment.ProcessId,
                restartExe: exePath,
                restartArgs: new[] { "--identify" });
            MFAAvalonia.Helper.Updater.InPlaceUpdater.LaunchExternalApplier(handoff);
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
            {
                status = "restart_launched",
                target = check.RemoteVersion,
                pendingPlan = handoff.PendingPlanPath,
                pythonExe = handoff.PythonExecutable,
            }));
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
            {
                status = "error",
                error = ex.Message,
            }));
            return 1;
        }
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
    }

    private static bool IsRunningInTemp()
    {
        try
        {
            var tempPath = Path.GetTempPath();
            var currentPath = AppContext.BaseDirectory;

            if (string.IsNullOrEmpty(tempPath) || string.IsNullOrEmpty(currentPath))
            {
                return false;
            }

            // Normalize paths
            tempPath = Path.GetFullPath(tempPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            currentPath = Path.GetFullPath(currentPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            return currentPath.StartsWith(tempPath, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}
