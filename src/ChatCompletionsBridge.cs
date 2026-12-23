using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Xml;

namespace CodexCliProfileManager
{
    /// <summary>
    /// 零外部依赖的本地协议桥接器：在 127.0.0.1 临时端口监听 OpenAI Responses API (/v1/responses)，
    /// 实时转换为上游 OpenAI Chat Completions API (/chat/completions)，并将流式 SSE 翻译回 Responses 事件流。
    /// 支持作为进程内实例（测试主模型）或隐藏子进程（--bridge，随 CLI 窗口生命周期自动退场）运行。
    /// </summary>
    internal sealed class ChatCompletionsBridge : IDisposable
    {
        public const string UpstreamEnvName = "CODEX_CLI_PM_BRIDGE_UPSTREAM";
        public const string KeyEnvPointerName = "CODEX_CLI_PM_BRIDGE_KEY_ENV";
        private static bool tlsConfigured;

        private readonly string upstreamBaseUrl;
        private readonly string apiKey;
        private readonly TcpListener listener;
        private readonly Thread acceptThread;
        private readonly object endpointLock = new object();
        private string cachedChatEndpoint;
        private volatile bool stopping;

        public int Port { get; private set; }

        public string LocalBaseUrl
        {
            get { return "http://127.0.0.1:" + Port + "/v1"; }
        }

        public ChatCompletionsBridge(string upstreamBaseUrl, string apiKey)
        {
            if (String.IsNullOrWhiteSpace(upstreamBaseUrl))
                throw new InvalidOperationException("Chat 桥接上游 API Base URL 不能为空。");
            this.upstreamBaseUrl = upstreamBaseUrl.Trim().TrimEnd('/');
            this.apiKey = apiKey ?? "";
            EnsureTls();

            listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;

            acceptThread = new Thread(AcceptLoop);
            acceptThread.IsBackground = true;
            acceptThread.Name = "ChatCompletionsBridge";
            acceptThread.Start();
        }

