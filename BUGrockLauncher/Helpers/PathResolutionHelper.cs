using System;
using System.IO;

namespace BUGrockLauncher.Helpers
{
    public static class PathResolutionHelper
    {
        public static string ResolveFinalDirectoryPath(string directoryPath)
        {
            if (string.IsNullOrWhiteSpace(directoryPath))
            {
                throw new ArgumentException("Directory path cannot be empty.", nameof(directoryPath));
            }

            var dirInfo = new DirectoryInfo(directoryPath);
            if (!dirInfo.Exists)
            {
                throw new DirectoryNotFoundException($"Directory not found: {directoryPath}");
            }

            FileSystemInfo? target = dirInfo.ResolveLinkTarget(returnFinalTarget: true);
            string resolved = target != null ? target.FullName : dirInfo.FullName;

            if (resolved.StartsWith(@"\\?\", StringComparison.Ordinal))
            {
                resolved = resolved.Substring(4);
            }

            return Path.GetFullPath(resolved);
        }
    }
}
