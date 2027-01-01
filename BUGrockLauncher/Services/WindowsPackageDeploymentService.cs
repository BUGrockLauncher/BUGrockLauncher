using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using BUGrockLauncher.Helpers;
using BUGrockLauncher.Models;
using Windows.ApplicationModel;
using Windows.Foundation;
using Windows.Management.Core;
using Windows.Management.Deployment;
using Windows.Storage;
using Windows.System;

namespace BUGrockLauncher.Services
{
    public sealed record MsixvcExtractionOutcome(
        bool Succeeded,
        string? UserMessage = null,
        string? DebugDetail = null,
        Exception? Exception = null);

    public static class WindowsPackageDeploymentService
    {
        private const string MicrosoftPublisherId = "8wekyb3d8bbwe";
        private const string StoreProductIdRelease = "9NBLGGH4279M";
        private const string StoreProductIdPreview = "9P5X4QVLC2XR";

        private static readonly XNamespace AppxFoundationNs = "http://schemas.microsoft.com/appx/manifest/foundation/windows10";
        private static readonly XNamespace AppxRestrictedCapsNs = "http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities";

        private static readonly HashSet<string> PatchableGdkExecutables = new(StringComparer.OrdinalIgnoreCase)
        {
            "GameLaunchHelper.exe",
            "Minecraft.Windows.exe"
        };

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CreateHardLinkW(string linkFileName, string existingFileName, IntPtr securityAttributes);

        public static bool IsWindowsAppRuntime18Installed(out string? detectedVersion)
        {
            detectedVersion = null;
            try
            {
                var pkgManager = new PackageManager();
                foreach (Package pkg in pkgManager.FindPackagesForUser(string.Empty, "Microsoft.WindowsAppRuntime.1.8_8wekyb3d8bbwe"))
                {
                    var v = pkg.Id.Version;
                    var parsed = new System.Version(v.Major, v.Minor, v.Build, v.Revision);
                    var minRequired = new System.Version(8000, 770, 947, 0);
                    if (parsed >= minRequired)
                    {
                        detectedVersion = parsed.ToString();
                        return true;
                    }
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"WindowsAppRuntime.1.8 check warning: {ex.Message}");
                // Do not block launch if PackageManager query itself fails unexpectedly.
                return true;
            }
            return false;
        }

        public static IEnumerable<Package> FindPackagesForFamily(string packageFamily)
        {
            return new PackageManager().FindPackages(packageFamily);
        }

