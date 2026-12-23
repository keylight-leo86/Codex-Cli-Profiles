using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;

namespace CodexCliProfileManager
{
    /// <summary>一次隐藏运行的 codex 会话管理命令的结果。</summary>
    internal sealed class SessionCommandResult
    {
        public int ExitCode;
        public string Output = "";
    }

    /// <summary>codex.exe 查找、子进程环境注入、启动与配置验证。</summary>
    internal static class CodexLauncher
    {
        private const int SessionCommandTimeoutMs = 60000;

        public static string FindCodexExe(string configuredPath)
        {
            if (!String.IsNullOrWhiteSpace(configuredPath))
            {
                string configured = Path.GetFullPath(configuredPath.Trim());
                if (!File.Exists(configured))
                    throw new FileNotFoundException("指定的 Codex 可执行文件不存在。", configured);
                return configured;
            }

            string known = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "OpenAI", "Codex", "bin", "codex.exe");
            if (File.Exists(known)) return known;

            var psi = new ProcessStartInfo();
            psi.FileName = "where.exe";
            psi.Arguments = "codex.exe";
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            using (var process = Process.Start(psi))
            {
                string output = process.StandardOutput.ReadToEnd();
                process.WaitForExit();
                foreach (string line in output.Split(new[] { '\r', '\n' },
                    StringSplitOptions.RemoveEmptyEntries))
                    if (File.Exists(line.Trim())) return line.Trim();
            }
            throw new FileNotFoundException("找不到 codex.exe，请先安装 Codex CLI。");
        }

        /// <summary>把模型目录路径与（可选的）解密 API Key 注入新启动的子进程环境。</summary>
        public static void ApplyModelEnvironment(ProcessStartInfo psi, AppSettings settings,
            string modelCatalogPath)
        {
            psi.EnvironmentVariables["CODEX_CLI_PM_MODEL_CATALOG"] = modelCatalogPath;
            if (!settings.CustomProviderMode || String.IsNullOrWhiteSpace(settings.MainApiKey))
                return;
            psi.EnvironmentVariables[TomlGenerator.GetEffectiveMainKeyEnvName(settings)] =
                settings.MainApiKey;
        }

        /// <summary>
        /// Unix 执行环境：解析 bash.exe（指定路径或自动检测），把 Git 的工具目录前置到
        /// 子进程 PATH。仅影响该子进程，不修改系统环境。
        /// </summary>
        public static string ResolveBashPath(AppSettings settings)
        {
            if (!String.IsNullOrWhiteSpace(settings.BashPath))
            {
                string configured = settings.BashPath.Trim();
                if (!File.Exists(configured))
                    throw new FileNotFoundException("指定的 bash.exe 不存在：" + configured);
                return configured;
            }

            string detected = ShellEnvironment.FindGitBash();
            if (detected == null)
                throw new FileNotFoundException(
                    "找不到 Git Bash（已排除 WSL 的 bash.exe）。请安装 Git for Windows：" +
                    "https://git-scm.com/download/win ，或在「启动与隔离」页手动指定 bash.exe 路径。");
            return detected;
        }

        public static void ApplyUnixShellEnvironment(ProcessStartInfo psi, AppSettings settings)
        {
            string bashPath = ResolveBashPath(settings);
            psi.EnvironmentVariables["PATH"] = ShellEnvironment.BuildUnixPath(
                bashPath, Environment.GetEnvironmentVariable("PATH"));
        }

        /// <summary>
        /// 彻底会话隔离：开关开启时给子进程注入 CODEX_HOME=&lt;独立目录&gt;（仅该子进程生效，
        /// 不修改系统/用户环境变量）。codex 要求该目录已存在，因此这里顺带创建。
        /// 开关关闭时不触碰 CODEX_HOME，子进程沿用本程序继承到的环境。
        /// 返回注入的目录；未注入时返回 null。
        /// </summary>
        public static string ApplySessionIsolation(ProcessStartInfo psi, AppSettings settings)
        {
            if (!settings.SessionIsolationEnabled) return null;
            string home = CodexHomes.ResolveIsolatedHome(settings.SessionIsolationHome);
            CodexHomes.ValidateIsolatedHome(home, CodexHomes.SharedHome());
            Directory.CreateDirectory(home);
            psi.EnvironmentVariables["CODEX_HOME"] = home;
            return home;
        }

