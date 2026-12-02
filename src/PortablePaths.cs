using System;
using System.IO;
using System.Reflection;

namespace CodexCliProfileManager
{
    /// <summary>Resolves application-owned data paths for installed and portable use.</summary>
    internal static class PortablePaths
    {
        public const string MarkerFileName = "portable.mode";
        private const string ApplicationDataFolderName = "CodexCliProfileManager";

        public static string ApplicationDirectory
        {
            get
            {
                string location = Assembly.GetExecutingAssembly().Location;
                return Path.GetDirectoryName(Path.GetFullPath(location));
            }
        }

        public static bool IsPortable
        {
            get { return File.Exists(Path.Combine(ApplicationDirectory, MarkerFileName)); }
        }

        public static string DataDirectory
        {
            get
            {
                return ResolveDataDirectory(ApplicationDirectory,
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    IsPortable);
            }
        }

        internal static string ResolveDataDirectory(string applicationDirectory,
            string localApplicationData, bool portable)
        {
            if (portable)
                return Path.Combine(Path.GetFullPath(applicationDirectory), "data");
            return Path.Combine(localApplicationData, ApplicationDataFolderName);
        }
    }
}
