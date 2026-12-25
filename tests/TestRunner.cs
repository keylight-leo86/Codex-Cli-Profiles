using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace CodexCliProfileManager
{
    /// <summary>
    /// 控制台冒烟测试：TOML 生成/解析往返、参数解析、Profile 文件操作、设置读写、
    /// 原子写入、模型目录合并与获取列表解析。
    /// 由 build.ps1 -BuildTests 编译并运行；任何断言失败退出码非 0。
    /// </summary>
    internal static class TestRunner
    {
        private static int passed;
        private static int failed;

        private static int Main()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(),
                "ccpm-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            try
            {
                TestTomlEscaping();
                TestTomlRoundTrip();
                TestModelCatalogAndOptions(tempRoot);
                TestNoVisionInjection();
                TestUnixShell();
                TestUnixPathBuilding();
                TestWslBashFilter();
                TestExtraArguments();
                TestEffectiveEnvName();
                TestModelIdsParsing();
                TestUtf8ProcessOutput();
                TestProviderCatalogMerge(tempRoot);
                TestProfileStore(tempRoot);
                TestSettingsRoundTrip(tempRoot);
                TestAtomicFile(tempRoot);
                TestCodexHomes();
                TestSessionMetaParsing();
                TestSessionListing(tempRoot);
                TestSessionRenameAndImport(tempRoot);
                TestSessionLaunchArguments(tempRoot);
                TestArchiveReplies();
                TestArchiveSession(tempRoot);
                TestLaunchPermissions(tempRoot);
                TestSessionIsolationEnvironment(tempRoot);
                TestProfileStoreHomeSwitch(tempRoot);
                TestPortablePaths(tempRoot);
                TestAppVersionAndFileNameSanitization();
                TestSessionCommandHomeOverride(tempRoot);
                TestCancellationSupport(tempRoot);
                TestReasoningLogicAndMainModelJson(tempRoot);
                TestAppUpdater(tempRoot);
                TestChatCompletionsBridgeAndMode(tempRoot);
                TestV200Enhancements(tempRoot);
            }
            finally
            {
                try { Directory.Delete(tempRoot, true); }
                catch { }
            }

            Console.WriteLine();
            Console.WriteLine("通过 " + passed + " 项，失败 " + failed + " 项。");
            return failed == 0 ? 0 : 1;
        }

        private static void Check(bool condition, string name, string detail = null)
        {
            if (condition)
            {
                passed++;
                Console.WriteLine("[PASS] " + name);
            }
            else
            {
                failed++;
                Console.WriteLine("[FAIL] " + name + (String.IsNullOrEmpty(detail) ? "" : " —— " + detail));
            }
        }

        private static AppSettings MakeSampleSettings()
        {
            var settings = new AppSettings();
            settings.Profile = "unit-test";
            settings.ProviderModeIndex = 0;
            settings.ProviderId = "acme_provider";
            settings.ProviderName = "Acme \"Pro\" API";
            settings.Model = "acme-x1\\beta";
            settings.BaseUrl = "https://api.example.com/v1";
            settings.MainKeyEnv = "";                       // 触发自动变量名
            settings.Reasoning = "";
            settings.ServiceTier = "auto";
            return settings;
        }

        private static void TestTomlEscaping()
        {
            string encoded = TomlGenerator.TomlString("a\"b\\c\nd\te");
            Check(encoded == "\"a\\\"b\\\\c\\nd\\te\"", "TomlString 转义", encoded);
            string json = TomlGenerator.JsonString("x\"y\nz\u0001");
            Check(json == "\"x\\\"y\\nz\\u0001\"", "JsonString 转义", json);
        }

        private static void TestModelCatalogAndOptions(string tempRoot)
        {
            var sol = CodexModelCatalog.Find(" GPT-6.2-SOL ");
            var luna = CodexModelCatalog.Find("gpt-6-luna");
            Check(sol != null && sol.DefaultReasoning == "medium" &&
                String.Join(",", sol.ReasoningLevels) == "low,medium,high,xhigh,max", "GPT-6.2 API 推理档位");
            Check(luna != null && String.Join(",", luna.ReasoningLevels) == "none,low,medium,high,xhigh,max",
                "GPT-6 Luna API 推理档位");
            Check(String.Join(",", sol.SpeedTiers) == "priority,ultrafast" &&
                String.Join(",", luna.SpeedTiers) == "flex,priority", "响应速度按型号过滤");
            Check(CodexModelCatalog.Find("gpt-5.4-2026-03-05").DefaultReasoning == "none" &&
                CodexModelCatalog.Find("gpt-6.2-sol-proxy") == null, "按已核实的型号 ID 匹配");
            var pro = CodexModelCatalog.Find("gpt-5.5-pro-2026-04-23");
            Check(pro.DefaultReasoning == "high" && String.Join(",", pro.ReasoningLevels) == "medium,high,xhigh",
                "Pro 快照使用独立的默认值和档位");
            Check(String.Join(",", CodexModelCatalog.Find("gpt-5-mini").ReasoningLevels) == "minimal,low,medium,high" &&
                String.Join(",", CodexModelCatalog.Find("gpt-5-pro").ReasoningLevels) == "high",
                "GPT-5 mini 与 Pro 不共享档位");
            var modelIds = CodexModelCatalog.ListModelIds();
            Check(Array.IndexOf(modelIds, "gpt-6.2-sol") >= 0 && Array.IndexOf(modelIds, "gpt-5.2") >= 0 &&
                Array.TrueForAll(modelIds, id => CodexModelCatalog.Find(id) != null),
                "内置模型选项与 JSON 字典一致");

            var settings = new AppSettings { Model = "gpt-6.2-sol", ServiceTier = "ultrafast", SupportsWebSockets = true };
            string settingsPath = Path.Combine(tempRoot, "model-options.txt");
            SettingsStore.Save(settingsPath, settings);
            AppSettings loaded = SettingsStore.Load(settingsPath);
            Check(loaded.Reasoning == "" && loaded.ServiceTier == "ultrafast" && loaded.SupportsWebSockets,
                "模型设置：默认推理、极速和 WebSocket 持久化");

            ManagedProfile parsed;
            string error;
            string catalogPath = Path.Combine(tempRoot, "api-catalog.json");
            string customToml = TomlGenerator.Build(loaded, catalogPath);
            loaded.ProviderModeIndex = 1;
            string openAiToml = TomlGenerator.Build(loaded);
            Check(customToml.Contains("model_catalog_json = " + TomlGenerator.TomlString(catalogPath)) &&
                !openAiToml.Contains("model_catalog_json"), "仅第三方加速 Profile 引用 API 模型目录");
            Check(customToml.Contains("supports_websockets = true") && !openAiToml.Contains("supports_websockets"),
                "WebSocket 仅对第三方端点生效");
            Check(!TomlGenerator.Build(new AppSettings()).Contains("supports_websockets"), "默认保持 HTTP");
            foreach (string toml in new[] { customToml, openAiToml })
            {
                Check(toml.Contains("model_reasoning_effort = " + TomlGenerator.TomlString("medium")) &&
                    toml.Contains("service_tier = " + TomlGenerator.TomlString("ultrafast")), "同名模型使用相同 API 档位");
                Check(ManagedTomlParser.TryParse(toml, out parsed, out error) &&
                    parsed.Reasoning == "" && parsed.ServiceTier == "ultrafast" &&
                    parsed.SupportsWebSockets == (toml == customToml), "Profile 回读保留默认推理和第三方传输");
            }

            Check(!TomlGenerator.Build(new AppSettings()).Contains("model_reasoning_effort"), "未知模型不强制推理档位");
            loaded.Reasoning = "max";
            loaded.ServiceTier = "fast";
            Check(ManagedTomlParser.TryParse(TomlGenerator.Build(loaded), out parsed, out error) &&
                parsed.Reasoning == "max" && parsed.ServiceTier == "priority", "保留 max，旧 fast 转为 priority");
            Check(CodexModelCatalog.NormalizeSpeed("default") == "auto", "旧默认档位与 Codex 实际请求一致");
            loaded.Reasoning = "ultra";
            TryExpectFailure(delegate { TomlGenerator.Build(loaded); }, "旧 ultra 不静默降档");
            loaded.Reasoning = "max";
            loaded.Model = "gpt-5.5";
            TryExpectFailure(delegate { TomlGenerator.Build(loaded); }, "不支持 max 的型号拒绝该档位");
            loaded.Reasoning = "high";
            loaded.ServiceTier = "ultrafast";
            TryExpectFailure(delegate { TomlGenerator.Build(loaded); }, "不支持 Ultrafast 的型号拒绝该档位");

            string bundled = @"{""models"":[{""slug"":""gpt-6.2-sol"",""service_tiers"":[],""unknown_field"":[true,7,null,""中文""]}," +
                @"{""slug"":""gpt-6-luna"",""service_tiers"":[]}] }";
            string adjusted = CodexModelCatalog.WithApiSpeed(bundled, "gpt-6.2-sol", "ultrafast");
            Check(adjusted.Contains(@"""service_tiers"":[{""id"":""ultrafast""") &&
                adjusted.Contains(@"""unknown_field"":[true,7,null,""中文""]") &&
                adjusted.Contains(@"{""slug"":""gpt-6-luna"",""service_tiers"":[]}"), "补齐选中型号，保留其他目录数据");
            Check(CodexModelCatalog.WithApiSpeed(adjusted, "gpt-6.2-sol", "ultrafast") == adjusted, "已有档位不重复追加");
            TryExpectFailure(delegate { CodexModelCatalog.WithApiSpeed(bundled, "gpt-6-astra", "ultrafast"); },
                "CLI 目录缺少模型时不声称极速生效");
        }

        private static void TestTomlRoundTrip()
        {
            AppSettings settings = MakeSampleSettings();
            string toml = TomlGenerator.Build(settings);
            ManagedProfile parsed;
            string error;
            bool ok = ManagedTomlParser.TryParse(toml, out parsed, out error);
            Check(ok, "受管 TOML 可解析", error);
            if (!ok) return;

            Check(parsed.Model == settings.Model, "往返：主模型", parsed.Model);
            Check(parsed.HasProviderSection &&
                parsed.ProviderSectionId == settings.ProviderId, "往返：提供商 ID",
                parsed.ProviderSectionId);
            Check(parsed.ProviderName == settings.ProviderName, "往返：提供商名称（含引号转义）",
                parsed.ProviderName);
            Check(parsed.BaseUrl == settings.BaseUrl, "往返：Base URL", parsed.BaseUrl);
            Check(parsed.EnvKey == "CODEX_CLI_PM_KEY_ACME_PROVIDER",
                "往返：自动密钥变量名", parsed.EnvKey);
            Check(parsed.Reasoning == "" && parsed.ServiceTier == "auto",
                "往返：推理强度与响应速度", parsed.Reasoning + "/" + parsed.ServiceTier);

            string rejected;
            ManagedProfile unused;
            Check(!ManagedTomlParser.TryParse("model = \"x\"", out unused, out rejected),
                "无受管标记的文件被拒绝");

            // 旧版（含视觉 MCP 段或旧精简段）Profile 仍可载入，历史段被忽略。
            string legacy = TomlGenerator.Build(settings)
                .Replace("wire_api = \"responses\"",
                    "wire_api = \"responses\"\r\n\r\n[features]\r\napps = false\r\n\r\n[mcp_servers.qwen_vision]\r\nenabled = true\r\ncommand = \"python\"\r\n\r\n[mcp_servers.qwen_vision.env]\r\nVISION_MODEL = \"old\"\r\n");
            ok = ManagedTomlParser.TryParse(legacy, out parsed, out error);
            Check(ok && parsed.Model == settings.Model, "旧版含历史段的 Profile 可载入且忽略旧内容",
                error);
        }

        private static void TestNoVisionInjection()
        {
            var settings = MakeSampleSettings();
            string toml = TomlGenerator.Build(settings);
            Check(toml.IndexOf("mcp_servers", StringComparison.Ordinal) < 0,
                "生成 TOML 完全不写 MCP 段（继承桌面端完整工具）");
            Check(toml.IndexOf("qwen_vision", StringComparison.Ordinal) < 0 &&
                toml.IndexOf("VISION", StringComparison.Ordinal) < 0,
                "生成 TOML 无任何视觉痕迹");
            Check(toml.IndexOf("developer_instructions", StringComparison.Ordinal) < 0,
                "生成 TOML 不注入 developer_instructions");
        }

        private static void TestUnixShell()
        {
            // 默认关闭：保持 v1.2 的零注入语义。
            var settings = MakeSampleSettings();
            string toml = TomlGenerator.Build(settings);
            Check(!toml.Contains("developer_instructions"),
                "Unix 环境默认关闭：不注入 developer_instructions");

            // 开启：注入 bash 引导指令。
            settings.UnixShellEnabled = true;
            toml = TomlGenerator.Build(settings);
            string instructions = ShellEnvironment.BuildUnixInstructions();
            Check(toml.Contains("developer_instructions") &&
                toml.IndexOf("bash -lc", StringComparison.Ordinal) >= 0 &&
                toml.IndexOf(ShellEnvironment.InstructionsMarker, StringComparison.Ordinal) >= 0,
                "Unix 环境开启：注入 bash 引导指令");

            // Profile 往返：载入后还原 Unix 开关。
            ManagedProfile parsed;
            string error;
            Check(ManagedTomlParser.TryParse(toml, out parsed, out error) &&
                parsed.DeveloperInstructions != null &&
                parsed.DeveloperInstructions.Contains(ShellEnvironment.InstructionsMarker),
                "Unix 环境往返：载入后引导指令还原", error);

            // 旧版无 developer_instructions 的 Profile 不受影响。
            string legacy = TomlGenerator.Build(MakeSampleSettings());
            Check(ManagedTomlParser.TryParse(legacy, out parsed, out error) &&
                String.IsNullOrEmpty(parsed.DeveloperInstructions),
                "无引导指令的 Profile 载入后 DeveloperInstructions 为空", error);
        }

        private static void TestUnixPathBuilding()
        {
            string gitBash = "C:\\Program Files\\Git\\bin\\bash.exe";
            string path = ShellEnvironment.BuildUnixPath(gitBash, "C:\\win;C:\\other");
            Check(path == "C:\\Program Files\\Git\\usr\\bin;C:\\Program Files\\Git\\bin;C:\\win;C:\\other",
                "PATH 前置：bin 形式推导 usr/bin 与 bin", path);

            string usrBinBash = "C:\\Program Files\\Git\\usr\\bin\\bash.exe";
            path = ShellEnvironment.BuildUnixPath(usrBinBash, "C:\\win");
            Check(path == "C:\\Program Files\\Git\\usr\\bin;C:\\Program Files\\Git\\bin;C:\\win",
                "PATH 前置：usr/bin 形式推导同样两个目录", path);

            // 幂等：重复前置不叠加。
            string again = ShellEnvironment.BuildUnixPath(gitBash, path);
            Check(String.Equals(again, path, StringComparison.OrdinalIgnoreCase),
                "PATH 前置：幂等不重复叠加", again);

            // 空 bash 路径原样返回。
            Check(ShellEnvironment.BuildUnixPath("", "C:\\win") == "C:\\win",
                "PATH 前置：空 bash 路径原样返回");
        }

        private static void TestWslBashFilter()
        {
            string system32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
            Check(ShellEnvironment.IsWslBash(Path.Combine(system32, "bash.exe")),
                "WSL 过滤：System32 下的 bash.exe 被识别为 WSL 入口");
            Check(ShellEnvironment.IsWslBash(""),
                "WSL 过滤：空路径视为 WSL 入口");
            Check(!ShellEnvironment.IsWslBash("C:\\Program Files\\Git\\bin\\bash.exe"),
                "WSL 过滤：Git Bash 不被误判");

            string instructions = ShellEnvironment.BuildUnixInstructions();
            Check(instructions.Contains(ShellEnvironment.InstructionsMarker) &&
                instructions.Contains("bash -lc") &&
                instructions.Contains("POSIX"),
                "引导指令：包含标记词、bash -lc 与 POSIX 语义");
        }

        private static void TestExtraArguments()
        {
            List<string> arguments = CodexLauncher.ParseExtraArguments(
                "--search \"a b\" -s workspace-write 'c d'");
            Check(arguments.Count == 5 &&
                arguments[1] == "a b" && arguments[2] == "-s" && arguments[4] == "c d",
                "参数解析：引号与空格", String.Join("|", arguments.ToArray()));

            TryExpectFailure(delegate { CodexLauncher.ParseExtraArguments("--profile x"); },
                "参数解析：拒绝重复 --profile");
            TryExpectFailure(delegate { CodexLauncher.ParseExtraArguments("\"unclosed"); },
                "参数解析：拒绝未闭合引号");
        }

        private static void TestEffectiveEnvName()
        {
            var settings = MakeSampleSettings();
            Check(TomlGenerator.GetEffectiveMainKeyEnvName(settings) == "CODEX_CLI_PM_KEY_ACME_PROVIDER",
                "自动密钥变量名生成", TomlGenerator.GetEffectiveMainKeyEnvName(settings));

            settings.MainKeyEnv = "MY_KEY";
            Check(TomlGenerator.GetEffectiveMainKeyEnvName(settings) == "MY_KEY",
                "显式密钥变量名优先");
        }

        private static void TestModelIdsParsing()
        {
            string body = "{\"object\":\"list\",\"data\":[" +
                "{\"id\":\"model-b\",\"object\":\"model\",\"owned_by\":\"x\"}," +
                "{\"id\":\"model-a\",\"object\":\"model\"}," +
                "{\"id\":\"model-a\"}," +
                "{\"object\":\"model\",\"id\":\"escape\\/d\"}]}";
            List<string> ids = ProviderModels.ParseModelIds(body);
            Check(ids.Count == 3 && ids[0] == "escape/d" && ids[1] == "model-a" && ids[2] == "model-b",
                "解析 /models 响应：提取、去重、排序、反转义",
                String.Join("|", ids.ToArray()));

            Check(ProviderModels.ParseModelIds("{\"data\":[]}").Count == 0, "空模型列表");
            Check(ProviderModels.ParseModelIds("").Count == 0, "空响应");
            Check(ProviderModels.ParseModelIds("{not-json").Count == 0, "非法 JSON 返回空列表");

            string nestedBody = "{\"data\":[{\"id\":\"real-model\",\"permission\":[{\"id\":\"perm-1\"}],\"meta\":{\"id\":\"meta-1\"}}]}";
            List<string> nestedIds = ProviderModels.ParseModelIds(nestedBody);
            Check(nestedIds.Count == 1 && nestedIds[0] == "real-model",
                "解析 /models 响应：不误抓嵌套对象里的 id", String.Join("|", nestedIds.ToArray()));

            List<string> arrayIds = ProviderModels.ParseModelIds("[{\"id\":\"arr-b\"},{\"id\":\"arr-a\"}]");
            Check(arrayIds.Count == 2 && arrayIds[0] == "arr-a" && arrayIds[1] == "arr-b",
                "解析 /models 响应：兼容顶层数组格式", String.Join("|", arrayIds.ToArray()));
        }

        /// <summary>
        /// 验证子进程 UTF-8 输出按 UTF-8 读取（「测试主模型」结果弹窗乱码的回归测试）。
        /// 全程无窗口，不影响前台。
        /// </summary>
        private static void TestUtf8ProcessOutput()
        {
            var psi = new ProcessStartInfo();
            psi.FileName = "powershell.exe";
            psi.Arguments = "-NoProfile -Command \"[Console]::OutputEncoding=" +
                "[System.Text.Encoding]::UTF8; [Console]::Out.Write('中文OK-工作目录')\"";
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            CodexLauncher.ConfigureUtf8Capture(psi);
            using (var process = Process.Start(psi))
            {
                string output = process.StandardOutput.ReadToEnd();
                process.WaitForExit(20000);
                Check(output.Contains("中文OK-工作目录"),
                    "子进程 UTF-8 输出按 UTF-8 读取（验证结果无乱码）", output);
            }
        }

        private static void TestProviderCatalogMerge(string tempRoot)
        {
            string providersPath = Path.Combine(tempRoot, "providers.dat");
            string catalogPath = Path.Combine(tempRoot, "models.v1.json");
            string fetchedPath = Path.Combine(tempRoot, "fetched-models.v1.json");
            var store = new ProviderStore(providersPath, catalogPath, fetchedPath);

            store.Presets.Add(new ProviderPreset {
                ProviderId = "acme", DisplayName = "Acme", Model = "acme-old",
                BaseUrl = "https://api.example.com", KeyEnvironmentName = "", ProtectedApiKey = ""
            });
            store.Presets.Add(new ProviderPreset {
                ProviderId = "other", DisplayName = "Other", Model = "other-x",
                BaseUrl = "https://other.example.com", KeyEnvironmentName = "", ProtectedApiKey = ""
            });
            store.Save();
            string catalog = File.ReadAllText(catalogPath, Encoding.UTF8);
            Check(catalog.Contains("acme-old") && catalog.Contains("other-x"),
                "目录初始包含候选库条目");

            // 获取 acme 的真实列表后：acme 以真实列表为准，other 保留候选库条目。
            store.SaveFetched("acme", "https://api.example.com",
                new List<string> { "acme-new2", "acme-new1" });
            catalog = File.ReadAllText(catalogPath, Encoding.UTF8);
            Check(!catalog.Contains("acme-old"), "获取后：候选库中该提供商旧条目被替换");
            Check(catalog.Contains("acme-new1") && catalog.Contains("acme-new2"),
                "获取后：真实模型进入目录");
            Check(catalog.Contains("other-x"), "获取后：其他提供商候选条目保留");

            // fetched 文件读写往返。
            var reloaded = new ProviderStore(providersPath, catalogPath, fetchedPath);
            reloaded.Load();
            FetchedProviderModels fetched = reloaded.GetFetched("acme");
            Check(fetched != null && fetched.Models.Count == 2 &&
                fetched.Models[0] == "acme-new1" && fetched.Models[1] == "acme-new2" &&
                fetched.BaseUrl == "https://api.example.com",
                "fetched-models.v1.json 读写往返",
                fetched == null ? "(null)" : String.Join("|", fetched.Models.ToArray()));
            Check(String.Join(",", reloaded.GetFetchedModelIds(" ACME ", "https://api.example.com/")) ==
                "acme-new1,acme-new2", "主模型选项恢复当前端点的已获取列表");
            Check(String.Join(",", reloaded.GetFetchedModelIds("acme", "https://API.EXAMPLE.COM/")) ==
                "acme-new1,acme-new2", "主模型选项匹配 Base URL 时不区分大小写");
            Check(reloaded.GetFetchedModelIds("acme", "https://api.example.com/another").Length == 0 &&
                reloaded.GetFetchedModelIds("other", "https://api.example.com").Length == 0,
                "主模型选项不混用不同提供商或端点的缓存");

            // 含特殊字符（花括号/方括号）的模型名在 fetched-models.v1.json 中完整往返。
            store.SaveFetched("special", "https://special.example.com",
                new List<string> { "model-{v1}[beta]", "plain-model" });
            var reloadedSpecial = new ProviderStore(providersPath, catalogPath, fetchedPath);
            reloadedSpecial.Load();
            string[] specialModels = reloadedSpecial.GetFetchedModelIds("special", "https://SPECIAL.example.com");
            Check(specialModels.Length == 2 && specialModels[0] == "model-{v1}[beta]" &&
                specialModels[1] == "plain-model",
                "fetched-models.v1.json 正确往返含花括号与方括号的模型 ID",
                String.Join("|", specialModels));

            // 再次保存候选库不会冲掉已获取的列表。
            reloaded.Save();
            catalog = File.ReadAllText(catalogPath, Encoding.UTF8);
            Check(catalog.Contains("acme-new1") && !catalog.Contains("acme-old"),
                "保存候选库后：获取的模型列表不被冲掉");
        }

        private static void TestProfileStore(string tempRoot)
        {
            string codexHome = Path.Combine(tempRoot, "codex");
            Directory.CreateDirectory(codexHome);
            var store = new ProfileStore(codexHome);

            var alpha = MakeSampleSettings();
            alpha.Profile = "alpha";
            File.WriteAllText(store.GetPath("alpha"), TomlGenerator.Build(alpha), Encoding.UTF8);
            File.WriteAllText(store.GetPath("rogue"), "model = \"x\"\n", Encoding.UTF8);

            List<ProfileSummary> managed = store.ListManaged();
            Check(managed.Count == 1 && managed[0].Name == "alpha" &&
                managed[0].Model == alpha.Model,
                "Profile 扫描：仅识别受管文件", managed.Count + " 个");

            store.Duplicate("alpha", "beta");
            string betaContent = File.ReadAllText(store.GetPath("beta"), Encoding.UTF8);
            Check(store.Exists("beta") &&
                betaContent.Contains("codex --profile beta") &&
                !betaContent.Contains("codex --profile alpha"),
                "Profile 复制：重写首部 profile 名");

            TryExpectFailure(delegate { store.Duplicate("alpha", "beta"); },
                "Profile 复制：拒绝覆盖已存在目标");
            TryExpectFailure(delegate { store.Duplicate("alpha", "bad name!"); },
                "Profile 复制：拒绝非法名称");

            File.WriteAllText(store.GetPath("alpha") + ".bak", "old", Encoding.UTF8);
            store.Delete("alpha");
            Check(!File.Exists(store.GetPath("alpha")) &&
                !File.Exists(store.GetPath("alpha") + ".bak"),
                "Profile 删除：连同 .bak 一起删除");

            managed = store.ListManaged();
            Check(managed.Count == 1 && managed[0].Name == "beta",
                "删除后扫描结果正确", managed.Count + " 个");
        }

        private static void TestSettingsRoundTrip(string tempRoot)
        {
            string path = Path.Combine(tempRoot, "settings.txt");
            var settings = MakeSampleSettings();
            settings.MainApiKey = "";                       // 控制台测试不触碰 DPAPI 密文
            settings.WorkDir = "E:\\work dir";
            SettingsStore.Save(path, settings);

            AppSettings loaded = SettingsStore.Load(path);
            Check(loaded.Profile == settings.Profile &&
                loaded.ProviderId == settings.ProviderId &&
                loaded.ProviderName == settings.ProviderName &&
                loaded.Model == settings.Model &&
                loaded.BaseUrl == settings.BaseUrl &&
                loaded.MainKeyEnv == settings.MainKeyEnv &&
                loaded.Reasoning == settings.Reasoning &&
                loaded.ServiceTier == settings.ServiceTier &&
                loaded.WorkDir == settings.WorkDir &&
                loaded.NoAltScreen == settings.NoAltScreen,
                "设置读写往返");
            Check(!loaded.SessionIsolationEnabled && loaded.SessionIsolationHome == "",
                "会话隔离默认关闭且目录留空");

            settings.SessionIsolationEnabled = true;
            settings.SessionIsolationHome = "D:\\隔离 目录\\codex-home";
            SettingsStore.Save(path, settings);
            loaded = SettingsStore.Load(path);
            Check(loaded.SessionIsolationEnabled &&
                loaded.SessionIsolationHome == settings.SessionIsolationHome,
                "会话隔离设置读写往返", loaded.SessionIsolationHome);

            // 旧版历史键（visionMode/slimCli）残留被忽略，不影响载入。
            File.WriteAllText(path,
                "profile=" + Convert.ToBase64String(Encoding.UTF8.GetBytes("legacy")) + "\r\n" +
                "visionMode=" + Convert.ToBase64String(Encoding.UTF8.GetBytes("1")) + "\r\n" +
                "visionModel=" + Convert.ToBase64String(Encoding.UTF8.GetBytes("qwen")) + "\r\n" +
                "slimCli=" + Convert.ToBase64String(Encoding.UTF8.GetBytes("True")) + "\r\n",
                Encoding.UTF8);
            Check(SettingsStore.Load(path).Profile == "legacy", "旧版历史键被忽略且其他键正常载入");

            // 空工作目录不覆盖默认值。
            File.WriteAllText(path,
                "workDir=" + Convert.ToBase64String(Encoding.UTF8.GetBytes("  ")) + "\r\n",
                Encoding.UTF8);
            Check(!String.IsNullOrWhiteSpace(SettingsStore.Load(path).WorkDir),
                "空工作目录保留默认值");
        }

        private static void TestAtomicFile(string tempRoot)
        {
            string path = Path.Combine(tempRoot, "atomic.txt");
            AtomicFile.WriteAllText(path, "first");
            AtomicFile.WriteAllText(path, "second");
            Check(File.ReadAllText(path) == "second", "原子写入：内容更新");
            Check(File.ReadAllText(path + ".bak") == "first", "原子写入：旧内容保留为 .bak");
            Check(!File.Exists(path + ".tmp"), "原子写入：临时文件已清理");
        }

        // ---------- v1.4：会话隔离与会话管理 ----------

        private const string IdA = "019a0000-aaaa-7000-8000-000000000001";
        private const string IdB = "019a0000-bbbb-7000-8000-000000000002";
        private const string IdC = "019a0000-cccc-7000-8000-000000000003";
        private const string IdD = "019a0000-dddd-7000-8000-000000000004";

        /// <summary>合成一行与 codex 0.167 实际格式一致的 session_meta。</summary>
        private static string MakeMetaLine(string id, string timestamp, string cwd,
            string originator, string provider)
        {
            return "{\"timestamp\":\"2026-01-01T00:00:00.000Z\",\"ordinal\":0," +
                "\"type\":\"session_meta\",\"payload\":{\"creator_user_id\":null," +
                "\"session_id\":\"sess-" + id + "\",\"id\":\"" + id + "\"," +
                "\"timestamp\":\"" + timestamp + "\"," +
                "\"cwd\":" + TomlGenerator.JsonString(cwd) + "," +
                "\"originator\":\"" + originator + "\",\"cli_version\":\"0.167.0\"," +
                "\"source\":\"cli\",\"model_provider\":\"" + provider + "\"," +
                "\"base_instructions\":{\"text\":\"decoy \\\"id\\\":\\\"wrong\\\" " +
                "\\\"cwd\\\":\\\"C:\\\\decoy\\\" \\\"originator\\\":\\\"Codex Desktop\\\"\"}}}";
        }

        private static string WriteRollout(string home, string day, string stamp, string id,
            string firstLine)
        {
            string dir = Path.Combine(Path.Combine(home, "sessions"), day);
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "rollout-" + stamp + "-" + id + ".jsonl");
            File.WriteAllText(path,
                firstLine + "\n{\"type\":\"event_msg\",\"payload\":{\"id\":\"later-line\"}}\n",
                new UTF8Encoding(false));
            return path;
        }

        private static void TestCodexHomes()
        {
            string def = CodexHomes.DefaultIsolatedHome();
            Check(def.EndsWith("CodexCliProfileManager\\codex-home", StringComparison.Ordinal) &&
                Path.IsPathRooted(def), "隔离目录默认值位于 LOCALAPPDATA", def);
            Check(CodexHomes.ResolveIsolatedHome("  ") == def, "隔离目录留空使用默认值");
            Check(CodexHomes.ResolveIsolatedHome("\"D:\\iso\\home\\\\\"") == "D:\\iso\\home",
                "隔离目录：去引号与尾部斜杠", CodexHomes.ResolveIsolatedHome("\"D:\\iso\\home\\\\\""));
            string expanded = CodexHomes.ResolveIsolatedHome("%LOCALAPPDATA%\\x-home");
            Check(expanded.IndexOf('%') < 0 && expanded.EndsWith("\\x-home", StringComparison.Ordinal),
                "隔离目录：展开环境变量", expanded);
            TryExpectFailure(delegate { CodexHomes.ResolveIsolatedHome("relative\\dir"); },
                "隔离目录：拒绝相对路径");

            string shared = "C:\\Users\\u\\.codex";
            TryExpectFailure(delegate { CodexHomes.ValidateIsolatedHome("c:\\users\\U\\.codex\\", shared); },
                "隔离目录：拒绝与共享目录相同");
            TryExpectFailure(delegate { CodexHomes.ValidateIsolatedHome(shared + "\\iso", shared); },
                "隔离目录：拒绝位于共享目录内部");
            bool ok = true;
            try { CodexHomes.ValidateIsolatedHome("C:\\Users\\u\\.codex-iso", shared); }
            catch { ok = false; }
            Check(ok, "隔离目录：同前缀的兄弟目录允许");

            var settings = new AppSettings();
            Check(CodexHomes.EffectiveHome(settings, shared) == shared, "生效 home：开关关闭 = 共享目录");
            settings.SessionIsolationEnabled = true;
            settings.SessionIsolationHome = "D:\\iso";
            Check(CodexHomes.EffectiveHome(settings, shared) == "D:\\iso", "生效 home：开关开启 = 隔离目录");
        }

        private static void TestSessionMetaParsing()
        {
            SessionSummary summary;
            string originator;
            string line = MakeMetaLine(IdA, "2026-11-09T12:40:57.073Z", "C:\\示例\\演示项目",
                "codex-tui", "example-provider");
            bool ok = SessionStore.TryParseSessionMeta(line, out summary, out originator);
            Check(ok && summary.Id == IdA, "session_meta：id（不误取 session_id / 指令文本）",
                ok ? summary.Id : "解析失败");
            if (!ok) return;
            Check(summary.Cwd == "C:\\示例\\演示项目", "session_meta：\\\\ 转义路径还原", summary.Cwd);
            Check(summary.Provider == "example-provider" && originator == "codex-tui",
                "session_meta：提供商与 originator 取 base_instructions 之前的值",
                summary.Provider + "/" + originator);
            Check(summary.TimestampUtc == new DateTime(2026, 11, 9, 12, 40, 57, 73, DateTimeKind.Utc) &&
                summary.TimestampUtc.Kind == DateTimeKind.Utc,
                "session_meta：取 payload 内的会话时间（UTC）", summary.TimestampUtc.ToString("o"));

            // payload 内没有 timestamp 时退回外层。
            string noInner = line.Replace("\"timestamp\":\"2026-11-09T12:40:57.073Z\",", "");
            Check(SessionStore.TryParseSessionMeta(noInner, out summary, out originator) &&
                summary.TimestampUtc == new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                "session_meta：缺 payload 时间时退回外层 timestamp");

            Check(!SessionStore.TryParseSessionMeta("not json at all", out summary, out originator),
                "session_meta：非 JSON 首行被拒绝");
            Check(!SessionStore.TryParseSessionMeta("", out summary, out originator) &&
                !SessionStore.TryParseSessionMeta(null, out summary, out originator),
                "session_meta：空首行被拒绝");
            Check(!SessionStore.TryParseSessionMeta(
                "{\"type\":\"event_msg\",\"payload\":{\"id\":\"x\"}}", out summary, out originator),
                "session_meta：非 session_meta 行被拒绝");
            Check(SessionStore.ShortId(IdA) == "019a0000" && SessionStore.ShortId("abc") == "abc" &&
                SessionStore.ShortId(null) == "", "会话 ID 短显示");
        }

        private static void TestArchiveReplies()
        {
            var success = CodexLauncher.ReadSessionReplyAsync(new StringReader(
                "{\"method\":\"thread/archived\",\"params\":{}}\n" +
                "{\"id\":1,\"result\":{}}\n{\"id\":2,\"result\":{}}\n"), "2").GetAwaiter().GetResult();
            Check(success != null && success.ExitCode == 0, "归档响应：忽略通知与其他请求的响应");
            var locked = CodexLauncher.ReadSessionReplyAsync(new StringReader(
                "{\"id\":2,\"error\":{\"code\":-32603,\"message\":\"文件已打开 (os error 32)\"}}\n"),
                "2").GetAwaiter().GetResult();
            Check(locked != null && locked.ExitCode != 0 && locked.Output.Contains("会话文件正在被占用") &&
                locked.Output.Contains("文件已打开 (os error 32)"), "归档响应：提示文件占用并保留原始错误");
            var eof = CodexLauncher.ReadSessionReplyAsync(new StringReader(
                "{\"method\":\"thread/archived\",\"params\":{}}\n"), "2").GetAwaiter().GetResult();
            Check(eof == null, "归档响应：只收到通知不能判定归档成功");
        }

        private static void TestArchiveSession(string tempRoot)
        {
            string codex = Environment.GetEnvironmentVariable("CCPM_TEST_CODEX_PATH");
            if (String.IsNullOrWhiteSpace(codex)) return;
            string home = Path.Combine(tempRoot, "archive-home");
            var settings = new AppSettings { CodexPath = codex, WorkDir = home, UnixShellEnabled = false };
            string folder = Path.Combine(home, "sessions", "2026", "11", "09");
            Directory.CreateDirectory(folder);
            string rollout = Path.Combine(folder, "rollout-2026-11-09T09-00-00-" + IdA + ".jsonl");
            const string timestamp = "2026-11-09T09:00:00Z";
            string history = "{\"type\":\"session_meta\",\"timestamp\":\"" + timestamp +
                "\",\"payload\":{\"id\":\"" + IdA + "\",\"timestamp\":\"" + timestamp +
                "\",\"cwd\":" + TomlGenerator.JsonString(home) + ",\"originator\":\"codex-tui\",\"cli_version\":\"0.171.0\"," +
                "\"source\":\"cli\",\"model_provider\":\"openai\"}}\n" +
                "{\"type\":\"response_item\",\"timestamp\":\"" + timestamp +
                "\",\"payload\":{\"type\":\"message\",\"role\":\"user\",\"content\":[{\"type\":\"input_text\",\"text\":\"Archive test\"}]}}\n";
            File.WriteAllText(rollout, history, new UTF8Encoding(false));
            string catalogPath = Path.Combine(home, "unused-model-catalog.json");
            using (File.Open(rollout, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var locked = CodexLauncher.ArchiveSession(settings, catalogPath, home, IdA);
                Check(locked.ExitCode != 0 && locked.Output.Contains("会话文件正在被占用") &&
                    SessionStore.ListSessions(home, true).Count == 1, "真实归档：文件占用时保留原会话", locked.Output);
            }

            var archived = CodexLauncher.ArchiveSession(settings, catalogPath, home, IdA);
            string archivedRollout = Path.Combine(home, "archived_sessions", Path.GetFileName(rollout));
            Check(archived.ExitCode == 0 && !File.Exists(rollout) && File.Exists(archivedRollout) &&
                File.ReadAllText(archivedRollout) == history && SessionStore.ListSessions(home, true).Count == 0,
                "真实归档：解除占用后可归档，重新读取列表即隐藏", archived.Output);

            settings.SessionIsolationEnabled = true;
            settings.SessionIsolationHome = home;
            var restored = CodexLauncher.RunSessionCommand(settings, catalogPath, new[] { "unarchive", IdA });
            Check(restored.ExitCode == 0 && File.Exists(rollout) && File.ReadAllText(rollout) == history &&
                SessionStore.ListSessions(home, true).Count == 1, "真实归档：官方 unarchive 可完整恢复", restored.Output);
        }

        private static void TestSessionListing(string tempRoot)
        {
            string home = Path.Combine(tempRoot, "list-home");
            WriteRollout(home, "2026\\11\\08", "2026-11-08T09-00-00", IdA,
                MakeMetaLine(IdA, "2026-11-08T09:00:00Z", "E:\\a", "codex-tui", "example-provider"));
            WriteRollout(home, "2026\\11\\09", "2026-11-09T10-00-00", IdB,
                MakeMetaLine(IdB, "2026-11-09T10:00:00Z", "E:\\b", "codex-tui", "example-provider"));
            WriteRollout(home, "2026\\11\\10", "2026-11-10T08-00-00", IdC,
                MakeMetaLine(IdC, "2026-11-10T08:00:00Z", "E:\\c", "Codex Desktop", "openai"));
            WriteRollout(home, "2026\\11\\10", "2026-11-10T09-00-00", IdD, "garbage first line");
            File.WriteAllText(Path.Combine(home, "session_index.jsonl"),
                "{\"id\":\"" + IdA + "\",\"thread_name\":\"旧名称\",\"updated_at\":\"2026-11-08T09:00:01Z\"}\n" +
                "{\"id\":\"" + IdC + "\",\"thread_name\":\"桌面会话\",\"updated_at\":\"2026-11-10T08:00:01Z\"}\n" +
                "broken line\n" +
                "{\"id\":\"" + IdA + "\",\"thread_name\":\"回应问候\",\"updated_at\":\"2026-11-08T09:05:00Z\"}\n",
                new UTF8Encoding(false));

            List<SessionSummary> cli = SessionStore.ListSessions(home, true);
            Check(cli.Count == 2, "共享模式：仅保留 codex-tui 会话，桌面端与坏文件被排除",
                cli.Count + " 个");
            Check(cli.Count == 2 && cli[0].Id == IdB && cli[1].Id == IdA, "会话列表：时间倒序");
            Check(cli.Count == 2 && cli[1].Name == "回应问候" && cli[0].Name == "",
                "会话名称关联 session_index（同 id 以最后一条为准，无索引则为空）",
                cli.Count == 2 ? cli[1].Name + "|" + cli[0].Name : "");
            Check(cli.Count == 2 && File.Exists(cli[0].FilePath) && cli[0].Cwd == "E:\\b" &&
                cli[0].Provider == "example-provider", "会话列表：文件路径 / cwd / 提供商");

            List<SessionSummary> all = SessionStore.ListSessions(home, false);
            Check(all.Count == 3 && all[0].Id == IdC && all[0].Name == "桌面会话",
                "隔离模式：不过滤 originator（解析失败的文件仍跳过）", all.Count + " 个");

            Check(SessionStore.ListSessions(Path.Combine(tempRoot, "no-such-home"), false).Count == 0 &&
                SessionStore.ListSessions("", true).Count == 0,
                "会话列表：目录不存在或为空时返回空列表");
        }

        private static void TestSessionRenameAndImport(string tempRoot)
        {
            string shared = Path.Combine(tempRoot, "imp-shared");
            string isolated = Path.Combine(tempRoot, "imp-isolated");
            string sourceA = WriteRollout(shared, "2026\\11\\08", "2026-11-08T09-00-00", IdA,
                MakeMetaLine(IdA, "2026-11-08T09:00:00Z", "E:\\a", "codex-tui", "example-provider"));
            WriteRollout(shared, "2026\\11\\09", "2026-11-09T10-00-00", IdB,
                MakeMetaLine(IdB, "2026-11-09T10:00:00Z", "E:\\b", "codex-tui", "example-provider"));
            WriteRollout(shared, "2026\\11\\10", "2026-11-10T08-00-00", IdC,
                MakeMetaLine(IdC, "2026-11-10T08:00:00Z", "E:\\c", "Codex Desktop", "openai"));
            // 末尾故意不带换行：追加时必须先补换行，不能与上一行粘连。
            string indexPath = SessionStore.GetIndexPath(shared);
            File.WriteAllText(indexPath,
                "{\"id\":\"" + IdA + "\",\"thread_name\":\"回应问候\",\"updated_at\":\"2026-11-08T09:00:01Z\"}",
                new UTF8Encoding(false));

            SessionStore.Rename(shared, IdB, "  带\"引号\"\n的名称 ");
            Dictionary<string, string> names = SessionStore.ReadIndexNames(shared);
            Check(names.Count == 2 && names[IdB] == "带\"引号\" 的名称" && names[IdA] == "回应问候",
                "重命名：追加索引行（补换行、转义、压平换行），不破坏已有行",
                names.ContainsKey(IdB) ? names[IdB] : "(缺失)");
            SessionStore.Rename(shared, IdB, "第二次改名");
            Check(SessionStore.ReadIndexNames(shared)[IdB] == "第二次改名" &&
                File.ReadAllLines(indexPath).Length == 3, "重命名：再次改名以最后一条为准");
            TryExpectFailure(delegate { SessionStore.Rename(shared, IdB, "   "); },
                "重命名：拒绝空名称");
            string line = SessionStore.BuildIndexLine(IdA, "n",
                new DateTime(2026, 11, 9, 12, 40, 57, DateTimeKind.Utc));
            Check(line == "{\"id\":\"" + IdA + "\",\"thread_name\":\"n\"," +
                "\"updated_at\":\"2026-11-09T12:40:57.0000000Z\"}", "索引行格式与 codex 一致", line);

            long sizeBefore = new FileInfo(sourceA).Length;
            SessionImportResult result = SessionStore.ImportCliSessions(shared, isolated);
            List<SessionSummary> imported = SessionStore.ListSessions(isolated, false);
            Check(result.Imported == 2 && result.Failed == 0 && imported.Count == 2,
                "导入：只复制 codex-tui 会话", result.Imported + "/" + imported.Count);
            Check(imported.Count == 2 && imported[0].Id == IdB && imported[0].Name == "第二次改名" &&
                imported[1].Name == "回应问候", "导入：名称随索引行带入");
            Check(File.Exists(Path.Combine(isolated,
                "sessions\\2026\\11\\08\\rollout-2026-11-08T09-00-00-" + IdA + ".jsonl")),
                "导入：保持 sessions 下的相对路径");
            Check(File.Exists(sourceA) && new FileInfo(sourceA).Length == sizeBefore &&
                SessionStore.ListSessions(shared, false).Count == 3, "导入：原文件不动");

            result = SessionStore.ImportCliSessions(shared, isolated);
            Check(result.Imported == 0 && result.AlreadyPresent == 2 &&
                SessionStore.ListSessions(isolated, false).Count == 2 &&
                File.ReadAllLines(SessionStore.GetIndexPath(isolated)).Length == 2,
                "导入：重复执行幂等", result.Imported + "/" + result.AlreadyPresent);
            TryExpectFailure(delegate { SessionStore.ImportCliSessions(shared, shared + "\\"); },
                "导入：拒绝来源与目标相同");
        }

        private static void TestSessionLaunchArguments(string tempRoot)
        {
            var settings = MakeSampleSettings();
            settings.NoAltScreen = true;
            settings.LaunchArgs = "--search";

            string plain = String.Join(" ", CodexLauncher.BuildLaunchArguments(settings, null).ToArray());
            Check(plain == "--profile unit-test --no-alt-screen --search",
                "启动参数：无子命令时与旧版一致", plain);

            string resume = String.Join(" ", CodexLauncher.BuildLaunchArguments(settings,
                CodexLauncher.ResumeArguments(IdA)).ToArray());
            Check(resume == "--profile unit-test --no-alt-screen --search resume " + IdA,
                "启动参数：resume <id> 位于全局 flag 之后", resume);

            settings.NoAltScreen = false;
            settings.LaunchArgs = "";
            string fork = String.Join(" ", CodexLauncher.BuildLaunchArguments(settings,
                CodexLauncher.ForkArguments(" " + IdB + " ")).ToArray());
            Check(fork == "--profile unit-test fork " + IdB, "启动参数：fork <id>", fork);
            string last = String.Join(" ", CodexLauncher.BuildLaunchArguments(settings,
                CodexLauncher.ResumeLastArguments()).ToArray());
            Check(last == "--profile unit-test resume --last", "启动参数：resume --last", last);

            List<string> full = CodexLauncher.BuildLaunchArguments(settings,
                CodexLauncher.ResumeArguments(IdA));
            int profileCount = 0;
            foreach (string argument in full) if (argument == "--profile") profileCount++;
            Check(profileCount == 1, "启动参数：--profile 只出现一次");
            TryExpectFailure(delegate
            {
                CodexLauncher.BuildLaunchArguments(settings,
                    new List<string> { "resume", "--profile", "other" });
            }, "启动参数：子命令参数拒绝携带 --profile");

            Check(String.Join(" ", CodexLauncher.DeleteArguments(IdA).ToArray()) ==
                "delete --force " + IdA, "会话命令：delete --force 参数");
            TryExpectFailure(delegate { CodexLauncher.ResumeArguments("  "); },
                "会话命令：拒绝空会话 ID");
            TryExpectFailure(delegate { CodexLauncher.DeleteArguments("--all"); },
                "会话命令：拒绝以 - 开头的会话 ID");

            string existing = Path.Combine(tempRoot, "session cwd");
            Directory.CreateDirectory(existing);
            Check(CodexLauncher.ResolveSessionWorkDir(existing, "E:\\fallback") == existing,
                "会话工作目录：优先会话原 cwd");
            Check(CodexLauncher.ResolveSessionWorkDir(Path.Combine(tempRoot, "gone"), " E:\\fallback ")
                == "E:\\fallback" && CodexLauncher.ResolveSessionWorkDir("", "E:\\fallback") == "E:\\fallback",
                "会话工作目录：原 cwd 不存在时回退配置目录");
        }

        private static void TestLaunchPermissions(string tempRoot)
        {
            string settingsPath = Path.Combine(tempRoot, "permission-settings.txt");
            File.WriteAllText(settingsPath, "launchArgs=" + Convert.ToBase64String(
                Encoding.UTF8.GetBytes("-s workspace-write")));
            AppSettings settings = SettingsStore.Load(settingsPath);
            Check(settings.LaunchPermissions == CodexPermissions.Inherit &&
                CodexLauncher.BuildLaunchArguments(settings, null).Contains("-s"),
                "启动权限：旧设置继续沿用额外启动参数");

            var expected = new Dictionary<CodexPermissions, string>
            {
                { CodexPermissions.Inherit, "" },
                { CodexPermissions.ReadOnly, " --sandbox read-only --ask-for-approval never" },
                { CodexPermissions.Ask, " --sandbox workspace-write --ask-for-approval on-request --config approvals_reviewer=user" },
                { CodexPermissions.AutoReview, " --approve-for-me" },
                { CodexPermissions.FullAccess, " --sandbox danger-full-access --ask-for-approval never" }
            };
            settings = MakeSampleSettings();
            settings.LaunchArgs = "--search --config 'model_reasoning_effort=high'";
            string toml = TomlGenerator.Build(settings);
            foreach (CodexPermissions permissions in CodexPermissions.Options)
            {
                settings.LaunchPermissions = permissions;
                SettingsStore.Save(settingsPath, settings);
                AppSettings loaded = SettingsStore.Load(settingsPath);
                Check(loaded.LaunchPermissions == permissions, "启动权限：设置读写 " + permissions.Id);

                string prefix = "--profile unit-test" + expected[permissions] +
                    " --no-alt-screen --search --config model_reasoning_effort=high";
                Check(String.Join(" ", CodexLauncher.BuildLaunchArguments(loaded, null).ToArray()) == prefix &&
                    String.Join(" ", CodexLauncher.BuildLaunchArguments(loaded, CodexLauncher.ResumeArguments(IdA)).ToArray())
                        == prefix + " resume " + IdA &&
                    String.Join(" ", CodexLauncher.BuildLaunchArguments(loaded, CodexLauncher.ResumeLastArguments()).ToArray())
                        == prefix + " resume --last" &&
                    String.Join(" ", CodexLauncher.BuildLaunchArguments(loaded, CodexLauncher.ForkArguments(IdA)).ToArray())
                        == prefix + " fork " + IdA,
                    "启动权限：新建、继续和分支的原生参数 " + permissions.Id);
                Check(TomlGenerator.Build(loaded) == toml, "启动权限：不写入 Profile TOML " + permissions.Id);
            }

            settings.LaunchPermissions = CodexPermissions.ReadOnly;
            string[] conflicts = { "-s workspace-write", "-sdanger-full-access", "--sandbox=workspace-write",
                "-anever", "--ask-for-approval=on-request", "--approve-for-me", "--full-auto", "--yolo",
                "--dangerously-bypass-approvals-and-sandbox", "--add-dir other", "--remote ws://localhost:1234",
                "-c sandbox_mode=workspace-write", "--config=approvals_reviewer=auto_review",
                "-capproval_policy=on-request", "-c 'sandbox_workspace_write.network_access = true'",
                "-c 'default_permissions=:workspace'", "--config 'permissions.custom={}'" };
            foreach (string conflict in conflicts)
            {
                settings.LaunchArgs = conflict;
                TryExpectFailure(delegate { CodexLauncher.BuildLaunchArguments(settings, null); },
                    "启动权限：拒绝冲突参数 " + conflict);
            }

            File.WriteAllText(settingsPath, "launchPermissions=" + Convert.ToBase64String(
                Encoding.UTF8.GetBytes("unknown-preset")));
            Check(SettingsStore.Load(settingsPath).LaunchPermissions == CodexPermissions.Inherit,
                "启动权限：未知值回退到沿用配置");
        }

        private static void TestSessionIsolationEnvironment(string tempRoot)
        {
            var settings = MakeSampleSettings();
            var psi = new ProcessStartInfo();
            string inherited = Environment.GetEnvironmentVariable("CODEX_HOME");
            string applied = CodexLauncher.ApplySessionIsolation(psi, settings);
            Check(applied == null &&
                (psi.EnvironmentVariables.ContainsKey("CODEX_HOME")
                    ? psi.EnvironmentVariables["CODEX_HOME"] : null) == inherited,
                "CODEX_HOME：开关关闭时不注入、不改动继承环境");

            string isolated = Path.Combine(tempRoot, "iso env\\codex-home");
            settings.SessionIsolationEnabled = true;
            settings.SessionIsolationHome = isolated + "\\";
            psi = new ProcessStartInfo();
            applied = CodexLauncher.ApplySessionIsolation(psi, settings);
            Check(applied == isolated && psi.EnvironmentVariables["CODEX_HOME"] == isolated,
                "CODEX_HOME：开关开启时注入隔离目录", applied);
            Check(Directory.Exists(isolated), "CODEX_HOME：隔离目录自动创建");
            Check(Environment.GetEnvironmentVariable("CODEX_HOME") == inherited,
                "CODEX_HOME：只作用于子进程，不改本进程环境");

            // 三条路径共用的入口同样注入。
            psi = new ProcessStartInfo();
            CodexLauncher.ApplyChildEnvironment(psi, settings, Path.Combine(tempRoot, "models.v1.json"));
            Check(psi.EnvironmentVariables["CODEX_HOME"] == isolated,
                "CODEX_HOME：Launch / Validate / 会话命令共用入口注入");

            settings.SessionIsolationHome = CodexHomes.SharedHome();
            TryExpectFailure(delegate
            {
                CodexLauncher.ApplySessionIsolation(new ProcessStartInfo(), settings);
            }, "CODEX_HOME：拒绝把共享目录当作隔离目录");
        }

        private static void TestProfileStoreHomeSwitch(string tempRoot)
        {
            string sharedHome = Path.Combine(tempRoot, "ps-shared");
            string isolatedHome = Path.Combine(tempRoot, "ps-isolated");
            Directory.CreateDirectory(sharedHome);
            Directory.CreateDirectory(isolatedHome);
            var store = new ProfileStore(sharedHome);
            var settings = MakeSampleSettings();
            File.WriteAllText(store.GetPath("in-shared"), TomlGenerator.Build(settings), Encoding.UTF8);

            store.Home = isolatedHome;
            Check(store.GetPath("x") == Path.Combine(isolatedHome, "x.config.toml") &&
                store.ListManaged().Count == 0 && !store.Exists("in-shared"),
                "ProfileStore：切换到隔离目录后扫描/路径随之切换");
            File.WriteAllText(store.GetPath("in-iso"), TomlGenerator.Build(settings), Encoding.UTF8);
            store.Duplicate("in-iso", "in-iso-2");
            store.Delete("in-iso");
            List<ProfileSummary> managed = store.ListManaged();
            Check(managed.Count == 1 && managed[0].Name == "in-iso-2",
                "ProfileStore：复制/删除作用于隔离目录");
            store.Home = sharedHome;
            managed = store.ListManaged();
            Check(managed.Count == 1 && managed[0].Name == "in-shared",
                "ProfileStore：切回共享目录后原 Profile 不受影响");
        }

        private static void TestPortablePaths(string tempRoot)
        {
            string appDirectory = Path.Combine(tempRoot, "app");
            string localData = Path.Combine(tempRoot, "local");
            string portable = PortablePaths.ResolveDataDirectory(appDirectory, localData, true);
            string installed = PortablePaths.ResolveDataDirectory(appDirectory, localData, false);
            Check(portable == Path.Combine(Path.GetFullPath(appDirectory), "data"),
                "便携模式：数据放在程序目录的 data 子目录", portable);
            Check(installed == Path.Combine(localData, "CodexCliProfileManager"),
                "默认模式：兼容既有 LocalAppData 数据目录", installed);
        }

        private static void TestAppVersionAndFileNameSanitization()
        {
            Check(AppVersion.FourPart == "2.0.0.0" && AppVersion.Semantic == "2.0.0" &&
                AppVersion.Display == "v2.0.0",
                "AppVersion 与程序集版本一致",
                AppVersion.FourPart + " / " + AppVersion.Semantic + " / " + AppVersion.Display);

            string safe = CodexModelCatalog.GetSpeedCatalogFileName("openai/gpt-6:fast", "priority");
            Check(safe == "openai_gpt-6_fast.priority.json",
                "加速模型目录文件名自动清理非法路径字符", safe);
        }

        private static void TestSessionCommandHomeOverride(string tempRoot)
        {
            string explicitHome = Path.Combine(tempRoot, "locked-session-home");
            Directory.CreateDirectory(explicitHome);
            string psExe = Path.Combine(Environment.SystemDirectory,
                "WindowsPowerShell", "v1.0", "powershell.exe");
            var settings = new AppSettings
            {
                CodexPath = psExe,
                WorkDir = tempRoot,
                SessionIsolationEnabled = false,
                UnixShellEnabled = false
            };
            SessionCommandResult result = CodexLauncher.RunSessionCommand(
                settings, Path.Combine(tempRoot, "models.json"), explicitHome,
                new[] { "-NoProfile", "-Command",
                    "[Console]::OutputEncoding=[System.Text.Encoding]::UTF8; [Console]::Out.Write($env:CODEX_HOME)" });
            Check(result.ExitCode == 0 &&
                String.Equals(result.Output.Trim(), Path.GetFullPath(explicitHome), StringComparison.OrdinalIgnoreCase),
                "RunSessionCommand 显式传入 home 时强制锁定子进程 CODEX_HOME",
                result.Output);
        }

        private static void TestCancellationSupport(string tempRoot)
        {
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                bool fetchCanceled = false;
                try
                {
                    ProviderModels.FetchModelIds("https://api.example.com", "sk-test", 5000, cts.Token, null);
                }
                catch (OperationCanceledException)
                {
                    fetchCanceled = true;
                }
                Check(fetchCanceled, "FetchModelIds：已取消的令牌立即抛出 OperationCanceledException");
            }

            // 验证运行中子进程收到取消信号后立即中止，不等脚本睡满 20 秒。
            string psExe = Path.Combine(Environment.SystemDirectory,
                "WindowsPowerShell", "v1.0", "powershell.exe");
            var settings = new AppSettings
            {
                CodexPath = psExe,
                WorkDir = tempRoot,
                SessionIsolationEnabled = false,
                UnixShellEnabled = false
            };
            using (var cts = new CancellationTokenSource(350))
            {
                Stopwatch sw = Stopwatch.StartNew();
                bool cmdCanceled = false;
                try
                {
                    CodexLauncher.RunSessionCommand(settings, Path.Combine(tempRoot, "models.json"),
                        null, new[] { "-NoProfile", "-Command", "Start-Sleep -Seconds 20" }, cts.Token);
                }
                catch (OperationCanceledException)
                {
                    cmdCanceled = true;
                }
                sw.Stop();
                Check(cmdCanceled && sw.ElapsedMilliseconds < 5000,
                    "RunSessionCommand：取消令牌可秒级终止阻塞子进程",
                    sw.ElapsedMilliseconds + "ms");
            }
        }

        private static void TestReasoningLogicAndMainModelJson(string tempRoot)
        {
            try
            {
                // 1. 推理强度与速度的就近自动匹配逻辑。
                string[] gpt51Levels = CodexModelCatalog.GetAvailableReasoningLevels("gpt-5.1");
                Check(CodexModelCatalog.ResolveClosestReasoning("xhigh", gpt51Levels) == "high",
                    "推理就近匹配：xhigh 切到 gpt-5.1 自动降档为 high");
                string[] solLevels = CodexModelCatalog.GetAvailableReasoningLevels("gpt-6.2-sol");
                Check(CodexModelCatalog.ResolveClosestReasoning("none", solLevels) == "low",
                    "推理就近匹配：none 切到不支持 none 的 gpt-6.2-sol 自动升档为 low");
                string[] proLevels = CodexModelCatalog.GetAvailableReasoningLevels("gpt-5-pro");
                Check(CodexModelCatalog.ResolveClosestReasoning("medium", proLevels) == "high",
                    "推理就近匹配：medium 切到仅支持 high 的 gpt-5-pro 自动匹配为 high");
                Check(CodexModelCatalog.ResolveClosestReasoning("", solLevels) == "",
                    "推理就近匹配：空值保持使用模型默认");

                Check(CodexModelCatalog.ResolveClosestSpeed("ultrafast",
                    CodexModelCatalog.GetAvailableSpeedTiers("gpt-6-luna")) == "priority",
                    "速度就近匹配：不支持 ultrafast 时优先降档为 priority");
                Check(CodexModelCatalog.ResolveClosestSpeed("ultrafast",
                    CodexModelCatalog.GetAvailableSpeedTiers("gpt-5.4")) == "auto",
                    "速度就近匹配：无加速档位时回退为 auto");

                // 2. 未收录第三方模型允许选择标准推理档位，同时仍拒绝未声明的非法档位。
                var thirdParty = new AppSettings { Model = "deepseek-v4-flash", Reasoning = "high" };
                string thirdPartyToml = TomlGenerator.Build(thirdParty);
                Check(thirdPartyToml.Contains("model_reasoning_effort = \"high\""),
                    "未收录/第三方模型允许选择标准推理档位并写入 TOML");
                thirdParty.Reasoning = "ultra";
                TryExpectFailure(delegate { TomlGenerator.Build(thirdParty); },
                    "未收录模型仍拒绝未在自定义列表中声明的非法档位");

                // 3. MainModelJson 导出默认隐藏明文 api_key，勾选才包含。
                var baseSettings = new AppSettings
                {
                    Profile = "dev-json",
                    ProviderModeIndex = 0,
                    ProviderId = "acme_api",
                    ProviderName = "Acme",
                    Model = "gpt-6.2-sol",
                    BaseUrl = "https://api.example.com",
                    MainKeyEnv = "MY_KEY",
                    MainApiKey = "sk-secret-value",
                    Reasoning = "xhigh",
                    ServiceTier = "ultrafast",
                    SupportsWebSockets = true,
                    LaunchPermissions = CodexPermissions.AutoReview
                };
                string redactedJson = MainModelJson.Export(baseSettings, new CustomDropdownOptions(), false);
                Check(!redactedJson.Contains("sk-secret-value") && !redactedJson.Contains("\"api_key\""),
                    "MainModelJson 导出默认不包含明文 api_key");
                string withKeyJson = MainModelJson.Export(baseSettings, new CustomDropdownOptions(), true);
                Check(withKeyJson.Contains("\"api_key\": \"sk-secret-value\""),
                    "MainModelJson 开启包含密钥时正确导出 api_key");

                // 4. 增量 JSON 映射：只更新出现的字段，省略 api_key 时保留原密钥。
                string partialJson = "{\"model\":\"gpt-6-luna\",\"reasoning\":\"high\",\"launch_permissions\":\"read-only\"}";
                MainModelJsonApplyResult partial = MainModelJson.Apply(
                    partialJson, baseSettings, new CustomDropdownOptions());
                Check(partial.UpdatedFieldCount == 3 &&
                    partial.Settings.Model == "gpt-6-luna" &&
                    partial.Settings.Reasoning == "high" &&
                    partial.Settings.LaunchPermissions == CodexPermissions.ReadOnly &&
                    partial.Settings.MainApiKey == "sk-secret-value" &&
                    partial.Settings.BaseUrl == "https://api.example.com",
                    "MainModelJson 增量应用仅覆盖指定字段并保留原 API Key");

                // 5. 通过 JSON 定义下拉选项与自定义模型能力（含特殊字符模型名 / 与 :），并持久化往返。
                string customJson = "{" +
                    "\"model\":\"openai/gpt-6.3:preview\"," +
                    "\"reasoning\":\"deep_think\"," +
                    "\"service_tier\":\"priority\"," +
                    "\"options\":{" +
                    "  \"models\":[\"openai/gpt-6.3:preview\",\"custom-fast-1\"]," +
                    "  \"reasoning_levels\":[\"low\",\"high\",\"deep_think\"]," +
                    "  \"speed_tiers\":[\"auto\",\"priority\"]," +
                    "  \"model_capabilities\":{" +
                    "    \"openai/gpt-6.3:preview\":{\"default_reasoning\":\"high\",\"reasoning\":[\"low\",\"high\",\"deep_think\"],\"speed_tiers\":[\"priority\"]}" +
                    "  }" +
                    "}}";
                MainModelJsonApplyResult appliedCustom = MainModelJson.Apply(
                    customJson, baseSettings, new CustomDropdownOptions());
                string optionsPath = Path.Combine(tempRoot, MainModelJson.CustomOptionsFileName);
                MainModelJson.SaveCustomOptions(optionsPath, appliedCustom.Options);
                string loadError;
                CustomDropdownOptions reloadedOptions = MainModelJson.LoadCustomOptions(optionsPath, out loadError);
                Check(loadError == null, "custom-options.v1.json 读写无错", loadError);

                CodexModelCatalog.SetCustomOptions(reloadedOptions);
                CodexModelCatalog customModel = CodexModelCatalog.Find("openai/gpt-6.3:preview");
                Check(customModel != null && customModel.DefaultReasoning == "high" &&
                    String.Join(",", customModel.ReasoningLevels) == "low,high,deep_think" &&
                    String.Join(",", customModel.SpeedTiers) == "priority",
                    "JSON 自定义 model_capabilities（含 / 与 :）生效并往返一致");

                string[] mergedModels = CodexModelCatalog.MergeCustomModels(new[] { "fetched-a" });
                Check(Array.IndexOf(mergedModels, "openai/gpt-6.3:preview") >= 0 &&
                    Array.IndexOf(mergedModels, "custom-fast-1") >= 0 &&
                    Array.IndexOf(mergedModels, "fetched-a") >= 0,
                    "自定义模型列表与服务端拉取列表合并去重");

                string customModelToml = TomlGenerator.Build(appliedCustom.Settings, Path.Combine(tempRoot, "cat.json"));
                Check(customModelToml.Contains("model_reasoning_effort = \"deep_think\"") &&
                    customModelToml.Contains("service_tier = \"priority\""),
                    "自定义模型及其私有推理档位通过校验并写入 TOML");

                // 6. 格式化与错误拦截。
                string formatted = MainModelJson.FormatJson("{\"model\":\"a\",\"options\":{\"models\":[\"x\",\"y\"]}}");
                Check(formatted.Contains("\n") && formatted.Contains("\"model\": \"a\""),
                    "MainModelJson.FormatJson 正确美化 JSON");
                TryExpectFailure(delegate
                {
                    MainModelJson.Apply("{\"unknown_key\":\"x\"}", baseSettings, new CustomDropdownOptions());
                }, "MainModelJson 拒绝未识别的顶层字段");
                TryExpectFailure(delegate
                {
                    MainModelJson.Apply("{\"launch_permissions\":\"god-mode\"}", baseSettings, new CustomDropdownOptions());
                }, "MainModelJson 拒绝非法 launch_permissions");
            }
            finally
            {
                CodexModelCatalog.SetCustomOptions(new CustomDropdownOptions());
            }
        }

        private static void TestAppUpdater(string tempRoot)
        {
            Version v140 = null, v150 = null, v141 = null, bad = null;
            Check(AppUpdater.TryParseReleaseVersion("v1.4.0", out v140) &&
                AppUpdater.TryParseReleaseVersion("v1.5.0", out v150) &&
                AppUpdater.TryParseReleaseVersion("1.4.1", out v141) &&
                !AppUpdater.TryParseReleaseVersion("not-a-version", out bad),
                "AppUpdater：语义化版本标签解析");
            Check(AppUpdater.IsNewerVersion(v150, v140) &&
                AppUpdater.IsNewerVersion(v141, v140) &&
                !AppUpdater.IsNewerVersion(v140, v140) &&
                !AppUpdater.IsNewerVersion(v140, v150),
                "AppUpdater：版本高低比较准确");

            string releaseJson = "{" +
                "\"tag_name\":\"v1.5.0\"," +
                "\"html_url\":\"https://github.com/keylight-leo86/Codex-Cli-Profiles/releases/tag/v1.5.0\"," +
                "\"body\":\"- 新增功能 A\\n- 修复问题 B\"," +
                "\"assets\":[" +
                "  {\"name\":\"source.zip\",\"browser_download_url\":\"https://example.com/source.zip\"}," +
                "  {\"name\":\"Codex-Cli-Profiles-v1.5.0-windows.zip\",\"browser_download_url\":\"https://example.com/win.zip\"}," +
                "  {\"name\":\"Codex-Cli-Profiles-v1.5.0-windows.zip.sha256\",\"browser_download_url\":\"https://example.com/win.zip.sha256\"}" +
                "]}";
            ReleaseInfo parsed = AppUpdater.ParseLatestReleaseJson(releaseJson);
            Check(parsed != null && parsed.DisplayTag == "v1.5.0" &&
                parsed.AssetName == "Codex-Cli-Profiles-v1.5.0-windows.zip" &&
                parsed.AssetDownloadUrl == "https://example.com/win.zip" &&
                parsed.ChecksumDownloadUrl == "https://example.com/win.zip.sha256" &&
                parsed.ReleaseNotes.Contains("新增功能 A"),
                "AppUpdater：解析 GitHub Release JSON 并优先匹配 windows.zip 与 sha256");

            string updateDir = Path.Combine(tempRoot, "updater");
            Directory.CreateDirectory(updateDir);
            string sampleFile = Path.Combine(updateDir, "sample.bin");
            byte[] payload = new byte[2048];
            payload[0] = 0x4D; // 'M'
            payload[1] = 0x5A; // 'Z'
            for (int i = 2; i < payload.Length; i++) payload[i] = (byte)(i % 251);
            File.WriteAllBytes(sampleFile, payload);
            string computedHash = AppUpdater.ComputeFileSha256(sampleFile);
            Check(computedHash.Length == 64 &&
                AppUpdater.ParseSha256Text(computedHash.ToUpperInvariant() + "  Codex-Cli-Profiles-v1.5.0-windows.zip") == computedHash,
                "AppUpdater：SHA256 计算与校验文件解析一致");

            // Zip 解压与 PE 头验证。
            string zipSource = Path.Combine(updateDir, "zip-src");
            Directory.CreateDirectory(zipSource);
            File.WriteAllBytes(Path.Combine(zipSource, AppUpdater.ExecutableFileName), payload);
            string zipFile = Path.Combine(updateDir, "pkg.zip");
            ZipFile.CreateFromDirectory(zipSource, zipFile);
            string extractedExe = AppUpdater.ExtractExecutableFromZip(zipFile, Path.Combine(updateDir, "zip-out"));
            Check(File.Exists(extractedExe) && new FileInfo(extractedExe).Length == payload.Length,
                "AppUpdater：从更新压缩包提取并校验有效 PE 可执行文件");

            string badZipSource = Path.Combine(updateDir, "bad-zip-src");
            Directory.CreateDirectory(badZipSource);
            File.WriteAllText(Path.Combine(badZipSource, AppUpdater.ExecutableFileName), new string('x', 2048));
            string badZip = Path.Combine(updateDir, "bad.zip");
            ZipFile.CreateFromDirectory(badZipSource, badZip);
            TryExpectFailure(delegate
            {
                AppUpdater.ExtractExecutableFromZip(badZip, Path.Combine(updateDir, "bad-zip-out"));
            }, "AppUpdater：拒绝非 MZ 头的损坏/伪造可执行文件");

            // 原地安全替换（.old 备份）与启动清理。
            string currentExe = Path.Combine(updateDir, "CodexCliProfileManager.exe");
            File.WriteAllText(currentExe, "OLD-BINARY", Encoding.ASCII);
            AppUpdater.ReplaceExecutableInPlace(currentExe, extractedExe);
            Check(new FileInfo(currentExe).Length == payload.Length &&
                File.Exists(currentExe + ".old") &&
                File.ReadAllText(currentExe + ".old", Encoding.ASCII) == "OLD-BINARY",
                "AppUpdater：原地安全替换生成 .old 备份并写入新版文件");
            AppUpdater.CleanupOldBinary(currentExe);
            Check(!File.Exists(currentExe + ".old"), "AppUpdater：启动清理静默删除残留 .old 文件");

            // 源码目录识别、可写检测与超时错误分类。
            string fakeRepo = Path.Combine(updateDir, "repo");
            Directory.CreateDirectory(Path.Combine(fakeRepo, "src"));
            File.WriteAllText(Path.Combine(fakeRepo, "build.ps1"), "# build");
            Check(AppUpdater.IsSourceRepositoryDirectory(fakeRepo) &&
                !AppUpdater.IsSourceRepositoryDirectory(updateDir) &&
                AppUpdater.CanWriteToDirectory(updateDir),
                "AppUpdater：正确区分源码目录与普通可写目录");

            UpdateNetworkException timeoutEx = AppUpdater.TranslateWebException(
                new WebException("timed out", WebExceptionStatus.Timeout));
            Check(timeoutEx.Kind == UpdateErrorKind.Timeout,
                "AppUpdater：超时异常映射为 Timeout 类型");
        }

        private static void TestChatCompletionsBridgeAndMode(string tempRoot)
        {
            // 1. 设置、TOML、JSON、候选库的 Chat Completions 模式往返与向后兼容。
            var chatSettings = new AppSettings
            {
                Profile = "deepseek-chat-test",
                ProviderModeIndex = AppSettings.ModeCustomChatCompletions,
                ProviderId = "ds_chat",
                ProviderName = "DeepSeek Chat",
                Model = "deepseek-chat",
                BaseUrl = "https://api.deepseek.com",
                MainKeyEnv = "DEEPSEEK_API_KEY",
                SupportsWebSockets = true
            };
            string settingsPath = Path.Combine(tempRoot, "chat-settings.txt");
            SettingsStore.Save(settingsPath, chatSettings);
            AppSettings loadedSettings = SettingsStore.Load(settingsPath);
            Check(loadedSettings.ProviderModeIndex == AppSettings.ModeCustomChatCompletions &&
                loadedSettings.CustomProviderMode && loadedSettings.ChatCompletionsMode,
                "Chat 模式：SettingsStore 正确读写 ProviderModeIndex=2");

            string toml = TomlGenerator.Build(chatSettings);
            Check(toml.Contains(TomlGenerator.ChatCompatMarker) &&
                toml.Contains("wire_api = \"responses\"") &&
                !toml.Contains("supports_websockets = true"),
                "Chat 模式：TOML 写入兼容标记与 responses 协议并禁用 WebSocket");

            ManagedProfile parsedProfile;
            string parseErr;
            Check(ManagedTomlParser.TryParse(toml, out parsedProfile, out parseErr) &&
                parsedProfile.ChatCompletionsMode &&
                parsedProfile.BaseUrl == "https://api.deepseek.com",
                "Chat 模式：ManagedTomlParser 还原 Chat 模式与真实上游 Base URL", parseErr);

            string exportedJson = MainModelJson.Export(chatSettings, new CustomDropdownOptions(), false);
            Check(exportedJson.Contains("\"provider_mode\": \"chat\""),
                "Chat 模式：MainModelJson 导出 provider_mode 为 chat");
            MainModelJsonApplyResult applied = MainModelJson.Apply(
                "{\"provider_mode\":\"chat_completions\",\"model\":\"qwen-coder\"}",
                new AppSettings(), new CustomDropdownOptions());
            Check(applied.Settings.ChatCompletionsMode && applied.Settings.Model == "qwen-coder",
                "Chat 模式：MainModelJson 支持 chat / chat_completions 增量映射");

            // 候选 API 库：旧 6 字段兼容 + 新 7 字段保存 Chat 模式。
            string legacyProvidersPath = Path.Combine(tempRoot, "legacy-providers.dat");
            File.WriteAllText(legacyProvidersPath,
                "# Codex CLI Profile Manager provider library v1\r\n" +
                Convert.ToBase64String(Encoding.UTF8.GetBytes("old_p")) + "|" +
                Convert.ToBase64String(Encoding.UTF8.GetBytes("Old")) + "|" +
                Convert.ToBase64String(Encoding.UTF8.GetBytes("m1")) + "|" +
                Convert.ToBase64String(Encoding.UTF8.GetBytes("https://old.example.com")) + "|" +
                Convert.ToBase64String(Encoding.UTF8.GetBytes("OLD_KEY")) + "|" +
                Convert.ToBase64String(Encoding.UTF8.GetBytes("")) + "\r\n",
                Encoding.UTF8);
            var pstore = new ProviderStore(legacyProvidersPath,
                Path.Combine(tempRoot, "p-models.json"), Path.Combine(tempRoot, "p-fetched.json"));
            pstore.Load();
            Check(pstore.Presets.Count == 1 &&
                pstore.Presets[0].ProviderModeIndex == AppSettings.ModeCustomResponses,
                "候选 API 库：旧版 6 字段格式向下兼容为 Responses 模式");
            pstore.Presets.Add(new ProviderPreset
            {
                ProviderId = "ds_chat",
                DisplayName = "DeepSeek",
                Model = "deepseek-chat",
                BaseUrl = "https://api.deepseek.com",
                KeyEnvironmentName = "DEEPSEEK_API_KEY",
                ProtectedApiKey = "",
                ProviderModeIndex = AppSettings.ModeCustomChatCompletions
            });
            pstore.Save();
            var pstoreReloaded = new ProviderStore(legacyProvidersPath,
                Path.Combine(tempRoot, "p-models.json"), Path.Combine(tempRoot, "p-fetched.json"));
            pstoreReloaded.Load();
            ProviderPreset chatPreset = pstoreReloaded.Find("ds_chat", "deepseek-chat");
            Check(chatPreset != null && chatPreset.ProviderModeIndex == AppSettings.ModeCustomChatCompletions &&
                chatPreset.ToString().Contains("[Chat]"),
                "候选 API 库：7 字段完整往返 Chat 模式并展示 [Chat] 标识");

            // 2. 端点候选推导。
            string[] bareCandidates = ChatCompletionsBridge.BuildChatEndpointCandidates("https://api.deepseek.com");
            Check(bareCandidates.Length == 2 &&
                bareCandidates[0] == "https://api.deepseek.com/chat/completions" &&
                bareCandidates[1] == "https://api.deepseek.com/v1/chat/completions",
                "Chat 桥接：无路径根域名生成 /chat/completions 与 /v1/chat/completions 候选");
            string[] v4Candidates = ChatCompletionsBridge.BuildChatEndpointCandidates("https://open.bigmodel.cn/api/paas/v4");
            Check(v4Candidates.Length == 1 &&
                v4Candidates[0] == "https://open.bigmodel.cn/api/paas/v4/chat/completions",
                "Chat 桥接：带版本路径地址不误拼接 /v1");
            string[] fullCandidates = ChatCompletionsBridge.BuildChatEndpointCandidates("https://x.test/v1/chat/completions");
            Check(fullCandidates.Length == 1 && fullCandidates[0] == "https://x.test/v1/chat/completions",
                "Chat 桥接：完整 /chat/completions 地址原样保留");

            // 3. Responses -> Chat Completions 请求翻译（developer 映射、工具调用历史、过滤 web_search/namespace）。
            string responsesReq = "{" +
                "\"model\":\"deepseek-chat\",\"stream\":true," +
                "\"instructions\":\"Top sys\"," +
                "\"input\":[" +
                "  {\"type\":\"message\",\"role\":\"developer\",\"content\":[{\"type\":\"input_text\",\"text\":\"Dev rule\"}]}," +
                "  {\"type\":\"message\",\"role\":\"user\",\"content\":[{\"type\":\"input_text\",\"text\":\"List files\"}]}," +
                "  {\"type\":\"function_call\",\"call_id\":\"call_1\",\"name\":\"exec_command\",\"arguments\":\"{\\\"cmd\\\":\\\"ls\\\"}\"}," +
                "  {\"type\":\"function_call_output\",\"call_id\":\"call_1\",\"output\":\"README.md\"}" +
                "]," +
                "\"tools\":[" +
                "  {\"type\":\"function\",\"name\":\"exec_command\",\"description\":\"Run shell\",\"parameters\":{\"type\":\"object\",\"properties\":{\"cmd\":{\"type\":\"string\"}},\"required\":[\"cmd\"]}}," +
                "  {\"type\":\"namespace\",\"name\":\"multi_agent_v1\"}," +
                "  {\"type\":\"web_search\",\"external_web_access\":false}" +
                "]," +
                "\"tool_choice\":\"auto\",\"parallel_tool_calls\":true," +
                "\"reasoning\":{\"effort\":\"high\",\"summary\":\"auto\"}" +
                "}";
            ChatCompletionsBridge.ChatTranslationResult translated =
                ChatCompletionsBridge.TranslateResponsesRequestToChat(responsesReq);
            Check(translated.ChatRequestJson.Contains("\"role\":\"system\",\"content\":\"Top sys\"") &&
                translated.ChatRequestJson.Contains("\"role\":\"system\",\"content\":\"Dev rule\"") &&
                translated.ChatRequestJson.Contains("\"tool_calls\":[{\"id\":\"call_1\",\"type\":\"function\",\"function\":{\"name\":\"exec_command\"") &&
                translated.ChatRequestJson.Contains("\"role\":\"tool\",\"tool_call_id\":\"call_1\",\"content\":\"README.md\"") &&
                translated.ChatRequestJson.Contains("\"name\":\"exec_command\"") &&
                !translated.ChatRequestJson.Contains("web_search") &&
                !translated.ChatRequestJson.Contains("multi_agent_v1") &&
                translated.ChatRequestJson.Contains("\"reasoning_effort\":\"high\""),
                "Chat 桥接：Responses 请求精准翻译为 Chat Completions（消息/工具历史/过滤内置工具/推理强度）",
                translated.ChatRequestJson);

            // 4. Chat SSE -> Responses SSE 翻译（推理 + 文本 + 流式工具调用 + usage）。
            string mockChatSse =
                "data: {\"id\":\"cmpl_1\",\"model\":\"deepseek-r1\",\"choices\":[{\"index\":0,\"delta\":{\"reasoning_content\":\"think1\"}}]}\n\n" +
                "data: {\"id\":\"cmpl_1\",\"model\":\"deepseek-r1\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"Hello \"}}]}\n\n" +
                "data: {\"id\":\"cmpl_1\",\"model\":\"deepseek-r1\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"world\"}}]}\n\n" +
                "data: {\"id\":\"cmpl_1\",\"model\":\"deepseek-r1\",\"choices\":[{\"index\":0,\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"call_9\",\"type\":\"function\",\"function\":{\"name\":\"exec_command\",\"arguments\":\"{\\\"cmd\\\":\"}}]}}]}\n\n" +
                "data: {\"id\":\"cmpl_1\",\"model\":\"deepseek-r1\",\"choices\":[{\"index\":0,\"delta\":{\"tool_calls\":[{\"index\":0,\"function\":{\"name\":\"exec_command\",\"arguments\":\"\\\"ls\\\"}\"}}]}}]}\n\n" +
                "data: {\"id\":\"cmpl_1\",\"model\":\"deepseek-r1\",\"choices\":[],\"usage\":{\"prompt_tokens\":12,\"completion_tokens\":8,\"total_tokens\":20}}\n\n" +
                "data: [DONE]\n\n";
            using (var inputStream = new MemoryStream(Encoding.UTF8.GetBytes(mockChatSse)))
            using (var outStream = new MemoryStream())
            {
                ChatCompletionsBridge.TranslateChatSseStreamToResponses(inputStream, outStream, "deepseek-r1");
                string sseOut = Encoding.UTF8.GetString(outStream.ToArray());
                Check(sseOut.Contains("event: response.created") &&
                    sseOut.Contains("event: response.reasoning_summary_text.delta") &&
                    sseOut.Contains("\"delta\":\"think1\"") &&
                    sseOut.Contains("event: response.output_text.delta") &&
                    sseOut.Contains("\"text\":\"Hello world\"") &&
                    sseOut.Contains("\"type\":\"function_call\"") &&
                    sseOut.Contains("\"name\":\"exec_command\"") &&
                    !sseOut.Contains("exec_commandexec_command") &&
                    sseOut.Contains("\"arguments\":\"{\\\"cmd\\\":\\\"ls\\\"}\"") &&
                    sseOut.Contains("event: response.completed") &&
                    sseOut.Contains("\"total_tokens\":20"),
                    "Chat 桥接：流式 SSE 准确翻译推理、文本、分片工具调用与用量统计");
            }

            // 5. 本地回环 HTTP 桥接实测（Mock Chat Completions 服务端 -> ChatCompletionsBridge -> Responses 客户端）。
            var mockUpstream = new TcpListener(IPAddress.Loopback, 0);
            mockUpstream.Start();
            int upstreamPort = ((IPEndPoint)mockUpstream.LocalEndpoint).Port;
            string capturedUpstreamPath = "";
            string capturedUpstreamAuth = "";
            string capturedUpstreamBody = "";
            var upstreamThread = new Thread((ThreadStart)delegate
            {
                try
                {
                    using (TcpClient c = mockUpstream.AcceptTcpClient())
                    using (NetworkStream s = c.GetStream())
                    {
                        var ms = new MemoryStream();
                        byte[] buf = new byte[4096];
                        int headerEnd = -1;
                        while (headerEnd < 0)
                        {
                            int n = s.Read(buf, 0, buf.Length);
                            if (n <= 0) break;
                            ms.Write(buf, 0, n);
                            string hdr = Encoding.ASCII.GetString(ms.ToArray());
                            headerEnd = hdr.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                        }
                        byte[] all = ms.ToArray();
                        string headerStr = Encoding.ASCII.GetString(all, 0, headerEnd);
                        string[] lines = headerStr.Split(new[] { "\r\n" }, StringSplitOptions.None);
                        if (lines.Length > 0) capturedUpstreamPath = lines[0];
                        int cl = 0;
                        foreach (string l in lines)
                        {
                            if (l.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase))
                                capturedUpstreamAuth = l.Substring("Authorization:".Length).Trim();
                            if (l.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                                Int32.TryParse(l.Substring("Content-Length:".Length).Trim(), out cl);
                        }
                        int bodyStart = headerEnd + 4;
                        while ((ms.Length - bodyStart) < cl)
                        {
                            int n = s.Read(buf, 0, buf.Length);
                            if (n <= 0) break;
                            ms.Write(buf, 0, n);
                        }
                        all = ms.ToArray();
                        capturedUpstreamBody = Encoding.UTF8.GetString(all, bodyStart,
                            Math.Min(cl, all.Length - bodyStart));

                        string bodySse =
                            "data: {\"id\":\"c1\",\"model\":\"mock-chat\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"BRIDGE_OK\"}}]}\n\n" +
                            "data: [DONE]\n\n";
                        byte[] bodyBytes = Encoding.UTF8.GetBytes(bodySse);
                        byte[] respHdr = Encoding.ASCII.GetBytes(
                            "HTTP/1.1 200 OK\r\nContent-Type: text/event-stream; charset=utf-8\r\nContent-Length: " +
                            bodyBytes.Length + "\r\nConnection: close\r\n\r\n");
                        s.Write(respHdr, 0, respHdr.Length);
                        s.Write(bodyBytes, 0, bodyBytes.Length);
                        s.Flush();
                    }
                }
                catch { }
            });
            upstreamThread.IsBackground = true;
            upstreamThread.Start();

            try
            {
                using (var bridge = new ChatCompletionsBridge("http://127.0.0.1:" + upstreamPort + "/v1", "sk-bridge-test"))
                {
                    var req = (HttpWebRequest)WebRequest.Create(bridge.LocalBaseUrl + "/responses");
                    req.Method = "POST";
                    req.ContentType = "application/json";
                    req.Timeout = 10000;
                    byte[] payload = Encoding.UTF8.GetBytes(
                        "{\"model\":\"mock-chat\",\"stream\":true,\"input\":[{\"type\":\"message\",\"role\":\"user\",\"content\":[{\"type\":\"input_text\",\"text\":\"hi\"}]}]}");
                    using (Stream rs = req.GetRequestStream()) rs.Write(payload, 0, payload.Length);
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    using (var reader = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    {
                        string bridgeOutput = reader.ReadToEnd();
                        upstreamThread.Join(3000);
                        Check(capturedUpstreamPath.StartsWith("POST /v1/chat/completions", StringComparison.Ordinal) &&
                            capturedUpstreamAuth == "Bearer sk-bridge-test" &&
                            capturedUpstreamBody.Contains("\"messages\"") &&
                            bridgeOutput.Contains("\"delta\":\"BRIDGE_OK\"") &&
                            bridgeOutput.Contains("event: response.completed"),
                            "Chat 桥接：完整本地 HTTP 回环转发与 SSE 响应通过");
                    }
                }
            }
            finally
            {
                try { mockUpstream.Stop(); }
                catch { }
            }

            // 6. 伴随启动脚本包含 --bridge 与 -c base_url 覆盖。
            string script = CodexLauncher.BuildChatBridgeLaunchScript(
                "C:\\codex\\codex.exe", "my-chat", "C:\\work", "ds_chat",
                new List<string> { "--profile", "my-chat", "--no-alt-screen" });
            Check(script.Contains("--bridge --parent-pid") &&
                script.Contains("model_providers.ds_chat.base_url=") &&
                script.Contains("model_providers.ds_chat.env_key=") &&
                script.Contains("Stop-Process -Id $bridgeProc.Id"),
                "Chat 桥接：独立托管启动脚本包含父进程监控、会话令牌覆写与退出自动回收");
        }

        private static void TestV200Enhancements(string tempRoot)
        {
            // 1. 输入清洗：API Key 自动剥离首尾空白、换行、引号与误粘的 Bearer 前缀。
            Check(AppSettings.CleanApiKey("  Bearer  \"sk-live-12345\" \r\n") == "sk-live-12345" &&
                AppSettings.CleanApiKey("bearer bearer sk-nested\n") == "sk-nested" &&
                AppSettings.CleanBaseUrl("  \"https://openrouter.ai/api\"\r\n ") == "https://openrouter.ai/api",
                "v2.0：API Key 与 Base URL 自动清洗空白、引号与 Bearer 前缀");

            // 2. AtomicFile keepBackup=false 不留 .bak 残留，且清理历史 .bak。
            string secretStateFile = Path.Combine(tempRoot, "no-bak-state.dat");
            File.WriteAllText(secretStateFile, "v1", Encoding.UTF8);
            File.WriteAllText(secretStateFile + ".bak", "stale-secret", Encoding.UTF8);
            AtomicFile.WriteAllText(secretStateFile, "v2", false);
            Check(File.ReadAllText(secretStateFile, Encoding.UTF8) == "v2" &&
                !File.Exists(secretStateFile + ".bak"),
                "v2.0：内部状态文件 keepBackup=false 原子更新后不留 .bak 密文残留");

            // 3. SettingsStore 完整持久化主题模式、终端宿主、窗口尺寸、折叠状态与跳过版本号。
            string v2SettingsPath = Path.Combine(tempRoot, "v2-settings.txt");
            var v2Settings = new AppSettings
            {
                ThemeMode = AppThemeMode.Dark,
                TerminalHost = AppSettings.TerminalWindowsTerminal,
                WindowWidth = 1180,
                WindowHeight = 820,
                DevPanelExpanded = true,
                SkippedUpdateVersion = "v2.0.1",
                MainApiKey = "Bearer sk-clean-me\r\n"
            };
            SettingsStore.Save(v2SettingsPath, v2Settings);
            AppSettings v2Loaded = SettingsStore.Load(v2SettingsPath);
            Check(v2Loaded.ThemeMode == AppThemeMode.Dark &&
                v2Loaded.TerminalHost == AppSettings.TerminalWindowsTerminal &&
                v2Loaded.WindowWidth == 1180 &&
                v2Loaded.WindowHeight == 820 &&
                v2Loaded.DevPanelExpanded &&
                v2Loaded.SkippedUpdateVersion == "v2.0.1" &&
                v2Loaded.MainApiKey == "sk-clean-me" &&
                !File.Exists(v2SettingsPath + ".bak"),
                "v2.0：SettingsStore 往返主题、终端宿主、窗口尺寸、面板状态与跳过版本");

            // 4. 进程内极速 PATH 查找与 codex.cmd 兼容。
            string fakeBinDir = Path.Combine(tempRoot, "fake-npm-bin");
            Directory.CreateDirectory(fakeBinDir);
            string fakeCodexCmd = Path.Combine(fakeBinDir, "codex.cmd");
            File.WriteAllText(fakeCodexCmd, "@echo off\r\necho CODEX_CMD_OK\r\n", Encoding.ASCII);
            string foundCmd = ShellEnvironment.SearchPathExecutable(
                new[] { "codex.exe", "codex.cmd" }, null, fakeBinDir);
            Check(String.Equals(foundCmd, Path.GetFullPath(fakeCodexCmd), StringComparison.OrdinalIgnoreCase),
                "v2.0：进程内 PATH 搜索支持 npm 全局安装的 codex.cmd");

            string hostExe, hostArgs;
            string dummyScript = Path.Combine(tempRoot, "launch.ps1");
            CodexLauncher.ResolveTerminalHostCommand(AppSettings.TerminalWindowsPowerShell, tempRoot + "\\", dummyScript,
                out hostExe, out hostArgs);
            Check(hostExe == "powershell.exe" &&
                hostArgs.Contains("-ExecutionPolicy Bypass -File") &&
                !hostArgs.Contains("-EncodedCommand"),
                "v2.0：终端宿主采用自毁 -File 引导脚本替代超长 Base64 -EncodedCommand");

            // 回归测试：末尾带反斜杠的中文工作目录（如 E:\工作\1编程\Codex_code\）与盘符根目录 E:\ 在 CommandLineToArgvW 下绝不吞引号！
            string trailingSlashDir = @"E:\工作\1编程\Codex_code\";
            Check(CodexLauncher.NormalizeWorkingDirectory(trailingSlashDir) == @"E:\工作\1编程\Codex_code" &&
                CodexLauncher.NormalizeWorkingDirectory(@"E:\") == @"E:\",
                "v2.0：NormalizeWorkingDirectory 剥离普通目录末尾反斜杠并保留盘符根目录");

            string wtCmdLine = "wt.exe -w 0 nt -d " + CodexLauncher.QuoteArg(trailingSlashDir) + " " +
                CodexLauncher.QuoteArg(@"C:\Users\20328\AppData\Local\Microsoft\WindowsApps\pwsh.exe") +
                " -NoExit -ExecutionPolicy Bypass -File " + CodexLauncher.QuoteArg(@"C:\Temp\ccpm-launch-1.ps1");
            string[] parsedArgv = SplitWin32CommandLine(wtCmdLine);
            Check(parsedArgv.Length == 12 &&
                parsedArgv[5] == trailingSlashDir &&
                parsedArgv[6] == @"C:\Users\20328\AppData\Local\Microsoft\WindowsApps\pwsh.exe" &&
                parsedArgv[11] == @"C:\Temp\ccpm-launch-1.ps1",
                "v2.0：QuoteArg 遵循 Win32 CommandLineToArgvW 规范，末尾反斜杠目录绝不吞并后续 pwsh.exe 参数",
                String.Join(" | ", parsedArgv));

            string rootDriveCmd = "wt.exe -d " + CodexLauncher.QuoteArg(@"E:\") + " pwsh.exe";
            string[] rootArgv = SplitWin32CommandLine(rootDriveCmd);
            Check(rootArgv.Length == 4 && rootArgv[2] == @"E:\" && rootArgv[3] == "pwsh.exe",
                "v2.0：QuoteArg 对盘符根目录 E:\\ 同样严格反转义，不吞闭合双引号");

            // 回归测试：自毁引导脚本在独立子进程（不继承父进程环境变量，模拟 wt.exe 跨进程开新标签页）中准确解密 DPAPI 密钥并自删脚本文件
            string fakeCodexDump = Path.Combine(tempRoot, "dump-env.cmd");
            string dumpOutFile = Path.Combine(tempRoot, "dumped-key.txt");
            File.WriteAllText(fakeCodexDump,
                "@echo off\r\n" +
                "echo %CODEX_CLI_PM_KEY_TEST_PROV%| findstr /r \".\" > \"" + dumpOutFile + "\"\r\n",
                Encoding.ASCII);
            var bootstrapSettings = new AppSettings
            {
                Profile = "wt-tab-test",
                ProviderModeIndex = AppSettings.ModeCustomResponses,
                ProviderId = "test_prov",
                ProviderName = "Test",
                Model = "deepseek-v4-flash",
                BaseUrl = "https://api.example.com",
                MainKeyEnv = "",
                MainApiKey = "sk-wt-tab-dpapi-ok",
                WorkDir = tempRoot + "\\"
            };
            string bootScript = CodexLauncher.WriteLaunchBootstrapScript(
                bootstrapSettings, Path.Combine(tempRoot, "models.json"), fakeCodexDump,
                "wt-tab-test", CodexLauncher.NormalizeWorkingDirectory(bootstrapSettings.WorkDir),
                new List<string> { "--profile", "wt-tab-test" });
            string rawScriptOnDisk = File.ReadAllText(bootScript, Encoding.UTF8);
            Check(!rawScriptOnDisk.Contains("sk-wt-tab-dpapi-ok"),
                "v2.0：引导脚本磁盘内容绝不包含明文 API Key（全程 DPAPI 密文）");

            var bootPsi = new ProcessStartInfo("powershell.exe",
                "-NoProfile -ExecutionPolicy Bypass -File " + CodexLauncher.QuoteArg(bootScript))
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using (Process bootProc = Process.Start(bootPsi))
            {
                bootProc.WaitForExit(10000);
            }
            string dumped = File.Exists(dumpOutFile) ? File.ReadAllText(dumpOutFile, Encoding.ASCII).Trim() : "";
            Check(!File.Exists(bootScript) && dumped == "sk-wt-tab-dpapi-ok",
                "v2.0：自毁引导脚本执行后立即自删并在无父环境继承的终端内准确解密注入 API Key",
                "exists=" + File.Exists(bootScript) + ", dumped=" + dumped);

            // 5. 注册表代理字符串解析（支持多协议映射与裸 host:port，过滤 socks）。
            Uri p1 = WinTheme.ParseRegistryProxyServer("127.0.0.1:12000");
            Uri p2 = WinTheme.ParseRegistryProxyServer("http=127.0.0.1:7890;https=127.0.0.1:7891");
            Uri p3 = WinTheme.ParseRegistryProxyServer("socks=127.0.0.1:1080");
            Check(p1 != null && p1.Host == "127.0.0.1" && p1.Port == 12000 &&
                p2 != null && p2.Port == 7891 &&
                p3 == null,
                "v2.0：WinTheme 准确解析注册表 ProxyServer 配置");

            // 6. AppUpdater：302 Location 提取、SHA256SUMS.txt 多文件匹配、403 直连兜底、Markdown 排版与强制 SHA-256 拦截。
            Check(AppUpdater.ExtractTagFromRedirectLocation(
                    "https://github.com/keylight-leo86/Codex-Cli-Profiles/releases/tag/v2.1.0?foo=1") == "v2.1.0" &&
                AppUpdater.ExtractTagFromRedirectLocation(
                    "https://github.com/keylight-leo86/Codex-Cli-Profiles/releases") == null,
                "v2.0：AppUpdater 从 302 Location 准确提取版本标签");

            string shaSumsSample = "\uFEFF" +
                "1111111111111111111111111111111111111111111111111111111111111111  CodexCliProfileManager.exe\r\n" +
                "2222222222222222222222222222222222222222222222222222222222222222 *Codex-Cli-Profiles-v2.0.0-windows.zip\r\n";
            Check(AppUpdater.ParseSha256ForAsset(shaSumsSample, "CodexCliProfileManager.exe") ==
                    "1111111111111111111111111111111111111111111111111111111111111111" &&
                AppUpdater.ParseSha256ForAsset(shaSumsSample, "Codex-Cli-Profiles-v2.0.0-windows.zip") ==
                    "2222222222222222222222222222222222222222222222222222222222222222" &&
                AppUpdater.ParseSha256ForAsset(shaSumsSample, "other.zip") == null,
                "v2.0：AppUpdater 精准按文件名匹配多行 SHA256SUMS.txt（兼容 BOM 与 * 标记）");

            string richReleaseJson = "{" +
                "\"tag_name\":\"v2.0.0\"," +
                "\"published_at\":\"2026-12-25T04:00:00Z\"," +
                "\"draft\":false,\"prerelease\":false," +
                "\"html_url\":\"https://github.com/keylight-leo86/Codex-Cli-Profiles/releases/tag/v2.0.0\"," +
                "\"body\":\"## 标题\\n- **亮点**：支持 `SHA-256`\"," +
                "\"assets\":[" +
                "  {\"name\":\"Codex-Cli-Profiles-v2.0.0-windows.zip\",\"browser_download_url\":\"https://example.com/v2.zip\",\"size\":123456,\"digest\":\"sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\"}," +
                "  {\"name\":\"SHA256SUMS.txt\",\"browser_download_url\":\"https://example.com/SHA256SUMS.txt\",\"size\":200}" +
                "]}";
            ReleaseInfo richParsed = AppUpdater.ParseLatestReleaseJson(richReleaseJson);
            Check(richParsed != null &&
                richParsed.PublishedDate == "2026-12-25" &&
                richParsed.AssetSize == 123456 &&
                richParsed.AssetDigestSha256 == "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa" &&
                richParsed.ChecksumDownloadUrl == "https://example.com/SHA256SUMS.txt",
                "v2.0：AppUpdater 解析发布日期、文件大小、SHA256SUMS.txt 与原生 digest");

            Check(AppUpdater.ParseLatestReleaseJson("{\"tag_name\":\"v2.1.0\",\"draft\":true}") == null,
                "v2.0：AppUpdater 自动忽略草稿或预发布版本");

            string formattedNotes = UpdateConfirmDialog.FormatReleaseNotesMarkdown("## 新版标题\r\n- **功能 A**：支持 `Cascadia Mono`\r\n> 升级提示");
            Check(formattedNotes.Contains("【新版标题】") &&
                formattedNotes.Contains("• 功能 A：支持 Cascadia Mono") &&
                !formattedNotes.Contains("**") && !formattedNotes.Contains("`"),
                "v2.0：更新弹窗轻量 Markdown 渲染去除裸符号");

            // 模拟无任何 SHA-256 来源的更新包：必须被强制拦截，绝不静默放行！
            var unverifiedServer = new TcpListener(IPAddress.Loopback, 0);
            unverifiedServer.Start();
            int unverifiedPort = ((IPEndPoint)unverifiedServer.LocalEndpoint).Port;
            var unverifiedThread = new Thread((ThreadStart)delegate
            {
                try
                {
                    using (TcpClient c = unverifiedServer.AcceptTcpClient())
                    using (NetworkStream s = c.GetStream())
                    {
                        byte[] buf = new byte[1024];
                        s.Read(buf, 0, buf.Length);
                        byte[] body = new byte[2048];
                        body[0] = 0x4D; body[1] = 0x5A;
                        byte[] hdr = Encoding.ASCII.GetBytes(
                            "HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Length: " +
                            body.Length + "\r\nConnection: close\r\n\r\n");
                        s.Write(hdr, 0, hdr.Length);
                        s.Write(body, 0, body.Length);
                    }
                }
                catch { }
            });
            unverifiedThread.IsBackground = true;
            unverifiedThread.Start();
            try
            {
                var unverifiedRelease = new ReleaseInfo
                {
                    TagName = "v9.9.9",
                    Version = new Version(9, 9, 9, 0),
                    AssetName = "CodexCliProfileManager.exe",
                    AssetDownloadUrl = "http://127.0.0.1:" + unverifiedPort + "/CodexCliProfileManager.exe",
                    AssetKind = UpdateAssetKind.Executable,
                    ChecksumDownloadUrl = "",
                    AssetDigestSha256 = ""
                };
                bool blockedUnverified = false;
                try
                {
                    AppUpdater.DownloadAndPrepareExecutable(unverifiedRelease, 5000, CancellationToken.None, (Action<string>)null);
                }
                catch (UpdateNetworkException ex)
                {
                    blockedUnverified = (ex.Kind == UpdateErrorKind.VerificationFailed);
                }
                Check(blockedUnverified, "v2.0：缺失 SHA-256 校验信息时强制拦截更新，绝不运行未校验二进制");
            }
            finally
            {
                try { unverifiedServer.Stop(); }
                catch { }
            }

            // 7. ChatCompletionsBridge v2.0 安全与协议边界测试：
            // 7a) 子路径网关（如 https://openrouter.ai/api）自动包含 /v1/chat/completions 回退
            string[] subpathCandidates = ChatCompletionsBridge.BuildChatEndpointCandidates("https://openrouter.ai/api");
            Check(subpathCandidates.Length == 2 &&
                subpathCandidates[0] == "https://openrouter.ai/api/chat/completions" &&
                subpathCandidates[1] == "https://openrouter.ai/api/v1/chat/completions",
                "v2.0：Chat 桥接对无版本号的子路径网关（如 /api）补齐 /v1/chat/completions 候选");

            // 7b) 工具函数名被拆成多个 SSE chunk 到达时完整拼接不截断
            string splitToolNameSse =
                "data: {\"id\":\"c2\",\"model\":\"m\",\"choices\":[{\"index\":0,\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"call_split\",\"type\":\"function\",\"function\":{\"name\":\"exec_\"}}]}}]}\n\n" +
                "data: {\"id\":\"c2\",\"model\":\"m\",\"choices\":[{\"index\":0,\"delta\":{\"tool_calls\":[{\"index\":0,\"function\":{\"name\":\"command\",\"arguments\":\"{\\\"cmd\\\":\\\"pwd\\\"}\"}}]}}]}\n\n" +
                "data: [DONE]\n\n";
            using (var inS = new MemoryStream(Encoding.UTF8.GetBytes(splitToolNameSse)))
            using (var outS = new MemoryStream())
            {
                ChatCompletionsBridge.TranslateChatSseStreamToResponses(inS, outS, "m");
                string sseText = Encoding.UTF8.GetString(outS.ToArray());
                Check(sseText.Contains("\"name\":\"exec_command\"") &&
                    !sseText.Contains("\"name\":\"exec_\""),
                    "v2.0：Chat 桥接正确拼接跨多个 SSE 分片到达的工具函数名");
            }

            // 7c) 流内上游报错 -> response.failed；finish_reason=length -> response.incomplete
            string midStreamErrSse =
                "data: {\"error\":{\"message\":\"Upstream rate limit hit\",\"type\":\"rate_limit_error\"}}\n\n" +
                "data: [DONE]\n\n";
            using (var inErr = new MemoryStream(Encoding.UTF8.GetBytes(midStreamErrSse)))
            using (var outErr = new MemoryStream())
            {
                ChatCompletionsBridge.TranslateChatSseStreamToResponses(inErr, outErr, "m");
                string errOut = Encoding.UTF8.GetString(outErr.ToArray());
                Check(errOut.Contains("event: response.failed") &&
                    errOut.Contains("\"status\":\"failed\"") &&
                    errOut.Contains("Upstream rate limit hit"),
                    "v2.0：Chat 桥接将流内 error 准确映射为 response.failed 而非空成功");
            }

            string lengthTruncatedSse =
                "data: {\"id\":\"c3\",\"model\":\"m\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"partial\"},\"finish_reason\":\"length\"}]}\n\n" +
                "data: [DONE]\n\n";
            using (var inLen = new MemoryStream(Encoding.UTF8.GetBytes(lengthTruncatedSse)))
            using (var outLen = new MemoryStream())
            {
                ChatCompletionsBridge.TranslateChatSseStreamToResponses(inLen, outLen, "m");
                string lenOut = Encoding.UTF8.GetString(outLen.ToArray());
                Check(lenOut.Contains("event: response.incomplete") &&
                    lenOut.Contains("\"status\":\"incomplete\"") &&
                    lenOut.Contains("max_output_tokens"),
                    "v2.0：Chat 桥接将 finish_reason=length 映射为 response.incomplete");
            }

            // 7d) 本地会话令牌鉴权（401）、浏览器跨域拦截（403）、64MB 超限保护（413）与真实上游 Key 隔离
            var secUpstream = new TcpListener(IPAddress.Loopback, 0);
            secUpstream.Start();
            int secUpPort = ((IPEndPoint)secUpstream.LocalEndpoint).Port;
            string observedUpstreamAuth = "";
            var secUpThread = new Thread((ThreadStart)delegate
            {
                try
                {
                    using (TcpClient c = secUpstream.AcceptTcpClient())
                    using (NetworkStream s = c.GetStream())
                    {
                        byte[] buf = new byte[4096];
                        int n = s.Read(buf, 0, buf.Length);
                        string reqText = Encoding.ASCII.GetString(buf, 0, Math.Max(0, n));
                        foreach (string line in reqText.Split(new[] { "\r\n" }, StringSplitOptions.None))
                        {
                            if (line.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase))
                                observedUpstreamAuth = line.Substring("Authorization:".Length).Trim();
                        }
                        string respBody = "{\"data\":[{\"id\":\"sec-model-1\"}]}";
                        byte[] bodyBytes = Encoding.UTF8.GetBytes(respBody);
                        byte[] hdr = Encoding.ASCII.GetBytes(
                            "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: " +
                            bodyBytes.Length + "\r\nConnection: close\r\n\r\n");
                        s.Write(hdr, 0, hdr.Length);
                        s.Write(bodyBytes, 0, bodyBytes.Length);
                    }
                }
                catch { }
            });
            secUpThread.IsBackground = true;
            secUpThread.Start();

            try
            {
                string sessionToken = ChatCompletionsBridge.GenerateSessionToken();
                using (var secBridge = new ChatCompletionsBridge(
                    "http://127.0.0.1:" + secUpPort + "/v1", "sk-real-paid-key", sessionToken))
                {
                    // 无令牌 -> 401
                    int noTokenStatus = ProbeBridgeHttpStatus(secBridge.LocalBaseUrl + "/models", null, null);
                    // 错误令牌 -> 401
                    int wrongTokenStatus = ProbeBridgeHttpStatus(secBridge.LocalBaseUrl + "/models", "Bearer wrong", null);
                    // 带浏览器 Origin -> 403（即使携带正确令牌也拒绝）
                    int browserOriginStatus = ProbeBridgeHttpStatus(secBridge.LocalBaseUrl + "/models",
                        "Bearer " + sessionToken, "https://evil.example");
                    // 超大 Content-Length -> 413（原始 TCP 发送声明 100 MB 的请求头，不实际发 100 MB 数据）
                    int oversizeStatus = ProbeRawOversizeStatus(secBridge.Port, sessionToken);
                    // 正确一次性会话令牌 -> 200，且上游收到的是真实 sk-real-paid-key 而非本地会话令牌
                    int validStatus = ProbeBridgeHttpStatus(secBridge.LocalBaseUrl + "/models",
                        "Bearer " + sessionToken, null);
                    secUpThread.Join(2000);

                    Check(noTokenStatus == 401 && wrongTokenStatus == 401,
                        "v2.0：Chat 桥接拦截无令牌或错误令牌的本机请求（HTTP 401）",
                        noTokenStatus + "/" + wrongTokenStatus);
                    Check(browserOriginStatus == 403,
                        "v2.0：Chat 桥接拦截浏览器跨站探测请求（HTTP 403）",
                        browserOriginStatus.ToString());
                    Check(oversizeStatus == 413,
                        "v2.0：Chat 桥接拦截超过 64 MB 的超大请求体（HTTP 413）",
                        oversizeStatus.ToString());
                    Check(validStatus == 200 && observedUpstreamAuth == "Bearer sk-real-paid-key",
                        "v2.0：Chat 桥接校验本地令牌通过后自动换用真实上游 API Key",
                        validStatus + " / " + observedUpstreamAuth);
                }
            }
            finally
            {
                try { secUpstream.Stop(); }
                catch { }
            }

            // 8. ProfileSummary 扩展元数据（模式/提供商/地址）与主窗口无异常深浅色实例化测试。
            string profDir = Path.Combine(tempRoot, "v2-profiles");
            Directory.CreateDirectory(profDir);
            var pChat = new AppSettings
            {
                Profile = "p-chat",
                ProviderModeIndex = AppSettings.ModeCustomChatCompletions,
                ProviderId = "openrouter",
                ProviderName = "OpenRouter",
                Model = "deepseek/deepseek-r1",
                BaseUrl = "https://openrouter.ai/api/v1"
            };
            File.WriteAllText(Path.Combine(profDir, "p-chat.config.toml"), TomlGenerator.Build(pChat), Encoding.UTF8);
            var pStore = new ProfileStore(profDir);
            List<ProfileSummary> summaries = pStore.ListManaged();
            Check(summaries.Count == 1 &&
                summaries[0].ProviderModeLabel == "Chat 桥接" &&
                summaries[0].ProviderDisplay == "OpenRouter" &&
                summaries[0].BaseUrl == "https://openrouter.ai/api/v1",
                "v2.0：ProfileStore 提取模式标签、服务商名称与 Base URL 供六列表格展示");

            using (var form = new MainForm(
                Path.Combine(tempRoot, "isolated-ui-data"),
                Path.Combine(tempRoot, "isolated-ui-home")))
            {
                Check(form.Text.Contains("v2.0.0") && form.AllowDrop && form.KeyPreview,
                    "v2.0：MainForm 实例化、v2.0.0 标题、拖拽与全局快捷键初始化正常");
            }
        }

        private static int ProbeBridgeHttpStatus(string url, string authHeader, string originHeader)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.Timeout = 5000;
            if (!String.IsNullOrEmpty(authHeader)) req.Headers["Authorization"] = authHeader;
            if (!String.IsNullOrEmpty(originHeader)) req.Headers["Origin"] = originHeader;
            try
            {
                using (var resp = (HttpWebResponse)req.GetResponse())
                    return (int)resp.StatusCode;
            }
            catch (WebException ex)
            {
                var httpResp = ex.Response as HttpWebResponse;
                return httpResp == null ? -1 : (int)httpResp.StatusCode;
            }
        }

        private static int ProbeRawOversizeStatus(int port, string token)
        {
            using (var client = new TcpClient("127.0.0.1", port))
            using (NetworkStream s = client.GetStream())
            {
                string rawReq =
                    "POST /v1/responses HTTP/1.1\r\n" +
                    "Host: 127.0.0.1:" + port + "\r\n" +
                    "Authorization: Bearer " + token + "\r\n" +
                    "Content-Length: 100000000\r\n" +
                    "Connection: close\r\n\r\n";
                byte[] reqBytes = Encoding.ASCII.GetBytes(rawReq);
                s.Write(reqBytes, 0, reqBytes.Length);
                s.Flush();
                using (var reader = new StreamReader(s, Encoding.ASCII))
                {
                    string statusLine = reader.ReadLine() ?? "";
                    string[] parts = statusLine.Split(' ');
                    int code;
                    return parts.Length >= 2 && Int32.TryParse(parts[1], out code) ? code : -1;
                }
            }
        }

        [DllImport("shell32.dll", SetLastError = true)]
        private static extern IntPtr CommandLineToArgvW(
            [MarshalAs(UnmanagedType.LPWStr)] string lpCmdLine, out int pNumArgs);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr hMem);

        private static string[] SplitWin32CommandLine(string commandLine)
        {
            int count;
            IntPtr ptr = CommandLineToArgvW(commandLine, out count);
            if (ptr == IntPtr.Zero) throw new InvalidOperationException("CommandLineToArgvW failed");
            try
            {
                var args = new string[count];
                for (int i = 0; i < count; i++)
                {
                    IntPtr itemPtr = Marshal.ReadIntPtr(ptr, i * IntPtr.Size);
                    args[i] = Marshal.PtrToStringUni(itemPtr);
                }
                return args;
            }
            finally
            {
                LocalFree(ptr);
            }
        }

        private static void TryExpectFailure(Action action, string name)
        {
            try
            {
                action();
                Check(false, name, "未抛出异常");
            }
            catch
            {
                Check(true, name, null);
            }
        }
    }
}
