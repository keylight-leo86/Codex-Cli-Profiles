using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace CodexCliProfileManager
{
    /// <summary>生成受管 Profile 的 config.toml 内容。只处理本工具自己的格式。</summary>
    internal static class TomlGenerator
    {
        public const string ManagedMarker = "# Managed by Codex CLI Profile Manager";
        internal const string ModelDefaultReasoningMarker = "# CodexCliProfileManager: use model default reasoning";

        public static string Build(AppSettings s, string apiCatalogPath = null)
        {
            CodexModelCatalog.Validate(s);
            if (CodexModelCatalog.NeedsSpeedCatalog(s) && String.IsNullOrWhiteSpace(apiCatalogPath))
                throw new InvalidOperationException("第三方加速档位需要 Codex 模型目录。");
            var sb = new StringBuilder();
            sb.AppendLine(ManagedMarker);
            sb.AppendLine("# This file is CLI-only. Launch with: codex --profile " + s.Profile);
            sb.AppendLine();
            sb.AppendLine("model = " + TomlString(s.Model ?? ""));
            sb.AppendLine("model_provider = " + TomlString(
                s.CustomProviderMode ? (s.ProviderId ?? "") : "openai"));
            string reasoning = CodexModelCatalog.NormalizeReasoning(s.Reasoning);
            var model = CodexModelCatalog.Find(s.Model);
            if (reasoning.Length == 0 && model != null)
            {
                reasoning = model.DefaultReasoning;
                sb.AppendLine(ModelDefaultReasoningMarker);
            }
            if (!String.IsNullOrWhiteSpace(reasoning))
                sb.AppendLine("model_reasoning_effort = " + TomlString(reasoning));
            sb.AppendLine("service_tier = " + TomlString(CodexModelCatalog.NormalizeSpeed(s.ServiceTier)));
            if (CodexModelCatalog.NeedsSpeedCatalog(s))
                sb.AppendLine("model_catalog_json = " + TomlString(apiCatalogPath));
            if (s.UnixShellEnabled)
                sb.AppendLine("developer_instructions = " +
                    TomlString(ShellEnvironment.BuildUnixInstructions()));
            sb.AppendLine();

            if (s.CustomProviderMode)
            {
                sb.AppendLine("[model_providers." + s.ProviderId + "]");
                sb.AppendLine("name = " + TomlString(s.ProviderName ?? ""));
                sb.AppendLine("base_url = " + TomlString(s.BaseUrl ?? ""));
                sb.AppendLine("env_key = " + TomlString(GetEffectiveMainKeyEnvName(s)));
                sb.AppendLine("wire_api = \"responses\"");
                if (s.SupportsWebSockets) sb.AppendLine("supports_websockets = true");
                sb.AppendLine("request_max_retries = 4");
                sb.AppendLine("stream_max_retries = 5");
                sb.AppendLine("stream_idle_timeout_ms = 300000");
                sb.AppendLine();
            }

            if (s.SlimCli)
            {
                sb.AppendLine("[features]");
                sb.AppendLine("apps = false");
                sb.AppendLine();
                sb.AppendLine("[mcp_servers.node_repl]");
                sb.AppendLine("enabled = false");
                sb.AppendLine();
                sb.AppendLine("[mcp_servers.openaiDeveloperDocs]");
                sb.AppendLine("enabled = false");
                sb.AppendLine();
                sb.AppendLine("[plugins.\"data-analytics@openai-curated-remote\"]");
                sb.AppendLine("enabled = false");
            }

            return sb.ToString();
        }

        public static string GetEffectiveMainKeyEnvName(AppSettings s)
        {
            string configured = (s.MainKeyEnv ?? "").Trim();
            if (!String.IsNullOrWhiteSpace(configured))
            {
                ValidateEnvName(configured, "主模型密钥环境变量");
                return configured;
            }

            string providerId = (s.ProviderId ?? "").Trim().ToUpperInvariant();
            providerId = Regex.Replace(providerId, "[^A-Z0-9_]", "_");
            return "CODEX_CLI_PM_KEY_" + providerId;
        }

        public static void ValidateEnvName(string value, string label)
        {
            if (!Regex.IsMatch(value, "^[A-Za-z_][A-Za-z0-9_]*$"))
                throw new InvalidOperationException(label + "不是有效的环境变量名称。");
        }

        public static string TomlString(string value)
        {
            if (value == null) value = "";
            return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"")
                .Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t") + "\"";
        }

        public static string JsonString(string value)
        {
            if (value == null) value = "";
            var sb = new StringBuilder("\"");
            foreach (char c in value)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 32) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.Append('"').ToString();
        }
    }

    /// <summary>
    /// 解析本工具生成的 config.toml 子集。仅支持 TomlGenerator 写出的结构，
    /// 无法解析的行与其他段（如旧版视觉 MCP 段）静默跳过。
    /// </summary>
    internal static class ManagedTomlParser
    {
        private static readonly Regex SectionRegex =
            new Regex(@"^\[([^\]]+)\]$", RegexOptions.Compiled);
        private static readonly Regex KeyValueRegex =
            new Regex(@"^([A-Za-z0-9_]+)\s*=\s*(.+)$", RegexOptions.Compiled);

        public static bool TryParse(string content, out ManagedProfile profile, out string error)
        {
            profile = new ManagedProfile();
            error = null;
            if (String.IsNullOrEmpty(content) ||
                !content.StartsWith(TomlGenerator.ManagedMarker, StringComparison.Ordinal))
            {
                error = "文件不是由本工具生成的受管 Profile。";
                return false;
            }

            string section = "";
            bool usesModelDefault = false;
            foreach (string rawLine in content.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None))
            {
                string line = rawLine.Trim();
                if (section.Length == 0 && line == TomlGenerator.ModelDefaultReasoningMarker) usesModelDefault = true;
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;

                Match sectionMatch = SectionRegex.Match(line);
                if (sectionMatch.Success)
                {
                    section = sectionMatch.Groups[1].Value.Trim();
                    if (section.StartsWith("model_providers.", StringComparison.Ordinal) &&
                        !profile.HasProviderSection)
                    {
                        profile.HasProviderSection = true;
                        profile.ProviderSectionId = section.Substring("model_providers.".Length);
                    }
                    continue;
                }

                Match kvMatch = KeyValueRegex.Match(line);
                if (!kvMatch.Success) continue;
                string key = kvMatch.Groups[1].Value;
                string rawValue = kvMatch.Groups[2].Value.Trim();
                Apply(profile, section, key, rawValue);
            }

            if (String.IsNullOrWhiteSpace(profile.Model))
            {
                error = "文件缺少 model 字段，可能已损坏。";
                return false;
            }
            if (usesModelDefault) profile.Reasoning = "";
            return true;
        }

        private static void Apply(ManagedProfile profile, string section, string key, string rawValue)
        {
            if (section.Length == 0)
            {
                if (key == "model") profile.Model = ParseString(rawValue);
                else if (key == "model_provider") profile.ModelProvider = ParseString(rawValue);
                else if (key == "model_reasoning_effort") profile.Reasoning = ParseString(rawValue);
                else if (key == "service_tier") profile.ServiceTier = ParseString(rawValue);
                else if (key == "developer_instructions")
                    profile.DeveloperInstructions = ParseString(rawValue);
                return;
            }

            if (profile.HasProviderSection &&
                String.Equals(section, "model_providers." + profile.ProviderSectionId, StringComparison.Ordinal))
            {
                if (key == "name") profile.ProviderName = ParseString(rawValue);
                else if (key == "base_url") profile.BaseUrl = ParseString(rawValue);
                else if (key == "env_key") profile.EnvKey = ParseString(rawValue);
                else if (key == "supports_websockets") profile.SupportsWebSockets = ParseBoolean(rawValue, false);
                return;
            }

            if (String.Equals(section, "features", StringComparison.Ordinal))
            {
                if (key == "apps") profile.SlimFeatures = !ParseBoolean(rawValue, true);
            }
        }

        private static string ParseString(string rawValue)
        {
            if (rawValue.Length == 0) return "";
            if (rawValue[0] != '"') return rawValue;
            var sb = new StringBuilder();
            for (int i = 1; i < rawValue.Length; i++)
            {
                char c = rawValue[i];
                if (c == '"') break;
                if (c == '\\' && i + 1 < rawValue.Length)
                {
                    i++;
                    char escaped = rawValue[i];
                    switch (escaped)
                    {
                        case '\\': sb.Append('\\'); break;
                        case '"': sb.Append('"'); break;
                        case 'r': sb.Append('\r'); break;
                        case 'n': sb.Append('\n'); break;
                        case 't': sb.Append('\t'); break;
                        default: sb.Append(escaped); break;
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }

        private static bool ParseBoolean(string rawValue, bool fallback)
        {
            if (String.Equals(rawValue, "true", StringComparison.OrdinalIgnoreCase)) return true;
            if (String.Equals(rawValue, "false", StringComparison.OrdinalIgnoreCase)) return false;
            return fallback;
        }
    }
}
