using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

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
            if (String.IsNullOrWhiteSpace(baseUrl))
                throw new InvalidOperationException("API Base URL 为空。");
            if (String.IsNullOrWhiteSpace(apiKey))
                throw new InvalidOperationException("没有可用的 API Key。");
            Uri parsed;
            if (!Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out parsed) ||
                (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
                throw new InvalidOperationException("API Base URL 必须是有效的 http/https 地址。");

            string trimmed = baseUrl.Trim().TrimEnd('/');
            var candidates = new List<string> { trimmed + "/models" };
            if (!trimmed.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
                candidates.Add(trimmed + "/v1/models");

            EnsureTls();
            Exception lastError = null;
            foreach (string candidate in candidates)
            {
                try
                {
                    List<string> models = RequestModelIds(candidate, apiKey, timeoutMs);
                    if (models.Count > 0) return models;
                    lastError = new InvalidOperationException(
                        "端点 " + candidate + " 返回的模型列表为空。");
                }
                catch (WebException ex)
                {
                    // 404/405 等端点不存在的情况继续尝试下一个候选；其余网络错误也继续。
                    lastError = ex;
                }
            }
            throw new InvalidOperationException(
                "无法从提供商获取模型列表：" + (lastError == null ? "未知错误" : lastError.Message));
        }

        private static List<string> RequestModelIds(string url, string apiKey, int timeoutMs)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "GET";
            request.Timeout = timeoutMs;
            request.ReadWriteTimeout = timeoutMs;
            request.UserAgent = "CodexCliProfileManager/1.2";
            request.Headers.Add("Authorization", "Bearer " + apiKey);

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
                List<string> models = ParseModelIds(body);
                if (models.Count == 0)
                    throw new InvalidOperationException("响应中没有解析到模型 ID。");
                return models;
            }
        }

        /// <summary>提取响应中 data 数组（或全文）里的 "id" 字符串值。</summary>
        internal static List<string> ParseModelIds(string body)
        {
            var result = new List<string>();
            if (String.IsNullOrWhiteSpace(body)) return result;

            int dataIndex = body.IndexOf("\"data\"", StringComparison.Ordinal);
            string scope = dataIndex >= 0 ? body.Substring(dataIndex) : body;

            MatchCollection matches = Regex.Matches(scope, "\"id\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
            foreach (Match match in matches)
            {
                string id = UnescapeJson(match.Groups[1].Value);
                if (!String.IsNullOrWhiteSpace(id) && !result.Contains(id))
                    result.Add(id);
            }
            result.Sort(StringComparer.OrdinalIgnoreCase);
            return result;
        }

        private static string UnescapeJson(string value)
        {
            var sb = new StringBuilder(value.Length);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c == '\\' && i + 1 < value.Length)
                {
                    i++;
                    char escaped = value[i];
                    switch (escaped)
                    {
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
            }
            return sb.ToString();
        }

        private static void EnsureTls()
        {
            if (tlsConfigured) return;
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            }
            catch
            {
            }
            tlsConfigured = true;
        }
    }
}