        /// <summary>全部子进程（启动 / 验证 / 会话管理命令）共用的环境注入。</summary>
        public static void ApplyChildEnvironment(ProcessStartInfo psi, AppSettings settings,
            string modelCatalogPath)
        {
            ApplyModelEnvironment(psi, settings, modelCatalogPath);
            ApplySessionIsolation(psi, settings);
            if (settings.UnixShellEnabled) ApplyUnixShellEnvironment(psi, settings);
        }

        // ---------- 会话子命令 ----------

        public static List<string> ResumeArguments(string sessionId)
        {
            return new List<string> { "resume", RequireSessionId(sessionId) };
        }

        public static List<string> ResumeLastArguments()
        {
            return new List<string> { "resume", "--last" };
        }

        public static List<string> ForkArguments(string sessionId)
        {
            return new List<string> { "fork", RequireSessionId(sessionId) };
        }

        /// <summary>delete 默认会交互确认；--force 跳过（要求 SESSION 为 UUID）。</summary>
        public static List<string> DeleteArguments(string sessionId)
        {
            return new List<string> { "delete", "--force", RequireSessionId(sessionId) };
        }

        private static string RequireSessionId(string sessionId)
        {
            string id = (sessionId ?? "").Trim();
            if (id.Length == 0 || id.StartsWith("-", StringComparison.Ordinal))
                throw new InvalidOperationException("会话 ID 无效：" + sessionId);
            return id;
        }

