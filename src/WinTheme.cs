using System;
using System.Drawing;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace CodexCliProfileManager
{
    internal enum AppThemeMode
    {
        Auto = 0,
        Light = 1,
        Dark = 2
    }

    internal sealed class ThemePalette
    {
        public readonly bool IsDark;
        public readonly Color Canvas;
        public readonly Color Surface;
        public readonly Color NeutralSurface;
        public readonly Color Ink;
        public readonly Color Muted;
        public readonly Color Accent;
        public readonly Color AccentSurface;
        public readonly Color Divider;
        public readonly Color InputBack;
        public readonly Color InputReadOnlyBack;
        public readonly Color GutterBack;
        public readonly Color GutterInk;
        public readonly Color WarningSurface;
        public readonly Color WarningInk;
        public readonly Color SuccessSurface;
        public readonly Color SuccessInk;
        public readonly Color DisabledSurface;
        public readonly Color DisabledInk;

        private ThemePalette(
            bool isDark,
            Color canvas,
            Color surface,
            Color neutralSurface,
            Color ink,
            Color muted,
            Color accent,
            Color accentSurface,
            Color divider,
            Color inputBack,
            Color inputReadOnlyBack,
            Color gutterBack,
            Color gutterInk,
            Color warningSurface,
            Color warningInk,
            Color successSurface,
            Color successInk,
            Color disabledSurface,
            Color disabledInk)
        {
            IsDark = isDark;
            Canvas = canvas;
            Surface = surface;
            NeutralSurface = neutralSurface;
            Ink = ink;
            Muted = muted;
            Accent = accent;
            AccentSurface = accentSurface;
            Divider = divider;
            InputBack = inputBack;
            InputReadOnlyBack = inputReadOnlyBack;
            GutterBack = gutterBack;
            GutterInk = gutterInk;
            WarningSurface = warningSurface;
            WarningInk = warningInk;
            SuccessSurface = successSurface;
            SuccessInk = successInk;
            DisabledSurface = disabledSurface;
            DisabledInk = disabledInk;
        }

        public static readonly ThemePalette Light = new ThemePalette(
            false,
            Color.FromArgb(244, 247, 248),
            Color.White,
            Color.FromArgb(236, 241, 244),
            Color.FromArgb(24, 39, 45),
            Color.FromArgb(80, 99, 108),
            Color.FromArgb(0, 105, 97),
            Color.FromArgb(230, 245, 241),
            Color.FromArgb(220, 229, 232),
            Color.White,
            Color.FromArgb(249, 251, 252),
            Color.FromArgb(244, 247, 248),
            Color.FromArgb(132, 148, 156),
            Color.FromArgb(255, 242, 224),
            Color.FromArgb(130, 62, 14),
            Color.FromArgb(226, 245, 234),
            Color.FromArgb(19, 115, 66),
            Color.FromArgb(233, 238, 240),
            Color.FromArgb(152, 166, 173));

        public static readonly ThemePalette Dark = new ThemePalette(
            true,
            Color.FromArgb(20, 25, 28),
            Color.FromArgb(28, 34, 38),
            Color.FromArgb(39, 47, 52),
            Color.FromArgb(232, 238, 241),
            Color.FromArgb(154, 170, 178),
            Color.FromArgb(46, 184, 168),
            Color.FromArgb(25, 56, 53),
            Color.FromArgb(52, 63, 70),
            Color.FromArgb(23, 28, 32),
            Color.FromArgb(20, 25, 28),
            Color.FromArgb(26, 32, 36),
            Color.FromArgb(118, 134, 143),
            Color.FromArgb(64, 44, 24),
            Color.FromArgb(245, 186, 120),
            Color.FromArgb(24, 58, 40),
            Color.FromArgb(94, 212, 145),
            Color.FromArgb(40, 48, 53),
            Color.FromArgb(105, 119, 126));

        public static ThemePalette For(bool dark)
        {
            return dark ? Dark : Light;
        }
    }

    /// <summary>
    /// Windows 10/11 原生主题检测、DWM 沉浸式标题栏同步、字体栈优选、双缓冲与注册表代理探测（全进程内调用，零子进程开销）。
    /// </summary>
    internal static class WinTheme
    {
        private const int DwmwaUseImmersiveDarkMode = 20;
        private const int DwmwaUseImmersiveDarkModeLegacy = 19;

        private static string cachedCodeFontFamily;
        private static string cachedIconFontFamily;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        public static string ThemeModeToKey(AppThemeMode mode)
        {
            switch (mode)
            {
                case AppThemeMode.Light: return "light";
                case AppThemeMode.Dark: return "dark";
                default: return "auto";
            }
        }

        public static AppThemeMode ParseThemeMode(string raw)
        {
            string norm = (raw ?? "").Trim().ToLowerInvariant();
            if (norm == "light" || norm == "1") return AppThemeMode.Light;
            if (norm == "dark" || norm == "2") return AppThemeMode.Dark;
            return AppThemeMode.Auto;
        }

        public static bool ResolveEffectiveDark(AppThemeMode mode)
        {
            if (mode == AppThemeMode.Dark) return true;
            if (mode == AppThemeMode.Light) return false;
            return DetectSystemDarkMode();
        }

        public static bool DetectSystemDarkMode()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (key == null) return false;
                    object raw = key.GetValue("AppsUseLightTheme");
                    if (raw is int) return ((int)raw) == 0;
                    int parsed;
                    if (raw != null && Int32.TryParse(raw.ToString(), out parsed))
                        return parsed == 0;
                }
            }
            catch
            {
            }
            return false;
        }

        public static void ApplyWindowFrameDarkMode(IntPtr hwnd, bool dark)
        {
            if (hwnd == IntPtr.Zero) return;
            try
            {
                int flag = dark ? 1 : 0;
                int hr = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref flag, sizeof(int));
                if (hr != 0)
                    DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkModeLegacy, ref flag, sizeof(int));
            }
            catch
            {
            }
        }

        public static void EnableDoubleBuffering(Control control)
        {
            if (control == null) return;
            try
            {
                PropertyInfo prop = typeof(Control).GetProperty(
                    "DoubleBuffered", BindingFlags.Instance | BindingFlags.NonPublic);
                if (prop != null) prop.SetValue(control, true, null);
            }
            catch
            {
            }
        }

        public static Font CreateCodeFont(float sizePt)
        {
            if (cachedCodeFontFamily == null)
            {
                cachedCodeFontFamily = PickInstalledFontFamily(
                    new[] { "Cascadia Mono", "Cascadia Code", "Consolas" }, "Consolas");
            }
            return new Font(cachedCodeFontFamily, sizePt);
        }

        public static string GetIconFontFamily()
        {
            if (cachedIconFontFamily == null)
            {
                cachedIconFontFamily = PickInstalledFontFamily(
                    new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" }, "Segoe MDL2 Assets");
            }
            return cachedIconFontFamily;
        }

        private static string PickInstalledFontFamily(string[] candidates, string fallback)
        {
            foreach (string candidate in candidates)
            {
                try
                {
                    using (var test = new Font(candidate, 9.5F))
                    {
                        if (String.Equals(test.Name, candidate, StringComparison.OrdinalIgnoreCase))
                            return candidate;
                    }
                }
                catch
                {
                }
            }
            return fallback;
        }

        /// <summary>
        /// 读取 Windows 注册表 Internet Settings 中已登记的代理服务器地址（即使 ProxyEnable == 0 未开启全局代理）。
        /// 当检测到本机回环代理（127.0.0.1 / localhost）时，额外做一次极短的 TCP 端口存活探测，避免指向已关闭的代理客户端。
        /// </summary>
        public static Uri DetectConfiguredWindowsProxy(out bool systemProxyEnabled)
        {
            systemProxyEnabled = false;
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Internet Settings"))
                {
                    if (key == null) return null;
                    object enableObj = key.GetValue("ProxyEnable");
                    if (enableObj is int)
                        systemProxyEnabled = ((int)enableObj) != 0;
                    else if (enableObj != null)
                    {
                        int parsedEnable;
                        if (Int32.TryParse(enableObj.ToString(), out parsedEnable))
                            systemProxyEnabled = parsedEnable != 0;
                    }

                    object serverObj = key.GetValue("ProxyServer");
                    string rawServer = serverObj == null ? "" : serverObj.ToString();
                    Uri parsed = ParseRegistryProxyServer(rawServer);
                    if (parsed == null) return null;

                    if (parsed.IsLoopback && !IsTcpPortReachable(parsed.Host, parsed.Port, 180))
                        return null;
                    return parsed;
                }
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 解析注册表 ProxyServer 字段（支持 "127.0.0.1:7890"、"http://127.0.0.1:7890" 或 "http=127.0.0.1:7890;https=127.0.0.1:7890"）。
        /// </summary>
        internal static Uri ParseRegistryProxyServer(string rawServer)
        {
            if (String.IsNullOrWhiteSpace(rawServer)) return null;
            string selected = null;
            string fallback = null;
            string[] parts = rawServer.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string rawPart in parts)
            {
                string part = rawPart.Trim();
                if (part.Length == 0) continue;
                int eq = part.IndexOf('=');
                if (eq > 0)
                {
                    string schemeKey = part.Substring(0, eq).Trim().ToLowerInvariant();
                    string val = part.Substring(eq + 1).Trim();
                    if (val.Length == 0) continue;
                    if (schemeKey == "https" || schemeKey == "http")
                    {
                        selected = val;
                        if (schemeKey == "https") break;
                    }
                    else if (fallback == null && schemeKey != "socks" && schemeKey != "socks5")
                    {
                        fallback = val;
                    }
                }
                else if (selected == null)
                {
                    selected = part;
                }
            }

            string candidate = selected ?? fallback;
            if (String.IsNullOrWhiteSpace(candidate)) return null;
            if (candidate.StartsWith("socks", StringComparison.OrdinalIgnoreCase)) return null;
            if (candidate.IndexOf("://", StringComparison.Ordinal) < 0)
                candidate = "http://" + candidate;

            Uri uri;
            if (!Uri.TryCreate(candidate, UriKind.Absolute, out uri)) return null;
            if ((uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) || uri.Port <= 0)
                return null;
            return uri;
        }

        private static bool IsTcpPortReachable(string host, int port, int timeoutMs)
        {
            try
            {
                using (var client = new TcpClient())
                {
                    IAsyncResult ar = client.BeginConnect(host, port, null, null);
                    bool signaled = ar.AsyncWaitHandle.WaitOne(timeoutMs);
                    if (!signaled) return false;
                    client.EndConnect(ar);
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }
    }
}
