using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace BypassSoftware
{
    internal static class ChatPreferences
    {
        private const string LegacyPath = @"Software\Niilit\Chat";
        private const string LegacyProfiles = LegacyPath + @"\CodexAccounts";
        private const string DefaultAccount = "Default";
        private static readonly object Sync = new object();

        public static string DataDirectory
        {
            get { return AppPaths.DataDirectory; }
        }

        private static string PreferencesPath
        {
            get { return Path.Combine(DataDirectory, "preferences.json"); }
        }

        public static string Instructions { get { return Load().Instructions ?? ""; } }
        public static bool Notify { get { return (Load().Notify ?? "yes") == "yes"; } }
        public static string ActiveCodexProfile
        {
            get
            {
                string id = Load().ActiveCodexProfile ?? "";
                Guid ignored;
                return Guid.TryParseExact(id, "N", out ignored) ? id : "";
            }
            set
            {
                lock (Sync)
                {
                    var data = Load();
                    data.ActiveCodexProfile = value ?? "";
                    Write(data);
                }
            }
        }

        public static void Save(string instructions, bool notify)
        {
            lock (Sync)
            {
                var data = Load();
                data.Instructions = instructions ?? "";
                data.Notify = notify ? "yes" : "no";
                Write(data);
            }
        }

        public static void RememberAccount(string id, CodexAccess.Account account)
        {
            if (account == null) return;
            lock (Sync)
            {
                var data = Load();
                if (data.CodexAccounts == null) data.CodexAccounts = new Dictionary<string, string>();
                data.CodexAccounts[id.Length == 0 ? DefaultAccount : id] = account.Email ?? "";
                Write(data);
            }
        }

        public static Dictionary<string, string> CodexAccounts()
        {
            var result = new Dictionary<string, string>();
            var saved = Load().CodexAccounts;
            if (saved == null) return result;
            foreach (var entry in saved)
            {
                Guid ignored;
                if (entry.Key == DefaultAccount || Guid.TryParseExact(entry.Key, "N", out ignored))
                    result[entry.Key == DefaultAccount ? "" : entry.Key] = entry.Value ?? "";
            }
            return result;
        }

        private static StoredPreferences Load()
        {
            lock (Sync)
            {
                string path = PreferencesPath;
                if (File.Exists(path))
                {
                    try
                    {
                        var loaded = new JavaScriptSerializer().Deserialize<StoredPreferences>(File.ReadAllText(path, Encoding.UTF8));
                        if (loaded != null)
                        {
                            if (loaded.CodexAccounts == null) loaded.CodexAccounts = new Dictionary<string, string>();
                            return loaded;
                        }
                    }
                    catch (IOException) { }
                    catch (ArgumentException) { }
                    catch (InvalidOperationException) { }
                }

                var migrated = AppPaths.IsPortable ? null : ReadLegacyRegistry();
                if (migrated != null)
                {
                    try { Write(migrated); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    return migrated;
                }
                return new StoredPreferences();
            }
        }

        private static StoredPreferences ReadLegacyRegistry()
        {
            var data = new StoredPreferences();
            bool found = false;
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(LegacyPath))
                {
                    if (key != null)
                    {
                        found = true;
                        data.Instructions = Convert.ToString(key.GetValue("Instructions", "")) ?? "";
                        data.Notify = Convert.ToString(key.GetValue("Notify", "yes")) ?? "yes";
                        data.ActiveCodexProfile = Convert.ToString(key.GetValue("ActiveCodexProfile", "")) ?? "";
                    }
                }
                using (var key = Registry.CurrentUser.OpenSubKey(LegacyProfiles))
                {
                    if (key != null)
                    {
                        found = true;
                        foreach (string name in key.GetValueNames())
                        {
                            Guid ignored;
                            if (name == DefaultAccount || Guid.TryParseExact(name, "N", out ignored))
                                data.CodexAccounts[name == DefaultAccount ? DefaultAccount : name] = Convert.ToString(key.GetValue(name)) ?? "";
                        }
                    }
                }
            }
            catch (System.Security.SecurityException) { }
            catch (UnauthorizedAccessException) { }
            return found ? data : null;
        }

        private static void Write(StoredPreferences data)
        {
            Directory.CreateDirectory(DataDirectory);
            string path = PreferencesPath;
            string temporary = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temporary, new JavaScriptSerializer().Serialize(data), new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        private sealed class StoredPreferences
        {
            public StoredPreferences() { CodexAccounts = new Dictionary<string, string>(); }
            public string Instructions { get; set; }
            public string Notify { get; set; }
            public string ActiveCodexProfile { get; set; }
            public Dictionary<string, string> CodexAccounts { get; set; }
        }
    }
}
