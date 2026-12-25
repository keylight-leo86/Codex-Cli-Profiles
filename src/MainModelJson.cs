using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml;

namespace CodexCliProfileManager
{
    /// <summary>主模型 JSON 应用结果：合并后的设置、自定义下拉选项与实际更新项计数。</summary>
    internal sealed class MainModelJsonApplyResult
    {
        public AppSettings Settings;
        public CustomDropdownOptions Options;
        public int UpdatedFieldCount;
        public bool OptionsUpdated;
    }

    /// <summary>
    /// 主模型表单与自定义下拉选项的 JSON 双向序列化/增量映射，
    /// 以及 custom-options.v1.json 的持久化。零外部依赖，使用内置 JSON 读取器。
    /// </summary>
    internal static class MainModelJson
    {
        public const string CustomOptionsFileName = "custom-options.v1.json";

        // ---------- custom-options.v1.json 读写 ----------

        public static CustomDropdownOptions LoadCustomOptions(string path, out string error)
        {
            error = null;
            if (String.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return new CustomDropdownOptions();
            try
            {
                string content = File.ReadAllText(path, Encoding.UTF8);
                XmlElement root = LoadJsonRoot(content);
                return ParseOptionsElement(root, false);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return new CustomDropdownOptions();
            }
        }

        public static void SaveCustomOptions(string path, CustomDropdownOptions options)
        {
            CustomDropdownOptions safe = options ?? new CustomDropdownOptions();
            var sb = new StringBuilder();
            AppendOptionsObject(sb, safe, "");
            sb.AppendLine();
            AtomicFile.WriteAllText(path, sb.ToString(), false);
        }

        // ---------- 表单 -> 格式化 JSON ----------

        public static string Export(AppSettings settings, CustomDropdownOptions options, bool includeApiKey)
        {
            AppSettings s = settings ?? new AppSettings();
            CustomDropdownOptions opt = options ?? new CustomDropdownOptions();

            var sb = new StringBuilder();
            sb.AppendLine("{");
            sb.Append("  \"profile\": ").Append(TomlGenerator.JsonString((s.Profile ?? "").Trim())).AppendLine(",");
            string providerModeValue = s.ChatCompletionsMode
                ? "chat" : (s.CustomProviderMode ? "custom" : "openai");
            sb.Append("  \"provider_mode\": ").Append(TomlGenerator.JsonString(providerModeValue)).AppendLine(",");
            sb.Append("  \"provider_id\": ").Append(TomlGenerator.JsonString((s.ProviderId ?? "").Trim())).AppendLine(",");
            sb.Append("  \"provider_name\": ").Append(TomlGenerator.JsonString((s.ProviderName ?? "").Trim())).AppendLine(",");
            sb.Append("  \"model\": ").Append(TomlGenerator.JsonString((s.Model ?? "").Trim())).AppendLine(",");
            sb.Append("  \"base_url\": ").Append(TomlGenerator.JsonString((s.BaseUrl ?? "").Trim())).AppendLine(",");
            sb.Append("  \"key_env\": ").Append(TomlGenerator.JsonString((s.MainKeyEnv ?? "").Trim())).AppendLine(",");
            if (includeApiKey)
                sb.Append("  \"api_key\": ").Append(TomlGenerator.JsonString(s.MainApiKey ?? "")).AppendLine(",");
            sb.Append("  \"reasoning\": ").Append(TomlGenerator.JsonString(CodexModelCatalog.NormalizeReasoning(s.Reasoning))).AppendLine(",");
            sb.Append("  \"service_tier\": ").Append(TomlGenerator.JsonString(CodexModelCatalog.NormalizeSpeed(s.ServiceTier))).AppendLine(",");
            sb.Append("  \"supports_websockets\": ").Append(s.SupportsWebSockets ? "true" : "false").AppendLine(",");
            sb.Append("  \"launch_permissions\": ").Append(TomlGenerator.JsonString(
                s.LaunchPermissions == null ? CodexPermissions.Inherit.Id : s.LaunchPermissions.Id)).AppendLine(",");
            sb.Append("  \"options\": ");
            AppendOptionsObject(sb, opt, "  ");
            sb.AppendLine();
            sb.Append("}");
            return sb.ToString();
        }

        /// <summary>校验并美化任意合法 JSON 文本（2 空格缩进）。</summary>
        public static string FormatJson(string json)
        {
            XmlElement root = LoadJsonRoot(json);
            var sb = new StringBuilder();
            WriteXmlJsonNode(sb, root, 0);
            return sb.ToString();
        }

        // ---------- JSON -> 增量映射回主模型设置与下拉选项 ----------

        public static MainModelJsonApplyResult Apply(string json, AppSettings currentSettings,
            CustomDropdownOptions currentOptions)
        {
            XmlElement root = LoadJsonRoot(json);
            if (root.GetAttribute("type") != "object")
                throw new InvalidOperationException("顶层 JSON 必须是对象（以 { ... } 包裹）。");

            AppSettings updated = CloneSettings(currentSettings ?? new AppSettings());
            CustomDropdownOptions updatedOptions = currentOptions == null
                ? new CustomDropdownOptions() : currentOptions.Clone();
            int count = 0;
            bool optionsUpdated = false;

            foreach (XmlNode node in root.ChildNodes)
            {
                var element = node as XmlElement;
                if (element == null) continue;
                string key = GetJsonFieldName(element);
                switch (key)
                {
                    case "profile":
                        updated.Profile = RequireString(element, key);
                        count++;
                        break;
                    case "provider_mode":
                        string mode = RequireString(element, key).Trim().ToLowerInvariant();
                        if (mode == "custom" || mode == "responses") updated.ProviderModeIndex = AppSettings.ModeCustomResponses;
                        else if (mode == "openai") updated.ProviderModeIndex = AppSettings.ModeOpenAiBuiltIn;
                        else if (mode == "chat" || mode == "chat_completions" || mode == "chat-completions")
                            updated.ProviderModeIndex = AppSettings.ModeCustomChatCompletions;
                        else throw new InvalidOperationException("provider_mode 仅支持 \"custom\"（Responses）、\"chat\"（Chat Completions）或 \"openai\"。");
                        count++;
                        break;
                    case "provider_id":
                        updated.ProviderId = RequireString(element, key);
                        count++;
                        break;
                    case "provider_name":
                        updated.ProviderName = RequireString(element, key);
                        count++;
                        break;
                    case "model":
                        updated.Model = RequireString(element, key).Trim();
                        count++;
                        break;
                    case "base_url":
                        updated.BaseUrl = RequireString(element, key);
                        count++;
                        break;
                    case "key_env":
                        updated.MainKeyEnv = RequireString(element, key);
                        count++;
                        break;
                    case "api_key":
                        if (element.GetAttribute("type") != "null")
                        {
                            updated.MainApiKey = RequireString(element, key);
                            count++;
                        }
                        break;
                    case "reasoning":
                        updated.Reasoning = CodexModelCatalog.NormalizeReasoning(
                            element.GetAttribute("type") == "null" ? "" : RequireString(element, key));
                        count++;
                        break;
                    case "service_tier":
                        updated.ServiceTier = CodexModelCatalog.NormalizeSpeed(
                            element.GetAttribute("type") == "null" ? "auto" : RequireString(element, key));
                        count++;
                        break;
                    case "supports_websockets":
                        updated.SupportsWebSockets = RequireBoolean(element, key);
                        count++;
                        break;
                    case "launch_permissions":
                        string permId = RequireString(element, key).Trim().ToLowerInvariant();
                        CodexPermissions resolvedPerm = FindPermissionStrict(permId);
                        if (resolvedPerm == null)
                            throw new InvalidOperationException(
                                "launch_permissions 不支持「" + permId +
                                "」，可选值：inherit / read-only / ask / auto-review / full-access。");
                        updated.LaunchPermissions = resolvedPerm;
                        count++;
                        break;
                    case "options":
                        if (element.GetAttribute("type") != "object")
                            throw new InvalidOperationException("options 字段必须是 JSON 对象。");
                        updatedOptions = ParseOptionsElement(element, true);
                        optionsUpdated = true;
                        count++;
                        break;
                    default:
                        throw new InvalidOperationException("存在未识别的字段「" + key + "」。请检查拼写或将其移入 options。");
                }
            }

            if (count == 0)
                throw new InvalidOperationException("JSON 中未包含任何可应用的配置字段。");

            return new MainModelJsonApplyResult
            {
                Settings = updated,
                Options = updatedOptions,
                UpdatedFieldCount = count,
                OptionsUpdated = optionsUpdated
            };
        }

        // ---------- 内部解析与序列化辅助 ----------

        private static CustomDropdownOptions ParseOptionsElement(XmlElement container, bool strict)
        {
            var options = new CustomDropdownOptions();
            foreach (XmlNode node in container.ChildNodes)
            {
                var element = node as XmlElement;
                if (element == null) continue;
                string key = GetJsonFieldName(element);
                switch (key)
                {
                    case "models":
                        options.Models = ParseStringList(element, "options.models");
                        break;
                    case "reasoning_levels":
                        List<string> rawLevels = ParseStringList(element, "options.reasoning_levels");
                        var levels = new List<string>();
                        var seenLevels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (string item in rawLevels)
                        {
                            string norm = CodexModelCatalog.NormalizeReasoning(item);
                            if (norm.Length == 0) continue;
                            if (!CodexModelCatalog.IsValidReasoningToken(norm))
                                throw new InvalidOperationException(
                                    "options.reasoning_levels 包含非法档位名「" + item + "」（仅支持字母、数字、下划线和连字符）。");
                            if (seenLevels.Add(norm)) levels.Add(norm);
                        }
                        options.ReasoningLevels = levels;
                        break;
                    case "speed_tiers":
                        List<string> rawTiers = ParseStringList(element, "options.speed_tiers");
                        var tiers = new List<string>();
                        var seenTiers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (string item in rawTiers)
                        {
                            string norm = CodexModelCatalog.NormalizeSpeed(item);
                            if (norm != "auto" && norm != "flex" && norm != "priority" && norm != "ultrafast")
                                throw new InvalidOperationException(
                                    "options.speed_tiers 不支持「" + item + "」，可选值：auto / flex / priority / ultrafast。");
                            if (seenTiers.Add(norm)) tiers.Add(norm);
                        }
                        options.SpeedTiers = tiers;
                        break;
                    case "model_capabilities":
                        if (element.GetAttribute("type") != "object")
                            throw new InvalidOperationException("options.model_capabilities 必须是对象（以模型 ID 为键）。");
                        ParseModelCapabilities(element, options.ModelCapabilities);
                        break;
                    default:
                        if (strict)
                            throw new InvalidOperationException(
                                "options 中存在未识别的字段「" + key +
                                "」，支持：models / reasoning_levels / speed_tiers / model_capabilities。");
                        break;
                }
            }
            return options;
        }

        private static void ParseModelCapabilities(XmlElement element,
            Dictionary<string, CodexModelCatalog> target)
        {
            foreach (XmlNode node in element.ChildNodes)
            {
                var entryElement = node as XmlElement;
                if (entryElement == null) continue;
                string modelId = GetJsonFieldName(entryElement).Trim();
                if (modelId.Length == 0) continue;
                if (entryElement.GetAttribute("type") != "object")
                    throw new InvalidOperationException("model_capabilities[\"" + modelId + "\"] 必须是 JSON 对象。");

                string defaultReasoning = "";
                var reasoningLevels = new List<string>();
                var speedTiers = new List<string>();

                foreach (XmlNode fieldNode in entryElement.ChildNodes)
                {
                    var field = fieldNode as XmlElement;
                    if (field == null) continue;
                    string fieldName = GetJsonFieldName(field);
                    if (fieldName == "default_reasoning")
                    {
                        defaultReasoning = field.GetAttribute("type") == "null"
                            ? "" : CodexModelCatalog.NormalizeReasoning(RequireString(field, modelId + ".default_reasoning"));
                    }
                    else if (fieldName == "reasoning")
                    {
                        foreach (string item in ParseStringList(field, modelId + ".reasoning"))
                        {
                            string norm = CodexModelCatalog.NormalizeReasoning(item);
                            if (!CodexModelCatalog.IsValidReasoningToken(norm))
                                throw new InvalidOperationException(
                                    modelId + ".reasoning 包含非法档位名「" + item + "」。");
                            reasoningLevels.Add(norm);
                        }
                    }
                    else if (fieldName == "speed_tiers")
                    {
                        foreach (string item in ParseStringList(field, modelId + ".speed_tiers"))
                        {
                            string norm = CodexModelCatalog.NormalizeSpeed(item);
                            if (norm != "auto" && norm != "flex" && norm != "priority" && norm != "ultrafast")
                                throw new InvalidOperationException(
                                    modelId + ".speed_tiers 不支持「" + item + "」。");
                            if (norm != "auto") speedTiers.Add(norm);
                        }
                    }
                }

                target[modelId] = CodexModelCatalog.Create(defaultReasoning, reasoningLevels, speedTiers);
            }
        }

        private static void AppendOptionsObject(StringBuilder sb, CustomDropdownOptions options, string indent)
        {
            string inner = indent + "  ";
            string[] displayedReasoning = options.ReasoningLevels.Count > 0
                ? options.ReasoningLevels.ToArray()
                : CodexModelCatalog.StandardReasoningLevels;
            string[] displayedSpeeds = options.SpeedTiers.Count > 0
                ? options.SpeedTiers.ToArray()
                : new[] { "auto" };

            sb.AppendLine("{");
            sb.Append(inner).Append("\"models\": ");
            AppendStringArray(sb, options.Models);
            sb.AppendLine(",");
            sb.Append(inner).Append("\"reasoning_levels\": ");
            AppendStringArray(sb, displayedReasoning);
            sb.AppendLine(",");
            sb.Append(inner).Append("\"speed_tiers\": ");
            AppendStringArray(sb, displayedSpeeds);
            sb.AppendLine(",");
            sb.Append(inner).Append("\"model_capabilities\": ");
            AppendCapabilitiesObject(sb, options.ModelCapabilities, inner);
            sb.AppendLine();
            sb.Append(indent).Append("}");
        }

        private static void AppendCapabilitiesObject(StringBuilder sb,
            Dictionary<string, CodexModelCatalog> capabilities, string indent)
        {
            if (capabilities == null || capabilities.Count == 0)
            {
                sb.Append("{}");
                return;
            }
            string inner = indent + "  ";
            sb.AppendLine("{");
            string[] keys = capabilities.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToArray();
            for (int i = 0; i < keys.Length; i++)
            {
                string modelId = keys[i];
                CodexModelCatalog cap = capabilities[modelId];
                sb.Append(inner).Append(TomlGenerator.JsonString(modelId)).Append(": { ")
                    .Append("\"default_reasoning\": ")
                    .Append(String.IsNullOrEmpty(cap.DefaultReasoning) ? "null" : TomlGenerator.JsonString(cap.DefaultReasoning))
                    .Append(", \"reasoning\": ");
                AppendStringArray(sb, cap.ReasoningLevels);
                sb.Append(", \"speed_tiers\": ");
                AppendStringArray(sb, cap.SpeedTiers);
                sb.Append(" }");
                if (i < keys.Length - 1) sb.Append(',');
                sb.AppendLine();
            }
            sb.Append(indent).Append("}");
        }

        private static void AppendStringArray(StringBuilder sb, IEnumerable<string> items)
        {
            sb.Append('[');
            bool first = true;
            if (items != null)
            {
                foreach (string item in items)
                {
                    if (!first) sb.Append(", ");
                    first = false;
                    sb.Append(TomlGenerator.JsonString(item ?? ""));
                }
            }
            sb.Append(']');
        }

        private static XmlElement LoadJsonRoot(string json)
        {
            if (String.IsNullOrWhiteSpace(json))
                throw new InvalidOperationException("JSON 内容不能为空。");
            try
            {
                var document = new XmlDocument { XmlResolver = null };
                using (var reader = JsonReaderWriterFactory.CreateJsonReader(
                    Encoding.UTF8.GetBytes(json), XmlDictionaryReaderQuotas.Max))
                {
                    document.Load(reader);
                }
                if (document.DocumentElement == null)
                    throw new InvalidOperationException("JSON 内容无效。");
                return document.DocumentElement;
            }
            catch (XmlException ex)
            {
                throw new InvalidOperationException("JSON 语法错误：" + ex.Message);
            }
        }

        private static string GetJsonFieldName(XmlElement element)
        {
            string itemAttr = element.GetAttribute("item");
            return String.IsNullOrEmpty(itemAttr) ? element.Name : itemAttr;
        }

        private static string RequireString(XmlElement element, string fieldName)
        {
            if (element.GetAttribute("type") != "string")
                throw new InvalidOperationException("字段「" + fieldName + "」必须是字符串。");
            return element.InnerText ?? "";
        }

        private static bool RequireBoolean(XmlElement element, string fieldName)
        {
            if (element.GetAttribute("type") != "boolean")
                throw new InvalidOperationException("字段「" + fieldName + "」必须是布尔值（true / false）。");
            return String.Equals(element.InnerText, "true", StringComparison.OrdinalIgnoreCase);
        }

        private static List<string> ParseStringList(XmlElement element, string fieldName)
        {
            if (element.GetAttribute("type") != "array")
                throw new InvalidOperationException("字段「" + fieldName + "」必须是字符串数组。");
            var result = new List<string>();
            foreach (XmlNode child in element.ChildNodes)
            {
                var item = child as XmlElement;
                if (item == null) continue;
                if (item.GetAttribute("type") != "string")
                    throw new InvalidOperationException("字段「" + fieldName + "」中的每一项都必须是字符串。");
                string text = (item.InnerText ?? "").Trim();
                if (text.Length > 0 && !result.Contains(text))
                    result.Add(text);
            }
            return result;
        }

        private static CodexPermissions FindPermissionStrict(string id)
        {
            foreach (CodexPermissions option in CodexPermissions.Options)
                if (String.Equals(option.Id, id, StringComparison.OrdinalIgnoreCase))
                    return option;
            return null;
        }

        private static AppSettings CloneSettings(AppSettings s)
        {
            return new AppSettings
            {
                Profile = s.Profile,
                ProviderModeIndex = s.ProviderModeIndex,
                ProviderId = s.ProviderId,
                ProviderName = s.ProviderName,
                Model = s.Model,
                BaseUrl = s.BaseUrl,
                MainKeyEnv = s.MainKeyEnv,
                MainApiKey = AppSettings.CleanApiKey(s.MainApiKey),
                MainApiKeyProtected = s.MainApiKeyProtected,
                Reasoning = s.Reasoning,
                ServiceTier = s.ServiceTier,
                SupportsWebSockets = s.SupportsWebSockets,
                WorkDir = s.WorkDir,
                CodexPath = s.CodexPath,
                LaunchArgs = s.LaunchArgs,
                LaunchPermissions = s.LaunchPermissions,
                NoAltScreen = s.NoAltScreen,
                UnixShellEnabled = s.UnixShellEnabled,
                BashPath = s.BashPath,
                TerminalHost = s.TerminalHost,
                SessionIsolationEnabled = s.SessionIsolationEnabled,
                SessionIsolationHome = s.SessionIsolationHome,
                SelectedProviderId = s.SelectedProviderId,
                SelectedModel = s.SelectedModel,
                ThemeMode = s.ThemeMode,
                WindowWidth = s.WindowWidth,
                WindowHeight = s.WindowHeight,
                DevPanelExpanded = s.DevPanelExpanded,
                SkippedUpdateVersion = s.SkippedUpdateVersion
            };
        }

        private static void WriteXmlJsonNode(StringBuilder sb, XmlElement element, int depth)
        {
            string type = element.GetAttribute("type");
            if (type == "object")
            {
                var children = new List<XmlElement>();
                foreach (XmlNode child in element.ChildNodes)
                    if (child is XmlElement) children.Add((XmlElement)child);
                if (children.Count == 0)
                {
                    sb.Append("{}");
                    return;
                }
                sb.AppendLine("{");
                string inner = new string(' ', (depth + 1) * 2);
                for (int i = 0; i < children.Count; i++)
                {
                    sb.Append(inner).Append(TomlGenerator.JsonString(GetJsonFieldName(children[i]))).Append(": ");
                    WriteXmlJsonNode(sb, children[i], depth + 1);
                    if (i < children.Count - 1) sb.Append(',');
                    sb.AppendLine();
                }
                sb.Append(new string(' ', depth * 2)).Append('}');
            }
            else if (type == "array")
            {
                var items = new List<XmlElement>();
                foreach (XmlNode child in element.ChildNodes)
                    if (child is XmlElement) items.Add((XmlElement)child);
                if (items.Count == 0)
                {
                    sb.Append("[]");
                    return;
                }
                bool allPrimitives = items.All(item =>
                {
                    string t = item.GetAttribute("type");
                    return t != "object" && t != "array";
                });
                if (allPrimitives && items.Count <= 8)
                {
                    sb.Append('[');
                    for (int i = 0; i < items.Count; i++)
                    {
                        if (i > 0) sb.Append(", ");
                        WriteXmlJsonNode(sb, items[i], depth + 1);
                    }
                    sb.Append(']');
                    return;
                }
                sb.AppendLine("[");
                string inner = new string(' ', (depth + 1) * 2);
                for (int i = 0; i < items.Count; i++)
                {
                    sb.Append(inner);
                    WriteXmlJsonNode(sb, items[i], depth + 1);
                    if (i < items.Count - 1) sb.Append(',');
                    sb.AppendLine();
                }
                sb.Append(new string(' ', depth * 2)).Append(']');
            }
            else if (type == "string")
            {
                sb.Append(TomlGenerator.JsonString(element.InnerText ?? ""));
            }
            else if (type == "boolean" || type == "number")
            {
                sb.Append(element.InnerText);
            }
            else
            {
                sb.Append("null");
            }
        }
    }
}