        /// <summary>
        /// 拼装交互式启动的完整参数：--profile &lt;名称&gt; [权限参数…] [--no-alt-screen] [额外参数…] [子命令…]。
        /// --profile 等为全局 flag，放在子命令（resume/fork）之前；子命令参数由本程序生成，
        /// 不会再带 --profile，因此两者不会冲突。
        /// </summary>
        public static List<string> BuildLaunchArguments(AppSettings settings,
            IList<string> sessionArguments)
        {
            var arguments = new List<string>();
            arguments.Add("--profile");
            arguments.Add(settings.Profile.Trim());
            List<string> extraArguments = ParseExtraArguments(settings.LaunchArgs);
            settings.LaunchPermissions.Apply(arguments, extraArguments);
            if (settings.NoAltScreen) arguments.Add("--no-alt-screen");
            arguments.AddRange(extraArguments);
            if (sessionArguments != null)
            {
                foreach (string argument in sessionArguments)
                {
                    if (String.Equals(argument, "--profile", StringComparison.OrdinalIgnoreCase) ||
                        String.Equals(argument, "-p", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("会话子命令参数不能包含 --profile。");
                    arguments.Add(argument);
                }
            }
            return arguments;
        }

        /// <summary>resume/fork 的工作目录：优先会话原 cwd，不存在时回退用户配置的目录。</summary>
        public static string ResolveSessionWorkDir(string sessionCwd, string fallbackWorkDir)
        {
            if (!String.IsNullOrWhiteSpace(sessionCwd))
            {
                try
                {
                    if (Directory.Exists(sessionCwd.Trim())) return sessionCwd.Trim();
                }
                catch
                {
                }
            }
            return (fallbackWorkDir ?? "").Trim();
        }

        public static void Launch(AppSettings settings, string modelCatalogPath)
        {
            Launch(settings, modelCatalogPath, null, null);
        }

        /// <summary>
        /// 在新的 PowerShell 窗口中启动 codex。sessionArguments 为可选的会话子命令
        /// （resume &lt;id&gt; / fork &lt;id&gt; / resume --last）；sessionCwd 为会话原工作目录。
        /// 若启用 Chat Completions 兼容模式，会在该 PowerShell 窗口内自动托管一个隐藏伴随桥接进程，
        /// 关掉配置器主界面不受影响，CLI 窗口关闭时自动回收。
        /// </summary>
        public static void Launch(AppSettings settings, string modelCatalogPath,
            IList<string> sessionArguments, string sessionCwd)
        {
            string codex = FindCodexExe(settings.CodexPath);
            string profile = settings.Profile.Trim();
            string workDir = ResolveSessionWorkDir(sessionCwd, settings.WorkDir);
            List<string> launchArguments = BuildLaunchArguments(settings, sessionArguments);
            string command = settings.ChatCompletionsMode
                ? BuildChatBridgeLaunchScript(codex, profile, workDir, settings.ProviderId.Trim(), launchArguments)
                : "$host.UI.RawUI.WindowTitle = 'Codex CLI - " + PsSingle(profile) + "'; " +
                  "Set-Location -LiteralPath '" + PsSingle(workDir) + "'; " +
                  "& '" + PsSingle(codex) + "' " + BuildPowerShellArguments(launchArguments);
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(command));
            var psi = new ProcessStartInfo();
            psi.FileName = "powershell.exe";
            psi.Arguments = "-NoExit -EncodedCommand " + encoded;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = false;
            psi.WindowStyle = ProcessWindowStyle.Normal;
            psi.WorkingDirectory = workDir;
            ApplyChildEnvironment(psi, settings, modelCatalogPath);
            if (settings.ChatCompletionsMode)
            {
                psi.EnvironmentVariables[ChatCompletionsBridge.UpstreamEnvName] = (settings.BaseUrl ?? "").Trim();
                psi.EnvironmentVariables[ChatCompletionsBridge.KeyEnvPointerName] =
                    TomlGenerator.GetEffectiveMainKeyEnvName(settings);
            }
            using (Process.Start(psi))
            {
            }
        }

        internal static string BuildChatBridgeLaunchScript(string codexExe, string profile, string workDir,
            string providerId, List<string> launchArguments)
        {
            string selfExe = Assembly.GetExecutingAssembly().Location;
            string preArgs = BuildPowerShellArguments(launchArguments.GetRange(0, Math.Min(2, launchArguments.Count)));
            string postArgs = launchArguments.Count > 2
                ? BuildPowerShellArguments(launchArguments.GetRange(2, launchArguments.Count - 2))
                : "";

            var sb = new StringBuilder();
            sb.Append("$host.UI.RawUI.WindowTitle = 'Codex CLI - ").Append(PsSingle(profile)).Append(" [Chat Bridge]'; ");
            sb.Append("Set-Location -LiteralPath '").Append(PsSingle(workDir)).Append("'; ");
            sb.Append("$bridgePortFile = Join-Path $env:TEMP ('ccpm-bridge-' + [Guid]::NewGuid().ToString('N') + '.port'); ");
            sb.Append("$bp = New-Object System.Diagnostics.ProcessStartInfo; ");
            sb.Append("$bp.FileName = '").Append(PsSingle(selfExe)).Append("'; ");
            sb.Append("$bp.Arguments = '--bridge --parent-pid ' + $PID + ' --port-file \"' + $bridgePortFile + '\"'; ");
            sb.Append("$bp.UseShellExecute = $false; $bp.CreateNoWindow = $true; ");
            sb.Append("$bridgeProc = [System.Diagnostics.Process]::Start($bp); ");
            sb.Append("try { ");
            sb.Append("$bridgePort = ''; ");
            sb.Append("for ($i = 0; $i -lt 100; $i++) { ");
            sb.Append("if (Test-Path -LiteralPath $bridgePortFile) { $bridgePort = (Get-Content -LiteralPath $bridgePortFile -Raw -ErrorAction SilentlyContinue).Trim(); if ($bridgePort.Length -gt 0) { break } } ");
            sb.Append("if ($bridgeProc.HasExited) { throw '内置 Chat Completions 桥接进程启动失败。' } ");
            sb.Append("Start-Sleep -Milliseconds 50 ");
            sb.Append("} ");
            sb.Append("Remove-Item -LiteralPath $bridgePortFile -Force -ErrorAction SilentlyContinue; ");
            sb.Append("if (-not $bridgePort) { throw '内置 Chat Completions 桥接启动超时。' } ");
            sb.Append("Write-Host ('[Chat Bridge] http://127.0.0.1:' + $bridgePort + '/v1 -> ' + $env:CODEX_CLI_PM_BRIDGE_UPSTREAM) -ForegroundColor DarkCyan; ");
            sb.Append("$bridgeOverride = 'model_providers.").Append(PsSingle(providerId))
                .Append(".base_url=\"http://127.0.0.1:' + $bridgePort + '/v1\"'; ");
            sb.Append("& '").Append(PsSingle(codexExe)).Append("' ").Append(preArgs)
                .Append(" '-c' $bridgeOverride");
            if (postArgs.Length > 0) sb.Append(' ').Append(postArgs);
            sb.Append("; } finally { ");
            sb.Append("Remove-Item -LiteralPath $bridgePortFile -Force -ErrorAction SilentlyContinue; ");
            sb.Append("if ($bridgeProc -and -not $bridgeProc.HasExited) { Stop-Process -Id $bridgeProc.Id -Force -ErrorAction SilentlyContinue } ");
            sb.Append("}");
            return sb.ToString();
        }

        private static ProcessStartInfo CreateSessionStartInfo(AppSettings settings,
            string modelCatalogPath, string arguments)
        {
            var psi = new ProcessStartInfo();
            psi.FileName = FindCodexExe(settings.CodexPath);
            psi.Arguments = arguments;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardInput = true;
            ConfigureUtf8Capture(psi);
            string workDir = (settings.WorkDir ?? "").Trim();
            if (workDir.Length > 0 && Directory.Exists(workDir)) psi.WorkingDirectory = workDir;
            ApplyChildEnvironment(psi, settings, modelCatalogPath);
            return psi;
        }

        public static SessionCommandResult ArchiveSession(AppSettings settings,
            string modelCatalogPath, string home, string sessionId,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            Guid id;
            if (!Guid.TryParseExact(sessionId, "D", out id))
                throw new InvalidOperationException("会话 ID 无效：" + sessionId);
            if (!Directory.Exists(home))
                throw new DirectoryNotFoundException("会话目录不存在：" + home);
            cancellationToken.ThrowIfCancellationRequested();

            var psi = CreateSessionStartInfo(settings, modelCatalogPath, "app-server");
            psi.EnvironmentVariables["CODEX_HOME"] = Path.GetFullPath(home);
            using (var process = Process.Start(psi))
            using (cancellationToken.Register(delegate { TryKillProcess(process); }))
            {
                Task<string> stderr = process.StandardError.ReadToEndAsync();
                try
                {
                    Task<SessionCommandResult> exchange = RequestArchiveAsync(process, id);
                    Task completed = Task.WhenAny(exchange, Task.Delay(SessionCommandTimeoutMs, cancellationToken))
                        .GetAwaiter().GetResult();
                    if (cancellationToken.IsCancellationRequested)
                        throw new OperationCanceledException(cancellationToken);
                    if (completed != exchange)
                        throw new TimeoutException("Codex 归档超过 60 秒。请刷新会话列表确认结果后再试。");
                    SessionCommandResult result = exchange.GetAwaiter().GetResult();
                    if (result != null) return result;

                    string detail = stderr.Wait(2000) ? stderr.Result.Trim() : "";
                    return new SessionCommandResult
                    {
                        ExitCode = 1,
                        Output = "Codex 未返回归档结果。请刷新会话列表确认结果。" +
                            (detail.Length == 0 ? "" : "\r\n\r\n" + detail)
                    };
                }
                catch (TaskCanceledException)
                {
                    throw new OperationCanceledException(cancellationToken);
                }
                finally
                {
                    try { process.StandardInput.Close(); }
                    catch (IOException) { }
                    if (!process.WaitForExit(2000))
                        TryKillProcess(process);
                }
            }
        }

        private static async Task<SessionCommandResult> RequestArchiveAsync(Process process, Guid id)
        {
            StreamWriter input = process.StandardInput;
            StreamReader output = process.StandardOutput;
            input.WriteLine("{\"id\":1,\"method\":\"initialize\",\"params\":{\"clientInfo\":" +
                "{\"name\":\"codex_cli_profile_manager\",\"version\":" +
                TomlGenerator.JsonString(AppVersion.Semantic) + "}}}");
            input.Flush();
            SessionCommandResult initialized = await ReadSessionReplyAsync(output, "1").ConfigureAwait(false);
            if (initialized == null || initialized.ExitCode != 0) return initialized;

            input.WriteLine("{\"method\":\"initialized\"}");
            input.WriteLine("{\"id\":2,\"method\":\"thread/archive\",\"params\":{\"threadId\":\"" + id.ToString("D") + "\"}}");
            input.Flush();
            return await ReadSessionReplyAsync(output, "2").ConfigureAwait(false);
        }

        internal static async Task<SessionCommandResult> ReadSessionReplyAsync(TextReader output, string requestId)
        {
            string line;
            while ((line = await output.ReadLineAsync().ConfigureAwait(false)) != null)
            {
                if (String.IsNullOrWhiteSpace(line)) continue;
                var document = new XmlDocument { XmlResolver = null };
                using (var reader = JsonReaderWriterFactory.CreateJsonReader(Encoding.UTF8.GetBytes(line), XmlDictionaryReaderQuotas.Max))
                    document.Load(reader);
                XmlElement reply = document.DocumentElement;
                XmlElement id = reply["id"];
                if (id == null || id.GetAttribute("type") != "number" || id.InnerText != requestId) continue;
                XmlElement error = reply["error"];
                if (error != null)
                {
                    XmlElement message = error["message"];
                    string detail = message == null ? "Codex 未提供错误详情。" : message.InnerText;
                    if (detail.Contains("(os error 32)") || detail.Contains("(os error 33)"))
                        detail = "会话文件正在被占用。请退出仍打开该会话的 Codex CLI 窗口，然后重试归档。\r\n\r\n" + detail;
                    return new SessionCommandResult { ExitCode = 1, Output = detail };
                }
                if (reply["result"] != null) return new SessionCommandResult();
            }
            return null;
        }

        /// <summary>后台运行本地会话命令，不加载模型 Profile，保留 codex 的退出码和输出。</summary>
        public static SessionCommandResult RunSessionCommand(AppSettings settings,
            string modelCatalogPath, IList<string> arguments)
        {
            return RunSessionCommand(settings, modelCatalogPath, null, arguments);
        }

        /// <summary>后台运行本地会话命令；传入 home 时显式锁定 CODEX_HOME，避免与当前表单错位。</summary>
        public static SessionCommandResult RunSessionCommand(AppSettings settings,
            string modelCatalogPath, string home, IList<string> arguments,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var quoted = new List<string>();
            foreach (string argument in arguments) quoted.Add(QuoteArg(argument));
            var psi = CreateSessionStartInfo(settings, modelCatalogPath, String.Join(" ", quoted.ToArray()));
            if (!String.IsNullOrWhiteSpace(home))
                psi.EnvironmentVariables["CODEX_HOME"] = Path.GetFullPath(home);

            var result = new SessionCommandResult();
            var error = new StringBuilder();
            using (var process = new Process())
            using (cancellationToken.Register(delegate { TryKillProcess(process); }))
            {
                process.StartInfo = psi;
                process.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e)
                {
                    if (e.Data != null) lock (error) error.AppendLine(e.Data);
                };
                process.Start();
                process.BeginErrorReadLine();
                // 关闭 stdin：万一命令想交互确认，立即读到 EOF 而不是挂起。
                try { process.StandardInput.Close(); }
                catch { }
                Task<string> stdout = process.StandardOutput.ReadToEndAsync();
                bool exited = process.WaitForExit(SessionCommandTimeoutMs);
                if (cancellationToken.IsCancellationRequested)
                {
                    TryKillProcess(process);
                    throw new OperationCanceledException(cancellationToken);
                }
                if (!exited)
                {
                    TryKillProcess(process);
                    throw new TimeoutException("codex " + psi.Arguments + " 超过 60 秒未结束。");
                }
                process.WaitForExit();   // 等待异步 stderr 读完
                string output = stdout.Wait(5000) ? stdout.Result : "";
                result.ExitCode = process.ExitCode;
                lock (error) result.Output = (output + "\r\n" + error).Trim();
            }
            return result;
        }

