using System;
using System.Diagnostics;

namespace MFAAvalonia.Helper;

/// <summary>
/// pretask 子进程环境：把当前实例的配置文件路径传下去。
/// 多实例下 pretask 不能只读 config/instances/default.json——关闭该实例时文件会被删除，
/// 活跃实例可能是 adfe8750 等任意 id。
/// </summary>
public static class PretaskEnvironment
{
    public const string InstanceConfigPathVariable = "MFA_INSTANCE_CONFIG_PATH";
    public const string LegacyInstanceConfigVariable = "MFA_INSTANCE_CONFIG";
    public const string MaainstanceConfigPathVariable = "MAA_INSTANCE_CONFIG_PATH";

    public static void Apply(ProcessStartInfo info, string instanceConfigPath)
    {
        if (info == null) throw new ArgumentNullException(nameof(info));
        if (string.IsNullOrWhiteSpace(instanceConfigPath)) return;
        info.Environment[InstanceConfigPathVariable] = instanceConfigPath;
        info.Environment[LegacyInstanceConfigVariable] = instanceConfigPath;
        info.Environment[MaainstanceConfigPathVariable] = instanceConfigPath;
    }
}
