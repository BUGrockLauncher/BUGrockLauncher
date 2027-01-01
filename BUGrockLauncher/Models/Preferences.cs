using System.Collections.Generic;
using Newtonsoft.Json;

namespace BUGrockLauncher.Models
{
    public sealed class Preferences
    {
        public bool ShowInstalledOnly { get; set; }
        public bool DeleteAppxAfterDownload { get; set; }
        public bool AutoFetchDecryptionKeys { get; set; } = true;
        public bool AutoCheckLauncherUpdates { get; set; } = true;

        public string WebPerformanceMode { get; set; } = "High";
        public bool SmoothAnimationsEnabled { get; set; } = true;

        public bool FpsUnlockerEnabled { get; set; }
        public int MaxFramerate { get; set; }

        public bool WorldAutoBackupEnabled { get; set; }

        public bool DiscordRpcEnabled { get; set; }
        public string DiscordClientId { get; set; } = "450485984333660181";
        public string DiscordCustomPlayerName { get; set; } = string.Empty;

        // Retain "VersionsApi" JSON key for compatibility with existing preferences.json files.
        [JsonProperty("VersionsApi")]
        public string VersionsApiUWP { get; set; } = string.Empty;

        public string VersionsApiGDK { get; set; } = string.Empty;

        public string ActiveSkinType { get; set; } = "BUGrock";
        public string CustomSkinPath { get; set; } = string.Empty;
        public string CustomSkinName { get; set; } = string.Empty;

        public Dictionary<string, string> CustomInstallDirectories { get; set; } = new();
    }
}
