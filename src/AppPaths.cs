using System;
using System.IO;
using System.Windows.Forms;

namespace BypassSoftware
{
    internal static class AppPaths
    {
        private const string ConsentFile = ".bypass-portable";
        private static readonly string ExecutableDirectory = AppDomain.CurrentDomain.BaseDirectory;

        public static string LocalProfileDirectory
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Niilit"); }
        }

        public static bool IsPortable { get; private set; }
        public static string PortableDirectory { get; private set; }
        public static string DataDirectory { get { return Path.Combine(PortableDirectory, "data"); } }
        public static string LogsDirectory { get { return Path.Combine(PortableDirectory, "logs"); } }
        public static string RecordingsDirectory { get { return Path.Combine(PortableDirectory, "recordings"); } }

        public static void Initialize(string[] args)
        {
            string requested = ExecutableDirectory;
            bool portableRequested = IsRemovable(ExecutableDirectory);
            for (int i = 0; i < args.Length; i++)
            {
                if (String.Equals(args[i], "--portable", StringComparison.OrdinalIgnoreCase))
                    portableRequested = true;
                else if (String.Equals(args[i], "--portable-dir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    requested = args[++i];
                    portableRequested = true;
                }
            }

            PortableDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bypass Software");
            try
            {
                string folder = Path.GetFullPath(requested);
                string consent = Path.Combine(folder, ConsentFile);
                bool approved = File.Exists(consent);
                if (!approved && !portableRequested) return;

                if (!approved)
                {
                    var answer = MessageBox.Show(
                        "Save sign-ins, preferences, logs, and recordings in this folder?\r\n\r\n" + folder +
                        "\r\n\r\nSaved sign-ins can be used by anyone who can read the files. Use a private, encrypted drive and trusted PCs. Choose No to use your Windows profile.",
                        "Bypass Software · Portable storage", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                        MessageBoxDefaultButton.Button2);
                    if (answer != DialogResult.Yes) return;
                    Directory.CreateDirectory(folder);
                    using (File.Open(consent, FileMode.OpenOrCreate, FileAccess.Write)) { }
                }
                PortableDirectory = folder;
                IsPortable = true;
            }
            catch (IOException) { WarnPortableUnavailable(); }
            catch (UnauthorizedAccessException) { WarnPortableUnavailable(); }
            catch (ArgumentException) { WarnPortableUnavailable(); }
            catch (NotSupportedException) { WarnPortableUnavailable(); }
        }

        private static bool IsRemovable(string directory)
        {
            try { return new DriveInfo(Path.GetPathRoot(directory)).DriveType == DriveType.Removable; }
            catch (IOException) { return false; }
            catch (ArgumentException) { return false; }
        }

        private static void WarnPortableUnavailable()
        {
            MessageBox.Show("Bypass Software will use your Windows profile because the portable folder is unavailable.",
                "Bypass Software", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