        public static string TryGetPackageInstallPath(Package pkg)
        {
            try
            {
                return pkg.InstalledLocation?.Path ?? string.Empty;
            }
            catch (FileNotFoundException)
            {
                return string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        public static async Task AwaitDeploymentAsync(
            IAsyncOperationWithProgress<DeploymentResult, DeploymentProgress> operation,
            Action<int>? onPercent = null,
            CancellationToken cancellationToken = default,
            TimeSpan? stallTimeout = null,
            Action<int, int, int, double>? onStageActivity = null,
            bool monitorXboxGamesFolder = false)
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            long lastActivityTick = Environment.TickCount64;
            int currentPercent = 0;
            int lastFileCount = 0;
            double lastTotalMb = 0;

            using var reg = cancellationToken.Register(() =>
            {
                try { operation.Cancel(); } catch { }
                tcs.TrySetCanceled(cancellationToken);
            });

            operation.Progress = (_, progressInfo) =>
            {
                int pct = Math.Clamp((int)progressInfo.percentage, 0, 100);
                if (pct != currentPercent)
                {
                    currentPercent = pct;
                    Volatile.Write(ref lastActivityTick, Environment.TickCount64);
                }
                Trace.WriteLine($"Package deployment progress: {progressInfo.state} {pct}%");
                onPercent?.Invoke(pct);
            };

            operation.Completed = (asyncOp, status) =>
            {
                if (status == AsyncStatus.Canceled)
                {
                    tcs.TrySetCanceled(cancellationToken);
                    return;
                }

                if (status == AsyncStatus.Error)
                {
                    var res = asyncOp.GetResults();
                    string errText = res?.ErrorText ?? "Unknown deployment error";
                    int hr = res?.ExtendedErrorCode?.HResult ?? 0;
                    Trace.WriteLine($"Package deployment failed: {errText} (0x{hr:X8})");
                    tcs.TrySetException(new InvalidOperationException($"Windows deployment failed: {errText}"));
                    return;
                }

                tcs.TrySetResult(true);
            };

            if (stallTimeout.HasValue || onStageActivity != null)
            {
                using var monitorCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                Task monitorTask = Task.Run(async () =>
                {
                    try
                    {
                        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
                        while (await timer.WaitForNextTickAsync(monitorCts.Token))
                        {
                            if (monitorXboxGamesFolder)
                            {
                                var (files, totalMb) = ProbeActiveXboxGamesUnpack();
                                if (files != lastFileCount || Math.Abs(totalMb - lastTotalMb) >= 0.5)
                                {
                                    lastFileCount = files;
                                    lastTotalMb = totalMb;
                                    Volatile.Write(ref lastActivityTick, Environment.TickCount64);
                                }
                            }

                            long idleMs = Environment.TickCount64 - Volatile.Read(ref lastActivityTick);
                            int idleSec = (int)(idleMs / 1000);
                            if (lastFileCount > 0 || idleSec >= 10)
                            {
                                onStageActivity?.Invoke(currentPercent, idleSec, lastFileCount, lastTotalMb);
                            }

                            if (stallTimeout.HasValue && idleMs >= stallTimeout.Value.TotalMilliseconds)
                            {
                                try { operation.Cancel(); } catch { }
                                tcs.TrySetException(new TimeoutException("Windows GamingServices / AppXSvc stopped making progress during package staging."));
                                break;
                            }
                        }
                    }
                    catch (OperationCanceledException)
                    {
                    }
                }, CancellationToken.None);

                try
                {
                    await tcs.Task;
                }
                finally
                {
                    monitorCts.Cancel();
                    try { await monitorTask; } catch { }
                }
                return;
            }

            await tcs.Task;
        }

        private static (int FileCount, double TotalMb) ProbeActiveXboxGamesUnpack()
        {
            try
            {
                string xboxRoot = @"C:\XboxGames";
                if (!Directory.Exists(xboxRoot)) return (0, 0);

                int totalFiles = 0;
                long totalBytes = 0;

                foreach (string subDir in Directory.EnumerateDirectories(xboxRoot))
                {
                    string folderName = Path.GetFileName(subDir);
                    if (string.Equals(folderName, "GameSave", StringComparison.OrdinalIgnoreCase)) continue;

                    string contentDir = Path.Combine(subDir, "Content");
                    if (!Directory.Exists(contentDir)) continue;

                    var opts = new EnumerationOptions
                    {
                        RecurseSubdirectories = true,
                        IgnoreInaccessible = true,
                        ReturnSpecialDirectories = false
                    };
                    foreach (string file in Directory.EnumerateFiles(contentDir, "*", opts))
                    {
                        totalFiles++;
                        try { totalBytes += new FileInfo(file).Length; } catch { }
                    }
                }

                return (totalFiles, Math.Round(totalBytes / (1024.0 * 1024.0), 1));
            }
            catch
            {
                return (0, 0);
            }
        }

        public static bool HasValidPeHeader(string filePath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return false;
                using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                if (fs.Length < 64) return false;
                Span<byte> magic = stackalloc byte[2];
                return fs.Read(magic) == 2 && magic[0] == 0x4D && magic[1] == 0x5A;
            }
            catch
            {
                return false;
            }
        }

        public static async Task RemovePackageAsync(
            Package pkg,
            string packageFamily,
            bool skipBackup,
            Func<string, bool>? confirmExistingBackup = null,
            Action<int>? onPercent = null,
            CancellationToken cancellationToken = default)
        {
            Trace.WriteLine($"Unregistering package: {pkg.Id.FullName} (DevMode={pkg.IsDevelopmentMode})");
            var pkgManager = new PackageManager();

            if (!pkg.IsDevelopmentMode)
            {
                if (!skipBackup && !BackupStoreLocalStateBeforeRemoval(packageFamily, confirmExistingBackup))
                {
                    throw new InvalidOperationException("Cancelled because existing saved worlds backup was not confirmed.");
                }

                await AwaitDeploymentAsync(
                    pkgManager.RemovePackageAsync(pkg.Id.FullName, RemovalOptions.RemoveForAllUsers),
                    onPercent,
                    cancellationToken);
            }
            else
            {
                await AwaitDeploymentAsync(
                    pkgManager.RemovePackageAsync(pkg.Id.FullName, RemovalOptions.PreserveApplicationData | RemovalOptions.RemoveForAllUsers),
                    onPercent,
                    cancellationToken);
            }
        }

