using System;
using System.IO;

namespace CodexCliProfileManager
{
    /// <summary>
    /// CODEX_HOME 的解析：共享目录（官方 ~/.codex）与「彻底会话隔离」使用的独立目录。
    /// 所有需要知道“当前 home”的地方（Profile 落盘、会话列举、子进程环境）统一经由这里。
    /// </summary>
    internal static class CodexHomes
    {
        /// <summary>官方/桌面端使用的共享目录 %USERPROFILE%\.codex。</summary>
        public static string SharedHome()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        }

        /// <summary>隔离目录的默认位置为应用数据目录下的 codex-home。</summary>
        public static string DefaultIsolatedHome()
        {
            return Path.Combine(PortablePaths.DataDirectory, "codex-home");
        }

        /// <summary>把用户填写的隔离目录解析为绝对路径；留空用默认值，支持 %ENV% 变量。</summary>
        public static string ResolveIsolatedHome(string configured)
        {
            if (String.IsNullOrWhiteSpace(configured)) return DefaultIsolatedHome();
            string expanded = Environment.ExpandEnvironmentVariables(configured.Trim().Trim('"'));
            if (!Path.IsPathRooted(expanded))
                throw new InvalidOperationException("会话隔离目录必须是绝对路径：" + expanded);
            return Path.GetFullPath(expanded).TrimEnd('\\', '/');
        }

        /// <summary>按隔离开关返回当前生效的 home。</summary>
        public static string EffectiveHome(AppSettings settings, string sharedHome)
        {
            return settings.SessionIsolationEnabled
                ? ResolveIsolatedHome(settings.SessionIsolationHome)
                : sharedHome;
        }

        public static bool SamePath(string left, string right)
        {
            return String.Equals(Normalize(left), Normalize(right),
                StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 隔离目录不能就是共享目录本身（等于没有隔离），也不能位于共享目录内部
        /// （会被官方 codex 的清理/扫描波及）。
        /// </summary>
        public static void ValidateIsolatedHome(string isolatedHome, string sharedHome)
        {
            string isolated = Normalize(isolatedHome);
            string shared = Normalize(sharedHome);
            if (String.Equals(isolated, shared, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    "会话隔离目录不能是官方的 " + sharedHome + "，否则等于没有隔离。");
            if (isolated.StartsWith(shared + "\\", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    "会话隔离目录不能位于官方的 " + sharedHome + " 内部，请选择其他位置。");
        }

        private static string Normalize(string path)
        {
            return Path.GetFullPath(path ?? "").TrimEnd('\\', '/');
        }
    }
}
