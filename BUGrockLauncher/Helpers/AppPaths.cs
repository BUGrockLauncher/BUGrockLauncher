using System;
using System.Collections.Generic;
using System.IO;

namespace BUGrockLauncher.Helpers
{
    /// <summary>
    /// Resolves the launcher's user-facing root directory (where instances, packages, Backups,
    /// preferences.json, and Log.txt live) separately from the runtime binary directory
    /// (<c>BUGrock_Launcher_Bin</c>) when organized into a subfolder.
    /// </summary>
    public static class AppPaths
    {
        public const string BinFolderName = "BUGrock_Launcher_Bin";

        public static string BinDirectory { get; } =
            AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        public static string RootDirectory { get; } = ResolveRootDirectory();

        private static string ResolveRootDirectory()
        {
            string folderName = Path.GetFileName(BinDirectory);
            if (string.Equals(folderName, BinFolderName, StringComparison.OrdinalIgnoreCase))
            {
                string? parent = Path.GetDirectoryName(BinDirectory);
                if (!string.IsNullOrWhiteSpace(parent))
                {
                    return parent;
                }
            }
            return BinDirectory;
        }

        public static string ResolveBinFile(string fileName)
        {
            string inBin = Path.Combine(BinDirectory, fileName);
            if (File.Exists(inBin)) return inBin;

            string inSubBin = Path.Combine(RootDirectory, BinFolderName, fileName);
            if (File.Exists(inSubBin)) return inSubBin;

            return Path.Combine(RootDirectory, fileName);
        }

        private static readonly HashSet<string> ProtectedRootFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "BUGrock_Launcher.exe",
            "README.md",
            "LICENSE.txt",
            "THIRD-PARTY-LICENSES.md",
            "preferences.json",
            "Log.txt",
            "SHA256SUMS.txt"
        };

        private static readonly HashSet<string> ProtectedRootDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            BinFolderName,
            "instances",
            "packages",
            "Backups",
            "cache",
            "DDFW",
            "imported_versions",
            "versions",
            "skins"
        };

        /// <summary>
        /// Safely removes legacy runtime files/subfolders left directly in the root folder
        /// after upgrading from v1.3.2 or earlier to the <c>BUGrock_Launcher_Bin</c> layout.
        /// Only deletes root entries that have a matching entry inside <see cref="BinDirectory"/>
        /// and are not in the protected user/root lists.
        /// </summary>
        public static void CleanupLegacyRootBinaries()
        {
            if (string.Equals(BinDirectory, RootDirectory, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (!File.Exists(Path.Combine(BinDirectory, "coreclr.dll")))
            {
                return;
            }

            foreach (string binFile in Directory.EnumerateFiles(BinDirectory))
            {
                string name = Path.GetFileName(binFile);
                if (ProtectedRootFiles.Contains(name)) continue;

                string rootCopy = Path.Combine(RootDirectory, name);
                if (File.Exists(rootCopy))
                {
                    try { File.Delete(rootCopy); } catch { }
                }
            }

            foreach (string binSubDir in Directory.EnumerateDirectories(BinDirectory))
            {
                string dirName = Path.GetFileName(binSubDir);
                if (ProtectedRootDirectories.Contains(dirName)) continue;

                string rootSubDir = Path.Combine(RootDirectory, dirName);
                if (Directory.Exists(rootSubDir))
                {
                    try { Directory.Delete(rootSubDir, recursive: true); } catch { }
                }
            }
        }
    }
}
