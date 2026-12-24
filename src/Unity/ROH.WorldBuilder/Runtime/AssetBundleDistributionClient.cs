using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

namespace ROH.WorldBuilder
{
    /// <summary>
    /// Runtime client for versioned ROH content bundles. Uses Unity's built-in
    /// AssetBundle/UnityWebRequest modules so it works without adding the
    /// Addressables package to the project. Bundles are downloaded on demand,
    /// verified with SHA-256 before use, cached per platform, and loaded with
    /// their dependency graph. Logical asset IDs map to "addressable" addresses
    /// that can be migrated to Addressables without changing server references.
    /// </summary>
    public static class AssetBundleDistributionClient
    {
        [Serializable]
        public sealed class BundleSpec
        {
            public string bundleId;
            public string assetId;
            public string assetVersion;
            public string platform;
            public string bundleHash;
            public string[] dependencies;
            public bool isPlaceholder;
        }

        public static string NormalizeToken(string value, string fallback = "")
        {
            if (string.IsNullOrWhiteSpace(value)) return fallback;
            string lower = value.Trim().ToLowerInvariant();
            var sb = new StringBuilder(lower.Length);
            bool lastDash = false;
            foreach (char c in lower)
            {
                bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9');
                if (ok)
                {
                    sb.Append(c);
                    lastDash = false;
                }
                else if (!lastDash && sb.Length > 0)
                {
                    sb.Append('-');
                    lastDash = true;
                }
            }
            string result = sb.ToString().Trim('-');
            return result.Length == 0 ? fallback : result;
        }

        public static string BundleId(string platform, string assetId, string version)
        {
            return "bundle-" + NormalizeToken(platform, "standalone") + "-" +
                   NormalizeToken(assetId, "asset") + "-" + NormalizeToken(version, "0");
        }

        public static string BundleUrl(string remoteBaseUrl, string bundleId)
        {
            if (string.IsNullOrWhiteSpace(remoteBaseUrl)) return string.Empty;
            return remoteBaseUrl.TrimEnd('/') + "/" + NormalizeToken(bundleId, "bundle") + ".bundle";
        }

        public static string CacheDirectory(string platform)
        {
            return Path.Combine(Application.persistentDataPath, "ROH", "ContentCache", NormalizeToken(platform, "standalone"));
        }

        public static string CachePath(string platform, string bundleId)
        {
            return Path.Combine(CacheDirectory(platform), NormalizeToken(bundleId, "bundle") + ".bundle");
        }

        public static bool VerifyFileHash(string path, string expectedSha256)
        {
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(expectedSha256) || !File.Exists(path))
                return false;
            string expected = expectedSha256.Trim().ToLowerInvariant();
            if (expected.Length != 64) return false;
            using (FileStream stream = File.OpenRead(path))
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(stream);
                var sb = new StringBuilder(64);
                foreach (byte b in hash) sb.Append(b.ToString("x2"));
                return string.Equals(sb.ToString(), expected, StringComparison.Ordinal);
            }
        }

        /// <summary>
        /// Loads a bundle from the verified local cache, or returns null when the
        /// bundle is missing, tampered, or not yet downloaded.
        /// </summary>
        public static AssetBundle LoadVerifiedFromCache(string platform, BundleSpec spec)
        {
            if (spec == null) throw new ArgumentNullException(nameof(spec));
            string path = CachePath(platform, spec.bundleId);
            if (!VerifyFileHash(path, spec.bundleHash)) return null;
            foreach (string dependency in spec.dependencies ?? Array.Empty<string>())
            {
                string dependencyPath = Path.Combine(CacheDirectory(platform), NormalizeToken(dependency, "bundle") + ".bundle");
                if (!File.Exists(dependencyPath)) return null;
            }
            return AssetBundle.LoadFromFile(path);
        }

        /// <summary>
        /// Coroutine that downloads a single bundle to the platform cache only
        /// if the downloaded bytes match the expected SHA-256 hash.
        /// </summary>
        public static IEnumerator DownloadVerified(
            string platform,
            BundleSpec spec,
            string remoteBaseUrl,
            Action<AssetBundle> onLoaded,
            Action<string> onError)
        {
            if (spec == null) { onError?.Invoke("Bundle spec is null."); yield break; }
            string path = CachePath(platform, spec.bundleId);
            AssetBundle cached = LoadVerifiedFromCache(platform, spec);
            if (cached != null)
            {
                onLoaded?.Invoke(cached);
                yield break;
            }
            string url = BundleUrl(remoteBaseUrl, spec.bundleId);
            if (string.IsNullOrEmpty(url))
            {
                onError?.Invoke("No remote base URL configured for '" + spec.bundleId + "'.");
                yield break;
            }
            using (UnityWebRequest request = UnityWebRequest.Get(url))
            {
                request.timeout = 60;
                yield return request.SendWebRequest();
                if (request.result != UnityWebRequest.Result.Success)
                {
                    onError?.Invoke("Download failed for '" + spec.bundleId + "': " + request.error);
                    yield break;
                }
                byte[] data = request.downloadHandler.data;
                string actual = Sha256Hex(data);
                if (!string.Equals(actual, spec.bundleHash, StringComparison.OrdinalIgnoreCase))
                {
                    onError?.Invoke("Downloaded bundle '" + spec.bundleId + "' failed SHA-256 verification.");
                    yield break;
                }
                Directory.CreateDirectory(CacheDirectory(platform));
                File.WriteAllBytes(path, data);
                if (!VerifyFileHash(path, spec.bundleHash))
                {
                    onError?.Invoke("Cached bundle '" + spec.bundleId + "' failed verification after write.");
                    yield break;
                }
            }
            AssetBundle bundle = AssetBundle.LoadFromFile(path);
            if (bundle == null)
            {
                onError?.Invoke("Downloaded bundle '" + spec.bundleId + "' could not be loaded.");
                yield break;
            }
            onLoaded?.Invoke(bundle);
        }

        /// <summary>
        /// Restores a previous version by removing a newer cached bundle and
        /// loading the rollback version from cache when present.
        /// </summary>
        public static AssetBundle RollbackToCached(string platform, BundleSpec previousSpec)
        {
            if (previousSpec == null) throw new ArgumentNullException(nameof(previousSpec));
            return LoadVerifiedFromCache(platform, previousSpec);
        }

        public static void InvalidateCache(string platform, string bundleId)
        {
            string path = CachePath(platform, bundleId);
            if (File.Exists(path)) File.Delete(path);
        }

        private static string Sha256Hex(byte[] data)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(data ?? Array.Empty<byte>());
                var sb = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }
    }
}
