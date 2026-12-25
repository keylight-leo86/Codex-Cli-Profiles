using System;
using System.IO;
using System.Text;

namespace CodexCliProfileManager
{
    /// <summary>
    /// 原子写入：采用随机后缀临时文件彻底避免并发写碰撞；
    /// keepBackup=true（默认，用于用户 .config.toml）时用 File.Replace 原子替换并保留 .bak；
    /// keepBackup=false（用于内部 settings/providers 状态文件）时替换后自动清理临时备份，不留历史密文残留。
    /// </summary>
    internal static class AtomicFile
    {
        public static void WriteAllText(string path, string content, bool keepBackup = true)
        {
            string directory = Path.GetDirectoryName(path);
            if (!String.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            string suffix = Guid.NewGuid().ToString("N").Substring(0, 8);
            string temp = path + "." + suffix + ".tmp";
            File.WriteAllText(temp, content, new UTF8Encoding(false));
            try
            {
                if (File.Exists(path))
                {
                    string backup = keepBackup ? (path + ".bak") : (path + "." + suffix + ".bak.tmp");
                    try
                    {
                        File.Replace(temp, path, backup, true);
                        if (!keepBackup)
                        {
                            TryDeleteSilently(backup);
                            TryDeleteSilently(path + ".bak");
                        }
                        return;
                    }
                    catch (IOException)
                    {
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }
                    finally
                    {
                        if (!keepBackup)
                            TryDeleteSilently(backup);
                    }
                    File.Copy(temp, path, true);
                    if (!keepBackup) TryDeleteSilently(path + ".bak");
                    TryDeleteSilently(temp);
                }
                else
                {
                    try
                    {
                        File.Move(temp, path);
                    }
                    catch (IOException)
                    {
                        File.Copy(temp, path, true);
                        TryDeleteSilently(temp);
                    }
                    if (!keepBackup) TryDeleteSilently(path + ".bak");
                }
            }
            finally
            {
                TryDeleteSilently(temp);
            }
        }

        public static void TryDeleteSilently(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch
            {
            }
        }
    }

    /// <summary>未处理异常的追加式日志，位于应用数据目录的 error.log。</summary>
    internal static class ErrorLog
    {
        private static readonly object SyncRoot = new object();

        public static void Append(Exception ex)
        {
            try
            {
                string directory = PortablePaths.DataDirectory;
                string path = Path.Combine(directory, "error.log");
                Directory.CreateDirectory(directory);
                var sb = new StringBuilder();
                sb.Append('[').Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append(']')
                    .AppendLine(" 未处理异常")
                    .AppendLine(ex == null ? "(null)" : ex.ToString())
                    .AppendLine();
                lock (SyncRoot)
                {
                    File.AppendAllText(path, sb.ToString(), Encoding.UTF8);
                }
            }
            catch
            {
            }
        }
    }
}
