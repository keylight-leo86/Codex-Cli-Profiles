using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace CodexCliProfileManager
{
    /// <summary>
    /// 开发者通过 JSON 自定义的下拉候选项与扩展模型能力字典。
    /// 持久化在应用数据目录的 custom-options.v1.json。
    /// </summary>
    internal sealed class CustomDropdownOptions
    {
        public List<string> Models = new List<string>();
        public List<string> ReasoningLevels = new List<string>();
        public List<string> SpeedTiers = new List<string>();
        public Dictionary<string, CodexModelCatalog> ModelCapabilities =
            new Dictionary<string, CodexModelCatalog>(StringComparer.OrdinalIgnoreCase);

        public bool IsEmpty
        {
            get
            {
                return Models.Count == 0 &&
                    ReasoningLevels.Count == 0 &&
                    SpeedTiers.Count == 0 &&
                    ModelCapabilities.Count == 0;
            }
        }

        public CustomDropdownOptions Clone()
        {
            var copy = new CustomDropdownOptions();
            copy.Models.AddRange(Models);
            copy.ReasoningLevels.AddRange(ReasoningLevels);
            copy.SpeedTiers.AddRange(SpeedTiers);
            foreach (var pair in ModelCapabilities)
                copy.ModelCapabilities[pair.Key] = pair.Value.Clone();
            return copy;
        }
    }

    [DataContract]
    internal sealed class CodexModelCatalog
    {
        public static readonly string[] StandardReasoningLevels =
        {
            "none", "minimal", "low", "medium", "high", "xhigh", "max"
        };

        public static readonly string[] StandardSpeedTiers =
        {
            "auto", "flex", "priority", "ultrafast"
        };

        private static readonly Regex ReasoningTokenRegex =
            new Regex("^[a-z0-9_-]+$", RegexOptions.Compiled);

        private static readonly Dictionary<string, CodexModelCatalog> BuiltInModels = Load();
        private static CustomDropdownOptions customOptions = new CustomDropdownOptions();

        [DataMember(Name = "default_reasoning")]
        public string DefaultReasoning { get; private set; }
        [DataMember(Name = "reasoning", IsRequired = true)]
        public string[] ReasoningLevels { get; private set; }
        [DataMember(Name = "speed_tiers", IsRequired = true)]
        public string[] SpeedTiers { get; private set; }

        public CodexModelCatalog()
        {
            ReasoningLevels = new string[0];
            SpeedTiers = new string[0];
        }

        public static CodexModelCatalog Create(string defaultReasoning, IEnumerable<string> reasoningLevels,
            IEnumerable<string> speedTiers)
        {
            var entry = new CodexModelCatalog();
            entry.DefaultReasoning = NormalizeReasoning(defaultReasoning);
            if (entry.DefaultReasoning.Length == 0) entry.DefaultReasoning = null;
            entry.ReasoningLevels = NormalizeDistinct(reasoningLevels, NormalizeReasoning);
            entry.SpeedTiers = NormalizeDistinct(speedTiers, NormalizeSpeedTierOption);
            return entry;
        }

        public CodexModelCatalog Clone()
        {
            return Create(DefaultReasoning, ReasoningLevels, SpeedTiers);
        }

        private static Dictionary<string, CodexModelCatalog> Load()
        {
            const string resourceName = "CodexCliProfileManager.openai-model-capabilities.json";
            using (var stream = typeof(CodexModelCatalog).Assembly.GetManifestResourceStream(resourceName))
            {
                if (stream == null) throw new InvalidOperationException("缺少 OpenAI 模型能力字典：" + resourceName);
                var serializer = new DataContractJsonSerializer(typeof(Dictionary<string, CodexModelCatalog>),
                    new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true });
                var entries = (Dictionary<string, CodexModelCatalog>)serializer.ReadObject(stream);
                return new Dictionary<string, CodexModelCatalog>(entries, StringComparer.OrdinalIgnoreCase);
            }
        }

        public static CustomDropdownOptions GetCustomOptions()
        {
            return customOptions.Clone();
        }

        public static void SetCustomOptions(CustomDropdownOptions options)
        {
            customOptions = options == null ? new CustomDropdownOptions() : options.Clone();
        }

        public static string[] ListModelIds()
        {
            var merged = new HashSet<string>(BuiltInModels.Keys, StringComparer.OrdinalIgnoreCase);
            foreach (string id in customOptions.ModelCapabilities.Keys)
                if (!String.IsNullOrWhiteSpace(id)) merged.Add(id.Trim());
            foreach (string id in customOptions.Models)
                if (!String.IsNullOrWhiteSpace(id)) merged.Add(id.Trim());
            return merged.OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToArray();
        }

        /// <summary>合并服务端拉取模型与开发者 JSON 自定义模型列表（去重并保持自定义优先）。</summary>
        public static string[] MergeCustomModels(string[] fetchedModels)
        {
            var list = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string id in customOptions.Models)
            {
                string trimmed = (id ?? "").Trim();
                if (trimmed.Length > 0 && seen.Add(trimmed)) list.Add(trimmed);
            }
            foreach (string id in customOptions.ModelCapabilities.Keys)
            {
                string trimmed = (id ?? "").Trim();
                if (trimmed.Length > 0 && seen.Add(trimmed)) list.Add(trimmed);
            }
            if (fetchedModels != null)
            {
                foreach (string id in fetchedModels)
                {
                    string trimmed = (id ?? "").Trim();
                    if (trimmed.Length > 0 && seen.Add(trimmed)) list.Add(trimmed);
                }
            }
            return list.ToArray();
        }

        /// <summary>查找模型能力：优先命中开发者 JSON 自定义能力字典，其次回退内置字典。</summary>
        public static CodexModelCatalog Find(string model)
        {
            string key = (model ?? "").Trim();
            if (key.Length == 0) return null;
            CodexModelCatalog entry;
            if (customOptions.ModelCapabilities.TryGetValue(key, out entry)) return entry;
            return BuiltInModels.TryGetValue(key, out entry) ? entry : null;
        }

        /// <summary>获取某模型可用的推理档位：已知模型按其能力字典，未收录模型用自定义或标准 7 档。</summary>
        public static string[] GetAvailableReasoningLevels(string modelId)
        {
            CodexModelCatalog model = Find(modelId);
            if (model != null) return model.ReasoningLevels ?? new string[0];
            if (customOptions.ReasoningLevels.Count > 0)
                return customOptions.ReasoningLevels.ToArray();
            return (string[])StandardReasoningLevels.Clone();
        }

        /// <summary>获取某模型可用的响应速度档位（不含 auto）：已知模型按其能力字典，未收录模型参考自定义选项。</summary>
        public static string[] GetAvailableSpeedTiers(string modelId)
        {
            CodexModelCatalog model = Find(modelId);
            if (model != null) return model.SpeedTiers ?? new string[0];
            var tiers = new List<string>();
            foreach (string tier in customOptions.SpeedTiers)
            {
                string normalized = NormalizeSpeed(tier);
                if (normalized != "auto" && !tiers.Contains(normalized))
                    tiers.Add(normalized);
            }
            return tiers.ToArray();
        }

        /// <summary>
        /// 切换型号导致原推理档位不被支持时，按强度阶梯就近匹配可用档位：
        /// 优先取不超过原强度的最高可用档位；若原强度低于所有可用档位，则取最低可用档位；
        /// 无法比较时回退到空串（使用模型默认）。
        /// </summary>
        public static string ResolveClosestReasoning(string preferred, string[] availableLevels)
        {
            string normalized = NormalizeReasoning(preferred);
            if (normalized.Length == 0) return "";
            if (availableLevels == null || availableLevels.Length == 0) return "";
            foreach (string level in availableLevels)
                if (String.Equals(level, normalized, StringComparison.Ordinal)) return level;

            int targetRank = ReasoningRank(normalized);
            if (targetRank < 0) return "";

            string bestLower = null;
            int bestLowerRank = -1;
            string bestHigher = null;
            int bestHigherRank = Int32.MaxValue;

            foreach (string level in availableLevels)
            {
                int rank = ReasoningRank(level);
                if (rank < 0) continue;
                if (rank <= targetRank && rank > bestLowerRank)
                {
                    bestLowerRank = rank;
                    bestLower = level;
                }
                else if (rank > targetRank && rank < bestHigherRank)
                {
                    bestHigherRank = rank;
                    bestHigher = level;
                }
            }
            if (bestLower != null) return bestLower;
            if (bestHigher != null) return bestHigher;
            return "";
        }

        /// <summary>切换型号导致原速度档位不被支持时，依次就近降档到可用加速档位或 auto。</summary>
        public static string ResolveClosestSpeed(string preferred, string[] availableSpeedTiers)
        {
            string normalized = NormalizeSpeed(preferred);
            if (normalized == "auto") return "auto";
            if (availableSpeedTiers == null || availableSpeedTiers.Length == 0) return "auto";
            foreach (string tier in availableSpeedTiers)
                if (String.Equals(tier, normalized, StringComparison.Ordinal)) return tier;
            if (normalized == "ultrafast" && Array.IndexOf(availableSpeedTiers, "priority") >= 0)
                return "priority";
            return "auto";
        }

        private static int ReasoningRank(string level)
        {
            return Array.IndexOf(StandardReasoningLevels, NormalizeReasoning(level));
        }

        public static string FormatReasoningLabel(string level)
        {
            string normalized = NormalizeReasoning(level);
            switch (normalized)
            {
                case "none": return "none - 关闭推理（最快）";
                case "minimal": return "minimal - 极简推理";
                case "low": return "low - 轻度推理（较快）";
                case "medium": return "medium - 均衡推理";
                case "high": return "high - 深度推理";
                case "xhigh": return "xhigh - 超高推理";
                case "max": return "max - 极限推理（最慢/高消耗）";
                default: return normalized + " - 自定义档位";
            }
        }

        public static string FormatSpeedLabel(string speed)
        {
            string normalized = NormalizeSpeed(speed);
            switch (normalized)
            {
                case "auto": return "自动（由 API 项目决定）";
                case "flex": return "弹性（Flex · 成本更低）";
                case "priority": return "快速（Fast / Priority）";
                case "ultrafast": return "极速（Ultrafast）";
                default: return normalized;
            }
        }

        public static string NormalizeReasoning(string value)
        {
            return (value ?? "").Trim().ToLowerInvariant();
        }

        public static string NormalizeSpeed(string value)
        {
            value = (value ?? "").Trim().ToLowerInvariant();
            if (value == "" || value == "default") return "auto";
            return value == "fast" ? "priority" : value;
        }

        private static string NormalizeSpeedTierOption(string value)
        {
            string normalized = NormalizeSpeed(value);
            return normalized == "auto" ? "" : normalized;
        }

        public static bool IsValidReasoningToken(string value)
        {
            string normalized = NormalizeReasoning(value);
            return normalized.Length > 0 && ReasoningTokenRegex.IsMatch(normalized);
        }

        public static void Validate(AppSettings settings)
        {
            var model = Find(settings.Model);
            string effort = NormalizeReasoning(settings.Reasoning);
            string speed = NormalizeSpeed(settings.ServiceTier);
            if (effort != "")
            {
                if (model != null)
                {
                    if (!model.ReasoningLevels.Contains(effort))
                        throw new InvalidOperationException("模型 " + settings.Model + " 的 API 推理档位不支持「" + effort +
                            "」。请选择此模型支持的档位或「使用模型默认」。");
                }
                else
                {
                    string[] allowed = GetAvailableReasoningLevels(settings.Model);
                    if (!allowed.Contains(effort))
                        throw new InvalidOperationException("模型 " + settings.Model + " 的推理档位不支持「" + effort +
                            "」。如需使用私有档位，可在 JSON 面板的 options.reasoning_levels 中添加。");
                }
            }
            if (speed != "auto")
            {
                string[] allowedSpeeds = GetAvailableSpeedTiers(settings.Model);
                if (!allowedSpeeds.Contains(speed))
                    throw new InvalidOperationException("模型 " + settings.Model + " 的 API 响应速度不支持「" + speed +
                        "」。请选择此模型支持的速度或「自动」。");
            }
        }

        public static bool NeedsSpeedCatalog(AppSettings settings)
        {
            string speed = NormalizeSpeed(settings.ServiceTier);
            return settings.CustomProviderMode && (speed == "priority" || speed == "ultrafast");
        }

        public static string GetSpeedCatalogFileName(string model, string speed)
        {
            return SanitizeFileNameSegment(model) + "." + SanitizeFileNameSegment(speed) + ".json";
        }

        private static string SanitizeFileNameSegment(string value)
        {
            string trimmed = (value ?? "").Trim();
            if (trimmed.Length == 0) return "model";
            char[] invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(trimmed.Length);
            foreach (char c in trimmed)
                sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
            return sb.ToString();
        }

        private static string[] NormalizeDistinct(IEnumerable<string> source, Func<string, string> normalizer)
        {
            var result = new List<string>();
            if (source == null) return result.ToArray();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string item in source)
            {
                string value = normalizer(item);
                if (!String.IsNullOrWhiteSpace(value) && seen.Add(value))
                    result.Add(value);
            }
            return result.ToArray();
        }

        public static string ReadBundled(string codexPath)
        {
            var startInfo = new ProcessStartInfo(CodexLauncher.FindCodexExe(codexPath), "debug models --bundled")
            {
                UseShellExecute = false, CreateNoWindow = true
            };
            CodexLauncher.ConfigureUtf8Capture(startInfo);
            using (var process = Process.Start(startInfo))
            {
                var output = process.StandardOutput.ReadToEndAsync();
                process.BeginErrorReadLine();
                if (!process.WaitForExit(5000))
                {
                    try { process.Kill(); }
                    catch (InvalidOperationException) { }
                    throw new TimeoutException("读取 Codex 模型目录超时。");
                }
                if (process.ExitCode != 0 || !output.Wait(1000))
                    throw new InvalidOperationException("无法读取 Codex 模型目录。请更新 Codex CLI 或选择自动速度。");
                return output.Result;
            }
        }

        public static string WithApiSpeed(string json, string model, string value)
        {
            var document = new XmlDocument { XmlResolver = null, PreserveWhitespace = true };
            using (var reader = JsonReaderWriterFactory.CreateJsonReader(Encoding.UTF8.GetBytes(json), XmlDictionaryReaderQuotas.Max))
                document.Load(reader);
            var entry = document.SelectNodes("/root/models/item").Cast<XmlElement>().FirstOrDefault(item =>
            {
                var slug = item["slug"];
                return slug != null && String.Equals(slug.InnerText, model, StringComparison.OrdinalIgnoreCase);
            });
            if (entry == null)
                throw new InvalidOperationException("当前 Codex 目录不含模型 " + model + "。请更新 Codex CLI 或选择自动速度。");

            var tiers = entry["service_tiers"];
            if (tiers == null || tiers.GetAttribute("type") != "array")
            {
                if (tiers != null) entry.RemoveChild(tiers);
                tiers = document.CreateElement("service_tiers");
                tiers.SetAttribute("type", "array");
                entry.AppendChild(tiers);
            }
            if (tiers.SelectNodes("item/id").Cast<XmlNode>().Any(id => id.InnerText == value)) return json;

            var tier = document.CreateElement("item");
            tier.SetAttribute("type", "object");
            foreach (var field in new[] { "id", "name", "description" })
            {
                var element = document.CreateElement(field);
                element.InnerText = field == "id" ? value : field == "name"
                    ? (value == "ultrafast" ? "Ultrafast" : "Fast") : "OpenAI Responses API service tier";
                tier.AppendChild(element);
            }
            tiers.AppendChild(tier);

            using (var stream = new MemoryStream())
            {
                using (var writer = JsonReaderWriterFactory.CreateJsonWriter(stream, Encoding.UTF8, false))
                    document.DocumentElement.WriteTo(writer);
                return Encoding.UTF8.GetString(stream.ToArray());
            }
        }
    }
}
