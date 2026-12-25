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

    /// <summary>codex.exe / codex.cmd 进程内极速查找、多终端宿主启动、子进程环境注入与配置验证。</summary>
    internal static class CodexLauncher
    {
        private const int SessionCommandTimeoutMs = 60000;

        public static string FindCodexExe(string configuredPath)
        {
            if (!String.IsNullOrWhiteSpace(configuredPath))
            {
                string configured = Path.GetFullPath(Environment.ExpandEnvironmentVariables(configuredPath.Trim().Trim('"')));
                if (!File.Exists(configured))
                    throw new FileNotFoundException("指定的 Codex 可执行文件不存在。", configured);
                return configured;
            }

            string desktopBin = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "OpenAI", "Codex", "bin", "codex.exe");
            if (File.Exists(desktopBin)) return desktopBin;

            string foundInPath = ShellEnvironment.SearchPathExecutable(new[] { "codex.exe", "codex.cmd" });
            if (!String.IsNullOrEmpty(foundInPath)) return foundInPath;

            string npmCmd = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "npm", "codex.cmd");
            if (File.Exists(npmCmd)) return npmCmd;

            throw new FileNotFoundException("找不到 codex.exe 或 codex.cmd，请先安装 Codex CLI。");
        }

        private static bool IsBatchWrapper(string executablePath)
        {
            return !String.IsNullOrEmpty(executablePath) &&
                (executablePath.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
                 executablePath.EndsWith(".bat", StringComparison.OrdinalIgnoreCase));
        }

        private static void AssignExecutableAndArguments(ProcessStartInfo psi, string executablePath, string rawArguments)
        {
            if (IsBatchWrapper(executablePath))
            {
                psi.FileName = "cmd.exe";
                psi.Arguments = "/d /s /c \"\"" + executablePath + "\" " + (rawArguments ?? "") + "\"";
            }
            else
            {
                psi.FileName = executablePath;
                psi.Arguments = rawArguments ?? "";
            }
        }

        /// <summary>把模型目录路径与（可选的）解密 API Key 注入新启动的子进程环境。</summary>
        public static void ApplyModelEnvironment(ProcessStartInfo psi, AppSettings settings,
            string modelCatalogPath)
        {
            psi.EnvironmentVariables["CODEX_CLI_PM_MODEL_CATALOG"] = modelCatalogPath;
            string cleanedKey = AppSettings.CleanApiKey(settings.MainApiKey);
            if (!settings.CustomProviderMode || String.IsNullOrWhiteSpace(cleanedKey))
                return;
            psi.EnvironmentVariables[TomlGenerator.GetEffectiveMainKeyEnvName(settings)] = cleanedKey;
        }

        public static string ResolveBashPath(AppSettings settings)
        {
            if (!String.IsNullOrWhiteSpace(settings.BashPath))
            {
                string configured = Environment.ExpandEnvironmentVariables(settings.BashPath.Trim().Trim('"'));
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

        public static string ApplySessionIsolation(ProcessStartInfo psi, AppSettings settings)
        {
            if (!settings.SessionIsolationEnabled) return null;
            string home = CodexHomes.ResolveIsolatedHome(settings.SessionIsolationHome);
            CodexHomes.ValidateIsolatedHome(home, CodexHomes.SharedHome());
            Directory.CreateDirectory(home);
            psi.EnvironmentVariables["CODEX_HOME"] = home;
            return home;
        }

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
        /// 规范化启动工作目录：非盘符根目录一律剥离末尾反斜杠（如 "E:\工作\Codex_code\" -> "E:\工作\Codex_code"），
        /// 盘符根目录保持 "E:\"，配合遵循 CommandLineToArgvW 规则的 QuoteArg 彻底消除 wt.exe 0x8007010b 目录参数吞引号错误。
        /// </summary>
        public static string NormalizeWorkingDirectory(string workDir)
        {
            string trimmed = (workDir ?? "").Trim().Trim('"');
            if (trimmed.Length == 0) trimmed = Environment.CurrentDirectory;
            try
            {
                string full = Path.GetFullPath(trimmed);
                string root = Path.GetPathRoot(full);
                if (!String.IsNullOrEmpty(root))
                {
                    string normFull = full.TrimEnd('\\', '/') + "\\";
                    string normRoot = root.TrimEnd('\\', '/') + "\\";
                    if (String.Equals(normFull, normRoot, StringComparison.OrdinalIgnoreCase))
                        return normRoot;
                }
                return full.TrimEnd('\\', '/');
            }
            catch
            {
                return trimmed.Length > 3 ? trimmed.TrimEnd('\\', '/') : trimmed;
            }
        }

        /// <summary>
        /// 按用户首选终端宿主（自动 / Windows Terminal / PowerShell 7 / Windows PowerShell）启动 codex。
        /// 采用 UTF-8 BOM 自毁引导脚本（首行立即删除自身）+ DPAPI 内存解密传递环境变量：
        /// 1) 避免 -EncodedCommand 在终端产生数千字符的 Base64 乱码屏；
        /// 2) 彻底解决 wt.exe 复用已打开的 WindowsTerminal.exe 进程开新标签页时丢失父进程环境变量的问题；
        /// 3) API Key 在引导脚本瞬时存活期内亦为 DPAPI 密文，绝无明文落盘或命令行暴露。
        /// </summary>
        public static void Launch(AppSettings settings, string modelCatalogPath,
            IList<string> sessionArguments, string sessionCwd)
        {
            CleanupStaleBootstrapScripts();

            string codex = FindCodexExe(settings.CodexPath);
            string profile = settings.Profile.Trim();
            string rawWorkDir = ResolveSessionWorkDir(sessionCwd, settings.WorkDir);
            string workDir = NormalizeWorkingDirectory(rawWorkDir);
            List<string> launchArguments = BuildLaunchArguments(settings, sessionArguments);

            string bootstrapPath = WriteLaunchBootstrapScript(
                settings, modelCatalogPath, codex, profile, workDir, launchArguments);

            string hostExecutable;
            string hostArguments;
            ResolveTerminalHostCommand(settings.TerminalHost, workDir, bootstrapPath, out hostExecutable, out hostArguments);

            var psi = new ProcessStartInfo();
            psi.FileName = hostExecutable;
            psi.Arguments = hostArguments;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = false;
            psi.WindowStyle = ProcessWindowStyle.Normal;
            psi.WorkingDirectory = workDir;
            ApplyChildEnvironment(psi, settings, modelCatalogPath);

            try
            {
                using (Process.Start(psi))
                {
                }
            }
            catch
            {
                AtomicFile.TryDeleteSilently(bootstrapPath);
                throw;
            }
        }

        internal static string WriteLaunchBootstrapScript(AppSettings settings, string modelCatalogPath,
            string codexExe, string profile, string workDir, List<string> launchArguments)
        {
            string scriptPath = Path.Combine(Path.GetTempPath(),
                "ccpm-launch-" + Guid.NewGuid().ToString("N") + ".ps1");
            string content = BuildLaunchBootstrapScriptContent(
                settings, modelCatalogPath, codexExe, profile, workDir, launchArguments);
            File.WriteAllText(scriptPath, content, new UTF8Encoding(true));
            return scriptPath;
        }

        internal static string BuildLaunchBootstrapScriptContent(AppSettings settings, string modelCatalogPath,
            string codexExe, string profile, string workDir, List<string> launchArguments)
        {
            var sb = new StringBuilder();
            // 第一行：PowerShell 解析完脚本 AST 后立即自删临时文件
            sb.AppendLine("Remove-Item -LiteralPath $MyInvocation.MyCommand.Path -Force -ErrorAction SilentlyContinue");

            // 在目标终端标签页进程内显式注入子进程所需环境变量（兼容 wt.exe 跨进程标签页移交）
            if (!String.IsNullOrWhiteSpace(modelCatalogPath))
                sb.Append("$env:CODEX_CLI_PM_MODEL_CATALOG = '").Append(PsSingle(modelCatalogPath)).AppendLine("'");

            if (settings.SessionIsolationEnabled)
            {
                string isolatedHome = CodexHomes.ResolveIsolatedHome(settings.SessionIsolationHome);
                CodexHomes.ValidateIsolatedHome(isolatedHome, CodexHomes.SharedHome());
                Directory.CreateDirectory(isolatedHome);
                sb.Append("$env:CODEX_HOME = '").Append(PsSingle(isolatedHome)).AppendLine("'");
            }

            if (settings.UnixShellEnabled)
            {
                string bashPath = ResolveBashPath(settings);
                string unixPrefix = ShellEnvironment.BuildUnixPath(bashPath, "");
                unixPrefix = (unixPrefix ?? "").TrimEnd(';');
                if (unixPrefix.Length > 0)
                {
                    sb.Append("$_ccpmUnix = '").Append(PsSingle(unixPrefix)).AppendLine("'");
                    sb.AppendLine("if (-not $env:PATH.StartsWith($_ccpmUnix + ';', [StringComparison]::OrdinalIgnoreCase)) { $env:PATH = $_ccpmUnix + ';' + $env:PATH }");
                    sb.AppendLine("Remove-Variable _ccpmUnix -ErrorAction SilentlyContinue");
                }
            }

            string cleanedKey = AppSettings.CleanApiKey(settings.MainApiKey);
            string protectedKey = (settings.CustomProviderMode && !String.IsNullOrWhiteSpace(cleanedKey))
                ? Crypto.ProtectSecret(cleanedKey)
                : "";

            if (settings.CustomProviderMode && !String.IsNullOrEmpty(protectedKey))
            {
                sb.AppendLine("Add-Type -AssemblyName System.Security -ErrorAction SilentlyContinue");
                sb.Append("$_ccpmSecret = [System.Text.Encoding]::UTF8.GetString([System.Security.Cryptography.ProtectedData]::Unprotect([Convert]::FromBase64String('")
                    .Append(PsSingle(protectedKey))
                    .Append("'), [System.Text.Encoding]::UTF8.GetBytes('")
                    .Append(PsSingle(Crypto.EntropyLabel))
                    .AppendLine("'), [System.Security.Cryptography.DataProtectionScope]::CurrentUser))");
            }

            if (settings.ChatCompletionsMode)
            {
                string keyEnv = TomlGenerator.GetEffectiveMainKeyEnvName(settings);
                string sessionToken = ChatCompletionsBridge.GenerateSessionToken();
                sb.Append("$env:").Append(ChatCompletionsBridge.UpstreamEnvName)
                    .Append(" = '").Append(PsSingle(AppSettings.CleanBaseUrl(settings.BaseUrl))).AppendLine("'");
                sb.Append("$env:").Append(ChatCompletionsBridge.KeyEnvPointerName)
                    .Append(" = '").Append(PsSingle(keyEnv)).AppendLine("'");
                sb.Append("$env:").Append(ChatCompletionsBridge.LocalTokenEnvName)
                    .Append(" = '").Append(PsSingle(sessionToken)).AppendLine("'");

                if (!String.IsNullOrEmpty(protectedKey))
                {
                    sb.Append("$env:").Append(ChatCompletionsBridge.UpstreamKeyEnvName).AppendLine(" = $_ccpmSecret");
                    sb.AppendLine("Remove-Variable _ccpmSecret -ErrorAction SilentlyContinue");
                }
                else
                {
                    sb.Append("$env:").Append(ChatCompletionsBridge.UpstreamKeyEnvName)
                        .Append(" = [Environment]::GetEnvironmentVariable('").Append(PsSingle(keyEnv)).AppendLine("')");
                }

                sb.AppendLine(BuildChatBridgeLaunchScript(
                    codexExe, profile, workDir, settings.ProviderId.Trim(), launchArguments));
            }
            else
            {
                if (settings.CustomProviderMode && !String.IsNullOrEmpty(protectedKey))
                {
                    string keyEnv = TomlGenerator.GetEffectiveMainKeyEnvName(settings);
                    sb.Append("$env:").Append(keyEnv).AppendLine(" = $_ccpmSecret");
                    sb.AppendLine("Remove-Variable _ccpmSecret -ErrorAction SilentlyContinue");
                }

                sb.Append("$host.UI.RawUI.WindowTitle = 'Codex CLI - ").Append(PsSingle(profile)).AppendLine("'");
                sb.Append("Set-Location -LiteralPath '").Append(PsSingle(workDir)).AppendLine("'");
                sb.Append("& '").Append(PsSingle(codexExe)).Append("' ").AppendLine(BuildPowerShellArguments(launchArguments));
            }

            return sb.ToString();
        }

        private static void CleanupStaleBootstrapScripts()
        {
            try
            {
                string tempDir = Path.GetTempPath();
                DateTime cutoff = DateTime.UtcNow.AddMinutes(-3);
                foreach (string file in Directory.GetFiles(tempDir, "ccpm-launch-*.ps1"))
                {
                    try
                    {
                        if (File.GetLastWriteTimeUtc(file) < cutoff)
                            File.Delete(file);
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }
        }

        internal static void ResolveTerminalHostCommand(string preferredHost, string workDir,
            string bootstrapScriptPath, out string executable, out string arguments)
        {
            string mode = AppSettings.NormalizeTerminalHost(preferredHost);
            string normalizedDir = NormalizeWorkingDirectory(workDir);
            string pwsh = FindPowerShell7();
            string winPs = "powershell.exe";
            string psArgs = "-NoExit -ExecutionPolicy Bypass -File " + QuoteArg(bootstrapScriptPath);

            if (mode == AppSettings.TerminalWindowsPowerShell)
            {
                executable = winPs;
                arguments = psArgs;
                return;
            }

            if (mode == AppSettings.TerminalPowerShell7)
            {
                executable = !String.IsNullOrEmpty(pwsh) ? pwsh : winPs;
                arguments = psArgs;
                return;
            }

            string shellExe = !String.IsNullOrEmpty(pwsh) ? pwsh : winPs;
            string wt = (mode == AppSettings.TerminalWindowsTerminal || mode == AppSettings.TerminalAuto)
                ? FindWindowsTerminal()
                : null;
            if (!String.IsNullOrEmpty(wt))
            {
                executable = wt;
                arguments = "-w 0 nt -d " + QuoteArg(normalizedDir) + " " + QuoteArg(shellExe) + " " + psArgs;
                return;
            }

            executable = shellExe;
            arguments = psArgs;
        }

        internal static string FindWindowsTerminal()
        {
            string winAppsWt = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "WindowsApps", "wt.exe");
            if (File.Exists(winAppsWt)) return winAppsWt;
            return ShellEnvironment.SearchPathExecutable(new[] { "wt.exe" });
        }

        internal static string FindPowerShell7()
        {
            string progFilesPwsh = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "PowerShell", "7", "pwsh.exe");
            if (File.Exists(progFilesPwsh)) return progFilesPwsh;
            return ShellEnvironment.SearchPathExecutable(new[] { "pwsh.exe" });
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
            sb.Append("for ($i = 0; $i -lt 120; $i++) { ");
            sb.Append("if (Test-Path -LiteralPath $bridgePortFile) { $bridgePort = (Get-Content -LiteralPath $bridgePortFile -Raw -ErrorAction SilentlyContinue).Trim(); if ($bridgePort.Length -gt 0) { break } } ");
            sb.Append("if ($bridgeProc.HasExited) { throw '内置 Chat Completions 桥接进程启动失败。' } ");
            sb.Append("Start-Sleep -Milliseconds 50 ");
            sb.Append("} ");
            sb.Append("Remove-Item -LiteralPath $bridgePortFile -Force -ErrorAction SilentlyContinue; ");
            sb.Append("Remove-Item Env:\\").Append(ChatCompletionsBridge.UpstreamKeyEnvName)
                .Append(" -ErrorAction SilentlyContinue; ");
            sb.Append("if (-not $bridgePort) { throw '内置 Chat Completions 桥接启动超时。' } ");
            sb.Append("Write-Host ('[Chat Bridge] http://127.0.0.1:' + $bridgePort + '/v1 -> ' + $env:CODEX_CLI_PM_BRIDGE_UPSTREAM) -ForegroundColor DarkCyan; ");
            sb.Append("$bridgeOverride = 'model_providers.").Append(PsSingle(providerId))
                .Append(".base_url=\"http://127.0.0.1:' + $bridgePort + '/v1\"'; ");
            sb.Append("$bridgeKeyOverride = 'model_providers.").Append(PsSingle(providerId))
                .Append(".env_key=\"").Append(ChatCompletionsBridge.LocalTokenEnvName).Append("\"'; ");
            sb.Append("& '").Append(PsSingle(codexExe)).Append("' ").Append(preArgs)
                .Append(" '-c' $bridgeOverride '-c' $bridgeKeyOverride");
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
            string codex = FindCodexExe(settings.CodexPath);
            AssignExecutableAndArguments(psi, codex, arguments);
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

        public static SessionCommandResult RunSessionCommand(AppSettings settings,
            string modelCatalogPath, IList<string> arguments)
        {
            return RunSessionCommand(settings, modelCatalogPath, null, arguments);
        }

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
                process.WaitForExit();
                string output = stdout.Wait(5000) ? stdout.Result : "";
                result.ExitCode = process.ExitCode;
                lock (error) result.Output = (output + "\r\n" + error).Trim();
            }
            return result;
        }

        public static void ConfigureUtf8Capture(ProcessStartInfo psi)
        {
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;
        }

        public static string Validate(AppSettings settings, string modelCatalogPath)
        {
            return Validate(settings, modelCatalogPath, CancellationToken.None);
        }

        public static string Validate(AppSettings settings, string modelCatalogPath,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string codex = FindCodexExe(settings.CodexPath);
            ChatCompletionsBridge bridge = null;
            try
            {
                string overridePart = "";
                string localToken = null;
                if (settings.ChatCompletionsMode)
                {
                    string keyEnv = TomlGenerator.GetEffectiveMainKeyEnvName(settings);
                    string cleanedKey = AppSettings.CleanApiKey(settings.MainApiKey);
                    string effectiveKey = !String.IsNullOrWhiteSpace(cleanedKey)
                        ? cleanedKey
                        : AppSettings.CleanApiKey(Environment.GetEnvironmentVariable(keyEnv) ?? "");
                    localToken = ChatCompletionsBridge.GenerateSessionToken();
                    bridge = new ChatCompletionsBridge(AppSettings.CleanBaseUrl(settings.BaseUrl), effectiveKey, localToken);
                    overridePart = " -c " + QuoteArg(
                        "model_providers." + settings.ProviderId.Trim() + ".base_url=" +
                        TomlGenerator.TomlString(bridge.LocalBaseUrl)) +
                        " -c " + QuoteArg(
                        "model_providers." + settings.ProviderId.Trim() + ".env_key=" +
                        TomlGenerator.TomlString(ChatCompletionsBridge.LocalTokenEnvName));
                }

                var psi = new ProcessStartInfo();
                string rawArgs = "exec --profile " + QuoteArg(settings.Profile.Trim()) +
                    overridePart +
                    " -s read-only --skip-git-repo-check --ephemeral --color never " +
                    QuoteArg("只回复 CONFIG_OK，不要调用任何工具。");
                AssignExecutableAndArguments(psi, codex, rawArgs);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                ConfigureUtf8Capture(psi);
                psi.RedirectStandardInput = true;
                psi.WorkingDirectory = settings.WorkDir.Trim();
                ApplyChildEnvironment(psi, settings, modelCatalogPath);
                if (!String.IsNullOrEmpty(localToken))
                    psi.EnvironmentVariables[ChatCompletionsBridge.LocalTokenEnvName] = localToken;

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

        /// <summary>
        /// 遵循 Win32 CommandLineToArgvW / C++ CRT 规范的参数引号转义：
        /// 对双引号前的 N 个反斜杠翻倍为 2N+1 个，对闭合引号前的末尾 N 个反斜杠翻倍为 2N 个，
        /// 彻底杜绝 "E:\工作\Codex_code\" 末尾反斜杠吃掉闭合双引号导致参数粘连的 Bug。
        /// </summary>
        public static string QuoteArg(string value)
        {
            string s = value ?? "";
            var sb = new StringBuilder(s.Length + 8);
            sb.Append('"');
            int backslashes = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\\')
                {
                    backslashes++;
                }
                else if (c == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                    sb.Append('"');
                    backslashes = 0;
                }
                else
                {
                    if (backslashes > 0)
                    {
                        sb.Append('\\', backslashes);
                        backslashes = 0;
                    }
                    sb.Append(c);
                }
            }
            if (backslashes > 0)
                sb.Append('\\', backslashes * 2);
            sb.Append('"');
            return sb.ToString();
        }

        private static string PsSingle(string value)
        {
            return (value ?? "").Replace("'", "''");
        }
    }
}
