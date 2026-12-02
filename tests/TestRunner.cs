using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;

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
            settings.SlimCli = true;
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
            Check(parsed.SlimFeatures, "往返：精简 CLI 开关");

            string rejected;
            ManagedProfile unused;
            Check(!ManagedTomlParser.TryParse("model = \"x\"", out unused, out rejected),
                "无受管标记的文件被拒绝");

            // 旧版（含视觉 MCP 段）Profile 仍可载入，视觉段被忽略。
            string legacy = TomlGenerator.Build(settings)
                .Replace("wire_api = \"responses\"",
                    "wire_api = \"responses\"\r\n\r\n[mcp_servers.qwen_vision]\r\nenabled = true\r\ncommand = \"python\"\r\n\r\n[mcp_servers.qwen_vision.env]\r\nVISION_MODEL = \"old\"\r\n");
            ok = ManagedTomlParser.TryParse(legacy, out parsed, out error);
            Check(ok && parsed.Model == settings.Model, "旧版含视觉段的 Profile 可载入且忽略视觉内容",
                error);
        }

        private static void TestNoVisionInjection()
        {
            var settings = MakeSampleSettings();
            string toml = TomlGenerator.Build(settings);
            Check(toml.IndexOf("mcp_servers", StringComparison.Ordinal) < 0 ||
                toml.IndexOf("mcp_servers.qwen_vision", StringComparison.Ordinal) < 0,
                "生成 TOML 无 qwen_vision 视觉 MCP 段");
            Check(toml.IndexOf("qwen_vision", StringComparison.Ordinal) < 0 &&
                toml.IndexOf("VISION", StringComparison.Ordinal) < 0,
                "生成 TOML 无任何视觉痕迹");
            Check(toml.IndexOf("developer_instructions", StringComparison.Ordinal) < 0,
                "生成 TOML 不注入 developer_instructions");

            settings.SlimCli = false;
            toml = TomlGenerator.Build(settings);
            Check(toml.IndexOf("mcp_servers", StringComparison.Ordinal) < 0,
                "非精简模式下完全不写 MCP 段（继承桌面端完整工具）");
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
            Check(reloaded.GetFetchedModelIds("acme", "https://api.example.com/another").Length == 0 &&
                reloaded.GetFetchedModelIds("other", "https://api.example.com").Length == 0,
                "主模型选项不混用不同提供商或端点的缓存");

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
                loaded.SlimCli == settings.SlimCli &&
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

            // 旧版视觉键残留被忽略，不影响载入。
            File.WriteAllText(path,
                "profile=" + Convert.ToBase64String(Encoding.UTF8.GetBytes("legacy")) + "\r\n" +
                "visionMode=" + Convert.ToBase64String(Encoding.UTF8.GetBytes("1")) + "\r\n" +
                "visionModel=" + Convert.ToBase64String(Encoding.UTF8.GetBytes("qwen")) + "\r\n",
                Encoding.UTF8);
            Check(SettingsStore.Load(path).Profile == "legacy", "旧版视觉键被忽略且其他键正常载入");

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
