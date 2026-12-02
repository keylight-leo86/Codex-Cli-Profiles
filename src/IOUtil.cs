using System;
using System.IO;
using System.Text;

namespace CodexCliProfileManager
{
    /// <summary>原子写入：目标已存在时用 File.Replace 原子替换并自动保留 .bak 备份。</summary>
    internal static class AtomicFile
    {
        public static void WriteAllText(string path, string content)
        {
            string directory = Path.GetDirectoryName(path);
            if (!String.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            string temp = path + ".tmp";
            File.WriteAllText(temp, content, new UTF8Encoding(false));
            try
            {
                if (File.Exists(path))
                {
                    string backup = path + ".bak";
                    try
                    {
                        // NTFS 上原子替换：temp 替换 path，旧内容落为 .bak，temp 被自动删除。
                        File.Replace(temp, path, backup, true);
                        return;
                    }
                    catch (IOException)
                    {
                        // 目标被占用（如 codex 正在读取）等情况回退到覆盖复制。
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }
                    File.Copy(temp, path, true);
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
