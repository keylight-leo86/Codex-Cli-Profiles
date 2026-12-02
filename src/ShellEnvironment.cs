using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace CodexCliProfileManager
{
    /// <summary>
    /// Unix 执行环境（Git Bash）支持：bash.exe 探测（规避 WSL 入口）、
    /// 子进程 PATH 前置与写入 Profile 的模型引导指令。
    /// </summary>
    internal static class ShellEnvironment
    {
        /// <summary>载入 Profile 时用于识别 Unix 引导指令的标记词。</summary>
        public const string InstructionsMarker = "Git Bash";

        /// <summary>
        /// 写入 Profile 的模型引导指令。覆盖 codex 的三种命令工具形态：
        /// exec_command（shell 参数）、shell（argv 前缀）、shell_command（bash -lc 前缀）。
        /// </summary>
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

        /// <summary>判断某 bash.exe 路径是否为 WSL 入口（System32 下的 bash.exe 指向 Linux 子系统）。</summary>
        public static bool IsWslBash(string path)
        {
            if (String.IsNullOrWhiteSpace(path)) return true;
            try
            {
                string directory = Path.GetDirectoryName(Path.GetFullPath(path.Trim()));
                return String.Equals(directory, Environment.SystemDirectory,
                    StringComparison.OrdinalIgnoreCase);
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

        /// <summary>
        /// 查找 Git Bash；找不到（或只剩 WSL 的 bash）返回 null。
        /// PATH 上的 shim（chocolatey/scoop shims）也可用：bash -l 登录 shell 会自行
        /// 加载 Git 安装根的 usr/bin 工具链，因此 shim 场景仍能获得完整 Unix 工具。
        /// </summary>
        public static string FindGitBash()
        {
            foreach (string candidate in GetBashCandidates())
                if (File.Exists(candidate))
                    return candidate;

            foreach (string line in RunWhereBash())
                if (File.Exists(line))
                    return line;
            return null;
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
                    // <Git>\usr\bin\bash.exe
                    string gitRoot = Path.GetDirectoryName(parent);
                    usrBin = directory;
                    if (gitRoot != null) bin = Path.Combine(gitRoot, "bin");
                }
                else
                {
                    // <Git>\bin\bash.exe（含 scoop 的 current\bin）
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

        private static List<string> RunWhereBash()
        {
            var result = new List<string>();
            try
            {
                var psi = new ProcessStartInfo();
                psi.FileName = "where.exe";
                psi.Arguments = "bash.exe";
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                using (var process = Process.Start(psi))
                {
                    string output = process.StandardOutput.ReadToEnd();
                    process.WaitForExit(3000);
                    foreach (string line in output.Split(new[] { '\r', '\n' },
                        StringSplitOptions.RemoveEmptyEntries))
                    {
                        string trimmed = line.Trim();
                        if (trimmed.Length > 0 && !IsWslBash(trimmed))
                            result.Add(trimmed);
                    }
                }
            }
            catch
            {
            }
            return result;
        }
    }
}
