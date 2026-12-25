using System;
using System.Collections.Generic;
using System.IO;

namespace CodexCliProfileManager
{
    /// <summary>
    /// Unix 执行环境（Git Bash）与进程内极速 PATH 搜索支持：
    /// 彻底移除同步 where.exe 子进程调用，毫秒级定位可执行文件并主动规避 WSL bash.exe。
    /// </summary>
    internal static class ShellEnvironment
    {
        /// <summary>载入 Profile 时用于识别 Unix 引导指令的标记词。</summary>
        public const string InstructionsMarker = "Git Bash";

        public static string BuildUnixInstructions()
        {
            return "This machine provides a Unix execution environment through Git Bash. " +
                "All shell commands MUST run under bash with POSIX syntax; never use PowerShell syntax. " +
                "When a shell tool accepts a `shell` parameter, pass \"bash\". " +
                "Otherwise prefix commands with bash -lc " +
                "(e.g. [\"bash\", \"-lc\", \"grep -rn TODO src\"]) " +
                "or wrap plain-string commands as bash -lc '<command>'. " +
                "Use forward slashes in paths, quote paths containing spaces, " +
                "and prefer Unix tools (ls, grep, sed, awk, find) with pipes and redirection.";
        }

        /// <summary>判断某 bash.exe 路径是否为 WSL 入口（System32 / Sysnative / WindowsApps 下的 bash.exe 指向 Linux 子系统）。</summary>
        public static bool IsWslBash(string path)
        {
            if (String.IsNullOrWhiteSpace(path)) return true;
            try
            {
                string full = Path.GetFullPath(path.Trim());
                string directory = Path.GetDirectoryName(full);
                if (String.Equals(directory, Environment.SystemDirectory, StringComparison.OrdinalIgnoreCase))
                    return true;
                string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                if (!String.IsNullOrEmpty(winDir) &&
                    String.Equals(directory, Path.Combine(winDir, "Sysnative"), StringComparison.OrdinalIgnoreCase))
                    return true;
                if (full.IndexOf(@"\Microsoft\WindowsApps\bash.exe", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
                return false;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Git Bash 的常见安装位置，按优先级排列（均为真实安装根，非 shim）。</summary>
        public static List<string> GetBashCandidates()
        {
            var candidates = new List<string>();
            AddCandidate(candidates, Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Git", "bin", "bash.exe"));
            AddCandidate(candidates, Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "Git", "bin", "bash.exe"));
            AddCandidate(candidates, Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "Git", "bin", "bash.exe"));
            AddCandidate(candidates, Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "scoop", "apps", "git", "current", "bin", "bash.exe"));
            return candidates;
        }

        /// <summary>进程内扫描 PATH 查找首个满足条件的可执行文件，零子进程开销。</summary>
        public static string SearchPathExecutable(string[] candidateFileNames, Predicate<string> accept = null,
            string pathEnvOverride = null)
        {
            if (candidateFileNames == null || candidateFileNames.Length == 0) return null;
            string rawPath = pathEnvOverride ?? (Environment.GetEnvironmentVariable("PATH") ?? "");
            if (rawPath.Length == 0) return null;

            string[] dirs = rawPath.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string rawDir in dirs)
            {
                string dir = rawDir.Trim().Trim('"');
                if (dir.Length == 0) continue;
                try
                {
                    string expanded = Environment.ExpandEnvironmentVariables(dir);
                    foreach (string fileName in candidateFileNames)
                    {
                        string candidate = Path.Combine(expanded, fileName);
                        if (!File.Exists(candidate)) continue;
                        if (accept != null && !accept(candidate)) continue;
                        return Path.GetFullPath(candidate);
                    }
                }
                catch
                {
                }
            }
            return null;
        }

        /// <summary>查找 Git Bash；找不到（或只剩 WSL 的 bash）返回 null。</summary>
        public static string FindGitBash()
        {
            foreach (string candidate in GetBashCandidates())
                if (File.Exists(candidate))
                    return candidate;

            return SearchPathExecutable(new[] { "bash.exe" }, delegate(string p) { return !IsWslBash(p); });
        }

        /// <summary>
        /// 把 Git 的 usr/bin（Unix 工具链）与 bin（bash/git）前置到 PATH，仅作用于子进程。
        /// 幂等：PATH 已包含该前缀时原样返回。
        /// </summary>
        public static string BuildUnixPath(string bashPath, string currentPath)
        {
            string trimmed = (bashPath ?? "").Trim();
            if (trimmed.Length == 0) return currentPath;
            string directory = Path.GetDirectoryName(trimmed);
            if (String.IsNullOrEmpty(directory)) return currentPath;

            string usrBin = null;
            string bin = null;
            string directoryName = Path.GetFileName(directory.TrimEnd('\\', '/'));
            if (String.Equals(directoryName, "bin", StringComparison.OrdinalIgnoreCase))
            {
                string parent = Path.GetDirectoryName(directory);
                string grandParentName = parent == null
                    ? null
                    : Path.GetFileName(parent.TrimEnd('\\', '/'));
                if (String.Equals(grandParentName, "usr", StringComparison.OrdinalIgnoreCase))
                {
                    string gitRoot = Path.GetDirectoryName(parent);
                    usrBin = directory;
                    if (gitRoot != null) bin = Path.Combine(gitRoot, "bin");
                }
                else
                {
                    usrBin = Path.Combine(parent, "usr", "bin");
                    bin = directory;
                }
            }

            var prefixes = new List<string>();
            if (!String.IsNullOrEmpty(usrBin)) prefixes.Add(usrBin);
            if (!String.IsNullOrEmpty(bin)) prefixes.Add(bin);
            if (prefixes.Count == 0) prefixes.Add(directory);

            string prefix = String.Join(";", prefixes.ToArray());
            string pathValue = currentPath ?? "";
            if (pathValue.StartsWith(prefix + ";", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(pathValue, prefix, StringComparison.OrdinalIgnoreCase))
                return pathValue;
            return prefix + ";" + pathValue;
        }

        private static void AddCandidate(List<string> candidates, string path)
        {
            if (!String.IsNullOrWhiteSpace(path)) candidates.Add(path);
        }
    }
}
