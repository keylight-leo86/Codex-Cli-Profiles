using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace CodexCliProfileManager
{
    /// <summary>~/.codex 下受管 Profile（*.config.toml，首行为 ManagedMarker）的枚举与文件操作。</summary>
    internal sealed class ProfileStore
    {
        private static readonly Regex NameRegex = new Regex("^[A-Za-z0-9_-]+$", RegexOptions.Compiled);
        private static readonly Regex HeaderCommentRegex =
            new Regex(@"^# This file is CLI-only\. Launch with: codex --profile .*$", RegexOptions.Compiled);

        private string codexHome;

        public ProfileStore(string codexHome)
        {
            this.codexHome = codexHome;
        }

        /// <summary>
        /// 当前操作的 home。「彻底会话隔离」开关切换时由界面改写：
        /// 关闭 = 官方 ~/.codex，开启 = 独立的 CODEX_HOME 目录。
        /// </summary>
        public string Home
        {
            get { return codexHome; }
            set
            {
                if (String.IsNullOrWhiteSpace(value))
                    throw new ArgumentException("Profile 目录不能为空。");
                codexHome = value;
            }
        }

        public static bool IsValidProfileName(string name)
        {
            return !String.IsNullOrWhiteSpace(name) && NameRegex.IsMatch(name);
        }

        public string GetPath(string name)
        {
            return Path.Combine(codexHome, name + ".config.toml");
        }

        /// <summary>列出全部受管 Profile。首行不是 ManagedMarker 的文件被忽略。</summary>
        public List<ProfileSummary> ListManaged()
        {
            var result = new List<ProfileSummary>();
            if (!Directory.Exists(codexHome)) return result;
            foreach (string path in Directory.GetFiles(codexHome, "*.config.toml"))
            {
                try
                {
                    string content = File.ReadAllText(path, Encoding.UTF8);
                    if (!content.StartsWith(TomlGenerator.ManagedMarker, StringComparison.Ordinal))
                        continue;
                    var summary = new ProfileSummary();
                    summary.Name = Path.GetFileNameWithoutExtension(
                        Path.GetFileNameWithoutExtension(path)); // 去掉 .config.toml 两层后缀
                    summary.FilePath = path;
                    summary.ModifiedUtc = File.GetLastWriteTimeUtc(path);
                    ManagedProfile parsed;
                    string parseError;
                    if (ManagedTomlParser.TryParse(content, out parsed, out parseError))
                    {
                        summary.Model = parsed.Model;
                        if (parsed.HasProviderSection)
                        {
                            summary.ProviderModeLabel = parsed.ChatCompletionsMode ? "Chat 桥接" : "Responses";
                            summary.ProviderDisplay = !String.IsNullOrWhiteSpace(parsed.ProviderName)
                                ? parsed.ProviderName : parsed.ProviderSectionId;
                            summary.BaseUrl = parsed.BaseUrl ?? "";
                        }
                        else
                        {
                            summary.ProviderModeLabel = "OpenAI 内置";
                            summary.ProviderDisplay = "OpenAI";
                            summary.BaseUrl = "";
                        }
                    }
                    else
                    {
                        summary.Model = "";
                        summary.ProviderModeLabel = "—";
                        summary.ProviderDisplay = "—";
                        summary.ParseError = parseError;
                    }
                    result.Add(summary);
                }
                catch
                {
                    // 单个文件读取失败（被占用、权限等）跳过，不影响其余条目。
                }
            }
            result.Sort(delegate(ProfileSummary left, ProfileSummary right)
            {
                return StringComparer.CurrentCultureIgnoreCase.Compare(left.Name, right.Name);
            });
            return result;
        }

        public bool Exists(string name)
        {
            return File.Exists(GetPath(name));
        }

        public void Delete(string name)
        {
            string path = GetPath(name);
            if (File.Exists(path)) File.Delete(path);
            AtomicFile.TryDeleteSilently(path + ".bak");
        }

        /// <summary>把已有 Profile 复制为新名称；返回值为目标文件是否为受管文件。</summary>
        public void Duplicate(string sourceName, string newName)
        {
            if (!IsValidProfileName(newName))
                throw new InvalidOperationException("Profile 名称只能包含字母、数字、下划线和连字符。");
            string sourcePath = GetPath(sourceName);
            if (!File.Exists(sourcePath))
                throw new FileNotFoundException("源 Profile 不存在：" + sourcePath);
            string targetPath = GetPath(newName);
            if (File.Exists(targetPath))
                throw new InvalidOperationException("目标 Profile 已存在：" + targetPath);

            string content = File.ReadAllText(sourcePath, Encoding.UTF8);
            AtomicFile.WriteAllText(targetPath, RewriteHeaderProfile(content, newName));
        }

        /// <summary>把首部注释中的 profile 名替换为新名称；找不到该注释时原样返回。</summary>
        public static string RewriteHeaderProfile(string content, string newName)
        {
            string[] lines = content.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
            for (int i = 0; i < Math.Min(lines.Length, 5); i++)
            {
                if (HeaderCommentRegex.IsMatch(lines[i]))
                {
                    lines[i] = "# This file is CLI-only. Launch with: codex --profile " + newName;
                    break;
                }
            }
            // 与生成器保持一致的 CRLF 行尾。
            return String.Join("\r\n", lines);
        }
    }
}
