using System.Runtime.InteropServices;
using Windows.Storage;

namespace Kunai.Infrastructure
{
    /// <summary>
    /// Single source of truth for where the app keeps its data.
    ///
    /// Packaged:  %LOCALAPPDATA%\Packages\<PackageFamilyName>\LocalState
    /// Unpackaged: %LOCALAPPDATA%\Kunai
    ///
    /// LocalState is deliberate: LocalCache can be cleared by the system at any time, which
    /// would silently reset settings and drop the mission list.
    /// </summary>
    internal static class AppPaths
    {
        private static readonly Lazy<string> LazyDataDirectory = new(ResolveDataDirectory);

        public static string DataDirectory => LazyDataDirectory.Value;

        public static string SettingsFile => Path.Combine(DataDirectory, "settings.json");

        public static string ActiveMissionsFile => Path.Combine(DataDirectory, "missions-active.json");

        public static string CompletedMissionsFile => Path.Combine(DataDirectory, "missions-completed.json");

        public static string LogDirectory => Path.Combine(DataDirectory, "Logs");

        /// <summary>
        /// The shell's Downloads folder. <see cref="UserDataPaths"/> reports the real location,
        /// which the user may have redirected off the system drive; %USERPROFILE%\Downloads is
        /// only the default. Never throws and does not create the directory.
        /// </summary>
        public static string DownloadsFolder
        {
            get
            {
                try
                {
                    var folder = UserDataPaths.GetDefault().Downloads;
                    if (!string.IsNullOrEmpty(folder))
                    {
                        return folder;
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or COMException)
                {
                    // Fall through to the conventional location.
                }

                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "Downloads");
            }
        }

        private static string ResolveDataDirectory()
        {
            try
            {
                // Packaged identity: ...\Packages\<PackageFamilyName>\LocalState
                return ApplicationData.Current.LocalFolder.Path;
            }
            catch (Exception ex) when (ex is InvalidOperationException or COMException)
            {
                // Unpackaged runs have no ApplicationData; fall back to a plain folder.
                var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrEmpty(root))
                {
                    root = Path.GetTempPath();
                }

                var directory = Path.Combine(root, "Kunai");
                Directory.CreateDirectory(directory);
                return directory;
            }
        }
    }
}
