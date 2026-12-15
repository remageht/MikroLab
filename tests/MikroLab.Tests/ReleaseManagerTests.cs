using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MikroLab.Presentation;

namespace MikroLab.Tests
{
    /// <summary>
    /// Release catalogue parsing, download state detection and verified
    /// download used by the version manager in both shells.
    /// </summary>
    public static class ReleaseManagerTests
    {
        private static int _passed;

        public static void RunAll()
        {
            Console.WriteLine("[TEST SUITE] ReleaseManagerTests (parse, state, verified download)");
            _passed = 0;

            Test_ParseReleases();
            Test_CurrentPlatformAssetIsKnown();
            Test_DownloadedStateRequiresSizeAndHash();
            Test_DownloadWritesVerifiedFile();
            Test_DownloadResumesFromPartFile();
            Test_FindLatestStable();
            Test_DownloadRejectsHashMismatch();
            Test_ExtractTarGzBlocksTraversal();

            Console.WriteLine($"  All ReleaseManagerTests PASSED ({_passed} tests).\n");
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Assertion failed: " + message);
        }

        private static void Pass(string name)
        {
            _passed++;
            Console.WriteLine("  [PASS] " + name);
        }

        private const string SampleJson = @"[
  {
    ""tag_name"": ""v1.12.0"",
    ""name"": ""v1.12.0"",
    ""prerelease"": false,
    ""published_at"": ""2026-11-22T06:06:17Z"",
    ""assets"": [
      { ""name"": ""MikroLab.exe"", ""size"": 49591400,
        ""digest"": ""sha256:11f66852bb322fdb2c6adbb64e59085544b1768630d1cd3947e71d650eb263af"",
        ""browser_download_url"": ""https://github.com/remageht/MikroLab/releases/download/v1.12.0/MikroLab.exe"" },
      { ""name"": ""MikroLab-linux-x64.tar.gz"", ""size"": 41243614,
        ""digest"": ""sha256:6fc56fb27526526f199b8b81c6a78842500c17e11de0dfd79ec12c9158905b41"",
        ""browser_download_url"": ""https://github.com/remageht/MikroLab/releases/download/v1.12.0/MikroLab-linux-x64.tar.gz"" }
    ]
  },
  {
    ""tag_name"": ""v1.0.0-beta.1"",
    ""name"": ""MikroLab v1.0.0-beta.1"",
    ""prerelease"": true,
    ""published_at"": ""2026-10-30T18:03:51Z"",
    ""assets"": []
  }
]";

        private static void Test_ParseReleases()
        {
            var releases = EmulatorReleaseManager.ParseReleases(SampleJson);
            Assert(releases.Count == 2, "both releases must parse");

            ReleaseInfo stable = releases[0];
            Assert(stable.TagName == "v1.12.0", "tag must parse");
            Assert(!stable.IsPrerelease, "v1.12.0 must not be a prerelease");
            Assert(stable.PublishedAt.HasValue && stable.PublishedAt.Value.Year == 2026, "publish date must parse");

            ReleaseAssetInfo exe = stable.FindAsset("MikroLab.exe");
            Assert(exe != null && exe.Size == 49591400, "exe asset must be found with its size");
            Assert(exe.Sha256Hex != null && exe.Sha256Hex.StartsWith("11f66852"), "digest must expose the SHA-256 hex");
            Assert(stable.FindAsset("MikroLab-osx-arm64.tar.gz") == null, "missing asset must return null");
            Assert(releases[1].IsPrerelease, "beta tag must parse as prerelease");

            Pass("release JSON parses tags, assets and digests");
        }

        private static void Test_CurrentPlatformAssetIsKnown()
        {
            string current = EmulatorReleaseManager.CurrentPlatformAssetName();
            bool known = false;
            foreach ((string _, string assetName) in EmulatorReleaseManager.BuildVariants)
            {
                if (assetName == current) known = true;
            }
            Assert(known, "current platform asset must be one of the known build variants: " + current);

            Pass("current platform maps to a known build variant");
        }

        private static void Test_DownloadedStateRequiresSizeAndHash()
        {
            string root = NewTempDir();
            try
            {
                byte[] payload = Encoding.UTF8.GetBytes("hello mikrolab");
                var asset = new ReleaseAssetInfo
                {
                    Name = "MikroLab.exe",
                    Size = payload.Length,
                    Digest = "sha256:" + Sha256Hex(payload)
                };

                Assert(!EmulatorReleaseManager.IsVerifiedDownloaded(root, asset, "v9.9.9"),
                    "missing file must not count as downloaded");

                string path = EmulatorReleaseManager.GetAssetPath(root, "v9.9.9", asset.Name);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllBytes(path, payload);
                Assert(EmulatorReleaseManager.IsPresent(root, asset, "v9.9.9"), "file with matching size must be present");
                Assert(EmulatorReleaseManager.IsVerifiedDownloaded(root, asset, "v9.9.9"),
                    "file with matching size and hash must be verified");

                File.WriteAllBytes(path, Encoding.UTF8.GetBytes("tampered-data!"));
                Assert(!EmulatorReleaseManager.IsVerifiedDownloaded(root, asset, "v9.9.9"),
                    "tampered file must not verify");
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }

            Pass("downloaded state requires matching size and SHA-256");
        }

        private static void Test_DownloadWritesVerifiedFile()
        {
            string root = NewTempDir();
            try
            {
                byte[] payload = Encoding.UTF8.GetBytes("fake MikroLab.exe payload");
                var release = new ReleaseInfo { TagName = "v9.9.9" };
                var asset = new ReleaseAssetInfo
                {
                    Name = "MikroLab.exe",
                    Size = payload.Length,
                    Digest = "sha256:" + Sha256Hex(payload),
                    DownloadUrl = "https://github.com/remageht/MikroLab/releases/download/v9.9.9/MikroLab.exe"
                };

                double lastPercent = -1;
                var progress = new Progress<ReleaseDownloadProgress>(p => lastPercent = p.Percent);
                using (var client = new HttpClient(new StubHandler(payload)))
                {
                    string path = EmulatorReleaseManager.DownloadAsync(root, release, asset, progress, CancellationToken.None, client)
                        .GetAwaiter().GetResult();
                    Assert(File.Exists(path), "downloaded file must exist at its final path");
                    Assert(File.ReadAllText(path) == Encoding.UTF8.GetString(payload), "downloaded content must match");
                    Assert(!File.Exists(path + ".part"), "no .part file must remain after a verified download");
                }
                _ = lastPercent; // Progress<T> callbacks are async; the file state above is the real assertion.
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }

            Pass("verified download lands as the final file without a .part left behind");
        }

        private static void Test_DownloadResumesFromPartFile()
        {
            string root = NewTempDir();
            try
            {
                byte[] payload = Encoding.UTF8.GetBytes("fake MikroLab.exe payload");
                var release = new ReleaseInfo { TagName = "v9.9.9" };
                var asset = new ReleaseAssetInfo
                {
                    Name = "MikroLab.exe",
                    Size = payload.Length,
                    Digest = "sha256:" + Sha256Hex(payload),
                    DownloadUrl = "https://github.com/remageht/MikroLab/releases/download/v9.9.9/MikroLab.exe"
                };

                string finalPath = EmulatorReleaseManager.GetAssetPath(root, "v9.9.9", asset.Name);
                Directory.CreateDirectory(Path.GetDirectoryName(finalPath));
                File.WriteAllBytes(finalPath + ".part", payload.Take(5).ToArray());

                var handler = new RangeStubHandler(payload);
                using (var client = new HttpClient(handler))
                {
                    string path = EmulatorReleaseManager.DownloadAsync(root, release, asset, null, CancellationToken.None, client)
                        .GetAwaiter().GetResult();

                    Assert(handler.LastRangeFrom == 5,
                        "resume must request the missing tail via Range, got from=" + handler.LastRangeFrom);
                    Assert(File.ReadAllText(path) == Encoding.UTF8.GetString(payload),
                        "resumed download must produce the full payload");
                    Assert(!File.Exists(path + ".part"), "no .part file must remain after resume completes");
                }
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }

            Pass("interrupted download resumes from the .part file via Range");
        }

        private static void Test_FindLatestStable()
        {
            var releases = EmulatorReleaseManager.ParseReleases(SampleJson);
            ReleaseInfo latest = EmulatorReleaseManager.FindLatestStable(releases);
            Assert(latest != null && latest.TagName == "v1.12.0", "latest stable must skip the beta entry");
            Assert(EmulatorReleaseManager.IsNewerVersion("v1.13.0", "v1.12.0"), "v1.13.0 must be newer than v1.12.0");
            Assert(!EmulatorReleaseManager.IsNewerVersion("v1.12.0", "v1.12.0"), "same version must not count as newer");
            Assert(!EmulatorReleaseManager.IsNewerVersion("v1.0.0-beta.1", "v0.9.0"),
                "beta tags are not comparable stable versions");

            Pass("latest stable lookup and version comparison work");
        }

        private static void Test_DownloadRejectsHashMismatch()
        {
            string root = NewTempDir();
            try
            {
                byte[] payload = Encoding.UTF8.GetBytes("unexpected payload");
                var release = new ReleaseInfo { TagName = "v9.9.9" };
                var asset = new ReleaseAssetInfo
                {
                    Name = "MikroLab.exe",
                    Size = payload.Length,
                    Digest = "sha256:" + Sha256Hex(Encoding.UTF8.GetBytes("something else")),
                    DownloadUrl = "https://github.com/remageht/MikroLab/releases/download/v9.9.9/MikroLab.exe"
                };

                using (var client = new HttpClient(new StubHandler(payload)))
                {
                    bool rejected = false;
                    try
                    {
                        EmulatorReleaseManager.DownloadAsync(root, release, asset, null, CancellationToken.None, client)
                            .GetAwaiter().GetResult();
                    }
                    catch (InvalidDataException)
                    {
                        rejected = true;
                    }

                    string finalPath = EmulatorReleaseManager.GetAssetPath(root, "v9.9.9", asset.Name);
                    Assert(rejected, "hash mismatch must reject the download");
                    Assert(!File.Exists(finalPath), "rejected download must not leave a final file");
                    Assert(!File.Exists(finalPath + ".part"), "rejected download must remove the .part file");
                }
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }

            Pass("download with a mismatched digest is rejected and cleaned up");
        }

        private static void Test_ExtractTarGzBlocksTraversal()
        {
            string root = NewTempDir();
            try
            {
                string archive = Path.Combine(root, "build.tar.gz");
                using (FileStream file = File.Create(archive))
                using (GZipStream gzip = new GZipStream(file, CompressionMode.Compress))
                using (var writer = new System.Formats.Tar.TarWriter(gzip))
                {
                    byte[] good = Encoding.UTF8.GetBytes("ok");
                    using (var goodStream = new MemoryStream(good))
                    {
                        writer.WriteEntry(new System.Formats.Tar.UstarTarEntry(
                            System.Formats.Tar.TarEntryType.RegularFile, "MikroLab") { DataStream = goodStream });
                    }

                    byte[] evil = Encoding.UTF8.GetBytes("evil");
                    using (var evilStream = new MemoryStream(evil))
                    {
                        writer.WriteEntry(new System.Formats.Tar.UstarTarEntry(
                            System.Formats.Tar.TarEntryType.RegularFile, "../evil.txt") { DataStream = evilStream });
                    }
                }

                string destination = Path.Combine(root, "extracted");
                EmulatorReleaseManager.ExtractTarGz(archive, destination);

                Assert(File.Exists(Path.Combine(destination, "MikroLab")), "legitimate entry must be extracted");
                Assert(!File.Exists(Path.Combine(root, "evil.txt")), "traversal entry must not escape the destination");
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }

            Pass("tar.gz extraction keeps entries inside the destination");
        }

        private sealed class RangeStubHandler : HttpMessageHandler
        {
            private readonly byte[] _data;

            public long? LastRangeFrom { get; private set; }

            public RangeStubHandler(byte[] data) { _data = data; }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                long from = request.Headers.Range?.Ranges.FirstOrDefault()?.From ?? 0;
                LastRangeFrom = from;

                var slice = new byte[_data.Length - from];
                Array.Copy(_data, (int)from, slice, 0, slice.Length);
                var content = new ByteArrayContent(slice);
                content.Headers.ContentLength = slice.Length;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content });
            }
        }

        private sealed class StubHandler : HttpMessageHandler
        {
            private readonly byte[] _data;

            public StubHandler(byte[] data) { _data = data; }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var content = new ByteArrayContent(_data);
                content.Headers.ContentLength = _data.Length;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
            }
        }

        private static string Sha256Hex(byte[] data)
        {
            using (SHA256 sha = SHA256.Create())
                return Convert.ToHexString(sha.ComputeHash(data)).ToLowerInvariant();
        }

        private static string NewTempDir()
        {
            string path = Path.Combine(Path.GetTempPath(), "mikrolab-release-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            return path;
        }
    }
}
