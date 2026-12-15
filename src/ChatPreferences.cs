using System;
using System.Collections.Generic;
using Microsoft.Win32;

namespace BypassSoftware
{
    internal static class ChatPreferences
    {
        // Keep the existing Windows profile settings and saved account list.
        private const string Path = @"Software\Niilit\Chat";
        private const string Profiles = Path + @"\CodexAccounts";
        private const string DefaultAccount = "Default";

        public static string Instructions { get { return Read("Instructions", ""); } }
        public static bool Notify { get { return Read("Notify", "yes") == "yes"; } }
        public static string ActiveCodexProfile
        {
            get
            {
                string id = Read("ActiveCodexProfile", "");
                Guid ignored;
                return Guid.TryParseExact(id, "N", out ignored) ? id : "";
            }
            set { using (var key = Registry.CurrentUser.CreateSubKey(Path)) key.SetValue("ActiveCodexProfile", value); }
        }

        public static void Save(string instructions, bool notify)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(Path))
            {
                key.SetValue("Instructions", instructions);
                key.SetValue("Notify", notify ? "yes" : "no");
            }
        }

        public static void RememberAccount(string id, CodexAccess.Account account)
        {
            if (account == null) return;
            using (var key = Registry.CurrentUser.CreateSubKey(Profiles))
                key.SetValue(id.Length == 0 ? DefaultAccount : id, account.Email);
        }

        public static Dictionary<string, string> CodexAccounts()
        {
            var result = new Dictionary<string, string>();
            using (var key = Registry.CurrentUser.OpenSubKey(Profiles))
            {
                if (key == null) return result;
                foreach (string name in key.GetValueNames())
                {
                    Guid ignored;
                    if (name == DefaultAccount || Guid.TryParseExact(name, "N", out ignored))
                        result[name == DefaultAccount ? "" : name] = Convert.ToString(key.GetValue(name)) ?? "";
                }
            }
            return result;
        }

        private static string Read(string keyName, string fallback)
        {
            using (var key = Registry.CurrentUser.OpenSubKey(Path))
                return key == null ? fallback : Convert.ToString(key.GetValue(keyName, fallback));
        }
    }
}
