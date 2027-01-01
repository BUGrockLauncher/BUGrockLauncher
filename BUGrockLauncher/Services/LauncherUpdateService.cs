using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace BUGrockLauncher.Services
{
    public sealed record LauncherUpdateInfo(
        string TagName,
        System.Version ParsedVersion,
        string AssetName,
        string AssetDownloadUrl,
        string ChecksumUrl,
        long AssetSizeBytes,
        string ReleaseNotesSummary);

    public static class LauncherUpdateService
    {
        private const string LatestReleaseApiUrl = "https://api.github.com/repos/BUGrockLauncher/BUGrockLauncher/releases/latest";
        private const string LatestReleaseWebUrl = "https://github.com/BUGrockLauncher/BUGrockLauncher/releases/latest";
        private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(4);

        public static System.Version GetCurrentVersion()
        {
            System.Version? ver = Assembly.GetExecutingAssembly().GetName().Version;
            if (ver == null) return new System.Version(1, 0, 0);
            return new System.Version(ver.Major, Math.Max(0, ver.Minor), Math.Max(0, ver.Build));
        }

        public static bool IsLiteEdition()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            return File.Exists(Path.Combine(baseDir, "BUGrock_Launcher.runtimeconfig.json")) ||
                   File.Exists(Path.Combine(baseDir, "BUGrock_Launcher.dll"));
        }

        public static string BuildExpectedAssetName(string tagName, bool isLite)
        {
            return isLite
                ? $"BUGrock-Launcher-{tagName}-Lite-win-x64.zip"
                : $"BUGrock-Launcher-{tagName}-Full-Standalone-win-x64.zip";
        }

        public static async Task<LauncherUpdateInfo?> CheckForUpdateAsync(CancellationToken cancellationToken = default)
        {
            System.Version currentVer = GetCurrentVersion();
            bool isLite = IsLiteEdition();

            using var timeoutCts = new CancellationTokenSource(CheckTimeout);
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

            try
            {
                using var http = new HttpClient { Timeout = CheckTimeout };
                http.DefaultRequestHeaders.UserAgent.ParseAdd($"BUGrockLauncher/{currentVer}");
                http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

                using HttpResponseMessage resp = await http.GetAsync(LatestReleaseApiUrl, linkedCts.Token);
                if (resp.IsSuccessStatusCode)
                {
                    string json = await resp.Content.ReadAsStringAsync(linkedCts.Token);
                    LauncherUpdateInfo? apiUpdate = ParseLatestReleaseJson(json, currentVer, isLite);
                    if (apiUpdate != null) return apiUpdate;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"GitHub API update check fallback ({ex.Message})");
            }

            // Fallback: inspect releases/latest redirect without consuming GitHub API rate limit
            try
            {
                using var handler = new HttpClientHandler { AllowAutoRedirect = false };
                using var http = new HttpClient(handler) { Timeout = CheckTimeout };
                http.DefaultRequestHeaders.UserAgent.ParseAdd($"BUGrockLauncher/{currentVer}");

                using var req = new HttpRequestMessage(HttpMethod.Head, LatestReleaseWebUrl);
                using HttpResponseMessage resp = await http.SendAsync(req, linkedCts.Token);
                Uri? location = resp.Headers.Location;
                if (location != null)
                {
                    string locStr = location.ToString();
                    int tagIdx = locStr.LastIndexOf("/tag/", StringComparison.OrdinalIgnoreCase);
                    if (tagIdx >= 0)
                    {
                        string tagName = locStr.Substring(tagIdx + 5).Trim('/');
                        if (TryParseTagVersion(tagName, out System.Version? parsedVer) && parsedVer! > currentVer)
                        {
                            string assetName = BuildExpectedAssetName(tagName, isLite);
                            string dlBase = $"https://github.com/BUGrockLauncher/BUGrockLauncher/releases/download/{tagName}/";
                            return new LauncherUpdateInfo(
                                tagName,
                                parsedVer,
                                assetName,
                                dlBase + assetName,
                                dlBase + "SHA256SUMS.txt",
                                0,
                                string.Empty);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Update check skipped: {ex.Message}");
            }

            return null;
        }

        public static LauncherUpdateInfo? ParseLatestReleaseJson(string json, System.Version currentVer, bool isLite)
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            if (root.TryGetProperty("draft", out JsonElement draftEl) && draftEl.ValueKind == JsonValueKind.True) return null;
            if (root.TryGetProperty("prerelease", out JsonElement preEl) && preEl.ValueKind == JsonValueKind.True) return null;

            string? tagName = root.TryGetProperty("tag_name", out JsonElement tagEl) ? tagEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(tagName) || !TryParseTagVersion(tagName, out System.Version? latestVer) || latestVer! <= currentVer)
            {
                return null;
            }

            string expectedAsset = BuildExpectedAssetName(tagName, isLite);
            string? assetUrl = null;
            long assetSize = 0;
            string? checksumUrl = null;

            if (root.TryGetProperty("assets", out JsonElement assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement asset in assetsEl.EnumerateArray())
                {
                    string? name = asset.TryGetProperty("name", out JsonElement nEl) ? nEl.GetString() : null;
                    string? url = asset.TryGetProperty("browser_download_url", out JsonElement uEl) ? uEl.GetString() : null;
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url)) continue;

                    if (string.Equals(name, expectedAsset, StringComparison.OrdinalIgnoreCase))
                    {
                        assetUrl = url;
                        if (asset.TryGetProperty("size", out JsonElement sEl) && sEl.TryGetInt64(out long sz))
                        {
                            assetSize = sz;
                        }
                    }
                    else if (string.Equals(name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                    {
                        checksumUrl = url;
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(assetUrl)) return null;

            string rawBody = root.TryGetProperty("body", out JsonElement bodyEl) ? (bodyEl.GetString() ?? string.Empty) : string.Empty;
            string summary = SummarizeReleaseNotes(rawBody);

            return new LauncherUpdateInfo(
                tagName,
                latestVer,
                expectedAsset,
                assetUrl,
                checksumUrl ?? string.Empty,
                assetSize,
                summary);
        }

        public static bool TryParseTagVersion(string? tagName, [NotNullWhen(true)] out System.Version? parsed)
        {
            parsed = null;
            if (string.IsNullOrWhiteSpace(tagName)) return false;
            string cleaned = tagName.Trim().TrimStart('v', 'V');
            int dashIdx = cleaned.IndexOf('-');
            if (dashIdx > 0) cleaned = cleaned.Substring(0, dashIdx);
            if (!System.Version.TryParse(cleaned, out System.Version? v) || v == null) return false;
            parsed = new System.Version(v.Major, Math.Max(0, v.Minor), Math.Max(0, v.Build));
            return true;
        }

        public static async Task DownloadVerifyAndLaunchUpdaterAsync(
            LauncherUpdateInfo update,
            Action<string, int> onProgress,
            CancellationToken cancellationToken = default)
        {
            string stageRoot = Path.Combine(Path.GetTempPath(), $"BUGrockUpdate_{update.TagName}_{Guid.NewGuid():N}");
            string zipPath = Path.Combine(stageRoot, update.AssetName);
            string extractedDir = Path.Combine(stageRoot, "extracted");
            string scriptPath = Path.Combine(stageRoot, "apply_update.ps1");

            Directory.CreateDirectory(stageRoot);

            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd($"BUGrockLauncher/{GetCurrentVersion()}");

                onProgress($"Downloading {update.TagName}...", 0);
                using (HttpResponseMessage resp = await http.GetAsync(update.AssetDownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
                {
                    resp.EnsureSuccessStatusCode();
                    long total = resp.Content.Headers.ContentLength ?? update.AssetSizeBytes;

                    await using Stream src = await resp.Content.ReadAsStreamAsync(cancellationToken);
                    await using var dst = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None, 131072, useAsync: true);

                    byte[] buf = new byte[131072];
                    long downloaded = 0;
                    int read;
                    int lastPct = -1;
                    while ((read = await src.ReadAsync(buf.AsMemory(0, buf.Length), cancellationToken)) > 0)
                    {
                        await dst.WriteAsync(buf.AsMemory(0, read), cancellationToken);
                        downloaded += read;
                        int pct = total > 0 ? (int)Math.Clamp(downloaded * 100L / total, 0, 100) : 0;
                        if (pct != lastPct)
                        {
                            lastPct = pct;
                            onProgress($"Downloading {update.TagName}... {pct}%", pct);
                        }
                    }
                }

                if (!string.IsNullOrWhiteSpace(update.ChecksumUrl))
                {
                    onProgress("Verifying SHA-256 checksum...", 100);
                    string sumsText = await http.GetStringAsync(update.ChecksumUrl, cancellationToken);
                    string? expectedHex = FindChecksumForFile(sumsText, update.AssetName);
                    if (!string.IsNullOrWhiteSpace(expectedHex))
                    {
                        VerifySha256HexOrThrow(zipPath, expectedHex);
                    }
                }

                onProgress("Preparing update files...", 100);
                ZipFile.ExtractToDirectory(zipPath, extractedDir, overwriteFiles: true);

                string targetDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string targetExe = Path.Combine(targetDir, "BUGrock_Launcher.exe");
                int pid = Process.GetCurrentProcess().Id;

                string psScript =
                    "param()\n" +
                    $"$pidToWait = {pid}\n" +
                    $"$src = '{EscapePsSingle(extractedDir)}'\n" +
                    $"$dst = '{EscapePsSingle(targetDir)}'\n" +
                    $"$exe = '{EscapePsSingle(targetExe)}'\n" +
                    $"$stage = '{EscapePsSingle(stageRoot)}'\n" +
                    "try { Wait-Process -Id $pidToWait -Timeout 20 -ErrorAction SilentlyContinue } catch {}\n" +
                    "Start-Sleep -Milliseconds 600\n" +
                    "for ($i = 0; $i -lt 10; $i++) {\n" +
                    "    try {\n" +
                    "        Copy-Item -Path \"$src\\*\" -Destination $dst -Recurse -Force -ErrorAction Stop\n" +
                    "        break\n" +
                    "    } catch {\n" +
                    "        Start-Sleep -Milliseconds 500\n" +
                    "    }\n" +
                    "}\n" +
                    "Start-Process -FilePath $exe -WorkingDirectory $dst\n" +
                    "Remove-Item -Path $stage -Recurse -Force -ErrorAction SilentlyContinue\n";

                await File.WriteAllTextAsync(scriptPath, psScript, new UTF8Encoding(false), cancellationToken);

                Process.Start(new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
                    CreateNoWindow = true,
                    UseShellExecute = false
                });
            }
            catch
            {
                try { Directory.Delete(stageRoot, recursive: true); } catch { }
                throw;
            }
        }

        private static string? FindChecksumForFile(string sumsContent, string fileName)
        {
            foreach (string rawLine in sumsContent.Split('\n'))
            {
                string line = rawLine.Trim();
                if (string.IsNullOrEmpty(line)) continue;
                string[] parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && string.Equals(parts[1], fileName, StringComparison.OrdinalIgnoreCase))
                {
                    return parts[0].Trim();
                }
            }
            return null;
        }

        private static void VerifySha256HexOrThrow(string filePath, string expectedHex)
        {
            byte[] expected = Convert.FromHexString(expectedHex);
            byte[] actual;
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 131072))
            {
                actual = SHA256.HashData(fs);
            }
            if (!CryptographicOperations.FixedTimeEquals(actual, expected))
            {
                throw new InvalidDataException("Update package failed SHA-256 verification and was rejected.");
            }
        }

        private static string SummarizeReleaseNotes(string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return string.Empty;
            var bullets = new List<string>();
            foreach (string raw in body.Replace("\r\n", "\n").Split('\n'))
            {
                string line = raw.Trim();
                if (line.StartsWith("---")) break;
                if (line.StartsWith("- "))
                {
                    string clean = line.Replace("**", string.Empty).Replace("`", string.Empty);
                    bullets.Add(clean);
                    if (bullets.Count >= 4) break;
                }
            }
            return string.Join("\n", bullets);
        }

        private static string EscapePsSingle(string input) => input.Replace("'", "''");
    }
}
