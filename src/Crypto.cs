using System;
using System.Security.Cryptography;
using System.Text;

namespace CodexCliProfileManager
{
    /// <summary>API Key 的 DPAPI 加解密。密文只能由当前 Windows 用户在本机解开。</summary>
    internal static class Crypto
    {
        public const string EntropyLabel = "CodexCliProfileManager.ProviderKey.v1";
        private static readonly byte[] SecretEntropy =
            Encoding.UTF8.GetBytes(EntropyLabel);

        public static string ProtectSecret(string value)
        {
            if (String.IsNullOrEmpty(value)) return "";
            byte[] clear = Encoding.UTF8.GetBytes(value);
            byte[] protectedBytes = ProtectedData.Protect(clear, SecretEntropy, DataProtectionScope.CurrentUser);
            Array.Clear(clear, 0, clear.Length);
            return Convert.ToBase64String(protectedBytes);
        }

        public static string UnprotectSecret(string value)
        {
            if (String.IsNullOrWhiteSpace(value)) return "";
            byte[] protectedBytes = Convert.FromBase64String(value);
            byte[] clear = ProtectedData.Unprotect(protectedBytes, SecretEntropy, DataProtectionScope.CurrentUser);
            try
            {
                return Encoding.UTF8.GetString(clear);
            }
            finally
            {
                Array.Clear(clear, 0, clear.Length);
            }
        }
    }
}