        /// <summary>
        /// 配置子进程输出按 UTF-8 读取。codex 输出 UTF-8，而 .NET Framework 重定向流
        /// 默认按系统 ANSI 代码页（中文系统为 GBK）解码，会产生乱码。
        /// 注意：仅用于确定输出 UTF-8 的程序（codex）；where.exe 等按控制台代码页
        /// 输出的程序应保持默认编码。
        /// </summary>
        public static void ConfigureUtf8Capture(ProcessStartInfo psi)
        {
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;
        }

        /// <summary>运行一次 codex exec 验证配置；成功返回组合输出，失败抛异常。</summary>
        public static string Validate(AppSettings settings, string modelCatalogPath)
        {
            return Validate(settings, modelCatalogPath, CancellationToken.None);
        }

        /// <summary>运行一次可取消的 codex exec 验证配置；取消时立刻终止子进程。</summary>
        public static string Validate(AppSettings settings, string modelCatalogPath,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string codex = FindCodexExe(settings.CodexPath);
            ChatCompletionsBridge bridge = null;
            try
            {
                string overridePart = "";
                if (settings.ChatCompletionsMode)
                {
                    string keyEnv = TomlGenerator.GetEffectiveMainKeyEnvName(settings);
                    string effectiveKey = !String.IsNullOrWhiteSpace(settings.MainApiKey)
                        ? settings.MainApiKey
                        : (Environment.GetEnvironmentVariable(keyEnv) ?? "");
                    bridge = new ChatCompletionsBridge(settings.BaseUrl, effectiveKey);
                    overridePart = " -c " + QuoteArg(
                        "model_providers." + settings.ProviderId.Trim() + ".base_url=" +
                        TomlGenerator.TomlString(bridge.LocalBaseUrl));
                }

                var psi = new ProcessStartInfo();
                psi.FileName = codex;
                psi.Arguments = "exec --profile " + QuoteArg(settings.Profile.Trim()) +
                    overridePart +
                    " -s read-only --skip-git-repo-check --ephemeral --color never " +
                    QuoteArg("只回复 CONFIG_OK，不要调用任何工具。");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                ConfigureUtf8Capture(psi);
                psi.RedirectStandardInput = true;
                psi.WorkingDirectory = settings.WorkDir.Trim();
                ApplyChildEnvironment(psi, settings, modelCatalogPath);
                using (var process = Process.Start(psi))
                using (cancellationToken.Register(delegate { TryKillProcess(process); }))
                {
                    process.StandardInput.Close();
                    var output = process.StandardOutput.ReadToEndAsync();
                    var error = process.StandardError.ReadToEndAsync();
                    bool exited = process.WaitForExit(30000);
                    if (cancellationToken.IsCancellationRequested)
                    {
                        TryKillProcess(process);
                        throw new OperationCanceledException(cancellationToken);
                    }
                    if (!exited)
                    {
                        TryKillProcess(process);
                        throw new TimeoutException("Codex 配置验证超过 30 秒。");
                    }
                    string stdoutText = output.Wait(5000) ? output.Result : "";
                    string stderrText = error.Wait(5000) ? error.Result : "";
                    string combined = (stdoutText + "\r\n" + stderrText).Trim();
                    if (process.ExitCode != 0)
                    {
                        string hint = settings.CustomProviderMode && !settings.ChatCompletionsMode &&
                            combined.IndexOf("function_call_output requires call_id", StringComparison.OrdinalIgnoreCase) >= 0
                            ? "第三方接口拒绝了工具历史。请先尝试新建会话；若该接口支持 Responses WebSocket，可勾选「启用 Responses WebSocket」后再试。\r\n\r\n"
                            : "";
                        throw new InvalidOperationException(hint + "Codex 返回退出码 " + process.ExitCode + "：\r\n\r\n" + combined);
                    }
                    return combined;
                }
            }
            finally
            {
                if (bridge != null) bridge.Dispose();
            }
        }

