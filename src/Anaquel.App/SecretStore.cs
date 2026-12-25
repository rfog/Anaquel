using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Anaquel
{
    internal static class SecretNames
    {
        public const string LmStudioToken = "lmstudio-token";
        public const string GeminiKey = "gemini-key";
        public const string ClaudeKey = "claude-key";
    }

    /// <summary>
    /// API keys, encrypted with DPAPI (current Windows user, this machine only) in a file under the local data folder. They are never
    /// written to config.json, which is the file someone might copy or share.
    /// </summary>
    internal sealed class SecretStore
    {
        static string FilePath => Path.Combine(Config.Dir, "secrets.json");

        Dictionary<string, string> Read()
        {
            try
            {
                if (File.Exists(FilePath))
                    return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(FilePath)) ?? new Dictionary<string, string>();
            }
            catch (Exception ex) { App.Log("SecretStore.Read", ex); }
            return new Dictionary<string, string>();
        }

        public bool Has(string name) => Read().ContainsKey(name);

        /// <summary>The secret, or null when none is stored or it cannot be decrypted (a copied file from another user or machine).</summary>
        public string Get(string name)
        {
            if (!Read().TryGetValue(name, out var protectedValue)) return null;
            try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(protectedValue), null, DataProtectionScope.CurrentUser)); }
            catch (Exception ex) when (ex is CryptographicException || ex is FormatException) { App.Log("SecretStore.Get " + name, ex); return null; }
        }

        /// <summary>Stores a secret, or removes it when <paramref name="value"/> is null or empty.</summary>
        public void Set(string name, string value)
        {
            var secrets = Read();
            if (string.IsNullOrEmpty(value)) secrets.Remove(name);
            else secrets[name] = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser));

            Directory.CreateDirectory(Config.Dir);
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(secrets));
            if (File.Exists(FilePath)) File.Replace(temp, FilePath, null);
            else File.Move(temp, FilePath);
        }
    }
}
