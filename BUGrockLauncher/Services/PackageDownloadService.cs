using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using BUGrockLauncher.Helpers;
using Microsoft.Win32.SafeHandles;

namespace BUGrockLauncher.Services
{
    public sealed class PackageIdentityException : ArgumentException
    {
        public PackageIdentityException(string? message = null)
            : base(message ?? "Requested package update identity could not be resolved.")
        {
        }
    }

    public delegate void PackageTransferProgress(long bytesTransferred, long? totalBytes);

    public sealed record DownloadResumeContext(
        string VersionName,
        int VersionType,
        int PackageType,
        string ChosenInstanceName,
        string ChosenGameDirectory);

    public sealed record PendingDownloadInfo(
        string DestinationPath,
        string PartPath,
        string StatePath,
        string VersionName,
        int VersionType,
        int PackageType,
        string ChosenInstanceName,
        string ChosenGameDirectory,
        long DownloadedBytes,
        long TotalBytes);

    public sealed class PackageDownloadService
    {
        private const int TransferBufferBytes = 256 * 1024;
        private const int MaxConcurrentWorkers = 4;
        private const long WorkChunkSizeBytes = 16L * 1024 * 1024; // 16 MB work-stealing chunks
        private const long MinSegmentedFileSize = 16L * 1024 * 1024; // 16 MB
        private const int MaxChunkRetries = 4;
        private static readonly TimeSpan ReadStallTimeout = TimeSpan.FromSeconds(12);
        private static readonly TimeSpan StoreQueryTimeout = TimeSpan.FromSeconds(25);

        private static readonly HttpClient SharedTransferClient = CreateTransferClient();

        private readonly MicrosoftStoreClient _storeClient = new();

        private sealed class DownloadSegmentState
        {
            public long StartOffset { get; set; }
            public long EndOffset { get; set; }
            public long Cursor { get; set; }
        }

        private sealed class DownloadResumeState
        {
            public long TotalBytes { get; set; }
            public string? ExpectedDigest { get; set; }
            public string? DestinationPath { get; set; }
            public string? VersionName { get; set; }
            public int VersionType { get; set; }
            public int PackageType { get; set; }
            public string? ChosenInstanceName { get; set; }
            public string? ChosenGameDirectory { get; set; }
            public List<DownloadSegmentState> Segments { get; set; } = new();
        }

