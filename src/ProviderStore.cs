using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace CodexCliProfileManager
{
    /// <summary>从提供商 /models 端点真实获取到的模型列表。</summary>
    internal sealed class FetchedProviderModels
    {
        public string ProviderId;
        public string BaseUrl;
        public List<string> Models = new List<string>();
    }

    /// <summary>
    /// 第三方 API 候选库：providers.v1.dat（Base64 竖线分隔）、
    /// models.v1.json（不含 Key 的模型目录，供定制 CLI 的 /model 热切换使用）与
    /// fetched-models.v1.json（从提供商 API 实际获取的模型列表）。
    /// 目录合并策略：某提供商 ID 有获取结果时，目录中该提供商以真实列表为准；
    /// 其余提供商使用候选库条目。
    /// 读写均为容错式：失败记录 LastLoadError/LastExportError，由界面层决定如何提示。
    /// </summary>
    internal sealed class ProviderStore
    {
        private readonly string providersPath;
        private readonly string modelCatalogPath;
        private readonly string fetchedModelsPath;
        private readonly List<ProviderPreset> presets = new List<ProviderPreset>();
        private readonly Dictionary<string, FetchedProviderModels> fetched =
            new Dictionary<string, FetchedProviderModels>(StringComparer.OrdinalIgnoreCase);

        public string LastLoadError;
        public string LastExportError;
        public string LastFetchedError;

        public IList<ProviderPreset> Presets
        {
            get { return presets; }
        }

        public ProviderStore(string providersPath, string modelCatalogPath, string fetchedModelsPath)
        {
            this.providersPath = providersPath;
            this.modelCatalogPath = modelCatalogPath;
            this.fetchedModelsPath = fetchedModelsPath;
        }

        // ---------- 候选 API 库 ----------

        public void Load()
        {
            presets.Clear();
            if (File.Exists(providersPath))
            {
                try
                {
                    foreach (string line in File.ReadAllLines(providersPath, Encoding.UTF8))
                    {
                        if (String.IsNullOrWhiteSpace(line) || line.StartsWith("#", StringComparison.Ordinal))
                            continue;
                        string[] fields = line.Split('|');
                        if (fields.Length != 6) continue;
                        var preset = new ProviderPreset();
                        preset.ProviderId = DecodeField(fields[0]);
                        preset.DisplayName = DecodeField(fields[1]);
                        preset.Model = DecodeField(fields[2]);
                        preset.BaseUrl = DecodeField(fields[3]);
                        preset.KeyEnvironmentName = DecodeField(fields[4]);
                        preset.ProtectedApiKey = DecodeField(fields[5]);
                        if (!String.IsNullOrWhiteSpace(preset.ProviderId)) presets.Add(preset);
                    }
                }
                catch (Exception ex)
                {
                    presets.Clear();
                    LastLoadError = ex.Message;
                }
            }

            fetched.Clear();
            if (File.Exists(fetchedModelsPath))
            {
                try
                {
                    foreach (FetchedProviderModels entry in ParseFetchedFile(
                        File.ReadAllText(fetchedModelsPath, Encoding.UTF8)))
                    {
                        if (!String.IsNullOrWhiteSpace(entry.ProviderId) &&
                            entry.Models.Count > 0)
                            fetched[entry.ProviderId] = entry;
                    }
                }
                catch (Exception ex)
                {
                    fetched.Clear();
                    LastFetchedError = ex.Message;
                }
            }
        }

        public void Save()
        {
            var sb = new StringBuilder();
            sb.AppendLine("# Codex CLI Profile Manager provider library v1");
            foreach (ProviderPreset preset in presets)
            {
                sb.Append(EncodeField(preset.ProviderId)).Append('|')
                    .Append(EncodeField(preset.DisplayName)).Append('|')
                    .Append(EncodeField(preset.Model)).Append('|')
                    .Append(EncodeField(preset.BaseUrl)).Append('|')
                    .Append(EncodeField(preset.KeyEnvironmentName)).Append('|')
                    .AppendLine(EncodeField(preset.ProtectedApiKey));
            }
            AtomicFile.WriteAllText(providersPath, sb.ToString());
            ExportModelCatalog();
        }

        public ProviderPreset Find(string providerId, string model)
        {
            return Find(presets, providerId, model);
        }

        public static ProviderPreset Find(IList<ProviderPreset> list, string providerId, string model)
        {
            foreach (ProviderPreset preset in list)
                if (String.Equals(preset.ProviderId, providerId, StringComparison.OrdinalIgnoreCase) &&
                    String.Equals(preset.Model, model, StringComparison.OrdinalIgnoreCase))
                    return preset;
            return null;
        }

        public static void Sort(IList<ProviderPreset> list)
        {
            var sortable = list as List<ProviderPreset>;
            if (sortable == null) return;
            sortable.Sort(delegate(ProviderPreset left, ProviderPreset right)
            {
                int byName = StringComparer.CurrentCultureIgnoreCase.Compare(
                    left.DisplayName, right.DisplayName);
                return byName != 0 ? byName : StringComparer.OrdinalIgnoreCase.Compare(
                    left.Model, right.Model);
            });
        }

        /// <summary>同一提供商 ID 下的候选模型必须使用相同的 Base URL 和 Key。</summary>
        public static void ValidateGroupCompatibility(IList<ProviderPreset> list,
            string providerId, string model, string baseUrl, string keyEnv, string apiKey)
        {
            foreach (ProviderPreset preset in list)
            {
                if (!String.Equals(preset.ProviderId, providerId, StringComparison.OrdinalIgnoreCase) ||
                    String.Equals(preset.Model, model, StringComparison.OrdinalIgnoreCase))
                    continue;

                bool sameBaseUrl = String.Equals(
                    NormalizeBaseUrl(preset.BaseUrl), NormalizeBaseUrl(baseUrl),
                    StringComparison.OrdinalIgnoreCase);
                bool sameKey;
                if (!String.IsNullOrWhiteSpace(preset.KeyEnvironmentName) ||
                    !String.IsNullOrWhiteSpace(keyEnv))
                {
                    sameKey = String.Equals((preset.KeyEnvironmentName ?? "").Trim(), (keyEnv ?? "").Trim(),
                        StringComparison.OrdinalIgnoreCase);
                }
                else
                {
                    try
                    {
                        sameKey = String.Equals(Crypto.UnprotectSecret(preset.ProtectedApiKey),
                            apiKey, StringComparison.Ordinal);
                    }
                    catch
                    {
                        sameKey = false;
                    }
                }

                if (!sameBaseUrl || !sameKey)
                    throw new InvalidOperationException(
                        "同一提供商 ID 下的候选模型必须使用相同的 API Base URL 和 Key。" +
                        "如需保存另一个接口或 Key，请使用新的提供商 ID。");
            }
        }

        public static string NormalizeBaseUrl(string value)
        {
            return (value ?? "").Trim().TrimEnd('/');
        }

        // ---------- 获取到的模型列表 ----------

        public FetchedProviderModels GetFetched(string providerId)
        {
            FetchedProviderModels entry;
            return fetched.TryGetValue(providerId, out entry) ? entry : null;
        }

        public string[] GetFetchedModelIds(string providerId, string baseUrl)
        {
            var entry = GetFetched((providerId ?? "").Trim());
            return entry != null && String.Equals(NormalizeBaseUrl(entry.BaseUrl),
                NormalizeBaseUrl(baseUrl), StringComparison.Ordinal)
                ? entry.Models.ToArray() : new string[0];
        }

        /// <summary>保存某次获取的提供商模型列表，并立即刷新模型目录。</summary>
        public void SaveFetched(string providerId, string baseUrl, IList<string> models)
        {
            var entry = new FetchedProviderModels();
            entry.ProviderId = providerId;
            entry.BaseUrl = baseUrl ?? "";
            entry.Models = new List<string>(models);
            entry.Models.Sort(StringComparer.OrdinalIgnoreCase);
            fetched[providerId] = entry;
            WriteFetchedFile();
            ExportModelCatalog();
        }

        // ---------- 模型目录 ----------

        public void ExportModelCatalog()
        {
            try
            {
                // 候选库条目；已有获取结果的提供商跳过（目录以真实列表为准）。
                var entries = new List<ProviderPreset>();
                foreach (ProviderPreset preset in presets)
                {
                    if (fetched.ContainsKey(preset.ProviderId)) continue;
                    entries.Add(preset);
                }
                // 去重：同一提供商 + 模型只保留一条。
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var sb = new StringBuilder();
                sb.AppendLine("{");
                sb.AppendLine("  \"version\": 1,");
                sb.AppendLine("  \"models\": [");
                bool first = true;

                foreach (ProviderPreset preset in entries)
                {
                    string dedupeKey = preset.ProviderId + "\u0001" + preset.Model;
                    if (!seen.Add(dedupeKey)) continue;
                    if (!first) sb.Append(',').AppendLine();
                    first = false;
                    sb.Append("    {\"provider_id\": ").Append(TomlGenerator.JsonString(preset.ProviderId))
                        .Append(", \"model\": ").Append(TomlGenerator.JsonString(preset.Model))
                        .Append(", \"display_name\": ").Append(TomlGenerator.JsonString(preset.DisplayName))
                        .Append(", \"base_url\": ").Append(TomlGenerator.JsonString(preset.BaseUrl)).Append("}");
                }

                foreach (FetchedProviderModels entry in fetched.Values)
                {
                    foreach (string model in entry.Models)
                    {
                        string dedupeKey = entry.ProviderId + "\u0001" + model;
                        if (!seen.Add(dedupeKey)) continue;
                        if (!first) sb.Append(',').AppendLine();
                        first = false;
                        sb.Append("    {\"provider_id\": ").Append(TomlGenerator.JsonString(entry.ProviderId))
                            .Append(", \"model\": ").Append(TomlGenerator.JsonString(model))
                            .Append(", \"display_name\": ").Append(TomlGenerator.JsonString(model))
                            .Append(", \"base_url\": ").Append(TomlGenerator.JsonString(entry.BaseUrl)).Append("}");
                    }
                }

                sb.AppendLine();
                sb.AppendLine("  ]");
                sb.AppendLine("}");
                AtomicFile.WriteAllText(modelCatalogPath, sb.ToString());
            }
            catch (Exception ex)
            {
                LastExportError = ex.Message;
            }
        }

        // ---------- fetched-models.v1.json ----------

        private void WriteFetchedFile()
        {
            var sb = new StringBuilder();
            sb.AppendLine("{");
            sb.AppendLine("  \"version\": 1,");
            sb.AppendLine("  \"providers\": [");
            bool first = true;
            foreach (FetchedProviderModels entry in fetched.Values)
            {
                if (!first) sb.Append(',').AppendLine();
                first = false;
                sb.Append("    {\"provider_id\": ").Append(TomlGenerator.JsonString(entry.ProviderId))
                    .Append(", \"base_url\": ").Append(TomlGenerator.JsonString(entry.BaseUrl))
                    .Append(", \"models\": [");
                for (int i = 0; i < entry.Models.Count; i++)
                {
                    if (i > 0) sb.Append(", ");
                    sb.Append(TomlGenerator.JsonString(entry.Models[i]));
                }
                sb.Append("]}");
            }
            sb.AppendLine();
            sb.AppendLine("  ]");
            sb.AppendLine("}");
            AtomicFile.WriteAllText(fetchedModelsPath, sb.ToString());
        }

        /// <summary>解析自产格式：花括号配平提取 providers 数组内每个对象。</summary>
        private static List<FetchedProviderModels> ParseFetchedFile(string content)
        {
            var result = new List<FetchedProviderModels>();
            if (String.IsNullOrEmpty(content)) return result;

            int providersIndex = content.IndexOf("\"providers\"", StringComparison.Ordinal);
            if (providersIndex < 0) return result;
            int arrayStart = content.IndexOf('[', providersIndex);
            if (arrayStart < 0) return result;

            int depth = 0;
            int objectStart = -1;
            for (int i = arrayStart; i < content.Length; i++)
            {
                char c = content[i];
                if (c == '{')
                {
                    if (depth == 0) objectStart = i;
                    depth++;
                }
                else if (c == '}')
                {
                    depth--;
                    if (depth == 0 && objectStart >= 0)
                    {
                        FetchedProviderModels entry = ParseFetchedObject(
                            content.Substring(objectStart, i - objectStart + 1));
                        if (entry != null) result.Add(entry);
                        objectStart = -1;
                    }
                    if (depth < 0) break;
                }
                else if (c == ']' && depth == 0)
                {
                    break;
                }
            }
            return result;
        }

        private static FetchedProviderModels ParseFetchedObject(string block)
        {
            string providerId = ExtractJsonString(block, "\"provider_id\"");
            if (String.IsNullOrWhiteSpace(providerId)) return null;
            var entry = new FetchedProviderModels();
            entry.ProviderId = providerId;
            entry.BaseUrl = ExtractJsonString(block, "\"base_url\"") ?? "";
            entry.Models = ExtractJsonStringArray(block, "\"models\"");
            return entry;
        }

        internal static string ExtractJsonString(string block, string key)
        {
            int keyIndex = block.IndexOf(key, StringComparison.Ordinal);
            if (keyIndex < 0) return null;
            int colon = block.IndexOf(':', keyIndex + key.Length);
            if (colon < 0) return null;
            int i = colon + 1;
            while (i < block.Length && Char.IsWhiteSpace(block[i])) i++;
            if (i >= block.Length || block[i] != '"') return null;
            i++;
            var sb = new StringBuilder();
            while (i < block.Length && block[i] != '"')
            {
                char c = block[i];
                if (c == '\\' && i + 1 < block.Length)
                {
                    i++;
                    char escaped = block[i];
                    switch (escaped)
                    {
                        case '\\': sb.Append('\\'); break;
                        case '"': sb.Append('"'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        default: sb.Append(escaped); break;
                    }
                }
                else
                {
                    sb.Append(c);
                }
                i++;
            }
            return sb.ToString();
        }

        internal static List<string> ExtractJsonStringArray(string block, string key)
        {
            var result = new List<string>();
            int keyIndex = block.IndexOf(key, StringComparison.Ordinal);
            if (keyIndex < 0) return result;
            int arrayStart = block.IndexOf('[', keyIndex);
            if (arrayStart < 0) return result;
            int arrayEnd = block.IndexOf(']', arrayStart);
            if (arrayEnd < 0) arrayEnd = block.Length;
            int i = arrayStart + 1;
            while (i < arrayEnd)
            {
                while (i < arrayEnd && Char.IsWhiteSpace(block[i])) i++;
                if (i >= arrayEnd || block[i] != '"') { i++; continue; }
                i++;
                var sb = new StringBuilder();
                while (i < arrayEnd && block[i] != '"')
                {
                    char c = block[i];
                    if (c == '\\' && i + 1 < arrayEnd)
                    {
                        i++;
                        char escaped = block[i];
                        switch (escaped)
                        {
                            case '\\': sb.Append('\\'); break;
                            case '"': sb.Append('"'); break;
                            case 'n': sb.Append('\n'); break;
                            case 'r': sb.Append('\r'); break;
                            case 't': sb.Append('\t'); break;
                            default: sb.Append(escaped); break;
                        }
                    }
                    else
                    {
                        sb.Append(c);
                    }
                    i++;
                }
                if (sb.Length > 0) result.Add(sb.ToString());
                i++;
            }
            return result;
        }

        private static string EncodeField(string value)
        {
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(value ?? ""));
        }

        private static string DecodeField(string value)
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(value));
        }
    }
}
