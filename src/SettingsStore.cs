using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace CodexCliProfileManager
{
    /// <summary>
    /// settings.txt 的读写。格式保持与历史版本兼容：每行 key=base64(utf8)。
    /// 读取时仅覆盖存在的键，缺失键保留 AppSettings 默认值；
    /// 已移除的历史键（visionMode/slimCli 等）会被静默忽略。
    /// </summary>
    internal static class SettingsStore
    {
        public static AppSettings Load(string path)
        {
            AppSettings settings = new AppSettings();
            Dictionary<string, string> values = ReadFile(path);

            string value;
            if (values.TryGetValue("profile", out value)) settings.Profile = value;
            if (values.TryGetValue("providerMode", out value))
            {
                int parsed;
                if (Int32.TryParse(value, out parsed) && parsed >= 0 && parsed <= 2)
                    settings.ProviderModeIndex = parsed;
            }
            if (values.TryGetValue("providerId", out value)) settings.ProviderId = value;
            if (values.TryGetValue("providerName", out value)) settings.ProviderName = value;
            if (values.TryGetValue("model", out value)) settings.Model = value;
            if (values.TryGetValue("baseUrl", out value)) settings.BaseUrl = AppSettings.CleanBaseUrl(value);
            if (values.TryGetValue("mainKeyEnv", out value)) settings.MainKeyEnv = value;
            if (values.TryGetValue("mainApiKeyProtected", out value) &&
                !String.IsNullOrWhiteSpace(value))
            {
                try { settings.MainApiKey = AppSettings.CleanApiKey(Crypto.UnprotectSecret(value)); }
                catch { settings.MainApiKey = ""; }
                settings.MainApiKeyProtected = value;
            }
            if (values.TryGetValue("reasoning", out value)) settings.Reasoning = value;
            if (values.TryGetValue("serviceTier", out value)) settings.ServiceTier = value;
            if (values.TryGetValue("supportsWebSockets", out value)) Boolean.TryParse(value, out settings.SupportsWebSockets);

            if (values.TryGetValue("workDir", out value) &&
                !String.IsNullOrWhiteSpace(value)) settings.WorkDir = value;
            if (values.TryGetValue("codexPath", out value)) settings.CodexPath = value;
            if (values.TryGetValue("launchArgs", out value)) settings.LaunchArgs = value;
            if (values.TryGetValue("launchPermissions", out value))
                settings.LaunchPermissions = CodexPermissions.Resolve(value);
            if (values.TryGetValue("noAltScreen", out value))
            {
                bool parsed;
                if (Boolean.TryParse(value, out parsed)) settings.NoAltScreen = parsed;
            }
            if (values.TryGetValue("unixShell", out value))
            {
                bool parsed;
                if (Boolean.TryParse(value, out parsed)) settings.UnixShellEnabled = parsed;
            }
            if (values.TryGetValue("bashPath", out value)) settings.BashPath = value;
            if (values.TryGetValue("terminalHost", out value))
                settings.TerminalHost = AppSettings.NormalizeTerminalHost(value);
            if (values.TryGetValue("sessionIsolation", out value))
            {
                bool parsed;
                if (Boolean.TryParse(value, out parsed)) settings.SessionIsolationEnabled = parsed;
            }
            if (values.TryGetValue("isolationHome", out value)) settings.SessionIsolationHome = value;

            if (values.TryGetValue("selectedProviderId", out value))
                settings.SelectedProviderId = value;
            if (values.TryGetValue("selectedModel", out value)) settings.SelectedModel = value;

            if (values.TryGetValue("themeMode", out value))
                settings.ThemeMode = WinTheme.ParseThemeMode(value);
            if (values.TryGetValue("windowWidth", out value))
            {
                int w;
                if (Int32.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out w) && w >= 600 && w <= 6000)
                    settings.WindowWidth = w;
            }
            if (values.TryGetValue("windowHeight", out value))
            {
                int h;
                if (Int32.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out h) && h >= 450 && h <= 4000)
                    settings.WindowHeight = h;
            }
            if (values.TryGetValue("devPanelExpanded", out value))
            {
                bool expanded;
                if (Boolean.TryParse(value, out expanded)) settings.DevPanelExpanded = expanded;
            }
            if (values.TryGetValue("skippedUpdateVersion", out value))
                settings.SkippedUpdateVersion = (value ?? "").Trim();

            return settings;
        }

        public static void Save(string path, AppSettings settings)
        {
            string cleanedKey = AppSettings.CleanApiKey(settings.MainApiKey);
            var values = new Dictionary<string, string>();
            values["profile"] = settings.Profile;
            values["providerMode"] = settings.ProviderModeIndex.ToString(CultureInfo.InvariantCulture);
            values["providerId"] = settings.ProviderId;
            values["providerName"] = settings.ProviderName;
            values["model"] = settings.Model;
            values["baseUrl"] = AppSettings.CleanBaseUrl(settings.BaseUrl);
            values["mainKeyEnv"] = settings.MainKeyEnv;
            values["mainApiKeyProtected"] = String.IsNullOrEmpty(cleanedKey)
                ? "" : Crypto.ProtectSecret(cleanedKey);
            values["selectedProviderId"] = settings.SelectedProviderId ?? "";
            values["selectedModel"] = settings.SelectedModel ?? "";
            values["reasoning"] = settings.Reasoning;
            values["serviceTier"] = settings.ServiceTier;
            values["supportsWebSockets"] = settings.SupportsWebSockets.ToString();
            values["workDir"] = settings.WorkDir;
            values["codexPath"] = settings.CodexPath;
            values["launchArgs"] = settings.LaunchArgs;
            values["launchPermissions"] = settings.LaunchPermissions == null
                ? CodexPermissions.Inherit.Id : settings.LaunchPermissions.Id;
            values["noAltScreen"] = settings.NoAltScreen.ToString();
            values["unixShell"] = settings.UnixShellEnabled.ToString();
            values["bashPath"] = settings.BashPath ?? "";
            values["terminalHost"] = AppSettings.NormalizeTerminalHost(settings.TerminalHost);
            values["sessionIsolation"] = settings.SessionIsolationEnabled.ToString();
            values["isolationHome"] = settings.SessionIsolationHome ?? "";
            values["themeMode"] = WinTheme.ThemeModeToKey(settings.ThemeMode);
            values["windowWidth"] = settings.WindowWidth.ToString(CultureInfo.InvariantCulture);
            values["windowHeight"] = settings.WindowHeight.ToString(CultureInfo.InvariantCulture);
            values["devPanelExpanded"] = settings.DevPanelExpanded.ToString();
            values["skippedUpdateVersion"] = settings.SkippedUpdateVersion ?? "";

            var sb = new StringBuilder();
            foreach (var pair in values)
            {
                string encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(pair.Value ?? ""));
                sb.AppendLine(pair.Key + "=" + encoded);
            }
            AtomicFile.WriteAllText(path, sb.ToString(), false);
        }

        private static Dictionary<string, string> ReadFile(string path)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!File.Exists(path)) return result;
            try
            {
                foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
                {
                    int split = line.IndexOf('=');
                    if (split <= 0) continue;
                    string key = line.Substring(0, split);
                    string raw = line.Substring(split + 1);
                    result[key] = Encoding.UTF8.GetString(Convert.FromBase64String(raw));
                }
            }
            catch
            {
            }
            return result;
        }
    }
}