        /// <summary>
        /// 独立伴随子进程入口：CodexCliProfileManager.exe --bridge --parent-pid &lt;pid&gt; --port-file &lt;path&gt;
        /// 从子进程环境变量读取上游地址与密钥（密钥绝不出现在命令行），父进程退出后自动结束。
        /// </summary>
        public static int RunCompanionProcess(string[] args)
        {
            int parentPid = 0;
            string portFile = null;
            for (int i = 0; i < args.Length; i++)
            {
                if (String.Equals(args[i], "--parent-pid", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    Int32.TryParse(args[++i], out parentPid);
                else if (String.Equals(args[i], "--port-file", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    portFile = args[++i];
            }

            string upstream = Environment.GetEnvironmentVariable(UpstreamEnvName);
            string keyEnvName = Environment.GetEnvironmentVariable(KeyEnvPointerName);
            string key = String.IsNullOrWhiteSpace(keyEnvName)
                ? "" : (Environment.GetEnvironmentVariable(keyEnvName) ?? "");
            if (String.IsNullOrWhiteSpace(upstream))
                return 2;

            try
            {
                using (var bridge = new ChatCompletionsBridge(upstream, key))
                {
                    if (!String.IsNullOrWhiteSpace(portFile))
                        File.WriteAllText(portFile, bridge.Port.ToString(CultureInfo.InvariantCulture), Encoding.ASCII);

                    while (true)
                    {
                        if (parentPid > 0 && !IsProcessAlive(parentPid))
                            break;
                        Thread.Sleep(400);
                    }
                }
                return 0;
            }
            catch
            {
                return 1;
            }
        }

        private static bool IsProcessAlive(int pid)
        {
            try
            {
                using (Process process = Process.GetProcessById(pid))
                    return !process.HasExited;
            }
            catch
            {
                return false;
            }
        }

        public void Dispose()
        {
            stopping = true;
            try { listener.Stop(); }
            catch { }
        }

        private void AcceptLoop()
        {
            while (!stopping)
            {
                TcpClient client = null;
                try
                {
                    client = listener.AcceptTcpClient();
                }
                catch
                {
                    if (stopping) break;
                    continue;
                }

                TcpClient captured = client;
                ThreadPool.QueueUserWorkItem(delegate { HandleClient(captured); });
            }
        }

        private void HandleClient(TcpClient client)
        {
            using (client)
            {
                try
                {
                    client.ReceiveTimeout = 60000;
                    client.SendTimeout = 300000;
                    using (NetworkStream stream = client.GetStream())
                    {
                        HttpRequestData request = ReadHttpRequest(stream);
                        if (request == null) return;

                        string pathOnly = StripQuery(request.Path);
                        if (String.Equals(request.Method, "GET", StringComparison.OrdinalIgnoreCase) &&
                            (pathOnly.EndsWith("/models", StringComparison.OrdinalIgnoreCase)))
                        {
                            HandleModelsPassThrough(stream, request);
                            return;
                        }

                        if (String.Equals(request.Method, "POST", StringComparison.OrdinalIgnoreCase) &&
                            (pathOnly.EndsWith("/responses", StringComparison.OrdinalIgnoreCase)))
                        {
                            HandleResponsesRequest(stream, request);
                            return;
                        }

                        WriteJsonResponse(stream, 404, "Not Found",
                            "{\"error\":{\"message\":\"Unsupported bridge endpoint: " +
                            EscapeJsonContent(request.Method + " " + request.Path) + "\",\"type\":\"invalid_request_error\"}}");
                    }
                }
                catch
                {
                }
            }
        }

        private void HandleModelsPassThrough(NetworkStream downstream, HttpRequestData request)
        {
            string authHeader = ResolveAuthorizationHeader(request);
            string[] candidates = BuildModelsCandidates(upstreamBaseUrl);
            for (int i = 0; i < candidates.Length; i++)
            {
                try
                {
                    var req = (HttpWebRequest)WebRequest.Create(candidates[i]);
                    req.Method = "GET";
                    req.Timeout = 15000;
                    req.ReadWriteTimeout = 15000;
                    if (!String.IsNullOrEmpty(authHeader))
                        req.Headers["Authorization"] = authHeader;
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    using (var rs = resp.GetResponseStream())
                    using (var reader = new StreamReader(rs, Encoding.UTF8))
                    {
                        WriteJsonResponse(downstream, (int)resp.StatusCode, resp.StatusDescription, reader.ReadToEnd());
                        return;
                    }
                }
                catch (WebException ex)
                {
                    var httpResp = ex.Response as HttpWebResponse;
                    if (httpResp != null && i < candidates.Length - 1 &&
                        (httpResp.StatusCode == HttpStatusCode.NotFound || httpResp.StatusCode == HttpStatusCode.MethodNotAllowed))
                        continue;
                    WriteWebExceptionResponse(downstream, ex);
                    return;
                }
            }
        }

        private void HandleResponsesRequest(NetworkStream downstream, HttpRequestData request)
        {
            string bodyText = Encoding.UTF8.GetString(request.Body);
            ChatTranslationResult translated;
            try
            {
                translated = TranslateResponsesRequestToChat(bodyText);
            }
            catch (Exception ex)
            {
                WriteJsonResponse(downstream, 400, "Bad Request",
                    "{\"error\":{\"message\":\"Bridge request translation failed: " +
                    EscapeJsonContent(ex.Message) + "\",\"type\":\"invalid_request_error\"}}");
                return;
            }

            string authHeader = ResolveAuthorizationHeader(request);
            string[] candidates = GetChatEndpointCandidates();
            byte[] chatBodyBytes = Encoding.UTF8.GetBytes(translated.ChatRequestJson);

            for (int i = 0; i < candidates.Length; i++)
            {
                string endpoint = candidates[i];
                try
                {
                    var upstreamReq = (HttpWebRequest)WebRequest.Create(endpoint);
                    upstreamReq.Method = "POST";
                    upstreamReq.ContentType = "application/json; charset=utf-8";
                    upstreamReq.Accept = translated.Stream ? "text/event-stream, application/json" : "application/json";
                    upstreamReq.Timeout = 300000;
                    upstreamReq.ReadWriteTimeout = 300000;
                    upstreamReq.UserAgent = "CodexCliProfileManager/" + AppVersion.Semantic;
                    upstreamReq.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                    if (!String.IsNullOrEmpty(authHeader))
                        upstreamReq.Headers["Authorization"] = authHeader;
                    upstreamReq.ContentLength = chatBodyBytes.Length;

                    using (Stream reqStream = upstreamReq.GetRequestStream())
                    {
                        reqStream.Write(chatBodyBytes, 0, chatBodyBytes.Length);
                    }

                    using (var upstreamResp = (HttpWebResponse)upstreamReq.GetResponse())
                    using (Stream respStream = upstreamResp.GetResponseStream())
                    {
                        lock (endpointLock) cachedChatEndpoint = endpoint;
                        string contentType = upstreamResp.ContentType ?? "";
                        bool isSse = contentType.IndexOf("text/event-stream", StringComparison.OrdinalIgnoreCase) >= 0;

                        if (translated.Stream)
                        {
                            WriteSseHeaders(downstream);
                            if (isSse)
                            {
                                TranslateChatSseStreamToResponses(respStream, downstream, translated.Model);
                            }
                            else
                            {
                                string jsonBody = ReadAllUtf8(respStream);
                                EmitNonStreamingChatJsonAsResponsesSse(jsonBody, downstream, translated.Model);
                            }
                            WriteChunkEnd(downstream);
                        }
                        else
                        {
                            string jsonBody = ReadAllUtf8(respStream);
                            string responseJson = BuildResponsesJsonFromChatJson(jsonBody, translated.Model);
                            WriteJsonResponse(downstream, 200, "OK", responseJson);
                        }
                        return;
                    }
                }
                catch (WebException ex)
                {
                    var httpResp = ex.Response as HttpWebResponse;
                    if (httpResp != null && i < candidates.Length - 1 &&
                        (httpResp.StatusCode == HttpStatusCode.NotFound || httpResp.StatusCode == HttpStatusCode.MethodNotAllowed))
                        continue;
                    WriteWebExceptionResponse(downstream, ex);
                    return;
                }
                catch (Exception ex)
                {
                    WriteJsonResponse(downstream, 502, "Bad Gateway",
                        "{\"error\":{\"message\":\"Chat Completions bridge error: " +
                        EscapeJsonContent(ex.Message) + "\",\"type\":\"api_error\"}}");
                    return;
                }
            }
        }

        private string ResolveAuthorizationHeader(HttpRequestData request)
        {
            string incoming;
            if (request.Headers.TryGetValue("authorization", out incoming) && !String.IsNullOrWhiteSpace(incoming))
                return incoming.Trim();
            if (!String.IsNullOrWhiteSpace(apiKey))
                return "Bearer " + apiKey;
            return "";
        }

        private string[] GetChatEndpointCandidates()
        {
            lock (endpointLock)
            {
                if (!String.IsNullOrEmpty(cachedChatEndpoint))
                    return new[] { cachedChatEndpoint };
            }
            return BuildChatEndpointCandidates(upstreamBaseUrl);
        }

        internal static string[] BuildChatEndpointCandidates(string baseUrl)
        {
            string trimmed = (baseUrl ?? "").Trim().TrimEnd('/');
            if (trimmed.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
                return new[] { trimmed };

            var candidates = new List<string> { trimmed + "/chat/completions" };
            Uri parsed;
            if (Uri.TryCreate(trimmed, UriKind.Absolute, out parsed))
            {
                string path = (parsed.AbsolutePath ?? "").TrimEnd('/');
                if (path.Length == 0)
                    candidates.Add(trimmed + "/v1/chat/completions");
            }
            return candidates.ToArray();
        }

        private static string[] BuildModelsCandidates(string baseUrl)
        {
            string trimmed = (baseUrl ?? "").Trim().TrimEnd('/');
            if (trimmed.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
                trimmed = trimmed.Substring(0, trimmed.Length - "/chat/completions".Length).TrimEnd('/');
            var list = new List<string> { trimmed + "/models" };
            if (!trimmed.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
                list.Add(trimmed + "/v1/models");
            return list.ToArray();
        }

        // ---------- Responses 请求 -> Chat Completions 请求 ----------

        internal sealed class ChatTranslationResult
        {
            public string Model = "";
            public bool Stream = true;
            public string ChatRequestJson = "";
        }

        private sealed class ChatToolCall
        {
            public string Id = "";
            public string Name = "";
            public string Arguments = "{}";
        }

        private sealed class ChatMessage
        {
            public string Role = "user";
            public string TextContent;
            public List<string> MultimodalParts;
            public string ToolCallId;
            public List<ChatToolCall> ToolCalls;
        }

        internal static ChatTranslationResult TranslateResponsesRequestToChat(string responsesBody)
        {
            XmlElement root = LoadJson(responsesBody);
            string model = ReadString(root, "model");
            bool stream = ReadBool(root, "stream", true);

            var messages = new List<ChatMessage>();
            string instructions = ReadString(root, "instructions");
            if (!String.IsNullOrEmpty(instructions))
            {
                messages.Add(new ChatMessage { Role = "system", TextContent = instructions });
            }

            XmlElement inputEl = root["input"];
            if (inputEl != null)
            {
                if (inputEl.GetAttribute("type") == "string")
                {
                    messages.Add(new ChatMessage { Role = "user", TextContent = inputEl.InnerText ?? "" });
                }
                else if (inputEl.GetAttribute("type") == "array")
                {
                    foreach (XmlNode child in inputEl.ChildNodes)
                    {
                        var item = child as XmlElement;
                        if (item == null) continue;
                        AppendInputItemToMessages(item, messages);
                    }
                }
            }

            var translatedTools = new List<string>();
            XmlElement toolsEl = root["tools"];
            if (toolsEl != null && toolsEl.GetAttribute("type") == "array")
            {
                foreach (XmlNode child in toolsEl.ChildNodes)
                {
                    var tool = child as XmlElement;
                    if (tool == null) continue;
                    string toolType = ReadString(tool, "type");
                    if (!String.Equals(toolType, "function", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string toolName = ReadString(tool, "name");
                    if (String.IsNullOrWhiteSpace(toolName)) continue;
                    string description = ReadString(tool, "description");
                    XmlElement parametersEl = tool["parameters"];

                    var tsb = new StringBuilder();
                    tsb.Append("{\"type\":\"function\",\"function\":{\"name\":")
                        .Append(TomlGenerator.JsonString(toolName));
                    if (!String.IsNullOrEmpty(description))
                        tsb.Append(",\"description\":").Append(TomlGenerator.JsonString(description));
                    tsb.Append(",\"parameters\":");
                    if (parametersEl != null && parametersEl.GetAttribute("type") == "object")
                        WriteXmlElementAsJson(tsb, parametersEl);
                    else
                        tsb.Append("{\"type\":\"object\",\"properties\":{}}");
                    tsb.Append("}}");
                    translatedTools.Add(tsb.ToString());
                }
            }

            var sb = new StringBuilder();
            sb.Append("{\"model\":").Append(TomlGenerator.JsonString(model));
            sb.Append(",\"stream\":").Append(stream ? "true" : "false");
            sb.Append(",\"messages\":[");
            for (int i = 0; i < messages.Count; i++)
            {
                if (i > 0) sb.Append(',');
                WriteChatMessageJson(sb, messages[i]);
            }
            sb.Append(']');

            if (translatedTools.Count > 0)
            {
                sb.Append(",\"tools\":[");
                for (int i = 0; i < translatedTools.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append(translatedTools[i]);
                }
                sb.Append(']');

                string toolChoiceJson = TranslateToolChoice(root["tool_choice"]);
                if (!String.IsNullOrEmpty(toolChoiceJson))
                    sb.Append(",\"tool_choice\":").Append(toolChoiceJson);

                XmlElement parallelEl = root["parallel_tool_calls"];
                if (parallelEl != null && parallelEl.GetAttribute("type") == "boolean")
                    sb.Append(",\"parallel_tool_calls\":").Append(parallelEl.InnerText);
            }

            XmlElement reasoningEl = root["reasoning"];
            if (reasoningEl != null && reasoningEl.GetAttribute("type") == "object")
            {
                string effort = ReadString(reasoningEl, "effort");
                if (!String.IsNullOrWhiteSpace(effort))
                    sb.Append(",\"reasoning_effort\":").Append(TomlGenerator.JsonString(effort.Trim()));
            }

            XmlElement maxTokensEl = root["max_output_tokens"];
            if (maxTokensEl != null && maxTokensEl.GetAttribute("type") == "number")
                sb.Append(",\"max_tokens\":").Append(maxTokensEl.InnerText);

            XmlElement tempEl = root["temperature"];
            if (tempEl != null && tempEl.GetAttribute("type") == "number")
                sb.Append(",\"temperature\":").Append(tempEl.InnerText);

            XmlElement topPEl = root["top_p"];
            if (topPEl != null && topPEl.GetAttribute("type") == "number")
                sb.Append(",\"top_p\":").Append(topPEl.InnerText);

            sb.Append('}');

            return new ChatTranslationResult
            {
                Model = model,
                Stream = stream,
                ChatRequestJson = sb.ToString()
            };
        }

        private static void AppendInputItemToMessages(XmlElement item, List<ChatMessage> messages)
        {
            string type = ReadString(item, "type");
            if (String.Equals(type, "reasoning", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(type, "item_reference", StringComparison.OrdinalIgnoreCase))
                return;

            if (String.Equals(type, "function_call", StringComparison.OrdinalIgnoreCase))
            {
                string callId = ReadString(item, "call_id");
                if (String.IsNullOrWhiteSpace(callId)) callId = ReadString(item, "id");
                if (String.IsNullOrWhiteSpace(callId)) callId = "call_" + Guid.NewGuid().ToString("N").Substring(0, 12);
                string name = ReadString(item, "name");
                string arguments = ReadString(item, "arguments");
                if (String.IsNullOrEmpty(arguments)) arguments = "{}";

                var call = new ChatToolCall { Id = callId, Name = name, Arguments = arguments };
                if (messages.Count > 0 && messages[messages.Count - 1].Role == "assistant")
                {
                    ChatMessage last = messages[messages.Count - 1];
                    if (last.ToolCalls == null) last.ToolCalls = new List<ChatToolCall>();
                    last.ToolCalls.Add(call);
                }
                else
                {
                    messages.Add(new ChatMessage
                    {
                        Role = "assistant",
                        TextContent = null,
                        ToolCalls = new List<ChatToolCall> { call }
                    });
                }
                return;
            }

            if (String.Equals(type, "function_call_output", StringComparison.OrdinalIgnoreCase))
            {
                string callId = ReadString(item, "call_id");
                string outputText = ExtractOutputText(item["output"]);
                messages.Add(new ChatMessage
                {
                    Role = "tool",
                    ToolCallId = callId,
                    TextContent = outputText
                });
                return;
            }

            // Standard message item (or role-bearing object)
            string role = ReadString(item, "role");
            if (String.IsNullOrWhiteSpace(role)) return;
            role = role.Trim().ToLowerInvariant();
            if (role == "developer") role = "system";

            XmlElement contentEl = item["content"];
            if (contentEl == null)
            {
                messages.Add(new ChatMessage { Role = role, TextContent = "" });
                return;
            }

            if (contentEl.GetAttribute("type") == "string")
            {
                messages.Add(new ChatMessage { Role = role, TextContent = contentEl.InnerText ?? "" });
                return;
            }

            if (contentEl.GetAttribute("type") == "array")
            {
                var textParts = new List<string>();
                var multiParts = new List<string>();
                bool hasImage = false;

                foreach (XmlNode partNode in contentEl.ChildNodes)
                {
                    var part = partNode as XmlElement;
                    if (part == null) continue;
                    string partType = ReadString(part, "type");
                    if (partType == "input_image" || partType == "image_url")
                    {
                        string imageUrl = ReadString(part, "image_url");
                        if (String.IsNullOrEmpty(imageUrl) && part["image_url"] != null)
                            imageUrl = ReadString(part["image_url"], "url");
                        if (!String.IsNullOrEmpty(imageUrl))
                        {
                            hasImage = true;
                            multiParts.Add("{\"type\":\"image_url\",\"image_url\":{\"url\":" +
                                TomlGenerator.JsonString(imageUrl) + "}}");
                        }
                    }
                    else
                    {
                        string text = ReadString(part, "text");
                        if (String.IsNullOrEmpty(text) && partType == "refusal")
                            text = ReadString(part, "refusal");
                        if (text != null)
                        {
                            textParts.Add(text);
                            multiParts.Add("{\"type\":\"text\",\"text\":" + TomlGenerator.JsonString(text) + "}");
                        }
                    }
                }

                if (hasImage && role == "user")
                {
                    messages.Add(new ChatMessage { Role = role, MultimodalParts = multiParts });
                }
                else
                {
                    messages.Add(new ChatMessage { Role = role, TextContent = String.Join("\n", textParts.ToArray()) });
                }
            }
        }

        private static string ExtractOutputText(XmlElement outputEl)
        {
            if (outputEl == null) return "";
            string type = outputEl.GetAttribute("type");
            if (type == "string") return outputEl.InnerText ?? "";
            if (type == "array")
            {
                var texts = new List<string>();
                foreach (XmlNode node in outputEl.ChildNodes)
                {
                    var part = node as XmlElement;
                    if (part == null) continue;
                    string text = ReadString(part, "text");
                    if (!String.IsNullOrEmpty(text)) texts.Add(text);
                }
                return String.Join("\n", texts.ToArray());
            }
            var sb = new StringBuilder();
            WriteXmlElementAsJson(sb, outputEl);
            return sb.ToString();
        }

        private static void WriteChatMessageJson(StringBuilder sb, ChatMessage msg)
        {
            sb.Append("{\"role\":").Append(TomlGenerator.JsonString(msg.Role));
            if (msg.Role == "tool")
            {
                sb.Append(",\"tool_call_id\":").Append(TomlGenerator.JsonString(msg.ToolCallId ?? ""));
                sb.Append(",\"content\":").Append(TomlGenerator.JsonString(msg.TextContent ?? ""));
                sb.Append('}');
                return;
            }

            if (msg.MultimodalParts != null && msg.MultimodalParts.Count > 0)
            {
                sb.Append(",\"content\":[");
                for (int i = 0; i < msg.MultimodalParts.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append(msg.MultimodalParts[i]);
                }
                sb.Append(']');
            }
            else if (msg.TextContent == null && msg.ToolCalls != null && msg.ToolCalls.Count > 0)
            {
                sb.Append(",\"content\":null");
            }
            else
            {
                sb.Append(",\"content\":").Append(TomlGenerator.JsonString(msg.TextContent ?? ""));
            }

            if (msg.ToolCalls != null && msg.ToolCalls.Count > 0)
            {
                sb.Append(",\"tool_calls\":[");
                for (int i = 0; i < msg.ToolCalls.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    ChatToolCall tc = msg.ToolCalls[i];
                    sb.Append("{\"id\":").Append(TomlGenerator.JsonString(tc.Id))
                        .Append(",\"type\":\"function\",\"function\":{\"name\":")
                        .Append(TomlGenerator.JsonString(tc.Name))
                        .Append(",\"arguments\":")
                        .Append(TomlGenerator.JsonString(tc.Arguments))
                        .Append("}}");
                }
                sb.Append(']');
            }
            sb.Append('}');
        }

        private static string TranslateToolChoice(XmlElement choiceEl)
        {
            if (choiceEl == null) return null;
            string type = choiceEl.GetAttribute("type");
            if (type == "string")
            {
                string val = (choiceEl.InnerText ?? "").Trim();
                if (val == "auto" || val == "none" || val == "required")
                    return TomlGenerator.JsonString(val);
                return null;
            }
            if (type == "object")
            {
                string choiceType = ReadString(choiceEl, "type");
                string name = ReadString(choiceEl, "name");
                if (choiceType == "function" && !String.IsNullOrWhiteSpace(name))
                    return "{\"type\":\"function\",\"function\":{\"name\":" + TomlGenerator.JsonString(name) + "}}";
            }
            return null;
        }

        // ---------- Chat Completions SSE -> Responses SSE ----------

        private sealed class ActiveToolCall
        {
            public int StreamIndex;
            public int OutputIndex = -1;
            public string ItemId;
            public string CallId;
            public string Name = "";
            public StringBuilder Arguments = new StringBuilder();
            public bool AddedEmitted;
            public bool DoneEmitted;
        }

        internal static void TranslateChatSseStreamToResponses(Stream upstreamStream, Stream downstream,
            string fallbackModel)
        {
            var state = new SseTranslatorState(downstream, fallbackModel);
            state.EmitCreated();

            using (var reader = new StreamReader(upstreamStream, Encoding.UTF8))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (line.Length == 0 || line[0] == ':') continue;
                    if (!line.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;
                    string payload = line.Substring(5).Trim();
                    if (payload.Length == 0) continue;
                    if (payload == "[DONE]") break;
                    state.ProcessChatChunkJson(payload);
                }
            }
            state.EmitCompleted();
        }

        internal static void EmitNonStreamingChatJsonAsResponsesSse(string chatJson, Stream downstream,
            string fallbackModel)
        {
            var state = new SseTranslatorState(downstream, fallbackModel);
            state.EmitCreated();
            state.ProcessNonStreamingChatJson(chatJson);
            state.EmitCompleted();
        }

        internal static string BuildResponsesJsonFromChatJson(string chatJson, string fallbackModel)
        {
            using (var ms = new MemoryStream())
            {
                var state = new SseTranslatorState(ms, fallbackModel);
                state.ProcessNonStreamingChatJson(chatJson);
                return state.BuildCompletedResponseObjectJson();
            }
        }

        private sealed class SseTranslatorState
        {
            private readonly Stream downstream;
            private readonly string responseId;
            private string model;
            private int nextOutputIndex;
            private long inputTokens;
            private long outputTokens;
            private long totalTokens;

            private bool reasoningOpened;
            private bool reasoningClosed;
            private int reasoningOutputIndex = -1;
            private string reasoningItemId;
            private readonly StringBuilder reasoningText = new StringBuilder();

            private bool messageOpened;
            private bool messageClosed;
            private int messageOutputIndex = -1;
            private string messageItemId;
            private readonly StringBuilder messageText = new StringBuilder();

            private readonly Dictionary<int, ActiveToolCall> toolCalls = new Dictionary<int, ActiveToolCall>();
            private readonly List<ActiveToolCall> orderedToolCalls = new List<ActiveToolCall>();
            private readonly List<string> completedOutputItems = new List<string>();

            public SseTranslatorState(Stream downstream, string fallbackModel)
            {
                this.downstream = downstream;
                responseId = "resp_" + Guid.NewGuid().ToString("N").Substring(0, 24);
                model = String.IsNullOrWhiteSpace(fallbackModel) ? "chat-model" : fallbackModel;
            }

            public void EmitCreated()
            {
                EmitSse("response.created",
                    "{\"type\":\"response.created\",\"response\":{\"id\":" + TomlGenerator.JsonString(responseId) +
                    ",\"object\":\"response\",\"status\":\"in_progress\",\"model\":" + TomlGenerator.JsonString(model) +
                    ",\"output\":[]}}");
            }

            public void ProcessChatChunkJson(string chunkJson)
            {
                XmlElement root;
                try { root = LoadJson(chunkJson); }
                catch { return; }

                string chunkModel = ReadString(root, "model");
                if (!String.IsNullOrWhiteSpace(chunkModel)) model = chunkModel;
                CaptureUsage(root["usage"]);

                XmlElement choices = root["choices"];
                if (choices == null || choices.GetAttribute("type") != "array") return;
                XmlElement firstChoice = null;
                foreach (XmlNode n in choices.ChildNodes)
                {
                    if (n is XmlElement) { firstChoice = (XmlElement)n; break; }
                }
                if (firstChoice == null) return;

                XmlElement delta = firstChoice["delta"];
                if (delta == null || delta.GetAttribute("type") != "object") return;

                string reasoningDelta = ReadString(delta, "reasoning_content");
                if (String.IsNullOrEmpty(reasoningDelta)) reasoningDelta = ReadString(delta, "reasoning");
                if (!String.IsNullOrEmpty(reasoningDelta))
                    AppendReasoningDelta(reasoningDelta);

                string textDelta = ReadString(delta, "content");
                if (!String.IsNullOrEmpty(textDelta))
                    AppendTextDelta(textDelta);

                XmlElement toolCallsEl = delta["tool_calls"];
                if (toolCallsEl != null && toolCallsEl.GetAttribute("type") == "array")
                {
                    foreach (XmlNode tcNode in toolCallsEl.ChildNodes)
                    {
                        var tc = tcNode as XmlElement;
                        if (tc == null) continue;
                        ProcessToolCallDelta(tc);
                    }
                }
            }

            public void ProcessNonStreamingChatJson(string chatJson)
            {
                XmlElement root = LoadJson(chatJson);
                string respModel = ReadString(root, "model");
                if (!String.IsNullOrWhiteSpace(respModel)) model = respModel;
                CaptureUsage(root["usage"]);

                XmlElement choices = root["choices"];
                if (choices == null || choices.GetAttribute("type") != "array") return;
                XmlElement firstChoice = null;
                foreach (XmlNode n in choices.ChildNodes)
                {
                    if (n is XmlElement) { firstChoice = (XmlElement)n; break; }
                }
                if (firstChoice == null) return;
                XmlElement message = firstChoice["message"];
                if (message == null || message.GetAttribute("type") != "object") return;

                string reasoning = ReadString(message, "reasoning_content");
                if (String.IsNullOrEmpty(reasoning)) reasoning = ReadString(message, "reasoning");
                if (!String.IsNullOrEmpty(reasoning)) AppendReasoningDelta(reasoning);

                string content = ReadString(message, "content");
                if (!String.IsNullOrEmpty(content)) AppendTextDelta(content);

                XmlElement tcArray = message["tool_calls"];
                if (tcArray != null && tcArray.GetAttribute("type") == "array")
                {
                    int idx = 0;
                    foreach (XmlNode tcNode in tcArray.ChildNodes)
                    {
                        var tc = tcNode as XmlElement;
                        if (tc == null) continue;
                        CloseReasoningIfOpen();
                        CloseMessageIfOpen();
                        string callId = ReadString(tc, "id");
                        XmlElement fn = tc["function"];
                        string name = fn == null ? "" : ReadString(fn, "name");
                        string args = fn == null ? "{}" : ReadString(fn, "arguments");
                        var state = GetOrCreateToolCall(idx++, callId, name);
                        EnsureToolCallAdded(state);
                        if (!String.IsNullOrEmpty(args))
                        {
                            state.Arguments.Append(args);
                            EmitToolCallArgumentsDelta(state, args);
                        }
                    }
                }
            }

            private void AppendReasoningDelta(string delta)
            {
                if (!reasoningOpened)
                {
                    reasoningOpened = true;
                    reasoningOutputIndex = nextOutputIndex++;
                    reasoningItemId = "rs_" + Guid.NewGuid().ToString("N").Substring(0, 20);
                    EmitSse("response.output_item.added",
                        "{\"type\":\"response.output_item.added\",\"output_index\":" + reasoningOutputIndex +
                        ",\"item\":{\"id\":" + TomlGenerator.JsonString(reasoningItemId) +
                        ",\"type\":\"reasoning\",\"status\":\"in_progress\",\"summary\":[]}}");
                    EmitSse("response.reasoning_summary_part.added",
                        "{\"type\":\"response.reasoning_summary_part.added\",\"item_id\":" +
                        TomlGenerator.JsonString(reasoningItemId) + ",\"output_index\":" + reasoningOutputIndex +
                        ",\"summary_index\":0,\"part\":{\"type\":\"summary_text\",\"text\":\"\"}}");
                }
                reasoningText.Append(delta);
                EmitSse("response.reasoning_summary_text.delta",
                    "{\"type\":\"response.reasoning_summary_text.delta\",\"item_id\":" +
                    TomlGenerator.JsonString(reasoningItemId) + ",\"output_index\":" + reasoningOutputIndex +
                    ",\"summary_index\":0,\"delta\":" + TomlGenerator.JsonString(delta) + "}");
            }

            private void CloseReasoningIfOpen()
            {
                if (!reasoningOpened || reasoningClosed) return;
                reasoningClosed = true;
                string full = reasoningText.ToString();
                EmitSse("response.reasoning_summary_text.done",
                    "{\"type\":\"response.reasoning_summary_text.done\",\"item_id\":" +
                    TomlGenerator.JsonString(reasoningItemId) + ",\"output_index\":" + reasoningOutputIndex +
                    ",\"summary_index\":0,\"text\":" + TomlGenerator.JsonString(full) + "}");
                EmitSse("response.reasoning_summary_part.done",
                    "{\"type\":\"response.reasoning_summary_part.done\",\"item_id\":" +
                    TomlGenerator.JsonString(reasoningItemId) + ",\"output_index\":" + reasoningOutputIndex +
                    ",\"summary_index\":0,\"part\":{\"type\":\"summary_text\",\"text\":" +
                    TomlGenerator.JsonString(full) + "}}");
                string itemJson = "{\"id\":" + TomlGenerator.JsonString(reasoningItemId) +
                    ",\"type\":\"reasoning\",\"status\":\"completed\",\"summary\":[{\"type\":\"summary_text\",\"text\":" +
                    TomlGenerator.JsonString(full) + "}]}";
                completedOutputItems.Add(itemJson);
                EmitSse("response.output_item.done",
                    "{\"type\":\"response.output_item.done\",\"output_index\":" + reasoningOutputIndex +
                    ",\"item\":" + itemJson + "}");
            }

            private void AppendTextDelta(string delta)
            {
                CloseReasoningIfOpen();
                if (!messageOpened)
                {
                    messageOpened = true;
                    messageOutputIndex = nextOutputIndex++;
                    messageItemId = "msg_" + Guid.NewGuid().ToString("N").Substring(0, 20);
                    EmitSse("response.output_item.added",
                        "{\"type\":\"response.output_item.added\",\"output_index\":" + messageOutputIndex +
                        ",\"item\":{\"id\":" + TomlGenerator.JsonString(messageItemId) +
                        ",\"type\":\"message\",\"status\":\"in_progress\",\"role\":\"assistant\",\"content\":[]}}");
                    EmitSse("response.content_part.added",
                        "{\"type\":\"response.content_part.added\",\"item_id\":" +
                        TomlGenerator.JsonString(messageItemId) + ",\"output_index\":" + messageOutputIndex +
                        ",\"content_index\":0,\"part\":{\"type\":\"output_text\",\"text\":\"\",\"annotations\":[]}}");
                }
                messageText.Append(delta);
                EmitSse("response.output_text.delta",
                    "{\"type\":\"response.output_text.delta\",\"item_id\":" +
                    TomlGenerator.JsonString(messageItemId) + ",\"output_index\":" + messageOutputIndex +
                    ",\"content_index\":0,\"delta\":" + TomlGenerator.JsonString(delta) + "}");
            }

            private void CloseMessageIfOpen()
            {
                if (!messageOpened || messageClosed) return;
                messageClosed = true;
                string full = messageText.ToString();
                EmitSse("response.output_text.done",
                    "{\"type\":\"response.output_text.done\",\"item_id\":" +
                    TomlGenerator.JsonString(messageItemId) + ",\"output_index\":" + messageOutputIndex +
                    ",\"content_index\":0,\"text\":" + TomlGenerator.JsonString(full) + "}");
                EmitSse("response.content_part.done",
                    "{\"type\":\"response.content_part.done\",\"item_id\":" +
                    TomlGenerator.JsonString(messageItemId) + ",\"output_index\":" + messageOutputIndex +
                    ",\"content_index\":0,\"part\":{\"type\":\"output_text\",\"text\":" +
                    TomlGenerator.JsonString(full) + ",\"annotations\":[]}}");
                string itemJson = "{\"id\":" + TomlGenerator.JsonString(messageItemId) +
                    ",\"type\":\"message\",\"status\":\"completed\",\"role\":\"assistant\",\"content\":[{\"type\":\"output_text\",\"text\":" +
                    TomlGenerator.JsonString(full) + ",\"annotations\":[]}]}";
                completedOutputItems.Add(itemJson);
                EmitSse("response.output_item.done",
                    "{\"type\":\"response.output_item.done\",\"output_index\":" + messageOutputIndex +
                    ",\"item\":" + itemJson + "}");
            }

            private void ProcessToolCallDelta(XmlElement tc)
            {
                CloseReasoningIfOpen();
                CloseMessageIfOpen();

                int index = (int)ReadLong(tc, "index", 0);
                string id = ReadString(tc, "id");
                XmlElement fn = tc["function"];
                string namePart = fn == null ? "" : ReadString(fn, "name");
                string argsPart = fn == null ? "" : ReadString(fn, "arguments");

                ActiveToolCall state = GetOrCreateToolCall(index, id, namePart);
                if (!String.IsNullOrEmpty(namePart) && String.IsNullOrEmpty(state.Name))
                    state.Name = namePart;

                if (!String.IsNullOrEmpty(state.Name))
                    EnsureToolCallAdded(state);

                if (!String.IsNullOrEmpty(argsPart))
                {
                    state.Arguments.Append(argsPart);
                    if (state.AddedEmitted)
                        EmitToolCallArgumentsDelta(state, argsPart);
                }
            }

            private ActiveToolCall GetOrCreateToolCall(int index, string callId, string name)
            {
                ActiveToolCall state;
                if (!toolCalls.TryGetValue(index, out state))
                {
                    state = new ActiveToolCall();
                    state.StreamIndex = index;
                    state.ItemId = "fc_" + Guid.NewGuid().ToString("N").Substring(0, 20);
                    state.CallId = String.IsNullOrWhiteSpace(callId)
                        ? "call_" + Guid.NewGuid().ToString("N").Substring(0, 16) : callId;
                    state.Name = name ?? "";
                    toolCalls[index] = state;
                    orderedToolCalls.Add(state);
                }
                else
                {
                    if (!String.IsNullOrWhiteSpace(callId)) state.CallId = callId;
                    if (!String.IsNullOrWhiteSpace(name) && !state.AddedEmitted &&
                        !String.Equals(state.Name, name, StringComparison.Ordinal))
                        state.Name += name;
                }
                return state;
            }

            private void EnsureToolCallAdded(ActiveToolCall state)
            {
                if (state.AddedEmitted) return;
                state.AddedEmitted = true;
                state.OutputIndex = nextOutputIndex++;
                EmitSse("response.output_item.added",
                    "{\"type\":\"response.output_item.added\",\"output_index\":" + state.OutputIndex +
                    ",\"item\":{\"id\":" + TomlGenerator.JsonString(state.ItemId) +
                    ",\"type\":\"function_call\",\"status\":\"in_progress\",\"call_id\":" +
                    TomlGenerator.JsonString(state.CallId) + ",\"name\":" +
                    TomlGenerator.JsonString(state.Name) + ",\"arguments\":\"\"}}");
                if (state.Arguments.Length > 0)
                    EmitToolCallArgumentsDelta(state, state.Arguments.ToString());
            }

            private void EmitToolCallArgumentsDelta(ActiveToolCall state, string delta)
            {
                EmitSse("response.function_call_arguments.delta",
                    "{\"type\":\"response.function_call_arguments.delta\",\"item_id\":" +
                    TomlGenerator.JsonString(state.ItemId) + ",\"output_index\":" + state.OutputIndex +
                    ",\"delta\":" + TomlGenerator.JsonString(delta) + "}");
            }

            public void EmitCompleted()
            {
                CloseReasoningIfOpen();
                CloseMessageIfOpen();
                foreach (ActiveToolCall tc in orderedToolCalls)
                {
                    if (tc.DoneEmitted) continue;
                    tc.DoneEmitted = true;
                    EnsureToolCallAdded(tc);
                    string fullArgs = tc.Arguments.Length == 0 ? "{}" : tc.Arguments.ToString();
                    EmitSse("response.function_call_arguments.done",
                        "{\"type\":\"response.function_call_arguments.done\",\"item_id\":" +
                        TomlGenerator.JsonString(tc.ItemId) + ",\"output_index\":" + tc.OutputIndex +
                        ",\"arguments\":" + TomlGenerator.JsonString(fullArgs) + "}");
                    string itemJson = "{\"id\":" + TomlGenerator.JsonString(tc.ItemId) +
                        ",\"type\":\"function_call\",\"status\":\"completed\",\"call_id\":" +
                        TomlGenerator.JsonString(tc.CallId) + ",\"name\":" +
                        TomlGenerator.JsonString(tc.Name) + ",\"arguments\":" +
                        TomlGenerator.JsonString(fullArgs) + "}";
                    completedOutputItems.Add(itemJson);
                    EmitSse("response.output_item.done",
                        "{\"type\":\"response.output_item.done\",\"output_index\":" + tc.OutputIndex +
                        ",\"item\":" + itemJson + "}");
                }

                EmitSse("response.completed",
                    "{\"type\":\"response.completed\",\"response\":" + BuildCompletedResponseObjectJson() + "}");
            }

            public string BuildCompletedResponseObjectJson()
            {
                if (totalTokens == 0 && (inputTokens > 0 || outputTokens > 0))
                    totalTokens = inputTokens + outputTokens;
                var sb = new StringBuilder();
                sb.Append("{\"id\":").Append(TomlGenerator.JsonString(responseId))
                    .Append(",\"object\":\"response\",\"status\":\"completed\",\"model\":")
                    .Append(TomlGenerator.JsonString(model))
                    .Append(",\"output\":[");
                for (int i = 0; i < completedOutputItems.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append(completedOutputItems[i]);
                }
                sb.Append("],\"usage\":{\"input_tokens\":").Append(inputTokens)
                    .Append(",\"output_tokens\":").Append(outputTokens)
                    .Append(",\"total_tokens\":").Append(totalTokens)
                    .Append("}}");
                return sb.ToString();
            }

            private void CaptureUsage(XmlElement usage)
            {
                if (usage == null || usage.GetAttribute("type") != "object") return;
                long prompt = ReadLong(usage, "prompt_tokens", -1);
                long completion = ReadLong(usage, "completion_tokens", -1);
                long total = ReadLong(usage, "total_tokens", -1);
                if (prompt >= 0) inputTokens = prompt;
                if (completion >= 0) outputTokens = completion;
                if (total >= 0) totalTokens = total;
            }

            private void EmitSse(string eventName, string dataJson)
            {
                string frame = "event: " + eventName + "\ndata: " + dataJson + "\n\n";
                WriteChunk(downstream, Encoding.UTF8.GetBytes(frame));
            }
        }

        // ---------- 轻量 HTTP/1.1 读写辅助 ----------

        private sealed class HttpRequestData
        {
            public string Method;
            public string Path;
            public Dictionary<string, string> Headers =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public byte[] Body = new byte[0];
        }

        private static HttpRequestData ReadHttpRequest(NetworkStream stream)
        {
            var raw = new MemoryStream();
            byte[] buf = new byte[8192];
            int headerEnd = -1;

            while (headerEnd < 0)
            {
                int n = stream.Read(buf, 0, buf.Length);
                if (n <= 0) return null;
                raw.Write(buf, 0, n);
                headerEnd = FindHeaderTerminator(raw.GetBuffer(), (int)raw.Length);
                if (raw.Length > 1024 * 1024) return null;
            }

            string headerBlock = Encoding.ASCII.GetString(raw.GetBuffer(), 0, headerEnd);
            string[] lines = headerBlock.Split(new[] { "\r\n" }, StringSplitOptions.None);
            if (lines.Length == 0) return null;
            string[] requestLine = lines[0].Split(' ');
            if (requestLine.Length < 2) return null;

            var req = new HttpRequestData();
            req.Method = requestLine[0].Trim();
            req.Path = requestLine[1].Trim();

            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon <= 0) continue;
                string k = lines[i].Substring(0, colon).Trim();
                string v = lines[i].Substring(colon + 1).Trim();
                req.Headers[k] = v;
            }

            int bodyOffset = headerEnd + 4;
            int alreadyRead = (int)raw.Length - bodyOffset;
            string transferEncoding;
            if (req.Headers.TryGetValue("transfer-encoding", out transferEncoding) &&
                transferEncoding.IndexOf("chunked", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                var remaining = new MemoryStream();
                if (alreadyRead > 0) remaining.Write(raw.GetBuffer(), bodyOffset, alreadyRead);
                req.Body = ReadChunkedBody(stream, remaining);
                return req;
            }

            int contentLength = 0;
            string clHeader;
            if (req.Headers.TryGetValue("content-length", out clHeader))
                Int32.TryParse(clHeader, out contentLength);

            if (contentLength <= 0)
            {
                req.Body = new byte[0];
                return req;
            }

            byte[] body = new byte[contentLength];
            int copied = Math.Min(alreadyRead, contentLength);
            if (copied > 0) Buffer.BlockCopy(raw.GetBuffer(), bodyOffset, body, 0, copied);
            while (copied < contentLength)
            {
                int n = stream.Read(body, copied, contentLength - copied);
                if (n <= 0) break;
                copied += n;
            }
            req.Body = body;
            return req;
        }

        private static byte[] ReadChunkedBody(NetworkStream stream, MemoryStream prebuffered)
        {
            var output = new MemoryStream();
            var buffer = new List<byte>();
            if (prebuffered.Length > 0) buffer.AddRange(prebuffered.ToArray());
            byte[] temp = new byte[8192];

            while (true)
            {
                int lineEnd;
                while ((lineEnd = FindCrLf(buffer)) < 0)
                {
                    int n = stream.Read(temp, 0, temp.Length);
                    if (n <= 0) return output.ToArray();
                    for (int i = 0; i < n; i++) buffer.Add(temp[i]);
                }
                string sizeLine = Encoding.ASCII.GetString(buffer.GetRange(0, lineEnd).ToArray()).Trim();
                buffer.RemoveRange(0, lineEnd + 2);
                int semi = sizeLine.IndexOf(';');
                if (semi >= 0) sizeLine = sizeLine.Substring(0, semi).Trim();
                int chunkSize;
                if (!Int32.TryParse(sizeLine, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out chunkSize) ||
                    chunkSize <= 0)
                    break;

                while (buffer.Count < chunkSize + 2)
                {
                    int n = stream.Read(temp, 0, temp.Length);
                    if (n <= 0) break;
                    for (int i = 0; i < n; i++) buffer.Add(temp[i]);
                }
                int take = Math.Min(chunkSize, buffer.Count);
                if (take > 0)
                {
                    output.Write(buffer.GetRange(0, take).ToArray(), 0, take);
                    buffer.RemoveRange(0, Math.Min(chunkSize + 2, buffer.Count));
                }
            }
            return output.ToArray();
        }

        private static int FindHeaderTerminator(byte[] buf, int length)
        {
            for (int i = 0; i <= length - 4; i++)
            {
                if (buf[i] == '\r' && buf[i + 1] == '\n' && buf[i + 2] == '\r' && buf[i + 3] == '\n')
                    return i;
            }
            return -1;
        }

        private static int FindCrLf(List<byte> buf)
        {
            for (int i = 0; i <= buf.Count - 2; i++)
                if (buf[i] == '\r' && buf[i + 1] == '\n') return i;
            return -1;
        }

        private static void WriteSseHeaders(Stream downstream)
        {
            byte[] header = Encoding.ASCII.GetBytes(
                "HTTP/1.1 200 OK\r\n" +
                "Content-Type: text/event-stream; charset=utf-8\r\n" +
                "Cache-Control: no-cache\r\n" +
                "Transfer-Encoding: chunked\r\n" +
                "Connection: close\r\n\r\n");
            downstream.Write(header, 0, header.Length);
            downstream.Flush();
        }

        private static void WriteChunk(Stream downstream, byte[] data)
        {
            if (data == null || data.Length == 0) return;
            if (downstream is MemoryStream)
            {
                downstream.Write(data, 0, data.Length);
                return;
            }
            byte[] prefix = Encoding.ASCII.GetBytes(data.Length.ToString("x", CultureInfo.InvariantCulture) + "\r\n");
            byte[] suffix = Encoding.ASCII.GetBytes("\r\n");
            downstream.Write(prefix, 0, prefix.Length);
            downstream.Write(data, 0, data.Length);
            downstream.Write(suffix, 0, suffix.Length);
            downstream.Flush();
        }

        private static void WriteChunkEnd(Stream downstream)
        {
            byte[] end = Encoding.ASCII.GetBytes("0\r\n\r\n");
            downstream.Write(end, 0, end.Length);
            downstream.Flush();
        }

        private static void WriteJsonResponse(Stream downstream, int statusCode, string reason, string jsonBody)
        {
            byte[] bodyBytes = Encoding.UTF8.GetBytes(jsonBody ?? "");
            byte[] header = Encoding.ASCII.GetBytes(
                "HTTP/1.1 " + statusCode + " " + (String.IsNullOrWhiteSpace(reason) ? "OK" : reason) + "\r\n" +
                "Content-Type: application/json; charset=utf-8\r\n" +
                "Content-Length: " + bodyBytes.Length + "\r\n" +
                "Connection: close\r\n\r\n");
            downstream.Write(header, 0, header.Length);
            if (bodyBytes.Length > 0) downstream.Write(bodyBytes, 0, bodyBytes.Length);
            downstream.Flush();
        }

        private static void WriteWebExceptionResponse(Stream downstream, WebException ex)
        {
            var resp = ex.Response as HttpWebResponse;
            if (resp != null)
            {
                string body = "";
                try
                {
                    using (Stream s = resp.GetResponseStream())
                        if (s != null) body = ReadAllUtf8(s);
                }
                catch { }
                if (String.IsNullOrWhiteSpace(body))
                    body = "{\"error\":{\"message\":\"" + EscapeJsonContent(ex.Message) + "\",\"type\":\"upstream_error\"}}";
                WriteJsonResponse(downstream, (int)resp.StatusCode, resp.StatusDescription, body);
                return;
            }
            WriteJsonResponse(downstream, 502, "Bad Gateway",
                "{\"error\":{\"message\":\"" + EscapeJsonContent(ex.Message) + "\",\"type\":\"upstream_error\"}}");
        }

        private static string ReadAllUtf8(Stream stream)
        {
            if (stream == null) return "";
            using (var reader = new StreamReader(stream, Encoding.UTF8))
                return reader.ReadToEnd();
        }

        private static string StripQuery(string path)
        {
            if (String.IsNullOrEmpty(path)) return "";
            int q = path.IndexOf('?');
            return q < 0 ? path : path.Substring(0, q);
        }

        // ---------- XML-JSON 通用辅助 ----------

        private static XmlElement LoadJson(string json)
        {
            var doc = new XmlDocument { XmlResolver = null };
            using (var reader = JsonReaderWriterFactory.CreateJsonReader(
                Encoding.UTF8.GetBytes(json ?? ""), XmlDictionaryReaderQuotas.Max))
            {
                doc.Load(reader);
            }
            return doc.DocumentElement;
        }

        private static string GetJsonKey(XmlElement el)
        {
            string item = el.GetAttribute("item");
            return String.IsNullOrEmpty(item) ? el.Name : item;
        }

        private static string ReadString(XmlElement parent, string name)
        {
            if (parent == null) return "";
            XmlElement child = parent[name];
            if (child == null || child.GetAttribute("type") == "null") return "";
            return child.InnerText ?? "";
        }

        private static bool ReadBool(XmlElement parent, string name, bool fallback)
        {
            if (parent == null) return fallback;
            XmlElement child = parent[name];
            if (child == null || child.GetAttribute("type") != "boolean") return fallback;
            return String.Equals(child.InnerText, "true", StringComparison.OrdinalIgnoreCase);
        }

        private static long ReadLong(XmlElement parent, string name, long fallback)
        {
            if (parent == null) return fallback;
            XmlElement child = parent[name];
            if (child == null || child.GetAttribute("type") != "number") return fallback;
            long val;
            return Int64.TryParse(child.InnerText, NumberStyles.Integer, CultureInfo.InvariantCulture, out val)
                ? val : fallback;
        }

        private static void WriteXmlElementAsJson(StringBuilder sb, XmlElement el)
        {
            string type = el.GetAttribute("type");
            if (type == "object")
            {
                sb.Append('{');
                bool first = true;
                foreach (XmlNode child in el.ChildNodes)
                {
                    var ce = child as XmlElement;
                    if (ce == null) continue;
                    if (!first) sb.Append(',');
                    first = false;
                    sb.Append(TomlGenerator.JsonString(GetJsonKey(ce))).Append(':');
                    WriteXmlElementAsJson(sb, ce);
                }
                sb.Append('}');
            }
            else if (type == "array")
            {
                sb.Append('[');
                bool first = true;
                foreach (XmlNode child in el.ChildNodes)
                {
                    var ce = child as XmlElement;
                    if (ce == null) continue;
                    if (!first) sb.Append(',');
                    first = false;
                    WriteXmlElementAsJson(sb, ce);
                }
                sb.Append(']');
            }
            else if (type == "string")
            {
                sb.Append(TomlGenerator.JsonString(el.InnerText ?? ""));
            }
            else if (type == "boolean" || type == "number")
            {
                sb.Append(el.InnerText);
            }
            else
            {
                sb.Append("null");
            }
        }

        private static string EscapeJsonContent(string value)
        {
            string quoted = TomlGenerator.JsonString(value ?? "");
            return quoted.Length >= 2 ? quoted.Substring(1, quoted.Length - 2) : "";
        }

        private static void EnsureTls()
        {
            if (tlsConfigured) return;
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; }
            catch { }
            tlsConfigured = true;
        }
    }
}