        private static void TryKillProcess(Process process)
        {
            try
            {
                if (process != null && !process.HasExited) process.Kill();
            }
            catch
            {
            }
        }

        public static List<string> ParseExtraArguments(string text)
        {
            var result = new List<string>();
            if (String.IsNullOrWhiteSpace(text)) return result;

            var current = new StringBuilder();
            char quote = '\0';
            for (int i = 0; i < text.Length; i++)
            {
                char value = text[i];
                if (quote != '\0')
                {
                    if (value == quote)
                    {
                        quote = '\0';
                    }
                    else if (value == '\\' && i + 1 < text.Length && text[i + 1] == quote)
                    {
                        current.Append(quote);
                        i++;
                    }
                    else
                    {
                        current.Append(value);
                    }
                }
                else if (value == '"' || value == '\'')
                {
                    quote = value;
                }
                else if (Char.IsWhiteSpace(value))
                {
                    if (current.Length > 0)
                    {
                        result.Add(current.ToString());
                        current.Length = 0;
                    }
                }
                else
                {
                    current.Append(value);
                }
            }

            if (quote != '\0')
                throw new InvalidOperationException("额外启动参数中存在未闭合的引号。");
            if (current.Length > 0) result.Add(current.ToString());

            for (int i = 0; i < result.Count; i++)
            {
                string argument = result[i];
                if (String.Equals(argument, "--profile", StringComparison.OrdinalIgnoreCase) ||
                    String.Equals(argument, "-p", StringComparison.OrdinalIgnoreCase) ||
                    argument.StartsWith("--profile=", StringComparison.OrdinalIgnoreCase) ||
                    argument.StartsWith("-p=", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("额外启动参数不能再次指定 --profile；请使用上方 CLI Profile 名称。");
            }
            return result;
        }

        private static string BuildPowerShellArguments(List<string> arguments)
        {
            var encoded = new List<string>();
            foreach (string argument in arguments)
                encoded.Add("'" + PsSingle(argument) + "'");
            return String.Join(" ", encoded.ToArray());
        }

        public static string QuoteArg(string value)
        {
            return "\"" + (value ?? "").Replace("\"", "\\\"") + "\"";
        }

        private static string PsSingle(string value)
        {
            return (value ?? "").Replace("'", "''");
        }
    }
}
