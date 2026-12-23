using System;
using System.Collections.Generic;
using System.IO;

namespace CodexCliProfileManager
{
    internal sealed class ProviderPreset
    {
        public string ProviderId;
        public string DisplayName;
        public string Model;
        public string BaseUrl;
        public string KeyEnvironmentName;
        public string ProtectedApiKey;
        public int ProviderModeIndex = AppSettings.ModeCustomResponses;

        public override string ToString()
        {
            string name = String.IsNullOrWhiteSpace(DisplayName) ? ProviderId : DisplayName;
            string badge = ProviderModeIndex == AppSettings.ModeCustomChatCompletions ? " [Chat]" : "";
            return name + badge + "  ·  " + Model;
        }
    }

    /// <summary>程序当前全部设置。MainForm 负责与控件互转，存储层负责序列化。</summary>
    internal sealed class AppSettings
    {
        public const int ModeCustomResponses = 0;
        public const int ModeOpenAiBuiltIn = 1;
        public const int ModeCustomChatCompletions = 2;

        public string Profile = "cli-managed";
        public int ProviderModeIndex = ModeCustomResponses;
        public string ProviderId = "cli_provider";
        public string ProviderName = "DeepSeek API";
        public string Model = "deepseek-v4-flash";
        public string BaseUrl = "https://api.deepseek.com";
        public string MainKeyEnv = "DEEPSEEK_API_KEY";
        public string MainApiKey = "";              // 运行期明文，仅存在于内存与子进程环境
        public string MainApiKeyProtected = "";     // DPAPI 密文，用于持久化
        public string Reasoning = "";
        public string ServiceTier = "auto";
        public bool SupportsWebSockets;
        public string WorkDir = Environment.CurrentDirectory;
        public string CodexPath = "";
        public string LaunchArgs = "";
        public CodexPermissions LaunchPermissions = CodexPermissions.Inherit;
        public bool NoAltScreen = true;
        public bool UnixShellEnabled = false;   // Unix 执行环境（Git Bash）
        public string BashPath = "";            // 留空时自动检测
        public bool SessionIsolationEnabled = false;  // 彻底会话隔离（独立 CODEX_HOME）
        public string SessionIsolationHome = "";      // 留空用默认 %LOCALAPPDATA%\...\codex-home
        public string SelectedProviderId = "";
        public string SelectedModel = "";

        public bool CustomProviderMode
        {
            get
            {
                return ProviderModeIndex == ModeCustomResponses ||
                    ProviderModeIndex == ModeCustomChatCompletions;
            }
        }

        public bool ChatCompletionsMode
        {
            get { return ProviderModeIndex == ModeCustomChatCompletions; }
        }
    }

    /// <summary>会话列表中一个 CLI 会话的摘要信息。</summary>
    internal sealed class SessionSummary
    {
        public string Id;
        public string Name = "";
        public DateTime TimestampUtc;
        public string Cwd = "";
        public string Provider = "";
        public string FilePath;

        public override string ToString()
        {
            return Name;
        }
    }

    /// <summary>~/.codex 下一个受管 Profile 配置文件的摘要信息。</summary>
    internal sealed class ProfileSummary
    {
        public string Name;
        public string FilePath;
        public string Model = "";
        public DateTime ModifiedUtc;
        public string ParseError;

        public override string ToString()
        {
            return Name;
        }
    }

    /// <summary>ManagedTomlParser 从受管 Profile 中还原出的配置内容。</summary>
    internal sealed class ManagedProfile
    {
        public string Model = "";
        public string ModelProvider = "";
        public string Reasoning = "";
        public string ServiceTier = "";
        public bool SupportsWebSockets;
        public string DeveloperInstructions = "";
        public bool HasProviderSection = false;
        public string ProviderSectionId = "";
        public string ProviderName = "";
        public string BaseUrl = "";
        public string EnvKey = "";
        public bool ChatCompletionsMode = false;
    }
}
