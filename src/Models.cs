using System;
using System.Collections.Generic;

namespace DeskHub
{
    public enum SubscriptionPolicy
    {
        AutoUpdate = 0,
        NotifyOnly = 1,
        Manual = 2
    }

    public class CatalogFeed
    {
        public int schemaVersion { get; set; }
        public string hubName { get; set; }
        public string updatedAt { get; set; }
        public List<CatalogAppEntry> apps { get; set; }

        public CatalogFeed()
        {
            schemaVersion = 1;
            hubName = "DeskHub";
            updatedAt = "";
            apps = new List<CatalogAppEntry>();
        }
    }

    public class CatalogAppEntry
    {
        public string id { get; set; }
        public string name { get; set; }
        public string tagline { get; set; }
        public string category { get; set; }
        public string repo { get; set; }
        public string exeName { get; set; }
        public string iconSymbol { get; set; }
        public string accentHex { get; set; }
        public bool supportsPortableFlag { get; set; }
        public bool official { get; set; }
        public string kind { get; set; }
        public string localDir { get; set; }

        public CatalogAppEntry()
        {
            id = "";
            name = "";
            tagline = "";
            category = "桌面工具";
            repo = "";
            exeName = "";
            iconSymbol = "📦";
            accentHex = "#2563EB";
            supportsPortableFlag = true;
            official = false;
            kind = "";
            localDir = "";
        }
    }

    public class ReleaseSnapshot
    {
        public string TagName { get; set; }
        public string ReleaseTitle { get; set; }
        public string PublishedAt { get; set; }
        public string Body { get; set; }
        public string HtmlUrl { get; set; }
        public string ZipDownloadUrl { get; set; }
        public string ZipFileName { get; set; }
        public long ZipSize { get; set; }
        public string ExeDownloadUrl { get; set; }
        public string ExeFileName { get; set; }
        public long ExeSize { get; set; }
        public string SumsDownloadUrl { get; set; }

        public ReleaseSnapshot()
        {
            TagName = "";
            ReleaseTitle = "";
            PublishedAt = "";
            Body = "";
            HtmlUrl = "";
            ZipDownloadUrl = "";
            ZipFileName = "";
            ExeDownloadUrl = "";
            ExeFileName = "";
            SumsDownloadUrl = "";
        }
    }

    public class ManagedAppRecord
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Tagline { get; set; }
        public string Category { get; set; }
        public string Repo { get; set; }
        public string ExeName { get; set; }
        public string IconSymbol { get; set; }
        public string AccentHex { get; set; }
        public bool SupportsPortableFlag { get; set; }
        public bool Official { get; set; }
        public string Kind { get; set; }
        public string LocalDir { get; set; }

        public bool Subscribed { get; set; }
        public int Policy { get; set; }
        public string InstalledVersion { get; set; }
        public string InstallDir { get; set; }
        public bool EnableChildPortableFlag { get; set; }

        public string LatestVersion { get; set; }
        public string LatestPublishedAt { get; set; }
        public string LatestNotes { get; set; }
        public string LatestZipUrl { get; set; }
        public string LatestZipName { get; set; }
        public string LatestExeUrl { get; set; }
        public string LatestExeName { get; set; }
        public string LatestSumsUrl { get; set; }
        public long PackageSizeBytes { get; set; }

        public ManagedAppRecord()
        {
            Id = "";
            Name = "";
            Tagline = "";
            Category = "桌面工具";
            Repo = "";
            ExeName = "";
            IconSymbol = "📦";
            AccentHex = "#2563EB";
            SupportsPortableFlag = true;
            Official = false;
            Kind = "desktop";
            LocalDir = "";
            Subscribed = true;
            Policy = (int)SubscriptionPolicy.NotifyOnly;
            InstalledVersion = "";
            InstallDir = "";
            EnableChildPortableFlag = false;
            LatestVersion = "";
            LatestPublishedAt = "";
            LatestNotes = "";
            LatestZipUrl = "";
            LatestZipName = "";
            LatestExeUrl = "";
            LatestExeName = "";
            LatestSumsUrl = "";
            PackageSizeBytes = 0;
        }

        public SubscriptionPolicy GetPolicy()
        {
            if (Policy < 0 || Policy > 2) return SubscriptionPolicy.NotifyOnly;
            return (SubscriptionPolicy)Policy;
        }

        public bool IsWebApp()
        {
            return string.Equals(Kind, "web", StringComparison.OrdinalIgnoreCase);
        }
    }

    public class ActivityLogItem
    {
        public string TimeText { get; set; }
        public string AppName { get; set; }
        public string Summary { get; set; }
        public bool IsError { get; set; }

        public ActivityLogItem()
        {
            TimeText = "";
            AppName = "";
            Summary = "";
            IsError = false;
        }
    }

    public class HubState
    {
        public string Theme { get; set; }
        public int CheckIntervalMinutes { get; set; }
        public bool LaunchAtStartup { get; set; }
        public bool PreferLocalSource { get; set; }
        public string CatalogUrl { get; set; }
        public string MirrorPrefix { get; set; }
        public string GitHubToken { get; set; }
        public List<ManagedAppRecord> Apps { get; set; }
        public List<ActivityLogItem> Logs { get; set; }

        public HubState()
        {
            Theme = "Dark";
            CheckIntervalMinutes = 120;
            LaunchAtStartup = false;
            CatalogUrl = "https://raw.githubusercontent.com/matteo-gz/DeskHub/main/catalog.json";
            MirrorPrefix = "";
            GitHubToken = "";
            Apps = new List<ManagedAppRecord>();
            Logs = new List<ActivityLogItem>();
        }
    }
}
