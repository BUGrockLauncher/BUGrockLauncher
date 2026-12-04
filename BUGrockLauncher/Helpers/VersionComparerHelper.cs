using System;
using System.Text.RegularExpressions;

namespace BUGrockLauncher.Helpers
{
    public static class VersionComparerHelper
    {
        public static int[] ParseVersionParts(string? version)
        {
            if (string.IsNullOrEmpty(version)) return Array.Empty<int>();
            try
            {
                var matches = Regex.Matches(version, @"\d+");
                var list = new int[matches.Count];
                for (int i = 0; i < matches.Count; i++)
                {
                    int.TryParse(matches[i].Value, out list[i]);
                }
                return list;
            }
            catch
            {
                return Array.Empty<int>();
            }
        }

        public static int CompareVersionParts(int[] p1, int[] p2)
        {
            int len = Math.Max(p1.Length, p2.Length);
            for (int i = 0; i < len; i++)
            {
                int n1 = i < p1.Length ? p1[i] : 0;
                int n2 = i < p2.Length ? p2[i] : 0;
                if (n1 != n2)
                {
                    return n1.CompareTo(n2);
                }
            }
            return 0;
        }

        public static int CompareVersionStrings(string? v1, string? v2)
        {
            if (string.Equals(v1, v2, StringComparison.OrdinalIgnoreCase)) return 0;
            if (string.IsNullOrEmpty(v1)) return -1;
            if (string.IsNullOrEmpty(v2)) return 1;

            try
            {
                var p1 = ParseVersionParts(v1);
                var p2 = ParseVersionParts(v2);
                return CompareVersionParts(p1, p2);
            }
            catch
            {
                return string.Compare(v1, v2, StringComparison.OrdinalIgnoreCase);
            }
        }

        public static string FormatBytes(long bytes)
        {
            if (bytes <= 0) return "0 B";
            if (bytes < 1024) return $"{bytes} B";
            if (bytes < 1024L * 1024L) return $"{bytes / 1024.0:F1} KB";
            if (bytes < 1024L * 1024L * 1024L) return $"{bytes / (1024.0 * 1024.0):F1} MB";
            return $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB";
        }
    }
}
