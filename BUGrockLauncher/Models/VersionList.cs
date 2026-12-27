using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using BUGrockLauncher.Helpers;
using Version = BUGrockLauncher.Models.Version;

namespace BUGrockLauncher.Models
{
    public sealed class VersionList : ObservableCollection<Version>
    {
        private const string GdkManifestMarker = "MicrosoftGame.Config";
        private const string EmbeddedUwpCatalogResource = "BUGrockLauncher.versions_uwp.json";
        private const string EmbeddedGdkCatalogResource = "BUGrockLauncher.versions_gdk.json";

        private static readonly HttpClient SharedHttpClient = CreateHttpClient();

        private readonly string _uwpCachePath;
        private readonly string _gdkCachePath;
        private readonly string _importedRoot;
        private readonly ICommonVersionCommands _commands;
        private readonly PropertyChangedEventHandler _itemPropertyChanged;
        private readonly HashSet<string> _trackedKeys = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<(string Name, PackageType PackageType, VersionType VersionType)> _preservedActiveCatalogKeys = new();

        public string VersionsApiUWP { get; set; }
        public string VersionsApiGDK { get; set; }
        public string FallbackApiUWP { get; set; }
        public string FallbackApiGDK { get; set; }

        public VersionList(
            string uwpCachePath,
            string importedRoot,
            string uwpEndpoint,
            ICommonVersionCommands commands,
            PropertyChangedEventHandler itemPropertyChanged,
            string gdkCachePath,
            string gdkEndpoint,
            string? uwpFallbackEndpoint = null,
            string? gdkFallbackEndpoint = null)
        {
            _uwpCachePath = uwpCachePath;
            _gdkCachePath = gdkCachePath;
            _importedRoot = importedRoot;
            VersionsApiUWP = uwpEndpoint;
            VersionsApiGDK = gdkEndpoint;
            FallbackApiUWP = uwpFallbackEndpoint ?? AppConfig.VersionsApiUwpFallback;
            FallbackApiGDK = gdkFallbackEndpoint ?? AppConfig.VersionsApiGdkFallback;
            _commands = commands;
            _itemPropertyChanged = itemPropertyChanged;
            CollectionChanged += HandleCollectionMutation;
        }

        private static HttpClient CreateHttpClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("BUGrockLauncher/1.2");
            return client;
        }

        private void HandleCollectionMutation(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.Action == NotifyCollectionChangedAction.Reset)
            {
                foreach (var entry in this)
                {
                    entry.PropertyChanged -= _itemPropertyChanged;
                    entry.PropertyChanged += _itemPropertyChanged;
                }
                return;
            }

            if (e.OldItems != null)
            {
                foreach (var oldItem in e.OldItems)
                {
                    if (oldItem is Version v) v.PropertyChanged -= _itemPropertyChanged;
                }
            }

