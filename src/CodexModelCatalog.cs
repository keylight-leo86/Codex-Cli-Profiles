using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml;

namespace CodexCliProfileManager
{
    [DataContract]
    internal sealed class CodexModelCatalog
    {
        private static readonly Dictionary<string, CodexModelCatalog> Models = Load();

        [DataMember(Name = "default_reasoning")]
        public string DefaultReasoning { get; private set; }
        [DataMember(Name = "reasoning", IsRequired = true)]
        public string[] ReasoningLevels { get; private set; }
        [DataMember(Name = "speed_tiers", IsRequired = true)]
        public string[] SpeedTiers { get; private set; }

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

        public static string[] ListModelIds()
        {
            return Models.Keys.OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToArray();
        }

        public static CodexModelCatalog Find(string model)
        {
            CodexModelCatalog entry;
            return Models.TryGetValue((model ?? "").Trim(), out entry) ? entry : null;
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

        public static void Validate(AppSettings settings)
        {
            var model = Find(settings.Model);
            string effort = NormalizeReasoning(settings.Reasoning);
            string speed = NormalizeSpeed(settings.ServiceTier);
            if (effort != "" && (model == null || !model.ReasoningLevels.Contains(effort)))
                throw new InvalidOperationException("模型 " + settings.Model + " 的 API 推理档位不支持「" + effort +
                    "」。请选择此模型支持的档位或「使用模型默认」。");
            if (speed != "auto" && (model == null || !model.SpeedTiers.Contains(speed)))
                throw new InvalidOperationException("模型 " + settings.Model + " 的 API 响应速度不支持「" + speed +
                    "」。请选择此模型支持的速度或「自动」。");
        }

        public static bool NeedsSpeedCatalog(AppSettings settings)
        {
            string speed = NormalizeSpeed(settings.ServiceTier);
            return settings.CustomProviderMode && (speed == "priority" || speed == "ultrafast");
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
