using System;
using System.IO;

namespace MFAAvalonia.Helper;

/// <summary>
/// 启动期目录可写性探针：配置写不进去时必须在界面上明确报错，
/// 不能等到任务侧只给出「读不到壳当前连接的设备」。
/// </summary>
public static class WritableDirectoryProbe
{
    public static void EnsureWritable(string path, string purpose)
    {
        var probePath = Path.Combine(path, $".write_probe_{Environment.ProcessId}");
        try
        {
            Directory.CreateDirectory(path);
            using (var stream = new FileStream(probePath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.WriteByte(0);
            }
            try
            {
                File.Delete(probePath);
            }
            catch
            {
                // 探针文件删不掉不影响写入能力，启动不因此中止。
            }
        }
        catch (Exception ex)
        {
            throw new IOException(
                $"无法写入{purpose}目录：{path}\n" +
                "请把程序移到当前用户可写的目录（例如 D:\\MaaCrossCoreX；不要放在 C:\\ 根目录或 Program Files），" +
                "或修复该目录的写入权限后重启。\n" +
                $"原因：{ex.Message}",
                ex);
        }
    }
}