        public static async Task UnregisterFamilyAsync(
            string packageFamily,
            bool skipBackup,
            Func<string, bool>? confirmExistingBackup = null,
            Action<int>? onPercent = null,
            CancellationToken cancellationToken = default)
        {
            foreach (Package pkg in FindPackagesForFamily(packageFamily))
            {
                await RemovePackageAsync(pkg, packageFamily, skipBackup, confirmExistingBackup, onPercent, cancellationToken);
            }
        }

        public static async Task RegisterInstanceDirectoryAsync(
            string packageFamily,
            string instanceDir,
            PackageType packageType,
            string gdkBridgeExeName,
            Func<string, bool>? confirmExistingBackup = null,
            Action<int>? onPercent = null,
            CancellationToken cancellationToken = default)
        {
            string fullInstanceDir = Path.GetFullPath(instanceDir);
            string manifestPath = Path.Combine(fullInstanceDir, "AppxManifest.xml");
            bool manifestUpdated = false;

            if (packageType == PackageType.GDK)
            {
                string bridgeDst = Path.Combine(fullInstanceDir, gdkBridgeExeName);
                string bridgeSrc = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, gdkBridgeExeName);
                string originalManifestBackup = Path.Combine(fullInstanceDir, "AppxManifest_original.xml");

                if (!File.Exists(bridgeDst))
                {
                    manifestUpdated = true;
                    if (File.Exists(originalManifestBackup))
                    {
                        File.Copy(originalManifestBackup, manifestPath, overwrite: true);
                    }
                }

                if (File.Exists(bridgeSrc))
                {
                    bool needsUpdate = !File.Exists(bridgeDst) ||
                                       new FileInfo(bridgeDst).Length != new FileInfo(bridgeSrc).Length ||
                                       File.GetLastWriteTimeUtc(bridgeDst) != File.GetLastWriteTimeUtc(bridgeSrc);
                    if (needsUpdate)
                    {
                        try
                        {
                            if (File.Exists(bridgeDst)) File.Delete(bridgeDst);
                            if (!CreateHardLinkW(bridgeDst, bridgeSrc, IntPtr.Zero))
                            {
                                File.Copy(bridgeSrc, bridgeDst, overwrite: true);
                            }
                        }
                        catch (IOException ex)
                        {
                            Trace.WriteLine($"Skipping locked bridge update at '{bridgeDst}': {ex.Message}");
                        }
                    }
                }

                // Refresh manifest if it still references GameLaunchHelper.exe or Minecraft.Windows.exe
                if (manifestUpdated || ManifestRequiresBridgePatch(manifestPath))
                {
                    if (!File.Exists(originalManifestBackup) && File.Exists(manifestPath))
                    {
                        File.Copy(manifestPath, originalManifestBackup);
                    }
                    PatchGdkManifest(manifestPath, gdkBridgeExeName);
                    manifestUpdated = true;
                }
            }

            foreach (Package pkg in FindPackagesForFamily(packageFamily))
            {
                string existingLoc = TryGetPackageInstallPath(pkg);
                if (!string.IsNullOrEmpty(existingLoc) &&
                    string.Equals(Path.GetFullPath(existingLoc), fullInstanceDir, StringComparison.OrdinalIgnoreCase) &&
                    !manifestUpdated)
                {
                    Trace.WriteLine($"Package already registered for '{fullInstanceDir}'; skipping re-registration.");
                    return;
                }

                await RemovePackageAsync(pkg, packageFamily, skipBackup: false, confirmExistingBackup, onPercent, cancellationToken);
            }

            var pkgManager = new PackageManager();
            await AwaitDeploymentAsync(
                pkgManager.RegisterPackageAsync(new Uri(manifestPath), null, DeploymentOptions.DevelopmentMode),
                onPercent,
                cancellationToken);
        }

