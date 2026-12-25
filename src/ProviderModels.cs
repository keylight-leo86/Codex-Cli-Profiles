using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Xml;

namespace CodexCliProfileManager
{
    /// <summary>
    /// 从 OpenAI 兼容提供商的 /models 端点获取真实模型 ID 列表。
    /// .NET Framework 4 默认不启用 TLS 1.2，这里在首次请求前显式开启。
    /// </summary>
    internal static class ProviderModels
    {
        private static bool tlsConfigured;

        /// <summary>
        /// 获取模型 ID 列表。依次尝试 {base}/models 与（base 不带 /v1 时）{base}/v1/models，
        /// 返回第一个解析出模型的响应；全部失败时抛出异常。
        /// </summary>
        public static List<string> FetchModelIds(string baseUrl, string apiKey, int timeoutMs)
        {
            return FetchModelIds(baseUrl, apiKey, timeoutMs, CancellationToken.None, null);
        }

        /// <summary>支持取消令牌与阶段提示的模型列表获取。仅在路径不存在或空列表时回退 /v1/models。</summary>
        public static List<string> FetchModelIds(string baseUrl, string apiKey, int timeoutMs,
            CancellationToken cancellationToken, Action<string> reportProgress)
        {
            string cleanedUrl = AppSettings.CleanBaseUrl(baseUrl);
            string cleanedKey = AppSettings.CleanApiKey(apiKey);
            if (String.IsNullOrWhiteSpace(cleanedUrl))
                throw new InvalidOperationException("API Base URL 为空。");
            if (String.IsNullOrWhiteSpace(cleanedKey))
                throw new InvalidOperationException("没有可用的 API Key。");
            Uri parsed;
            if (!Uri.TryCreate(cleanedUrl, UriKind.Absolute, out parsed) ||
                (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
                throw new InvalidOperationException("API Base URL 必须是有效的 http/https 地址。");

            string[] candidates = ChatCompletionsBridge.BuildModelsCandidates(cleanedUrl);

            EnsureTls();
            Exception lastError = null;
            for (int i = 0; i < candidates.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string candidate = candidates[i];
                if (reportProgress != null)
                {
                    Uri candidateUri;
                    string path = Uri.TryCreate(candidate, UriKind.Absolute, out candidateUri)
                        ? candidateUri.AbsolutePath : candidate;
                    reportProgress("正在请求 " + parsed.Host + path + "…");
                }
                try
                {
                    List<string> models = RequestModelIds(candidate, cleanedKey, timeoutMs, cancellationToken);
                    if (models.Count > 0) return models;
                    lastError = new InvalidOperationException(
                        "端点 " + candidate + " 返回的模型列表为空。");
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (WebException ex)
                {
                    if (cancellationToken.IsCancellationRequested)
                        throw new OperationCanceledException(cancellationToken);
                    lastError = ex;
                    if (!ShouldFallbackToNextCandidate(ex))
                        break;
                }
            }
            throw new InvalidOperationException(
                "无法从提供商获取模型列表：" + (lastError == null ? "未知错误" : lastError.Message));
        }

        /// <summary>仅当端点返回 404/405/501 时值得尝试 /v1/models；鉴权失败或网络超时直接短路。</summary>
        internal static bool ShouldFallbackToNextCandidate(WebException ex)
        {
            if (ex == null) return false;
            var response = ex.Response as HttpWebResponse;
            if (response == null) return false;
            return response.StatusCode == HttpStatusCode.NotFound ||
                response.StatusCode == HttpStatusCode.MethodNotAllowed ||
                response.StatusCode == HttpStatusCode.NotImplemented;
        }

        private static List<string> RequestModelIds(string url, string apiKey, int timeoutMs,
            CancellationToken cancellationToken)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "GET";
            request.Timeout = timeoutMs;
            request.ReadWriteTimeout = timeoutMs;
            request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            request.UserAgent = "CodexCliProfileManager/" + AppVersion.Semantic;
            request.Headers.Add("Authorization", "Bearer " + apiKey);

            using (cancellationToken.Register(delegate
            {
                try { request.Abort(); }
                catch { }
            }))
            {
                cancellationToken.ThrowIfCancellationRequested();
                using (var response = (HttpWebResponse)request.GetResponse())
                using (var stream = response.GetResponseStream())
                {
                    if (stream == null)
                        throw new InvalidOperationException("提供商返回了空响应。");
                    string body;
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        body = reader.ReadToEnd();
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    List<string> models = ParseModelIds(body);
                    if (models.Count == 0)
                        throw new InvalidOperationException("响应中没有解析到模型 ID。");
                    return models;
                }
            }
        }

        /// <summary>提取响应中 data（或顶层数组 / models）条目直属的 "id" 字符串值。</summary>
        internal static List<string> ParseModelIds(string body)
        {
            var result = new List<string>();
            if (String.IsNullOrWhiteSpace(body)) return result;

            XmlDocument document;
            try
            {
                document = new XmlDocument { XmlResolver = null };
                using (var reader = JsonReaderWriterFactory.CreateJsonReader(
                    Encoding.UTF8.GetBytes(body), XmlDictionaryReaderQuotas.Max))
                {
                    document.Load(reader);
                }
            }
            catch (XmlException)
            {
                return result;
            }

            XmlElement root = document.DocumentElement;
            if (root == null) return result;

            XmlNodeList items = root.SelectNodes("data/item");
            if (items == null || items.Count == 0)
                items = root.SelectNodes("models/item");
            if ((items == null || items.Count == 0) && root.GetAttribute("type") == "array")
                items = root.SelectNodes("item");
            if (items == null) return result;

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (XmlNode node in items)
            {
                var item = node as XmlElement;
                if (item == null) continue;
                XmlElement idElement = item["id"];
                if (idElement == null) continue;
                string id = idElement.InnerText;
                if (!String.IsNullOrWhiteSpace(id) && seen.Add(id))
                    result.Add(id);
            }
            result.Sort(StringComparer.OrdinalIgnoreCase);
            return result;
        }

        private static void EnsureTls()
        {
            if (tlsConfigured) return;
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                if (ServicePointManager.DefaultConnectionLimit < 32)
                    ServicePointManager.DefaultConnectionLimit = 32;
                ServicePointManager.Expect100Continue = false;
            }
            catch
            {
            }
            tlsConfigured = true;
        }
    }
}