        private static HttpClient CreateTransferClient()
        {
            var handler = new SocketsHttpHandler
            {
                MaxConnectionsPerServer = 8,
                PooledConnectionLifetime = TimeSpan.FromMinutes(10),
                ConnectTimeout = TimeSpan.FromSeconds(15),
                AutomaticDecompression = DecompressionMethods.None
            };
            var client = new HttpClient(handler)
            {
                Timeout = Timeout.InfiniteTimeSpan
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("BUGrockLauncher/1.2");
            return client;
        }

        public void AuthenticateUserSession()
        {
            string ticket = MicrosoftAccountTokenService.AcquireWindowsUpdateTicket();
            _storeClient.SetUserAuthTicket(ticket);
        }

        public async Task DownloadAppxAsync(
            string updateId,
            string revisionNumber,
            string destinationPath,
            PackageTransferProgress progress,
            CancellationToken cancellationToken,
            DownloadResumeContext? resumeContext = null)
        {
            StorePackageLocation? target = await ResolveAppxPackageLocationAsync(updateId, revisionNumber, cancellationToken);
            if (target == null || string.IsNullOrWhiteSpace(target.Url))
            {
                throw new PackageIdentityException();
            }

            Trace.WriteLine($"Resolved UWP package location (FileDigest present: {!string.IsNullOrWhiteSpace(target.FileDigest)}): {target.Url}");
            await DownloadSegmentedOrFallbackAsync(target.Url, destinationPath, target.FileDigest, resumeContext, progress, cancellationToken);
        }

        public async Task DownloadMsixvcAsync(
            IReadOnlyList<string> candidateUrls,
            string destinationPath,
            PackageTransferProgress progress,
            CancellationToken cancellationToken,
            DownloadResumeContext? resumeContext = null)
        {
            if (candidateUrls == null || candidateUrls.Count == 0)
            {
                throw new PackageIdentityException("No MSIXVC download mirrors were supplied.");
            }

            Exception? lastFailure = null;
            for (int idx = 0; idx < candidateUrls.Count; idx++)
            {
                string mirrorUrl = candidateUrls[idx];
                if (string.IsNullOrWhiteSpace(mirrorUrl)) continue;

                try
                {
                    Trace.WriteLine($"Downloading MSIXVC from mirror ({idx + 1}/{candidateUrls.Count}): {mirrorUrl}");
                    await DownloadSegmentedOrFallbackAsync(mirrorUrl, destinationPath, expectedDigest: null, resumeContext, progress, cancellationToken);
                    return;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    lastFailure = ex;
                    Trace.WriteLine($"Mirror {idx + 1} failed ({mirrorUrl}): {ex.Message}");
                }
            }

            if (lastFailure != null)
            {
                throw lastFailure;
            }

            throw new PackageIdentityException("All MSIXVC mirrors failed.");
        }

        public static IReadOnlyList<PendingDownloadInfo> FindPendingDownloads(string packagesDirectory)
        {
            var results = new List<PendingDownloadInfo>();
            if (string.IsNullOrWhiteSpace(packagesDirectory) || !Directory.Exists(packagesDirectory))
            {
                return results;
            }

            foreach (string statePath in Directory.EnumerateFiles(packagesDirectory, "*.download.state.json"))
            {
                try
                {
                    string prefix = statePath.Substring(0, statePath.Length - ".download.state.json".Length);
                    string partPath = prefix + ".download.part";
                    if (!File.Exists(partPath)) continue;

                    var state = JsonSerializer.Deserialize<DownloadResumeState>(File.ReadAllText(statePath));
                    if (state == null || string.IsNullOrWhiteSpace(state.VersionName) || state.TotalBytes <= 0 || state.Segments.Count == 0)
                    {
                        continue;
                    }

                    if (new FileInfo(partPath).Length != state.TotalBytes) continue;

                    long downloaded = state.Segments.Sum(s => Math.Max(0, s.Cursor - s.StartOffset));
                    string destPath = string.IsNullOrWhiteSpace(state.DestinationPath) ? prefix : state.DestinationPath;
                    int resolvedPkgType = destPath.EndsWith(".msixvc", StringComparison.OrdinalIgnoreCase)
                        ? 1
                        : (destPath.EndsWith(".appx", StringComparison.OrdinalIgnoreCase) ? 0 : state.PackageType);

                    results.Add(new PendingDownloadInfo(
                        DestinationPath: destPath,
                        PartPath: partPath,
                        StatePath: statePath,
                        VersionName: state.VersionName,
                        VersionType: state.VersionType,
                        PackageType: resolvedPkgType,
                        ChosenInstanceName: string.IsNullOrWhiteSpace(state.ChosenInstanceName) ? state.VersionName : state.ChosenInstanceName,
                        ChosenGameDirectory: state.ChosenGameDirectory ?? string.Empty,
                        DownloadedBytes: Math.Min(downloaded, state.TotalBytes),
                        TotalBytes: state.TotalBytes));
                }
                catch
                {
                }
            }

            return results;
        }

        public static void DeletePendingDownload(string? destinationPath)
        {
            if (string.IsNullOrWhiteSpace(destinationPath)) return;
            CleanupPartialFiles(destinationPath + ".download.part", destinationPath + ".download.state.json");
        }

        private async Task<StorePackageLocation?> ResolveAppxPackageLocationAsync(
            string updateId,
            string revisionNumber,
            CancellationToken cancellationToken)
        {
            using var queryTimeout = new CancellationTokenSource(StoreQueryTimeout);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, queryTimeout.Token);

            try
            {
                IReadOnlyList<StorePackageLocation> locations =
                    await _storeClient.QueryFileLocationsAsync(SharedTransferClient, updateId, revisionNumber, linked.Token);

                Trace.WriteLine($"MicrosoftStoreClient resolved {locations.Count} location(s) for {updateId} rev {revisionNumber}.");

                return locations.FirstOrDefault(loc => IsMicrosoftDeliveryHost(loc.Url));
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException("Timed out waiting for Windows Update package resolution.");
            }
        }

