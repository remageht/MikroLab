using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MikroLab.Presentation
{
    /// <summary>One downloadable file attached to a GitHub release.</summary>
    public sealed class ReleaseAssetInfo
    {
        public string Name { get; set; }
        public long Size { get; set; }
        public string DownloadUrl { get; set; }

        /// <summary>Raw digest from the GitHub API, e.g. "sha256:ab12…".</summary>
        public string Digest { get; set; }

        public string Sha256Hex =>
            !string.IsNullOrEmpty(Digest) && Digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
                ? Digest.Substring("sha256:".Length).Trim()
                : null;
    }

    /// <summary>One GitHub release (a MikroLab version).</summary>
    public sealed class ReleaseInfo
    {
        public string TagName { get; set; }
        public string Name { get; set; }
        public bool IsPrerelease { get; set; }
        public DateTimeOffset? PublishedAt { get; set; }
        public List<ReleaseAssetInfo> Assets { get; set; } = new List<ReleaseAssetInfo>();

        public ReleaseAssetInfo FindAsset(string assetName)
        {
            foreach (ReleaseAssetInfo asset in Assets)
            {
                if (string.Equals(asset.Name, assetName, StringComparison.OrdinalIgnoreCase))
                    return asset;
            }
            return null;
        }
    }

    /// <summary>Progress snapshot reported during an asset download.</summary>
    public sealed class ReleaseDownloadProgress
    {
        public long BytesDone { get; set; }
        public long TotalBytes { get; set; }
        public double Percent => TotalBytes > 0
            ? Math.Min(100.0, BytesDone * 100.0 / TotalBytes)
            : 0;
    }

    /// <summary>
    /// Downloads MikroLab builds from the official GitHub releases.
    /// Security: only HTTPS URLs on github.com / githubusercontent.com are
    /// accepted, files land in a ".part" file first and are moved into place
    /// only after the size and SHA-256 digest from the GitHub API match.
    /// </summary>
    public static class EmulatorReleaseManager
    {
        public const string Repository = "remageht/MikroLab";
        public const string ReleasesApiUrl =
            "https://api.github.com/repos/" + Repository + "/releases?per_page=30";

        public static readonly (string Label, string AssetName)[] BuildVariants =
        {
            ("Windows x64", "MikroLab.exe"),
            ("Linux x64", "MikroLab-linux-x64.tar.gz"),
            ("Linux ARM64", "MikroLab-linux-arm64.tar.gz"),
            ("macOS Intel", "MikroLab-osx-x64.tar.gz"),
            ("macOS Apple Silicon", "MikroLab-osx-arm64.tar.gz"),
        };

        /// <summary>Folder holding every downloaded version: %LOCALAPPDATA%\MikroLab\versions.</summary>
        public static string VersionsRoot
        {
            get
            {
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrEmpty(local))
                    local = AppContext.BaseDirectory;
                return Path.Combine(local, "MikroLab", "versions");
            }
        }

        public static string CurrentPlatformAssetName()
        {
            string arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return "MikroLab.exe";
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) return "MikroLab-linux-" + arch + ".tar.gz";
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) return "MikroLab-osx-" + arch + ".tar.gz";
            return "MikroLab.exe";
        }

        public static string GetAssetPath(string tag, string assetName) =>
            GetAssetPath(VersionsRoot, tag, assetName);

        public static string GetAssetPath(string root, string tag, string assetName) =>
            Path.Combine(root, SanitizeSegment(tag), Path.GetFileName(assetName ?? string.Empty));

        public static string GetExtractPath(string tag, string assetName) =>
            GetExtractPath(VersionsRoot, tag, assetName);

        public static string GetExtractPath(string root, string tag, string assetName)
        {
            string baseName = Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(assetName ?? string.Empty));
            return Path.Combine(root, SanitizeSegment(tag), baseName + "-extracted");
        }

        /// <summary>True when the file exists with the size announced by the API.</summary>
        public static bool IsPresent(ReleaseAssetInfo asset, string tag) =>
            IsPresent(VersionsRoot, asset, tag);

        public static bool IsPresent(string root, ReleaseAssetInfo asset, string tag)
        {
            if (asset == null) return false;
            string path = GetAssetPath(root, tag, asset.Name);
            return File.Exists(path) && (asset.Size <= 0 || new FileInfo(path).Length == asset.Size);
        }

        /// <summary>True when the downloaded file also matches its SHA-256 digest.</summary>
        public static bool IsVerifiedDownloaded(ReleaseAssetInfo asset, string tag) =>
            IsVerifiedDownloaded(VersionsRoot, asset, tag);

        public static bool IsVerifiedDownloaded(string root, ReleaseAssetInfo asset, string tag) =>
            asset != null && VerifyFile(GetAssetPath(root, tag, asset.Name), asset);

        public static bool VerifyFile(string path, ReleaseAssetInfo asset)
        {
            if (asset == null || !File.Exists(path)) return false;
            var info = new FileInfo(path);
            if (asset.Size > 0 && info.Length != asset.Size) return false;

            string expected = asset.Sha256Hex;
            if (string.IsNullOrEmpty(expected)) return true;

            using (FileStream stream = File.OpenRead(path))
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(stream);
                string actual = Convert.ToHexString(hash).ToLowerInvariant();
                return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
            }
        }

        /// <summary>First stable (non-prerelease) release, or null when there is none.</summary>
        public static ReleaseInfo FindLatestStable(IReadOnlyList<ReleaseInfo> releases)
        {
            if (releases == null) return null;
            foreach (ReleaseInfo release in releases)
            {
                if (release != null && !release.IsPrerelease && TryParseVersion(release.TagName) != null)
                    return release;
            }
            return null;
        }

        public static bool IsNewerVersion(string tag, string currentTag)
        {
            Version candidate = TryParseVersion(tag);
            Version current = TryParseVersion(currentTag);
            return candidate != null && current != null && candidate.CompareTo(current) > 0;
        }

        private static Version TryParseVersion(string tag)
        {
            if (string.IsNullOrWhiteSpace(tag)) return null;
            string trimmed = tag.Trim().TrimStart('v', 'V');
            return Version.TryParse(trimmed, out Version version) ? version : null;
        }

        public static List<ReleaseInfo> ParseReleases(string json)
        {
            var releases = new List<ReleaseInfo>();
            using (JsonDocument doc = JsonDocument.Parse(json))
            {
                foreach (JsonElement element in doc.RootElement.EnumerateArray())
                {
                    var release = new ReleaseInfo
                    {
                        TagName = GetString(element, "tag_name"),
                        Name = GetString(element, "name"),
                        IsPrerelease = element.TryGetProperty("prerelease", out JsonElement pre) && pre.ValueKind == JsonValueKind.True,
                        PublishedAt = DateTimeOffset.TryParse(GetString(element, "published_at"),
                            CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset published)
                            ? published
                            : (DateTimeOffset?)null
                    };

                    if (element.TryGetProperty("assets", out JsonElement assets))
                    {
                        foreach (JsonElement assetElement in assets.EnumerateArray())
                        {
                            release.Assets.Add(new ReleaseAssetInfo
                            {
                                Name = GetString(assetElement, "name"),
                                Size = assetElement.TryGetProperty("size", out JsonElement size) ? size.GetInt64() : 0,
                                DownloadUrl = GetString(assetElement, "browser_download_url"),
                                Digest = GetString(assetElement, "digest")
                            });
                        }
                    }

                    if (!string.IsNullOrEmpty(release.TagName))
                        releases.Add(release);
                }
            }
            return releases;
        }

        public static async Task<List<ReleaseInfo>> FetchReleasesAsync(
            CancellationToken cancellationToken = default,
            HttpClient client = null)
        {
            bool ownClient = client == null;
            client = client ?? CreateHttpClient();
            try
            {
                using (HttpResponseMessage response = await client
                    .GetAsync(ReleasesApiUrl, cancellationToken).ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    string json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    return ParseReleases(json);
                }
            }
            finally
            {
                if (ownClient) client.Dispose();
            }
        }

        public static Task<string> DownloadAsync(
            ReleaseInfo release,
            ReleaseAssetInfo asset,
            IProgress<ReleaseDownloadProgress> progress = null,
            CancellationToken cancellationToken = default,
            HttpClient client = null) =>
            DownloadAsync(VersionsRoot, release, asset, progress, cancellationToken, client);

        public static async Task<string> DownloadAsync(
            string root,
            ReleaseInfo release,
            ReleaseAssetInfo asset,
            IProgress<ReleaseDownloadProgress> progress = null,
            CancellationToken cancellationToken = default,
            HttpClient client = null)
        {
            if (release == null) throw new ArgumentNullException(nameof(release));
            if (asset == null) throw new ArgumentNullException(nameof(asset));
            EnsureAllowedDownloadUrl(asset.DownloadUrl);

            string finalPath = GetAssetPath(root, release.TagName, asset.Name);
            string partPath = finalPath + ".part";
            Directory.CreateDirectory(Path.GetDirectoryName(finalPath));

            bool ownClient = client == null;
            client = client ?? CreateHttpClient(download: true);
            try
            {
                // Resume: a leftover .part from a cancelled/failed download is
                // continued with an HTTP Range request instead of starting over.
                long existing = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;
                if (existing > 0 && asset.Size > 0 && existing > asset.Size)
                {
                    TryDelete(partPath);
                    existing = 0;
                }

                if (existing <= 0 || asset.Size <= 0 || existing < asset.Size)
                {
                    using (var request = new HttpRequestMessage(HttpMethod.Get, asset.DownloadUrl))
                    {
                        if (existing > 0)
                            request.Headers.Range = new RangeHeaderValue(existing, null);

                        using (HttpResponseMessage response = await client
                            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                            .ConfigureAwait(false))
                        {
                            response.EnsureSuccessStatusCode();
                            bool append = existing > 0 && response.StatusCode == HttpStatusCode.PartialContent;
                            long total = asset.Size > 0
                                ? asset.Size
                                : (append ? existing : 0) + (response.Content.Headers.ContentLength ?? 0);
                            long done = append ? existing : 0;

                            using (Stream source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
                            using (FileStream target = new FileStream(
                                partPath,
                                append ? FileMode.Append : FileMode.Create,
                                FileAccess.Write, FileShare.None, 128 * 1024))
                            {
                                byte[] buffer = new byte[128 * 1024];
                                int read;
                                while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                                {
                                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                                    done += read;
                                    progress?.Report(new ReleaseDownloadProgress { BytesDone = done, TotalBytes = total });
                                }
                            }
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Keep the .part file: the next attempt resumes from it.
                throw;
            }
            catch
            {
                TryDelete(partPath);
                throw;
            }
            finally
            {
                if (ownClient) client.Dispose();
            }

            if (!VerifyFile(partPath, asset))
            {
                TryDelete(partPath);
                throw new InvalidDataException(
                    "Скачанный файл не прошёл проверку размера/SHA-256 и был удалён: " + asset.Name);
            }

            File.Move(partPath, finalPath, overwrite: true);
            progress?.Report(new ReleaseDownloadProgress { BytesDone = asset.Size, TotalBytes = asset.Size });
            return finalPath;
        }

        /// <summary>Extracts a .tar.gz build into <paramref name="destinationDirectory"/>.</summary>
        public static void ExtractTarGz(string archivePath, string destinationDirectory)
        {
            Directory.CreateDirectory(destinationDirectory);
            string destinationFull = Path.GetFullPath(destinationDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

            using (FileStream file = File.OpenRead(archivePath))
            using (GZipStream gzip = new GZipStream(file, CompressionMode.Decompress))
            using (var reader = new System.Formats.Tar.TarReader(gzip))
            {
                System.Formats.Tar.TarEntry entry;
                while ((entry = reader.GetNextEntry()) != null)
                {
                    if (string.IsNullOrEmpty(entry.Name)) continue;
                    string target = Path.GetFullPath(Path.Combine(destinationDirectory, entry.Name));
                    if (!target.StartsWith(destinationFull, StringComparison.OrdinalIgnoreCase))
                        continue; // path traversal guard

                    if (entry.EntryType == System.Formats.Tar.TarEntryType.Directory)
                    {
                        Directory.CreateDirectory(target);
                    }
                    else if (entry.EntryType == System.Formats.Tar.TarEntryType.RegularFile ||
                             entry.EntryType == System.Formats.Tar.TarEntryType.V7RegularFile)
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(target));
                        using (Stream entryStream = entry.DataStream)
                        using (FileStream output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            entryStream?.CopyTo(output);
                        }

                        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
                        {
                            try { File.SetUnixFileMode(target, (UnixFileMode)entry.Mode); }
                            catch { /* unsupported mode from the archive */ }
                        }
                    }
                }
            }
        }

        public static string FormatSize(long bytes)
        {
            if (bytes <= 0) return "—";
            double mb = bytes / (1024.0 * 1024.0);
            return mb.ToString("0.0", CultureInfo.InvariantCulture).Replace('.', ',') + " МБ";
        }

        public static void EnsureAllowedDownloadUrl(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri uri) ||
                !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Разрешены только HTTPS-адреса загрузки: " + url);
            }

            string host = uri.Host;
            bool allowed = string.Equals(host, "github.com", StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(host, "api.github.com", StringComparison.OrdinalIgnoreCase) ||
                           host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);
            if (!allowed)
                throw new InvalidOperationException("Источник загрузки не из официального репозитория MikroLab: " + host);
        }

        internal static HttpClient CreateHttpClient(bool download = false)
        {
            var client = new HttpClient
            {
                Timeout = download ? TimeSpan.FromMinutes(30) : TimeSpan.FromSeconds(30)
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("MikroLab (+https://github.com/remageht/MikroLab)");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            return client;
        }

        private static string GetString(JsonElement element, string property) =>
            element.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;

        private static string SanitizeSegment(string segment)
        {
            if (string.IsNullOrWhiteSpace(segment)) return "unknown";
            foreach (char invalid in Path.GetInvalidFileNameChars())
                segment = segment.Replace(invalid, '-');
            return segment.Trim();
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch { /* best effort cleanup */ }
        }
    }
}
