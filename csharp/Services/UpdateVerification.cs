using System;
using System.IO;
using System.Security.Cryptography;

namespace OpenPixel.Services
{
    /// <summary>
    /// Integrity checks for downloaded updates. Pure helpers so the self-test can
    /// exercise them without touching the network or the user's install.
    /// </summary>
    public static class UpdateVerification
    {
        public const int Sha256HexLength = 64;

        /// <summary>
        /// True only for HTTPS URLs on GitHub itself or GitHub's asset storage.
        /// Every redirect hop of a download is checked with this as well.
        /// </summary>
        public static bool IsAllowedDownloadUri(Uri uri)
        {
            if (uri == null || !uri.IsAbsoluteUri) return false;
            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
            if (!uri.IsDefaultPort) return false;
            if (!string.IsNullOrEmpty(uri.UserInfo)) return false;
            string host = uri.Host ?? "";
            return string.Equals(host, "github.com", StringComparison.OrdinalIgnoreCase)
                || host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsAllowedDownloadUrl(string url)
            => Uri.TryCreate(url, UriKind.Absolute, out Uri uri) && IsAllowedDownloadUri(uri);

        /// <summary>
        /// Parses GitHub's release asset digest ("sha256:&lt;64 hex&gt;") into
        /// lowercase hex. Any other algorithm or malformed value is rejected.
        /// </summary>
        public static bool TryParseSha256Digest(string digest, out string hex)
        {
            hex = "";
            if (string.IsNullOrWhiteSpace(digest)) return false;
            string trimmed = digest.Trim();
            const string prefix = "sha256:";
            if (!trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
            string candidate = trimmed.Substring(prefix.Length).Trim();
            if (!IsHexSha256(candidate)) return false;
            hex = candidate.ToLowerInvariant();
            return true;
        }

        private static bool IsHexSha256(string value)
        {
            if (value == null || value.Length != Sha256HexLength) return false;
            for (int i = 0; i < value.Length; ++i)
            {
                char c = value[i];
                bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!ok) return false;
            }
            return true;
        }

        public static string ComputeSha256Hex(string path)
        {
            try
            {
                using var fs = File.OpenRead(path);
                return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
            }
            catch
            {
                return "";
            }
        }

        /// <summary>
        /// Checks a downloaded or cached update file against the size and SHA-256
        /// digest published for its release asset.
        /// </summary>
        public static bool VerifyFile(string path, long expectedSizeBytes, string expectedSha256Hex, out string error)
        {
            error = "";
            if (string.IsNullOrWhiteSpace(expectedSha256Hex) || !IsHexSha256(expectedSha256Hex.Trim()))
            {
                error = "The release does not publish a valid SHA-256 checksum.";
                return false;
            }
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                error = "The downloaded update file is missing.";
                return false;
            }

            string expected = expectedSha256Hex.Trim().ToLowerInvariant();
            try
            {
                using var fs = File.OpenRead(path);
                if (fs.Length == 0)
                {
                    error = "The downloaded update file is empty.";
                    return false;
                }
                if (expectedSizeBytes > 0 && fs.Length != expectedSizeBytes)
                {
                    error = "The downloaded update file is incomplete.";
                    return false;
                }
                string actual = Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
                if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                {
                    error = "The downloaded update failed its SHA-256 integrity check.";
                    return false;
                }
                return true;
            }
            catch
            {
                error = "The downloaded update could not be read or verified.";
                return false;
            }
        }
    }
}