        private static bool IsMicrosoftDeliveryHost(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)) return false;
            return string.Equals(uri.Host, "dl.delivery.mp.microsoft.com", StringComparison.OrdinalIgnoreCase) ||
                   uri.Host.EndsWith(".dl.delivery.mp.microsoft.com", StringComparison.OrdinalIgnoreCase);
        }

        private static async Task<(bool SupportsRanges, long? ContentLength)> ProbeRangeSupportAsync(
            string sourceUrl,
            CancellationToken cancellationToken)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, sourceUrl);
                req.Headers.Range = new RangeHeaderValue(0, 0);

                using HttpResponseMessage resp = await SharedTransferClient.SendAsync(
                    req,
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken);

                if (resp.StatusCode == HttpStatusCode.PartialContent)
                {
                    long? total = resp.Content.Headers.ContentRange?.Length;
                    return (total.HasValue && total.Value > 0, total);
                }

                if (resp.IsSuccessStatusCode)
                {
                    bool acceptBytes = resp.Headers.AcceptRanges.Any(r =>
                        string.Equals(r, "bytes", StringComparison.OrdinalIgnoreCase));
                    return (acceptBytes && resp.Content.Headers.ContentLength.HasValue, resp.Content.Headers.ContentLength);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Range probe failed, falling back to single-stream download: {ex.Message}");
            }

            return (false, null);
        }

        private static async Task DownloadSegmentedOrFallbackAsync(
            string sourceUrl,
            string destinationPath,
            string? expectedDigest,
            DownloadResumeContext? resumeContext,
            PackageTransferProgress progress,
            CancellationToken cancellationToken)
        {
            string? parentDir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            string partPath = destinationPath + ".download.part";
            string statePath = destinationPath + ".download.state.json";
            bool promoted = false;
            bool deletePartOnFailure = false;

            try
            {
                var (supportsRanges, totalLength) = await ProbeRangeSupportAsync(sourceUrl, cancellationToken);

                if (supportsRanges && totalLength.HasValue && totalLength.Value >= MinSegmentedFileSize)
                {
                    await DownloadSegmentedWithResumeAsync(sourceUrl, destinationPath, partPath, statePath, totalLength.Value, expectedDigest, resumeContext, progress, cancellationToken);
                }
                else
                {
                    deletePartOnFailure = true;
                    Trace.WriteLine("Starting single-stream download (server did not advertise byte ranges or file is small).");
                    await DownloadSingleStreamToFileAsync(sourceUrl, partPath, progress, cancellationToken);
                }

                if (!string.IsNullOrWhiteSpace(expectedDigest))
                {
                    try
                    {
                        PackageIntegrityVerifier.VerifyFileDigestOrThrow(partPath, expectedDigest);
                        Trace.WriteLine("APPX cryptographic FileDigest verification succeeded.");
                    }
                    catch
                    {
                        deletePartOnFailure = true;
                        throw;
                    }
                }

                File.Move(partPath, destinationPath, overwrite: true);
                try { if (File.Exists(statePath)) File.Delete(statePath); } catch { }
                promoted = true;
            }
            finally
            {
                if (!promoted && deletePartOnFailure)
                {
                    CleanupPartialFiles(partPath, statePath);
                }
            }
        }

        private static DownloadResumeState? TryLoadResumeState(string partPath, string statePath, long totalBytes, string? expectedDigest)
        {
            try
            {
                if (!File.Exists(partPath) || !File.Exists(statePath)) return null;
                if (new FileInfo(partPath).Length != totalBytes) return null;

                var state = JsonSerializer.Deserialize<DownloadResumeState>(File.ReadAllText(statePath));
                if (state == null || state.TotalBytes != totalBytes || state.Segments.Count == 0) return null;
                if (!string.IsNullOrWhiteSpace(expectedDigest) &&
                    !string.IsNullOrWhiteSpace(state.ExpectedDigest) &&
                    !string.Equals(state.ExpectedDigest, expectedDigest, StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                foreach (DownloadSegmentState seg in state.Segments)
                {
                    if (seg.StartOffset < 0 || seg.EndOffset >= totalBytes || seg.Cursor < seg.StartOffset || seg.Cursor > seg.EndOffset + 1)
                    {
                        return null;
                    }
                }

                return state;
            }
            catch
            {
                return null;
            }
        }

        private static DownloadResumeState CreateFreshResumeState(
            long totalBytes,
            string? expectedDigest,
            string destinationPath,
            DownloadResumeContext? ctx)
        {
            var state = new DownloadResumeState
            {
                TotalBytes = totalBytes,
                ExpectedDigest = expectedDigest,
                DestinationPath = destinationPath,
                VersionName = ctx?.VersionName,
                VersionType = ctx?.VersionType ?? 0,
                PackageType = ctx?.PackageType ?? 0,
                ChosenInstanceName = ctx?.ChosenInstanceName,
                ChosenGameDirectory = ctx?.ChosenGameDirectory
            };

            for (long start = 0; start < totalBytes; start += WorkChunkSizeBytes)
            {
                long end = Math.Min(totalBytes - 1, start + WorkChunkSizeBytes - 1);
                state.Segments.Add(new DownloadSegmentState
                {
                    StartOffset = start,
                    EndOffset = end,
                    Cursor = start
                });
            }

            return state;
        }

        private static void SaveResumeStateAtomic(string statePath, DownloadResumeState state, object stateLock)
        {
            string json;
            lock (stateLock)
            {
                json = JsonSerializer.Serialize(state);
            }

            string tmp = statePath + ".tmp";
            try
            {
                File.WriteAllText(tmp, json);
                File.Move(tmp, statePath, overwrite: true);
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        private static async Task DownloadSegmentedWithResumeAsync(
            string sourceUrl,
            string destinationPath,
            string partPath,
            string statePath,
            long totalBytes,
            string? expectedDigest,
            DownloadResumeContext? resumeContext,
            PackageTransferProgress progress,
            CancellationToken cancellationToken)
        {
            DownloadResumeState? existingState = TryLoadResumeState(partPath, statePath, totalBytes, expectedDigest);
            bool isResuming = existingState != null;
            DownloadResumeState state = existingState ?? CreateFreshResumeState(totalBytes, expectedDigest, destinationPath, resumeContext);
            if (isResuming && resumeContext != null)
            {
                state.DestinationPath = destinationPath;
                state.VersionName = resumeContext.VersionName;
                state.VersionType = resumeContext.VersionType;
                state.PackageType = resumeContext.PackageType;
                state.ChosenInstanceName = resumeContext.ChosenInstanceName;
                state.ChosenGameDirectory = resumeContext.ChosenGameDirectory;
            }

            long initialTransferred = state.Segments.Sum(s => s.Cursor - s.StartOffset);
            var pendingQueue = new ConcurrentQueue<DownloadSegmentState>(state.Segments.Where(s => s.Cursor <= s.EndOffset));

            if (isResuming)
            {
                Trace.WriteLine($"Resuming download ({MaxConcurrentWorkers} workers, {pendingQueue.Count} chunks left) from {initialTransferred / (1024.0 * 1024.0):F1} MB / {totalBytes / (1024.0 * 1024.0):F1} MB.");
            }
            else
            {
                Trace.WriteLine($"Starting {MaxConcurrentWorkers}-worker chunked download ({state.Segments.Count} chunks, {totalBytes / (1024.0 * 1024.0):F1} MB).");
            }

            long totalTransferred = initialTransferred;
            long lastReportTicks = Environment.TickCount64;
            object stateLock = new();

            progress(totalTransferred, totalBytes);

            using SafeFileHandle fileHandle = File.OpenHandle(
                partPath,
                isResuming ? FileMode.Open : FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                FileOptions.Asynchronous | FileOptions.RandomAccess,
                preallocationSize: isResuming ? 0 : totalBytes);

            if (!isResuming)
            {
                RandomAccess.SetLength(fileHandle, totalBytes);
                SaveResumeStateAtomic(statePath, state, stateLock);
            }

            using var stateSaverCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            Task stateSaverTask = Task.Run(async () =>
            {
                try
                {
                    using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
                    while (await timer.WaitForNextTickAsync(stateSaverCts.Token))
                    {
                        SaveResumeStateAtomic(statePath, state, stateLock);
                    }
                }
                catch (OperationCanceledException)
                {
                }
            }, CancellationToken.None);

            try
            {
                int workerCount = Math.Min(MaxConcurrentWorkers, Math.Max(1, pendingQueue.Count));
                var workers = new Task[workerCount];
                for (int w = 0; w < workerCount; w++)
                {
                    workers[w] = RunChunkWorkerAsync(
                        sourceUrl,
                        fileHandle,
                        pendingQueue,
                        stateLock,
                        delta =>
                        {
                            long current = Interlocked.Add(ref totalTransferred, delta);
                            long now = Environment.TickCount64;
                            long prev = Interlocked.Read(ref lastReportTicks);
                            if (current >= totalBytes || (now - prev >= 100 && Interlocked.CompareExchange(ref lastReportTicks, now, prev) == prev))
                            {
                                progress(current, totalBytes);
                            }
                        },
                        cancellationToken);
                }

                await Task.WhenAll(workers);
                RandomAccess.FlushToDisk(fileHandle);
                progress(totalBytes, totalBytes);
            }
            finally
            {
                stateSaverCts.Cancel();
                try { await stateSaverTask; } catch { }
                SaveResumeStateAtomic(statePath, state, stateLock);
            }
        }

        private static async Task RunChunkWorkerAsync(
            string sourceUrl,
            SafeFileHandle fileHandle,
            ConcurrentQueue<DownloadSegmentState> queue,
            object stateLock,
            Action<int> onBytesWritten,
            CancellationToken cancellationToken)
        {
            byte[] buffer = new byte[TransferBufferBytes];
            while (queue.TryDequeue(out DownloadSegmentState? chunk))
            {
                cancellationToken.ThrowIfCancellationRequested();
                await DownloadChunkWithRetryAsync(sourceUrl, fileHandle, chunk, stateLock, buffer, onBytesWritten, cancellationToken);
            }
        }

        private static async Task DownloadChunkWithRetryAsync(
            string sourceUrl,
            SafeFileHandle fileHandle,
            DownloadSegmentState chunk,
            object stateLock,
            byte[] buffer,
            Action<int> onBytesWritten,
            CancellationToken cancellationToken)
        {
            long cursor;
            lock (stateLock)
            {
                cursor = chunk.Cursor;
            }

            if (cursor > chunk.EndOffset) return;

            for (int attempt = 1; attempt <= MaxChunkRetries; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (cursor > chunk.EndOffset) return;

                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, sourceUrl);
                    req.Headers.Range = new RangeHeaderValue(cursor, chunk.EndOffset);

                    using var connectTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                    using var connectLinked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, connectTimeout.Token);

                    using HttpResponseMessage resp = await SharedTransferClient.SendAsync(
                        req,
                        HttpCompletionOption.ResponseHeadersRead,
                        connectLinked.Token);

                    if (resp.StatusCode != HttpStatusCode.PartialContent && cursor > chunk.StartOffset)
                    {
                        throw new HttpRequestException($"Expected 206 Partial Content for range resume, got {(int)resp.StatusCode}.");
                    }
                    resp.EnsureSuccessStatusCode();

                    await using Stream stream = await resp.Content.ReadAsStreamAsync(cancellationToken);
                    while (cursor <= chunk.EndOffset)
                    {
                        int maxToRead = (int)Math.Min(buffer.Length, (chunk.EndOffset - cursor) + 1);

                        using var readTimeout = new CancellationTokenSource(ReadStallTimeout);
                        using var readLinked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, readTimeout.Token);

                        int read = await stream.ReadAsync(buffer.AsMemory(0, maxToRead), readLinked.Token);
                        if (read == 0) break;

                        await RandomAccess.WriteAsync(fileHandle, buffer.AsMemory(0, read), cursor, cancellationToken);
                        cursor += read;
                        lock (stateLock)
                        {
                            chunk.Cursor = cursor;
                        }
                        onBytesWritten(read);
                    }

                    if (cursor > chunk.EndOffset) return;
                    throw new IOException($"Chunk stream ended early at offset {cursor} (expected {chunk.EndOffset + 1}).");
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (attempt < MaxChunkRetries)
                {
                    Trace.WriteLine($"Chunk [{chunk.StartOffset}-{chunk.EndOffset}] retry {attempt}/{MaxChunkRetries}: {ex.Message}");
                    await Task.Delay(300 * attempt, cancellationToken);
                }
            }

            throw new IOException($"Chunk [{chunk.StartOffset}-{chunk.EndOffset}] failed after {MaxChunkRetries} attempts.");
        }

        private static async Task DownloadSingleStreamToFileAsync(
            string sourceUrl,
            string partPath,
            PackageTransferProgress progress,
            CancellationToken cancellationToken)
        {
            using HttpResponseMessage response = await SharedTransferClient.GetAsync(
                sourceUrl,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);

            response.EnsureSuccessStatusCode();
            long? totalBytes = response.Content.Headers.ContentLength;
            progress(0, totalBytes);

            await using Stream networkStream = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using FileStream fileStream = new(
                partPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                TransferBufferBytes,
                useAsync: true);

            byte[] buffer = new byte[TransferBufferBytes];
            long written = 0;
            int bytesRead;

            while ((bytesRead = await networkStream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)) > 0)
            {
                await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
                written += bytesRead;
                progress(written, totalBytes);
            }
        }

        private static void CleanupPartialFiles(string partPath, string statePath)
        {
            try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
            try { if (File.Exists(statePath)) File.Delete(statePath); } catch { }
        }
    }
}