        public static async Task LaunchRegisteredPackageAsync(string packageFamily)
        {
            var diagnostics = await AppDiagnosticInfo.RequestInfoForPackageAsync(packageFamily);
            if (diagnostics == null || diagnostics.Count == 0)
            {
                throw new InvalidOperationException($"No registered package found for family '{packageFamily}'.");
            }

            string? aumid = diagnostics[0].AppInfo?.AppUserModelId;
            if (!string.IsNullOrWhiteSpace(aumid))
            {
                // Launch through Explorer so the Desktop AppX container is activated in the normal user shell
                // even when BUGrock_Launcher.exe is running elevated as Administrator.
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"shell:AppsFolder\\{aumid}",
                    UseShellExecute = true
                });
                return;
            }

            var launchResult = await diagnostics[0].LaunchAsync();
            if (launchResult.ExtendedError != null)
            {
                throw launchResult.ExtendedError;
            }
        }

        public static async Task ExtractAppxArchiveAsync(
            string appxFilePath,
            string destinationDir,
            Action<int, int>? onEntryProgress = null,
            CancellationToken cancellationToken = default)
        {
            await Task.Run(() =>
            {
                string fullTarget = Path.GetFullPath(destinationDir);
                string targetPrefix = fullTarget.EndsWith(Path.DirectorySeparatorChar)
                    ? fullTarget
                    : fullTarget + Path.DirectorySeparatorChar;
                Directory.CreateDirectory(fullTarget);

                using ZipArchive archive = ZipFile.OpenRead(appxFilePath);
                int total = archive.Entries.Count;
                int processed = 0;

                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    string destPath = Path.GetFullPath(Path.Combine(fullTarget, entry.FullName));
                    if (!destPath.StartsWith(targetPrefix, StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(destPath, fullTarget, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (string.IsNullOrEmpty(entry.Name))
                    {
                        Directory.CreateDirectory(destPath);
                    }
                    else
                    {
                        string? parent = Path.GetDirectoryName(destPath);
                        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                        entry.ExtractToFile(destPath, overwrite: true);
                    }

                    processed++;
                    if (processed % 15 == 0 || processed == total)
                    {
                        onEntryProgress?.Invoke(processed, total);
                    }
                }

                if (total > 0)
                {
                    onEntryProgress?.Invoke(total, total);
                }

                cancellationToken.ThrowIfCancellationRequested();

                string signatureFile = Path.Combine(fullTarget, "AppxSignature.p7x");
                if (File.Exists(signatureFile))
                {
                    File.Delete(signatureFile);
                }
            }, cancellationToken);
        }

        public static async Task<bool> EnsureStoreLicenseKeysViaWingetAsync(
            string packageFamily,
            bool isPreview,
            CancellationToken cancellationToken = default)
        {
            try
            {
                foreach (Package pkg in FindPackagesForFamily(packageFamily))
                {
                    if (!pkg.IsDevelopmentMode)
                    {
                        Trace.WriteLine("Official Microsoft Store package detected; GDK license keys are available.");
                        return true;
                    }
                }

                string productId = isPreview ? StoreProductIdPreview : StoreProductIdRelease;
                var psi = new ProcessStartInfo
                {
                    FileName = "winget.exe",
                    Arguments = $"install --id {productId} --source msstore --accept-package-agreements --accept-source-agreements",
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                using Process? proc = Process.Start(psi);
                if (proc == null) return false;

                using var reg = cancellationToken.Register(() =>
                {
                    try { proc.Kill(); } catch { }
                });

                await proc.WaitForExitAsync(cancellationToken);
                Trace.WriteLine($"winget Store key acquisition exited with code {proc.ExitCode}.");
                return proc.ExitCode == 0;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"winget Store key check skipped/failed: {ex.Message}");
                return false;
            }
        }

        public static async Task<MsixvcExtractionOutcome> StageAndExtractMsixvcAsync(
            string msixvcPath,
            string destinationDir,
            string packageFamily,
            bool isPreview,
            bool autoFetchLicenseKeys,
            string stageCopyExeName,
            Action<VersionState, int?, string?> onStageProgress,
            Func<string, bool>? confirmExistingBackup,
            Func<bool, bool>? promptOpenStoreForLicense,
            CancellationToken cancellationToken = default)
        {
            string fullDestDir = Path.GetFullPath(destinationDir);
            string helperExePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, stageCopyExeName);
            if (!File.Exists(helperExePath))
            {
                return new MsixvcExtractionOutcome(
                    false,
                    $"Required helper tool '{stageCopyExeName}' is missing from the launcher directory:\n{helperExePath}",
                    $"Missing stage copy helper: {helperExePath}");
            }

            onStageProgress(VersionState.Staging, 0, "Preparing staging environment...");

            try
            {
                await UnregisterFamilyAsync(packageFamily, skipBackup: false, confirmExistingBackup, null, cancellationToken);
            }
            catch (Exception ex)
            {
                return new MsixvcExtractionOutcome(
                    false,
                    "Could not clear the existing Minecraft installation before staging. Close Minecraft and try again.",
                    "Pre-stage unregister failed",
                    ex);
            }

            cancellationToken.ThrowIfCancellationRequested();

            var pkgManager = new PackageManager();
            bool stagedOnSystem = false;
            bool extractionSucceeded = false;

            try
            {
                try
                {
                    await AwaitDeploymentAsync(
                        pkgManager.StagePackageAsync(new Uri(msixvcPath), null),
                        pct =>
                        {
                            string stageMsg = pct >= 99
                                ? "Staging package... 99% (Windows is unpacking XVC container, please wait...)"
                                : $"Staging package... {pct}% ({100 - pct}% remaining)";
                            onStageProgress(VersionState.Staging, pct, stageMsg);
                        },
                        cancellationToken,
                        stallTimeout: TimeSpan.FromMinutes(4),
                        onStageActivity: (pct, idleSec, fileCount, totalMb) =>
                        {
                            string msg = fileCount > 0
                                ? $"Unpacking XVC... {fileCount:N0} files ({totalMb:0.0} MB){(idleSec >= 20 ? $" • idle {idleSec}s" : "")}"
                                : $"Staging package... {pct}% — Windows GamingServices is working ({idleSec}s)...";
                            onStageProgress(VersionState.Staging, pct, msg);
                        },
                        monitorXboxGamesFolder: true);
                    stagedOnSystem = true;
                }
                catch (OperationCanceledException)
                {
                    stagedOnSystem = true;
                    throw;
                }
                catch (TimeoutException ex)
                {
                    stagedOnSystem = true;
                    return new MsixvcExtractionOutcome(
                        false,
                        "Windows GamingServices / AppXSvc got stuck while unpacking the MSIXVC container.\n\n" +
                        "This usually happens when Windows has a pending GamingServices update or a locked system file.\n\n" +
                        "Please restart your PC and try installing/importing this version again (your downloaded package is already saved in packages\\ and will NOT need to be re-downloaded).",
                        "StagePackageAsync stalled for 4 minutes",
                        ex);
                }
                catch (Exception ex)
                {
                    string edition = isPreview ? "Minecraft Preview" : "Minecraft";
                    return new MsixvcExtractionOutcome(
                        false,
                        $"Failed to stage the MSIXVC package. Verify the file is intact and ensure {edition} has been installed from Microsoft Store at least once on this PC.",
                        "StagePackageAsync failed",
                        ex);
                }

                cancellationToken.ThrowIfCancellationRequested();

                string? stagedLocation = null;
                foreach (Package pkg in FindPackagesForFamily(packageFamily))
                {
                    if (pkg.SignatureKind == PackageSignatureKind.None ||
                        !string.Equals(pkg.Id.PublisherId, MicrosoftPublisherId, StringComparison.OrdinalIgnoreCase))
                    {
                        string details = $"SignatureKind={pkg.SignatureKind}, PublisherId={pkg.Id.PublisherId}";
                        return new MsixvcExtractionOutcome(
                            false,
                            "Security verification failed: this MSIXVC package is not signed by Microsoft Corporation.",
                            $"Untrusted staged package rejected ({details})");
                    }

                    if (stagedLocation != null)
                    {
                        return new MsixvcExtractionOutcome(
                            false,
                            "Multiple staged Minecraft installations were detected on this PC (possibly under another Windows user account).",
                            $"Ambiguous staged paths: {stagedLocation} and {pkg.InstalledLocation.Path}");
                    }

                    stagedLocation = pkg.InstalledLocation.Path;
                }

                if (string.IsNullOrWhiteSpace(stagedLocation))
                {
                    return new MsixvcExtractionOutcome(
                        false,
                        "Staged package location could not be found after staging completed.",
                        "FindPackages returned empty after StagePackageAsync");
                }

                string resolvedStagingDir = PathResolutionHelper.ResolveFinalDirectoryPath(stagedLocation);
                string stagedExePath = Path.Combine(resolvedStagingDir, "Minecraft.Windows.exe");

                // Allow a short grace period after StagePackageAsync reaches 100% for the XVC mount point to settle.
                bool exeVisible = false;
                for (int waitTick = 0; waitTick < 20; waitTick++)
                {
                    if (File.Exists(stagedExePath))
                    {
                        exeVisible = true;
                        break;
                    }
                    string rawCandidate = Path.Combine(stagedLocation, "Minecraft.Windows.exe");
                    if (File.Exists(rawCandidate))
                    {
                        resolvedStagingDir = stagedLocation;
                        stagedExePath = rawCandidate;
                        exeVisible = true;
                        break;
                    }
                    await Task.Delay(500, cancellationToken);
                }

                if (!exeVisible)
                {
                    // File.Exists returns false when NTFS/XVC denies metadata access outside the package context.
                    // Log directory presence and still proceed to BUGrockStageCopy inside Invoke-CommandInDesktopPackage.
                    Trace.WriteLine($"Warning: staged exe not directly visible to File.Exists ('{stagedExePath}'); attempting in-package copy anyway.");
                }

                cancellationToken.ThrowIfCancellationRequested();
                onStageProgress(VersionState.Decrypting, null, "Extracting decrypted Minecraft.Windows.exe...");

                string tempId = Guid.NewGuid().ToString("N");
                string tempExePath = Path.Combine(Path.GetTempPath(), $"BUGrock_MC_{tempId}.exe");
                string signalFile = tempExePath + ".done";
                string helperLogFile = Path.GetTempFileName();
                string finalExePath = Path.Combine(fullDestDir, "Minecraft.Windows.exe");

                try
                {
                    await InvokeStageCopyHelperAsync(
                        packageFamily,
                        helperExePath,
                        stagedExePath,
                        tempExePath,
                        helperLogFile,
                        signalFile,
                        cancellationToken);

                    Trace.WriteLine("Stage copy helper log: " + ReadFileWithRetry(helperLogFile));

                    if (!File.Exists(tempExePath))
                    {
                        string edition = isPreview ? "Minecraft Preview" : "Minecraft";
                        return new MsixvcExtractionOutcome(
                            false,
                            $"Could not extract Minecraft.Windows.exe from the staged package. Make sure your Microsoft account owns {edition} and has activated it via Microsoft Store.",
                            "Stage copy helper did not produce decrypted executable in time");
                    }

                    if (!HasValidPeHeader(tempExePath))
                    {
                        string diag = "unknown";
                        try
                        {
                            using var fs = new FileStream(tempExePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                            byte[] hdr = new byte[8];
                            int read = fs.Read(hdr, 0, hdr.Length);
                            diag = $"size={fs.Length} bytes, header=[{(read > 0 ? BitConverter.ToString(hdr, 0, read).Replace("-", " ") : "empty")}]";
                        }
                        catch (Exception diagEx)
                        {
                            diag = "readErr=" + diagEx.Message;
                        }
                        Trace.WriteLine($"Extracted executable failed PE header check ({diag}).");
                        if (promptOpenStoreForLicense != null && promptOpenStoreForLicense(isPreview))
                        {
                            try
                            {
                                string storeUri = isPreview
                                    ? $"ms-windows-store://pdp/?ProductId={StoreProductIdPreview}"
                                    : $"ms-windows-store://pdp/?ProductId={StoreProductIdRelease}";
                                Process.Start(new ProcessStartInfo { FileName = storeUri, UseShellExecute = true });
                            }
                            catch { }
                        }
                        return new MsixvcExtractionOutcome(false);
                    }

                    if (!PackageIntegrityVerifier.VerifyMicrosoftAuthenticode(tempExePath, out string sigError))
                    {
                        try { File.Delete(tempExePath); } catch { }
                        return new MsixvcExtractionOutcome(
                            false,
                            "Security verification failed on extracted Minecraft.Windows.exe: " + sigError,
                            "Authenticode verification failed");
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    onStageProgress(VersionState.Moving, null, "Finalizing instance files...");

                    try
                    {
                        if (string.Equals(Path.GetPathRoot(resolvedStagingDir), Path.GetPathRoot(fullDestDir), StringComparison.OrdinalIgnoreCase))
                        {
                            Directory.Move(resolvedStagingDir, fullDestDir);
                        }
                        else
                        {
                            var skipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { stagedExePath };
                            CopyDirectorySafeWithoutEfs(resolvedStagingDir, fullDestDir, skipped);
                        }

                        if (File.Exists(finalExePath)) File.Delete(finalExePath);
                        File.Move(tempExePath, finalExePath);
                    }
                    catch (Exception ex)
                    {
                        return new MsixvcExtractionOutcome(
                            false,
                            "Failed to move or copy staged game files into the instance folder.",
                            "Transfer from staged folder failed",
                            ex);
                    }
                }
                finally
                {
                    try { if (File.Exists(tempExePath)) File.Delete(tempExePath); } catch { }
                    try { if (File.Exists(signalFile)) File.Delete(signalFile); } catch { }
                    try { if (File.Exists(helperLogFile)) File.Delete(helperLogFile); } catch { }
                }

                await UnregisterFamilyAsync(packageFamily, skipBackup: true, cancellationToken: cancellationToken);
                stagedOnSystem = false;
                extractionSucceeded = true;
                return new MsixvcExtractionOutcome(true);
            }
            finally
            {
                if (stagedOnSystem && !extractionSucceeded)
                {
                    try
                    {
                        Trace.WriteLine("Rolling back incomplete staged MSIXVC package from system...");
                        await UnregisterFamilyAsync(packageFamily, skipBackup: true);
                    }
                    catch (Exception cleanupEx)
                    {
                        Trace.WriteLine("Rollback unregister warning: " + cleanupEx.Message);
                    }
                }
            }
        }

        private static bool ManifestRequiresBridgePatch(string manifestPath)
        {
            if (!File.Exists(manifestPath)) return false;
            try
            {
                XDocument doc = XDocument.Load(manifestPath);
                return doc.Descendants(AppxFoundationNs + "Application")
                    .Select(a => a.Attribute("Executable")?.Value)
                    .Any(val => !string.IsNullOrEmpty(val) && PatchableGdkExecutables.Contains(val));
            }
            catch
            {
                return false;
            }
        }

        public static void PatchGdkManifest(string manifestPath, string bridgeExeName)
        {
            XDocument doc = XDocument.Load(manifestPath);

            foreach (XElement app in doc.Descendants(AppxFoundationNs + "Application"))
            {
                XAttribute? execAttr = app.Attribute("Executable");
                if (execAttr != null && PatchableGdkExecutables.Contains(execAttr.Value))
                {
                    execAttr.Value = bridgeExeName;
                }
            }

            if (doc.Root != null)
            {
                foreach (XElement ext in doc.Root.Elements(AppxFoundationNs + "Extensions").ToList())
                {
                    ext.Remove();
                }
            }

            foreach (XElement cap in doc.Descendants(AppxFoundationNs + "Capabilities")
                         .Elements(AppxRestrictedCapsNs + "Capability")
                         .Where(c => string.Equals(c.Attribute("Name")?.Value, "customInstallActions", StringComparison.OrdinalIgnoreCase))
                         .ToList())
            {
                cap.Remove();
            }

            var writerSettings = new XmlWriterSettings
            {
                Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                Indent = true
            };
            using XmlWriter writer = XmlWriter.Create(manifestPath, writerSettings);
            doc.Save(writer);
        }

        private static bool BackupStoreLocalStateBeforeRemoval(string packageFamily, Func<string, bool>? confirmExistingBackup)
        {
            ApplicationData appData;
            try
            {
                appData = ApplicationDataManager.CreateForPackageFamily(packageFamily);
            }
            catch (FileNotFoundException)
            {
                return true;
            }

            string localFolderPath = appData.LocalFolder.Path;
            if (!Directory.Exists(localFolderPath)) return true;

            // If LocalState is already a BUGrock portable junction, simply detach the junction without moving portable instance data.
            var localDirInfo = new DirectoryInfo(localFolderPath);
            if ((localDirInfo.Attributes & System.IO.FileAttributes.ReparsePoint) != 0)
            {
                try { Directory.Delete(localFolderPath, recursive: false); } catch { }
                return true;
            }

            string tempBackupDir = Path.Combine(InstanceManager.Instance.BackupsDirectory, "TmpMinecraftLocalState");
            if (Directory.Exists(tempBackupDir))
            {
                string worldsDir = Path.Combine(tempBackupDir, "games", "com.mojang", "minecraftWorlds");
                int existingWorlds = Directory.Exists(worldsDir) ? Directory.GetDirectories(worldsDir).Length : 0;
                if (existingWorlds > 0)
                {
                    return confirmExistingBackup == null || confirmExistingBackup(tempBackupDir);
                }
                Directory.Delete(tempBackupDir, recursive: true);
            }

            Directory.CreateDirectory(InstanceManager.Instance.BackupsDirectory);
            if (string.Equals(Path.GetPathRoot(localFolderPath), Path.GetPathRoot(tempBackupDir), StringComparison.OrdinalIgnoreCase))
            {
                Directory.Move(localFolderPath, tempBackupDir);
            }
            else
            {
                CopyDirectorySafeWithoutEfs(localFolderPath, tempBackupDir, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                try { Directory.Delete(localFolderPath, recursive: true); } catch { }
            }
            return true;
        }

        private static async Task InvokeStageCopyHelperAsync(
            string packageFamily,
            string helperExePath,
            string sourceExe,
            string destExe,
            string logPath,
            string signalFile,
            CancellationToken cancellationToken)
        {
            static string EscapePsSingle(string input) => input.Replace("'", "''");
            string helperArgs = $"\"{EscapePsSingle(sourceExe)}\" \"{EscapePsSingle(destExe)}\" \"{EscapePsSingle(logPath)}\" \"{EscapePsSingle(signalFile)}\"";
            string psCommand = $"$ProgressPreference = 'SilentlyContinue'; Invoke-CommandInDesktopPackage -PackageFamilyName '{EscapePsSingle(packageFamily)}' -App Game -Command '{EscapePsSingle(helperExePath)}' -Args '{helperArgs}'";
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(psCommand));

            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -NonInteractive -EncodedCommand {encoded}",
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };

            int exitCode = 0;
            using Process? proc = Process.Start(psi);
            if (proc != null)
            {
                using var reg = cancellationToken.Register(() =>
                {
                    try { proc.Kill(); } catch { }
                });
                await proc.WaitForExitAsync(cancellationToken);
                string stdOut = await proc.StandardOutput.ReadToEndAsync();
                string stdErr = await proc.StandardError.ReadToEndAsync();
                exitCode = proc.ExitCode;
                if (!string.IsNullOrWhiteSpace(stdOut)) Trace.WriteLine("Invoke-CommandInDesktopPackage stdout: " + stdOut);
                if (exitCode != 0 && !string.IsNullOrWhiteSpace(stdErr)) Trace.WriteLine("Invoke-CommandInDesktopPackage stderr: " + stdErr);
            }

            // Invoke-CommandInDesktopPackage spawns the helper asynchronously inside the desktop package context;
            // wait up to 60 seconds for BUGrockStageCopy.exe to finish copying the ~130 MB executable and write signalFile.
            for (int tick = 0; tick < 600 && !File.Exists(signalFile); tick++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await Task.Delay(100, cancellationToken);
            }
        }

        private static void CopyDirectorySafeWithoutEfs(string sourceDir, string targetDir, HashSet<string> excludedFiles)
        {
            Directory.CreateDirectory(targetDir);

            foreach (string subDir in Directory.EnumerateDirectories(sourceDir, "*", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(sourceDir, subDir);
                Directory.CreateDirectory(Path.Combine(targetDir, rel));
            }

            List<string> filesToCopy = Directory
                .EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories)
                .Where(f => !excludedFiles.Contains(f))
                .ToList();

            Parallel.ForEach(
                filesToCopy,
                new ParallelOptions { MaxDegreeOfParallelism = 6 },
                srcFile =>
                {
                    string rel = Path.GetRelativePath(sourceDir, srcFile);
                    string destFile = Path.Combine(targetDir, rel);
                    InstanceManager.CopyFileSafeWithoutEfs(srcFile, destFile);
                });
        }

        private static string ReadFileWithRetry(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return string.Empty;
            for (int attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    using var reader = new StreamReader(fs);
                    return reader.ReadToEnd();
                }
                catch
                {
                    Thread.Sleep(80);
                }
            }
            return string.Empty;
        }
    }
}
