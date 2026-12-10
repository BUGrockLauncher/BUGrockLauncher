using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using BUGrockLauncher.Helpers;
using BUGrockLauncher.Models;
using Newtonsoft.Json;

namespace BUGrockLauncher.Services
{
    public class InstanceInfo
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "";
        public string VersionNumber { get; set; } = "";
        public PackageType PackageType { get; set; } = PackageType.GDK;
        public VersionType VersionType { get; set; } = VersionType.Release;
        public string GameDirectory { get; set; } = "";
        public string DataDirectory { get; set; } = "";
        public string? AppxFilePath { get; set; }
        public DateTime CreatedDate { get; set; } = DateTime.Now;
        public DateTime LastPlayedDate { get; set; } = DateTime.MinValue;
    }

    public class InstanceManager
    {
        private static InstanceManager? _instance;
        public static InstanceManager Instance => _instance ??= new InstanceManager();

        public string InstancesDirectory { get; }
        public string PackagesDirectory { get; }
        public string BackupsDirectory { get; }
        public string InstancesJsonPath { get; }

        private readonly List<InstanceInfo> _instances = new List<InstanceInfo>();
        private readonly object _lock = new object();

        public InstanceManager()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            InstancesDirectory = Path.Combine(baseDir, "instances");
            PackagesDirectory = Path.Combine(baseDir, "packages");
            BackupsDirectory = Path.Combine(baseDir, "Backups");
            InstancesJsonPath = Path.Combine(InstancesDirectory, "instances.json");

            try
            {
                if (!Directory.Exists(InstancesDirectory)) Directory.CreateDirectory(InstancesDirectory);
                if (!Directory.Exists(PackagesDirectory)) Directory.CreateDirectory(PackagesDirectory);
                if (!Directory.Exists(BackupsDirectory)) Directory.CreateDirectory(BackupsDirectory);
            }
            catch (Exception ex)
            {
                Trace.WriteLine("InstanceManager initialization error: " + ex.Message);
            }

            LoadInstances();
        }

        public List<InstanceInfo> GetInstances()
        {
            lock (_lock)
            {
                return new List<InstanceInfo>(_instances);
            }
        }

        public InstanceInfo? GetInstanceById(string id)
        {
            lock (_lock)
            {
                return _instances.FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));
            }
        }

        public InstanceInfo? GetInstanceByGameDir(string dir)
        {
            lock (_lock)
            {
                string full = Path.GetFullPath(dir);
                return _instances.FirstOrDefault(i => string.Equals(Path.GetFullPath(i.GameDirectory), full, StringComparison.OrdinalIgnoreCase));
            }
        }

        public void LoadInstances()
        {
            lock (_lock)
            {
                _instances.Clear();
                if (File.Exists(InstancesJsonPath))
                {
                    try
                    {
                        string json = File.ReadAllText(InstancesJsonPath);
                        var list = JsonConvert.DeserializeObject<List<InstanceInfo>>(json);
                        if (list != null)
                        {
                            foreach (var item in list)
                            {
                                if (Directory.Exists(item.GameDirectory))
                                {
                                    if (string.IsNullOrWhiteSpace(item.DataDirectory))
                                    {
                                        item.DataDirectory = Path.Combine(item.GameDirectory, "data", "com.mojang");
                                    }
                                    _instances.Add(item);
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Trace.WriteLine("Failed to load instances.json: " + ex.Message);
                    }
                }

                // Detect legacy & existing folder installations
                DetectLegacyAndFolderInstances();
                SaveInstances();
            }
        }

        public void SaveInstances()
        {
            lock (_lock)
            {
                try
                {
                    if (!Directory.Exists(InstancesDirectory)) Directory.CreateDirectory(InstancesDirectory);
                    string json = JsonConvert.SerializeObject(_instances, Formatting.Indented);
                    File.WriteAllText(InstancesJsonPath, json);
                }
                catch (Exception ex)
                {
                    Trace.WriteLine("Failed to save instances.json: " + ex.Message);
                }
            }
        }

        public static string SanitizeInstanceName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "Instance";
            string invalid = new string(Path.GetInvalidFileNameChars()) + new string(Path.GetInvalidPathChars());
            string clean = Regex.Replace(name.Trim(), "[" + Regex.Escape(invalid) + "]", "_");
            return string.IsNullOrWhiteSpace(clean) ? "Instance" : clean;
        }

        public InstanceInfo CreateInstance(string name, string versionNumber, PackageType packageType, VersionType versionType, string gameDirectory, string? appxFilePath = null)
        {
            lock (_lock)
            {
                string dataDir = Path.Combine(gameDirectory, "data", "com.mojang");
                if (!Directory.Exists(dataDir)) Directory.CreateDirectory(dataDir);

                var existing = _instances.FirstOrDefault(i => string.Equals(Path.GetFullPath(i.GameDirectory), Path.GetFullPath(gameDirectory), StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    existing.Name = name;
                    existing.VersionNumber = versionNumber;
                    existing.PackageType = packageType;
                    existing.VersionType = versionType;
                    existing.AppxFilePath = appxFilePath;
                    existing.DataDirectory = dataDir;
                    SaveInstances();
                    return existing;
                }

                var instance = new InstanceInfo
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Name = name,
                    VersionNumber = versionNumber,
                    PackageType = packageType,
                    VersionType = versionType,
                    GameDirectory = Path.GetFullPath(gameDirectory),
                    DataDirectory = dataDir,
                    AppxFilePath = appxFilePath,
                    CreatedDate = DateTime.Now,
                    LastPlayedDate = DateTime.MinValue
                };

                _instances.Add(instance);
                SaveInstances();
                return instance;
            }
        }

        public bool RenameInstance(string instanceId, string newName)
        {
            lock (_lock)
            {
                var instance = _instances.FirstOrDefault(i => i.Id == instanceId);
                if (instance == null) return false;

                instance.Name = newName.Trim();
                SaveInstances();
                return true;
            }
        }

        public async Task<InstanceInfo?> DuplicateInstanceAsync(string instanceId, string newName, Action<string, int>? progressCallback = null)
        {
            InstanceInfo? source;
            lock (_lock)
            {
                source = _instances.FirstOrDefault(i => i.Id == instanceId);
            }
            if (source == null || !Directory.Exists(source.GameDirectory)) return null;

            string safeNewName = SanitizeInstanceName(newName);
            string newGameDir = Path.Combine(InstancesDirectory, safeNewName);

            // If folder already exists, find unique name
            int count = 1;
            while (Directory.Exists(newGameDir))
            {
                newGameDir = Path.Combine(InstancesDirectory, $"{safeNewName}_{count++}");
            }

            progressCallback?.Invoke("Copying instance files...", 10);

            await Task.Run(() =>
            {
                RemoveInternalJunctions(source.GameDirectory);
                try
                {
                    CopyDirectoryRecursive(source.GameDirectory, newGameDir, progressCallback);
                }
                finally
                {
                    EnsureInternalGdkJunctions(source.GameDirectory, source.DataDirectory);
                }
            });

            lock (_lock)
            {
                string clonedDataDir = Path.Combine(newGameDir, "data", "com.mojang");
                EnsureInternalGdkJunctions(newGameDir, clonedDataDir);
                var newInstance = new InstanceInfo
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Name = newName.Trim(),
                    VersionNumber = source.VersionNumber,
                    PackageType = source.PackageType,
                    VersionType = source.VersionType,
                    GameDirectory = Path.GetFullPath(newGameDir),
                    DataDirectory = clonedDataDir,
                    AppxFilePath = source.AppxFilePath,
                    CreatedDate = DateTime.Now,
                    LastPlayedDate = DateTime.MinValue
                };

                _instances.Add(newInstance);
                SaveInstances();
                return newInstance;
            }
        }

        public bool DeleteInstance(string instanceId, bool deleteFiles = true)
        {
            lock (_lock)
            {
                var instance = _instances.FirstOrDefault(i => i.Id == instanceId);
                if (instance == null) return false;

                if (deleteFiles && Directory.Exists(instance.GameDirectory))
                {
                    try
                    {
                        DetachSystemJunctionsForDirectory(instance.GameDirectory);
                        RemoveInternalJunctions(instance.GameDirectory);
                        Directory.Delete(instance.GameDirectory, true);
                    }
                    catch (Exception ex)
                    {
                        Trace.WriteLine("Failed to delete instance folder: " + ex.Message);
                    }
                }

                _instances.Remove(instance);
                SaveInstances();
                return true;
            }
        }

        public async Task<string> CreateBackupZipAsync(string instanceId, string oldVersion, Action<string, int>? progressCallback = null)
        {
            InstanceInfo? instance;
            lock (_lock)
            {
                instance = _instances.FirstOrDefault(i => i.Id == instanceId);
            }
            if (instance == null || !Directory.Exists(instance.GameDirectory))
            {
                throw new DirectoryNotFoundException("Instance directory does not exist for backup.");
            }

            if (!Directory.Exists(BackupsDirectory)) Directory.CreateDirectory(BackupsDirectory);

            string safeName = SanitizeInstanceName(instance.Name);
            string versionTag = string.IsNullOrWhiteSpace(oldVersion) ? "vUnknown" : (oldVersion.StartsWith("v", StringComparison.OrdinalIgnoreCase) ? oldVersion : "v" + oldVersion);
            string versionFolder = Path.Combine(BackupsDirectory, $"{safeName}_{versionTag}".Trim('_'));
            if (!Directory.Exists(versionFolder)) Directory.CreateDirectory(versionFolder);

            string dateStamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
            string zipFileName = $"{safeName}_{versionTag}_Worlds_{dateStamp}.zip";
            string zipFilePath = Path.Combine(versionFolder, zipFileName);

            progressCallback?.Invoke("Creating compressed backup archive...", 20);

            await Task.Run(() =>
            {
                if (File.Exists(zipFilePath)) File.Delete(zipFilePath);
                RemoveInternalJunctions(instance.GameDirectory);
                try
                {
                    ZipFile.CreateFromDirectory(instance.GameDirectory, zipFilePath, CompressionLevel.Optimal, false);
                }
                finally
                {
                    EnsureInternalGdkJunctions(instance.GameDirectory, instance.DataDirectory);
                }
            });

            progressCallback?.Invoke("Backup complete!", 100);
            return zipFilePath;
        }

        public void DetachSystemJunctionsForPackageFamily(string packageFamily)
        {
            try
            {
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

                string uwpMojang = Path.Combine(localAppData, "Packages", packageFamily, "LocalState", "games", "com.mojang");
                if (JunctionHelper.IsJunction(uwpMojang))
                {
                    JunctionHelper.RemoveJunction(uwpMojang);
                }

                string infix = packageFamily == MinecraftPackageFamilies.MINECRAFT_PREVIEW ? "Minecraft Bedrock Preview" : "Minecraft Bedrock";
                string gdkRoot = Path.Combine(appData, infix);
                if (JunctionHelper.IsJunction(gdkRoot))
                {
                    JunctionHelper.RemoveJunction(gdkRoot);
                }
                else if (Directory.Exists(gdkRoot))
                {
                    string gdkBase = Path.Combine(gdkRoot, "games", "com.mojang");
                    if (JunctionHelper.IsJunction(gdkBase)) JunctionHelper.RemoveJunction(gdkBase);

                    string usersDir = Path.Combine(gdkRoot, "Users");
                    if (Directory.Exists(usersDir))
                    {
                        foreach (var u in Directory.GetDirectories(usersDir))
                        {
                            string uMojang = Path.Combine(u, "games", "com.mojang");
                            if (JunctionHelper.IsJunction(uMojang)) JunctionHelper.RemoveJunction(uMojang);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine("DetachSystemJunctionsForPackageFamily error: " + ex.Message);
            }
        }

        public void DetachSystemJunctionsForDirectory(string gameDirectory)
        {
            if (string.IsNullOrWhiteSpace(gameDirectory)) return;
            try
            {
                string fullGameDir = Path.GetFullPath(gameDirectory)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

                foreach (string family in new[] { MinecraftPackageFamilies.MINECRAFT, MinecraftPackageFamilies.MINECRAFT_PREVIEW })
                {
                    string uwpMojang = Path.Combine(localAppData, "Packages", family, "LocalState", "games", "com.mojang");
                    string? uwpTarget = JunctionHelper.GetJunctionTarget(uwpMojang);
                    if (!string.IsNullOrEmpty(uwpTarget) &&
                        (uwpTarget + Path.DirectorySeparatorChar).StartsWith(fullGameDir, StringComparison.OrdinalIgnoreCase))
                    {
                        JunctionHelper.RemoveJunction(uwpMojang);
                    }
                }

                foreach (string infix in new[] { "Minecraft Bedrock", "Minecraft Bedrock Preview" })
                {
                    string gdkRoot = Path.Combine(appData, infix);
                    string? gdkTarget = JunctionHelper.GetJunctionTarget(gdkRoot);
                    if (!string.IsNullOrEmpty(gdkTarget) &&
                        (gdkTarget + Path.DirectorySeparatorChar).StartsWith(fullGameDir, StringComparison.OrdinalIgnoreCase))
                    {
                        JunctionHelper.RemoveJunction(gdkRoot);
                    }
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine("DetachSystemJunctionsForDirectory error: " + ex.Message);
            }
        }

        public static void RemoveInternalJunctions(string gameDirectory)
        {
            if (string.IsNullOrWhiteSpace(gameDirectory)) return;
            try
            {
                string portableGdk = Path.Combine(gameDirectory, "data", "gdk");
                if (!Directory.Exists(portableGdk)) return;

                string baseMojang = Path.Combine(portableGdk, "games", "com.mojang");
                if (JunctionHelper.IsJunction(baseMojang)) JunctionHelper.RemoveJunction(baseMojang);

                string usersDir = Path.Combine(portableGdk, "Users");
                if (Directory.Exists(usersDir))
                {
                    foreach (var userDir in Directory.GetDirectories(usersDir))
                    {
                        string userMojang = Path.Combine(userDir, "games", "com.mojang");
                        if (JunctionHelper.IsJunction(userMojang)) JunctionHelper.RemoveJunction(userMojang);
                    }
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine("RemoveInternalJunctions error: " + ex.Message);
            }
        }

        public static void EnsureInternalGdkJunctions(string gameDirectory, string? canonicalComMojang = null)
        {
            if (string.IsNullOrWhiteSpace(gameDirectory)) return;
            try
            {
                string comMojang = string.IsNullOrWhiteSpace(canonicalComMojang)
                    ? Path.Combine(gameDirectory, "data", "com.mojang")
                    : canonicalComMojang;
                Directory.CreateDirectory(comMojang);

                string portableGdk = Path.Combine(gameDirectory, "data", "gdk");
                if (!Directory.Exists(portableGdk)) return;

                LinkMojangFolderToCanonical(Path.Combine(portableGdk, "games", "com.mojang"), comMojang);
                LinkMojangFolderToCanonical(Path.Combine(portableGdk, "Users", "Shared", "games", "com.mojang"), comMojang);

                string usersDir = Path.Combine(portableGdk, "Users");
                if (Directory.Exists(usersDir))
                {
                    foreach (var userDir in Directory.GetDirectories(usersDir))
                    {
                        if (Path.GetFileName(userDir).Equals("Shared", StringComparison.OrdinalIgnoreCase)) continue;
                        LinkMojangFolderToCanonical(Path.Combine(userDir, "games", "com.mojang"), comMojang);
                    }
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine("EnsureInternalGdkJunctions error: " + ex.Message);
            }
        }

        private static void LinkMojangFolderToCanonical(string linkPath, string canonicalComMojang)
        {
            if (JunctionHelper.IsJunction(linkPath))
            {
                JunctionHelper.CreateJunction(linkPath, canonicalComMojang);
                return;
            }

            if (Directory.Exists(linkPath))
            {
                // Merge any newly written files (e.g. from first Xbox sign-in) into canonical com.mojang before linking
                MergeDirectoryRecursive(linkPath, canonicalComMojang);
                try
                {
                    Directory.Delete(linkPath, true);
                }
                catch { }
            }

            JunctionHelper.CreateJunction(linkPath, canonicalComMojang);
        }

        public InstanceInfo ApplyPortableIsolationForDirectory(
            string gameDirectory,
            string displayName,
            string versionNumber,
            PackageType packageType,
            VersionType versionType,
            string packageFamily)
        {
            var inst = GetInstanceByGameDir(gameDirectory)
                       ?? CreateInstance(displayName, versionNumber, packageType, versionType, gameDirectory);
            ApplyDataIsolation(inst, packageFamily);
            return inst;
        }

        public bool ApplyDataIsolation(InstanceInfo instance, string packageFamily)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(instance.DataDirectory))
                {
                    instance.DataDirectory = Path.Combine(instance.GameDirectory, "data", "com.mojang");
                }

                Directory.CreateDirectory(instance.DataDirectory);

                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

                if (instance.PackageType == PackageType.UWP)
                {
                    string dataRoot = Path.Combine(instance.GameDirectory, "data");
                    JunctionHelper.GrantAppContainerAccess(instance.GameDirectory);
                    JunctionHelper.GrantAppContainerAccess(dataRoot);
                    JunctionHelper.GrantAppContainerAccess(instance.DataDirectory);

                    string uwpMojang = Path.Combine(localAppData, "Packages", packageFamily, "LocalState", "games", "com.mojang");
                    ReplaceSystemFolderWithPortableJunction(uwpMojang, instance.DataDirectory, grantAppContainer: true, seedIfInstanceEmpty: true);
                }
                else
                {
                    string infix = packageFamily == MinecraftPackageFamilies.MINECRAFT_PREVIEW ? "Minecraft Bedrock Preview" : "Minecraft Bedrock";
                    string systemGdkRoot = Path.Combine(appData, infix);
                    string portableGdkRoot = Path.Combine(instance.GameDirectory, "data", "gdk");
                    Directory.CreateDirectory(portableGdkRoot);

                    // Ensure portable GDK root redirects all com.mojang locations to instance.DataDirectory
                    EnsureInternalGdkJunctions(instance.GameDirectory, instance.DataDirectory);

                    // Redirect the entire %AppData%\Minecraft Bedrock folder into instances\<name>\data\gdk
                    if (JunctionHelper.IsJunction(systemGdkRoot))
                    {
                        JunctionHelper.CreateJunction(systemGdkRoot, portableGdkRoot);
                    }
                    else if (Directory.Exists(systemGdkRoot))
                    {
                        // Clean up any legacy nested junctions inside systemGdkRoot before backing up / removing it
                        string legacyBase = Path.Combine(systemGdkRoot, "games", "com.mojang");
                        if (JunctionHelper.IsJunction(legacyBase)) JunctionHelper.RemoveJunction(legacyBase);
                        string legacyUsers = Path.Combine(systemGdkRoot, "Users");
                        if (Directory.Exists(legacyUsers))
                        {
                            foreach (var u in Directory.GetDirectories(legacyUsers))
                            {
                                string uMojang = Path.Combine(u, "games", "com.mojang");
                                if (JunctionHelper.IsJunction(uMojang)) JunctionHelper.RemoveJunction(uMojang);
                            }
                        }

                        if (Directory.EnumerateFileSystemEntries(systemGdkRoot).Any())
                        {
                            string systemDataFolder = Path.Combine(BackupsDirectory, "SystemData");
                            Directory.CreateDirectory(systemDataFolder);
                            string backupFolder = Path.Combine(systemDataFolder, $"SystemData_GDK_Backup_{DateTime.Now:yyyy-MM-dd_HH-mm-ss_fff}");
                            Trace.WriteLine($"Backing up pre-existing system GDK folder from {systemGdkRoot} to {backupFolder}");
                            try
                            {
                                CopyDirectoryRecursive(systemGdkRoot, backupFolder);
                                if (!VerifyDirectoryCopyComplete(systemGdkRoot, backupFolder))
                                {
                                    throw new IOException("Backup verification failed: file count or byte size mismatch.");
                                }
                            }
                            catch (Exception backupEx)
                            {
                                Trace.WriteLine($"Aborting GDK junction replacement to protect user data — backup failed: {backupEx.Message}");
                                try { if (Directory.Exists(backupFolder)) Directory.Delete(backupFolder, true); } catch { }
                                return false;
                            }
                        }

                        try
                        {
                            Directory.Delete(systemGdkRoot, true);
                        }
                        catch (Exception delEx)
                        {
                            Trace.WriteLine("Could not replace system GDK root directly, falling back to nested junctions: " + delEx.Message);
                        }

                        if (!Directory.Exists(systemGdkRoot))
                        {
                            JunctionHelper.CreateJunction(systemGdkRoot, portableGdkRoot);
                        }
                        else
                        {
                            // Fallback if a background process held a lock on systemGdkRoot itself
                            ReplaceSystemFolderWithPortableJunction(Path.Combine(systemGdkRoot, "games", "com.mojang"), instance.DataDirectory, false, false);
                            ReplaceSystemFolderWithPortableJunction(Path.Combine(systemGdkRoot, "Users", "Shared", "games", "com.mojang"), instance.DataDirectory, false, false);
                        }
                    }
                    else
                    {
                        JunctionHelper.CreateJunction(systemGdkRoot, portableGdkRoot);
                    }
                }

                instance.LastPlayedDate = DateTime.Now;
                SaveInstances();
                return true;
            }
            catch (Exception ex)
            {
                Trace.WriteLine("ApplyDataIsolation general error: " + ex.Message);
                return false;
            }
        }

        private void ReplaceSystemFolderWithPortableJunction(string targetPath, string portableTarget, bool grantAppContainer, bool seedIfInstanceEmpty)
        {
            try
            {
                if (JunctionHelper.IsJunction(targetPath))
                {
                    JunctionHelper.CreateJunction(targetPath, portableTarget, grantAppContainer);
                    return;
                }

                if (Directory.Exists(targetPath))
                {
                    bool instanceEmpty = !Directory.EnumerateFileSystemEntries(portableTarget).Any();
                    bool targetHasData = Directory.EnumerateFileSystemEntries(targetPath).Any();
                    if (targetHasData)
                    {
                        if (seedIfInstanceEmpty && instanceEmpty)
                        {
                            Trace.WriteLine($"Seeding portable data from {targetPath} to {portableTarget}");
                            try
                            {
                                CopyDirectoryRecursive(targetPath, portableTarget);
                                if (!VerifyDirectoryCopyComplete(targetPath, portableTarget))
                                {
                                    throw new IOException("Seed verification failed: file count or byte size mismatch.");
                                }
                            }
                            catch (Exception seedEx)
                            {
                                Trace.WriteLine($"Aborting junction creation to protect user data — seeding failed: {seedEx.Message}");
                                try
                                {
                                    if (Directory.Exists(portableTarget))
                                    {
                                        Directory.Delete(portableTarget, true);
                                        Directory.CreateDirectory(portableTarget);
                                    }
                                }
                                catch { }
                                return;
                            }
                        }
                        else
                        {
                            string systemDataFolder = Path.Combine(BackupsDirectory, "SystemData");
                            Directory.CreateDirectory(systemDataFolder);
                            string backupFolder = Path.Combine(systemDataFolder, $"SystemData_Backup_{DateTime.Now:yyyy-MM-dd_HH-mm-ss_fff}");
                            Trace.WriteLine($"Backing up existing system data from {targetPath} to {backupFolder}");
                            try
                            {
                                CopyDirectoryRecursive(targetPath, backupFolder);
                                if (!VerifyDirectoryCopyComplete(targetPath, backupFolder))
                                {
                                    throw new IOException("System data backup verification failed: file count or byte size mismatch.");
                                }
                            }
                            catch (Exception backupEx)
                            {
                                Trace.WriteLine($"Aborting junction creation to protect user data — backup failed: {backupEx.Message}");
                                try { if (Directory.Exists(backupFolder)) Directory.Delete(backupFolder, true); } catch { }
                                return;
                            }
                        }
                    }

                    Directory.Delete(targetPath, true);
                }

                JunctionHelper.CreateJunction(targetPath, portableTarget, grantAppContainer);
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"ReplaceSystemFolderWithPortableJunction error ({targetPath}): {ex.Message}");
            }
        }

        private static void MergeDirectoryRecursive(string sourceDir, string targetDir)
        {
            Directory.CreateDirectory(targetDir);
            foreach (string file in Directory.GetFiles(sourceDir, "*.*", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(sourceDir, file);
                string dest = Path.Combine(targetDir, rel);
                string? destFolder = Path.GetDirectoryName(dest);
                if (!string.IsNullOrEmpty(destFolder)) Directory.CreateDirectory(destFolder);
                CopyFileSafeWithoutEfs(file, dest);
            }
        }

        private void DetectLegacyAndFolderInstances()
        {
            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;

                // 1. Scan inside instances directory for uncataloged subfolders
                if (Directory.Exists(InstancesDirectory))
                {
                    foreach (var dir in Directory.GetDirectories(InstancesDirectory))
                    {
                        string folderName = Path.GetFileName(dir);
                        if (string.Equals(folderName, "Backups instances", StringComparison.OrdinalIgnoreCase)) continue;

                        if (!_instances.Any(i => string.Equals(Path.GetFullPath(i.GameDirectory), Path.GetFullPath(dir), StringComparison.OrdinalIgnoreCase)))
                        {
                            bool isGdk = File.Exists(Path.Combine(dir, "MicrosoftGame.Config")) || File.Exists(Path.Combine(dir, "Minecraft.Windows.exe"));
                            string ver = ExtractVersionNumber(folderName);
                            _instances.Add(new InstanceInfo
                            {
                                Id = Guid.NewGuid().ToString("N"),
                                Name = folderName,
                                VersionNumber = ver,
                                PackageType = isGdk ? PackageType.GDK : PackageType.UWP,
                                VersionType = folderName.IndexOf("preview", StringComparison.OrdinalIgnoreCase) >= 0 ? VersionType.Preview : VersionType.Release,
                                GameDirectory = Path.GetFullPath(dir),
                                DataDirectory = Path.Combine(dir, "data", "com.mojang"),
                                CreatedDate = Directory.GetCreationTime(dir),
                                LastPlayedDate = DateTime.MinValue
                            });
                        }
                    }
                }

                // 2. Scan base directory for legacy Minecraft-* installations
                if (Directory.Exists(baseDir))
                {
                    var legacyDirs = Directory.GetDirectories(baseDir)
                        .Where(d => {
                            string fn = Path.GetFileName(d);
                            return fn.StartsWith("Minecraft-", StringComparison.OrdinalIgnoreCase) ||
                                   fn.StartsWith("Minecraft.Windows-", StringComparison.OrdinalIgnoreCase);
                        });

                    foreach (var dir in legacyDirs)
                    {
                        string folderName = Path.GetFileName(dir);
                        if (!_instances.Any(i => string.Equals(Path.GetFullPath(i.GameDirectory), Path.GetFullPath(dir), StringComparison.OrdinalIgnoreCase)))
                        {
                            bool isGdk = File.Exists(Path.Combine(dir, "MicrosoftGame.Config")) || File.Exists(Path.Combine(dir, "Minecraft.Windows.exe"));
                            string ver = ExtractVersionNumber(folderName);
                            _instances.Add(new InstanceInfo
                            {
                                Id = Guid.NewGuid().ToString("N"),
                                Name = folderName.Replace("Minecraft-Preview-", "").Replace("Minecraft-", ""),
                                VersionNumber = ver,
                                PackageType = isGdk ? PackageType.GDK : PackageType.UWP,
                                VersionType = folderName.IndexOf("preview", StringComparison.OrdinalIgnoreCase) >= 0 ? VersionType.Preview : VersionType.Release,
                                GameDirectory = Path.GetFullPath(dir),
                                DataDirectory = Path.Combine(dir, "data", "com.mojang"),
                                CreatedDate = Directory.GetCreationTime(dir),
                                LastPlayedDate = DateTime.MinValue
                            });
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine("DetectLegacyAndFolderInstances error: " + ex.Message);
            }
        }

        private static string ExtractVersionNumber(string text)
        {
            var match = Regex.Match(text, @"(?:^|[^\d])([0-9]+\.[0-9]+(?:\.[0-9]+)*)");
            if (match.Success) return match.Groups[1].Value;
            return text.Replace("Minecraft-Preview-", "").Replace("Minecraft-", "").Trim();
        }

        public static void CopyFileSafeWithoutEfs(string sourceFile, string destFile)
        {
            string? destFolder = Path.GetDirectoryName(destFile);
            if (!string.IsNullOrEmpty(destFolder) && !Directory.Exists(destFolder))
            {
                Directory.CreateDirectory(destFolder);
            }

            if (File.Exists(destFile))
            {
                try
                {
                    var destAttrs = File.GetAttributes(destFile);
                    if ((destAttrs & FileAttributes.ReadOnly) != 0)
                    {
                        File.SetAttributes(destFile, destAttrs & ~FileAttributes.ReadOnly);
                    }
                }
                catch { }
            }

            bool isEncrypted = false;
            try
            {
                isEncrypted = (File.GetAttributes(sourceFile) & FileAttributes.Encrypted) != 0;
            }
            catch { }

            if (!isEncrypted)
            {
                try
                {
                    File.Copy(sourceFile, destFile, overwrite: true);
                    return;
                }
                catch (IOException)
                {
                    // Fall back to stream copy when EFS or cross-volume attribute propagation fails (e.g. clientId.txt 0x80071770)
                }
            }

            using (var inStream = new FileStream(sourceFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536))
            using (var outStream = new FileStream(destFile, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
            {
                inStream.CopyTo(outStream, 65536);
            }

            try
            {
                File.SetLastWriteTimeUtc(destFile, File.GetLastWriteTimeUtc(sourceFile));
            }
            catch { }
        }

        private static bool VerifyDirectoryCopyComplete(string sourceDir, string targetDir)
        {
            if (!Directory.Exists(sourceDir)) return true;
            if (!Directory.Exists(targetDir)) return false;

            var srcFiles = Directory.GetFiles(sourceDir, "*.*", SearchOption.AllDirectories);
            foreach (string srcFile in srcFiles)
            {
                string rel = Path.GetRelativePath(sourceDir, srcFile);
                string dstFile = Path.Combine(targetDir, rel);
                if (!File.Exists(dstFile)) return false;

                long srcLen = new FileInfo(srcFile).Length;
                long dstLen = new FileInfo(dstFile).Length;
                if (srcLen != dstLen) return false;
            }

            return true;
        }

        private static void CopyDirectoryRecursive(string sourceDir, string targetDir, Action<string, int>? progressCallback = null)
        {
            Directory.CreateDirectory(targetDir);

            var files = Directory.GetFiles(sourceDir, "*.*", SearchOption.AllDirectories);
            int total = files.Length;
            int count = 0;

            foreach (string file in files)
            {
                string relPath = Path.GetRelativePath(sourceDir, file);
                string destFile = Path.Combine(targetDir, relPath);
                CopyFileSafeWithoutEfs(file, destFile);
                count++;
                if (total > 0 && count % 20 == 0)
                {
                    int pct = 10 + (int)((float)count / total * 85);
                    progressCallback?.Invoke($"Copying ({count}/{total})...", pct);
                }
            }
        }
    }
}
