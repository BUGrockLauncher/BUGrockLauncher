using System;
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
    }
}
