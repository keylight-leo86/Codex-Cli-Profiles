using System;
using System.Reflection;

namespace CodexCliProfileManager
{
    /// <summary>统一从程序集元数据读取版本号，避免多处硬编码漂移。</summary>
    internal static class AppVersion
    {
        public static string Display
        {
            get
            {
                Version version = GetVersion();
                if (version == null) return "";
                return "v" + version.Major + "." + version.Minor;
            }
        }

        public static string Semantic
        {
            get
            {
                Version version = GetVersion();
                if (version == null) return "0.0.0";
                return version.Major + "." + version.Minor + "." + Math.Max(0, version.Build);
            }
        }

        public static string FourPart
        {
            get
            {
                Version version = GetVersion();
                if (version == null) return "0.0.0.0";
                return version.Major + "." + version.Minor + "." +
                    Math.Max(0, version.Build) + "." + Math.Max(0, version.Revision);
            }
        }

        private static Version GetVersion()
        {
            try
            {
                return Assembly.GetExecutingAssembly().GetName().Version;
            }
            catch
            {
                return null;
            }
        }
    }
}