            if (e.NewItems != null)
            {
                foreach (var newItem in e.NewItems)
                {
                    if (newItem is Version v) v.PropertyChanged += _itemPropertyChanged;
                }
            }
        }

        public void AddRange(IEnumerable<Version> entries)
        {
            CheckReentrancy();
            foreach (var entry in entries)
            {
                entry.PropertyChanged += _itemPropertyChanged;
                Items.Add(entry);
            }
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }

        public void PrepareForReload()
        {
            var preserved = this.Where(v => v.VersionType == VersionType.Imported || v.IsStateChanging).ToList();
            _trackedKeys.Clear();
            _preservedActiveCatalogKeys.Clear();

            foreach (var item in preserved)
            {
                if (item.VersionType == VersionType.Imported)
                {
                    _trackedKeys.Add(BuildImportedKey(item.GameDirectory));
                }
                else
                {
                    _trackedKeys.Add(item.Name);
                    if (!item.IsInstance)
                    {
                        _preservedActiveCatalogKeys.Add((item.Name, item.PackageType, item.VersionType));
                    }
                }
            }

            Items.Clear();
            foreach (var item in preserved)
            {
                Items.Add(item);
            }

            OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }

        public async Task LoadImported()
        {
            string[] dirs = await Task.Run(() =>
                Directory.Exists(_importedRoot) ? Directory.GetDirectories(_importedRoot) : Array.Empty<string>());

            foreach (string dir in dirs)
            {
                if (_trackedKeys.Add(BuildImportedKey(dir)))
                {
                    PackageType pkgType = File.Exists(Path.Combine(dir, GdkManifestMarker))
                        ? PackageType.GDK
                        : PackageType.UWP;
                    AddEntry(Path.GetFileName(dir), dir, pkgType);
                }
            }
        }

        public async Task DownloadVersionsGDK()
        {
            string payload = await FetchCatalogWithFallbackAsync(VersionsApiGDK, FallbackApiGDK, "GDK");
            await SaveCacheSafeAsync(_gdkCachePath, payload);
            var parsed = await Task.Run(() => ParseGdkCatalog(payload));
            AppendCatalogEntries(parsed, fromCache: false);
        }

        public async Task DownloadVersionsUWP()
        {
            string payload = await FetchCatalogWithFallbackAsync(VersionsApiUWP, FallbackApiUWP, "UWP");
            await SaveCacheSafeAsync(_uwpCachePath, payload);
            var parsed = await Task.Run(() => ParseUwpCatalog(payload));
            AppendCatalogEntries(parsed, fromCache: false);
        }

        public async Task LoadFromCacheGDK()
        {
            try
            {
                string? raw = await ReadCacheOrEmbeddedAsync(_gdkCachePath, EmbeddedGdkCatalogResource);
                if (string.IsNullOrWhiteSpace(raw)) return;
                var parsed = await Task.Run(() => ParseGdkCatalog(raw));
                AppendCatalogEntries(parsed, fromCache: true);
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Ignoring invalid GDK catalog cache: {ex.Message}");
            }
        }

        public async Task LoadFromCacheUWP()
        {
            try
            {
                string? raw = await ReadCacheOrEmbeddedAsync(_uwpCachePath, EmbeddedUwpCatalogResource);
                if (string.IsNullOrWhiteSpace(raw)) return;
                var parsed = await Task.Run(() => ParseUwpCatalog(raw));
                AppendCatalogEntries(parsed, fromCache: true);
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Ignoring invalid UWP catalog cache: {ex.Message}");
            }
        }

        public Version AddEntry(string displayName, string directoryPath, PackageType packageType)
        {
            string trimmed = StripPackageExtension(displayName);
            var version = new Version(trimmed, directoryPath, _commands, packageType);
            Add(version);
            return version;
        }

        private static string BuildImportedKey(string directoryPath) =>
            "IMPORTED::" + Path.GetFileName(directoryPath);

        private static string StripPackageExtension(string name)
        {
            if (name.EndsWith(".appx", StringComparison.OrdinalIgnoreCase))
            {
                return name.Substring(0, name.Length - 5);
            }
            if (name.EndsWith(".msixvc", StringComparison.OrdinalIgnoreCase))
            {
                return name.Substring(0, name.Length - 7);
            }
            return name;
        }

        private static async Task<string> FetchCatalogWithFallbackAsync(string primaryUrl, string fallbackUrl, string label)
        {
            var candidates = new List<string>();
            if (!string.IsNullOrWhiteSpace(primaryUrl)) candidates.Add(primaryUrl.Trim());
            if (!string.IsNullOrWhiteSpace(fallbackUrl) &&
                !candidates.Any(u => string.Equals(u, fallbackUrl.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                candidates.Add(fallbackUrl.Trim());
            }

            Exception? lastError = null;
            foreach (string url in candidates)
            {
                try
                {
                    using var resp = await SharedHttpClient.GetAsync(url);
                    resp.EnsureSuccessStatusCode();
                    string body = await resp.Content.ReadAsStringAsync();
                    if (!string.IsNullOrWhiteSpace(body))
                    {
                        return body;
                    }
                }
                catch (Exception ex)
                {
                    lastError = ex;
                    Trace.WriteLine($"{label} catalog endpoint failed ({url}): {ex.Message}");
                }
            }

            throw lastError ?? new InvalidOperationException($"No reachable {label} catalog endpoint configured.");
        }

        private static async Task SaveCacheSafeAsync(string path, string content)
        {
            await Task.Run(() =>
            {
                try
                {
                    File.WriteAllText(path, content);
                }
                catch (Exception ex)
                {
                    Trace.WriteLine($"Unable to write catalog cache '{path}': {ex.Message}");
                }
            });
        }

        private static async Task<string?> ReadCacheOrEmbeddedAsync(string cachePath, string embeddedResourceName)
        {
            if (File.Exists(cachePath))
            {
                return await File.ReadAllTextAsync(cachePath);
            }

            using Stream? stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(embeddedResourceName);
            if (stream == null) return null;

            using var reader = new StreamReader(stream);
            string content = await reader.ReadToEndAsync();
            await SaveCacheSafeAsync(cachePath, content);
            return content;
        }

        private sealed record CatalogRecord(
            string Name,
            string Uuid,
            VersionType VersionType,
            PackageType PackageType,
            List<string>? DownloadUrls);

        private static List<CatalogRecord> ParseUwpCatalog(string json)
        {
            var records = new List<CatalogRecord>();
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return records;

            int count = doc.RootElement.GetArrayLength();
            for (int i = count - 1; i >= 0; i--)
            {
                JsonElement tuple = doc.RootElement[i];
                if (tuple.ValueKind != JsonValueKind.Array || tuple.GetArrayLength() < 3) continue;

                string? verName = tuple[0].GetString();
                string? uuid = tuple[1].GetString();
                if (string.IsNullOrWhiteSpace(verName) || string.IsNullOrWhiteSpace(uuid)) continue;
                if (!tuple[2].TryGetInt32(out int rawType)) continue;
                if (!Enum.IsDefined(typeof(VersionType), rawType) || rawType == (int)VersionType.Imported) continue;

                records.Add(new CatalogRecord(verName, uuid, (VersionType)rawType, PackageType.UWP, null));
            }

            return records;
        }

        private static List<CatalogRecord> ParseGdkCatalog(string json)
        {
            var records = new List<CatalogRecord>();
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return records;

            ExtractGdkChannel(doc.RootElement, "release", VersionType.Release, records);
            ExtractGdkChannel(doc.RootElement, "preview", VersionType.Preview, records);
            return records;
        }

        private static void ExtractGdkChannel(
            JsonElement root,
            string propertyName,
            VersionType versionType,
            List<CatalogRecord> destination)
        {
            if (!root.TryGetProperty(propertyName, out JsonElement channel) || channel.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            var props = channel.EnumerateObject().ToList();
            for (int i = props.Count - 1; i >= 0; i--)
            {
                JsonProperty entry = props[i];
                if (entry.Value.ValueKind != JsonValueKind.Array) continue;

                var urls = new List<string>();
                foreach (JsonElement urlElem in entry.Value.EnumerateArray())
                {
                    if (urlElem.ValueKind == JsonValueKind.String)
                    {
                        string? url = urlElem.GetString();
                        if (!string.IsNullOrWhiteSpace(url)) urls.Add(url);
                    }
                }

                if (urls.Count == 0) continue;
                destination.Add(new CatalogRecord(entry.Name, Version.UNKNOWN_UUID, versionType, PackageType.GDK, urls));
            }
        }

        private void AppendCatalogEntries(List<CatalogRecord> records, bool fromCache)
        {
            if (records.Count == 0) return;

            var built = new List<Version>(records.Count);
            foreach (CatalogRecord rec in records)
            {
                bool alreadyPresent = !_trackedKeys.Add(rec.Name);
                if (_preservedActiveCatalogKeys.Contains((rec.Name, rec.PackageType, rec.VersionType)))
                {
                    continue;
                }
                bool markNew = !alreadyPresent && !fromCache;
                built.Add(new Version(rec.Uuid, rec.Name, rec.VersionType, markNew, _commands, rec.PackageType, rec.DownloadUrls));
            }

            AddRange(built);
        }
    }
}
