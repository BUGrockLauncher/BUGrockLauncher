using System;
using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace BUGrockLauncher.Helpers
{
    public static class JunctionHelper
    {
        public static bool IsJunction(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            try
            {
                var attrs = File.GetAttributes(path);
                return (attrs & FileAttributes.ReparsePoint) != 0;
            }
            catch
            {
                return false;
            }
        }

        public static string? GetJunctionTarget(string? path)
        {
            if (!IsJunction(path) || string.IsNullOrWhiteSpace(path)) return null;
            try
            {
                var di = new DirectoryInfo(path);
                if (!string.IsNullOrWhiteSpace(di.LinkTarget))
                {
                    return Path.GetFullPath(di.LinkTarget);
                }
                var resolved = di.ResolveLinkTarget(returnFinalTarget: true);
                return resolved != null ? Path.GetFullPath(resolved.FullName) : null;
            }
            catch
            {
                return null;
            }
        }

        public static bool IsPointingInsideLauncher(string? path)
        {
            string? target = GetJunctionTarget(path);
            if (string.IsNullOrWhiteSpace(target)) return false;
            try
            {
                string baseDir = Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                string fullTarget = Path.GetFullPath(target)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                return fullTarget.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        public static void GrantAppContainerAccess(string directoryPath)
        {
            if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath)) return;
            try
            {
                var di = new DirectoryInfo(directoryPath);
                DirectorySecurity security = di.GetAccessControl();

                // S-1-15-2-1 = ALL APPLICATION PACKAGES, S-1-15-2-2 = ALL RESTRICTED APPLICATION PACKAGES
                foreach (string sidString in new[] { "S-1-15-2-1", "S-1-15-2-2" })
                {
                    try
                    {
                        var sid = new SecurityIdentifier(sidString);
                        var rule = new FileSystemAccessRule(
                            sid,
                            FileSystemRights.FullControl,
                            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                            PropagationFlags.None,
                            AccessControlType.Allow);
                        security.AddAccessRule(rule);
                    }
                    catch (Exception sidEx)
                    {
                        Trace.WriteLine($"JunctionHelper: SID {sidString} ACL warning: {sidEx.Message}");
                    }
                }

                di.SetAccessControl(security);
            }
            catch (Exception ex)
            {
                Trace.WriteLine("JunctionHelper: GrantAppContainerAccess error: " + ex.Message);
            }
        }

        public static bool CreateJunction(string junctionPath, string targetPath, bool grantAppContainerAccess = false)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(junctionPath) || string.IsNullOrWhiteSpace(targetPath)) return false;

                targetPath = Path.GetFullPath(targetPath);
                junctionPath = Path.GetFullPath(junctionPath);

                if (!Directory.Exists(targetPath))
                {
                    Directory.CreateDirectory(targetPath);
                }

                if (grantAppContainerAccess)
                {
                    GrantAppContainerAccess(targetPath);
                    string? targetParent = Path.GetDirectoryName(targetPath);
                    if (!string.IsNullOrEmpty(targetParent) && Directory.Exists(targetParent))
                    {
                        GrantAppContainerAccess(targetParent);
                    }
                }

                if (IsJunction(junctionPath))
                {
                    string? currentTarget = GetJunctionTarget(junctionPath);
                    if (!string.IsNullOrEmpty(currentTarget) &&
                        string.Equals(
                            currentTarget.TrimEnd(Path.DirectorySeparatorChar),
                            targetPath.TrimEnd(Path.DirectorySeparatorChar),
                            StringComparison.OrdinalIgnoreCase) &&
                        Directory.Exists(junctionPath))
                    {
                        return true;
                    }
                    RemoveJunction(junctionPath);
                }
                else if (Directory.Exists(junctionPath))
                {
                    // Directory exists as normal folder; cannot create junction over non-empty folder directly
                    return false;
                }

                string? parent = Path.GetDirectoryName(junctionPath);
                if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent))
                {
                    Directory.CreateDirectory(parent);
                }

                var psi = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/c mklink /J \"{junctionPath}\" \"{targetPath}\"",
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden
                };

                using var proc = Process.Start(psi);
                proc?.WaitForExit(4000);

                return IsJunction(junctionPath);
            }
            catch (Exception ex)
            {
                Trace.WriteLine("JunctionHelper: CreateJunction error: " + ex.Message);
                return false;
            }
        }

        public static void RemoveJunction(string? junctionPath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(junctionPath) || !IsJunction(junctionPath)) return;

                try
                {
                    // Directory.Delete(path, false) removes NTFS reparse point directly without touching target files
                    Directory.Delete(junctionPath, false);
                    if (!IsJunction(junctionPath)) return;
                }
                catch
                {
                }

                var psi = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/c rmdir \"{junctionPath}\"",
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden
                };

                using var proc = Process.Start(psi);
                proc?.WaitForExit(4000);
            }
            catch (Exception ex)
            {
                Trace.WriteLine("JunctionHelper: RemoveJunction error: " + ex.Message);
            }
        }
    }
}
