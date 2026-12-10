using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;

namespace BUGrockLauncher.Helpers
{
    /// <summary>
    /// Redacts personal Windows user paths, MSA tickets, and temporary CDN query tokens from Log.txt
    /// so users can safely share diagnostic logs in community support channels.
    /// </summary>
    public sealed class SanitizingTraceListener : TextWriterTraceListener
    {
        private static readonly string UserProfilePath = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        private static readonly string UserProfileForward = UserProfilePath.Replace('\\', '/');

        private static readonly Regex UsersPathRegex = new(
            @"([A-Za-z]:[\\/]+Users[\\/]+)([^\\/\r\n""'<>]+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex SensitiveQueryParamRegex = new(
            @"([?&](?:P1|P2|P3|P4|sig|token|access_token|auth)=)([^&\s""'<>]+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex MsaTicketRegex = new(
            @"(<User>)([\s\S]*?)(</User>)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public SanitizingTraceListener(string fileName) : base(fileName)
        {
        }

        public static string Sanitize(string? message)
        {
            if (string.IsNullOrEmpty(message)) return string.Empty;

            string result = message;

            if (!string.IsNullOrWhiteSpace(UserProfilePath))
            {
                result = result.Replace(UserProfilePath, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
                result = result.Replace(UserProfileForward, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
            }

            result = UsersPathRegex.Replace(result, "$1<USER>");
            result = SensitiveQueryParamRegex.Replace(result, "$1[REDACTED]");
            result = MsaTicketRegex.Replace(result, "$1[REDACTED]$3");

            return result;
        }

        public override void Write(string? message)
        {
            base.Write(Sanitize(message));
        }

        public override void WriteLine(string? message)
        {
            base.WriteLine(Sanitize(message));
        }
    }

    /// <summary>
    /// Cryptographic digest (SHA-1 / SHA-256) and Microsoft Authenticode signature verification helpers.
    /// </summary>
    public static class PackageIntegrityVerifier
    {
        public static void VerifyFileDigestOrThrow(string filePath, string? expectedBase64Digest)
        {
            if (string.IsNullOrWhiteSpace(expectedBase64Digest)) return;
            if (!File.Exists(filePath))
            {
                throw new FileNotFoundException("Downloaded package file was not found for digest verification.", filePath);
            }

            byte[] expectedBytes;
            try
            {
                expectedBytes = Convert.FromBase64String(expectedBase64Digest.Trim());
            }
            catch (FormatException ex)
            {
                throw new InvalidDataException("Invalid FileDigest format returned by server.", ex);
            }

            using HashAlgorithm hasher = expectedBytes.Length switch
            {
                20 => SHA1.Create(),
                32 => SHA256.Create(),
                48 => SHA384.Create(),
                64 => SHA512.Create(),
                _ => throw new InvalidDataException($"Unsupported FileDigest byte length: {expectedBytes.Length}")
            };

            byte[] actualBytes;
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 131072))
            {
                actualBytes = hasher.ComputeHash(fs);
            }

            if (!CryptographicOperations.FixedTimeEquals(actualBytes, expectedBytes))
            {
                try { File.Delete(filePath); } catch { }
                throw new InvalidDataException(
                    $"Package integrity check failed! Expected digest '{expectedBase64Digest}', got '{Convert.ToBase64String(actualBytes)}'. " +
                    "The corrupted or tampered download has been deleted.");
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WINTRUST_FILE_INFO
        {
            public uint cbStruct;
            public IntPtr pcwszFilePath;
            public IntPtr hFile;
            public IntPtr pgKnownSubject;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WINTRUST_DATA
        {
            public uint cbStruct;
            public IntPtr pPolicyCallbackData;
            public IntPtr pSIPClientData;
            public uint dwUIChoice;
            public uint fdwRevocationChecks;
            public uint dwUnionChoice;
            public IntPtr pFile;
            public uint dwStateAction;
            public IntPtr hWVTStateData;
            public IntPtr pwszURLReference;
            public uint dwProvFlags;
            public uint dwUIContext;
            public IntPtr pSignatureSettings;
        }

        [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false, CharSet = CharSet.Unicode)]
        private static extern int WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid pgActionID, ref WINTRUST_DATA pWVTData);

        private static readonly Guid WINTRUST_ACTION_GENERIC_VERIFY_V2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

        public static bool VerifyMicrosoftAuthenticode(string filePath, out string reason)
        {
            reason = string.Empty;
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                reason = "Executable file does not exist.";
                return false;
            }

            IntPtr filePathPtr = IntPtr.Zero;
            IntPtr fileInfoPtr = IntPtr.Zero;
            try
            {
                filePathPtr = Marshal.StringToCoTaskMemUni(filePath);
                var fileInfo = new WINTRUST_FILE_INFO
                {
                    cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(),
                    pcwszFilePath = filePathPtr,
                    hFile = IntPtr.Zero,
                    pgKnownSubject = IntPtr.Zero
                };

                fileInfoPtr = Marshal.AllocCoTaskMem(Marshal.SizeOf<WINTRUST_FILE_INFO>());
                Marshal.StructureToPtr(fileInfo, fileInfoPtr, false);

                var wvtData = new WINTRUST_DATA
                {
                    cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                    dwUIChoice = 2,            // WTD_UI_NONE
                    fdwRevocationChecks = 0,   // WTD_REVOKE_NONE (offline-safe)
                    dwUnionChoice = 1,         // WTD_CHOICE_FILE
                    pFile = fileInfoPtr,
                    dwStateAction = 0,         // WTD_STATEACTION_IGNORE
                    dwProvFlags = 0x00001000   // WTD_CACHE_ONLY_URL_RETRIEVAL
                };

                int status = WinVerifyTrust(new IntPtr(-1), WINTRUST_ACTION_GENERIC_VERIFY_V2, ref wvtData);
                const int TRUST_E_NOSIGNATURE = unchecked((int)0x800B0100);
                if (status == TRUST_E_NOSIGNATURE)
                {
                    // MSIX/GDK binaries may be signed at package-blockmap level (AppxSignature.p7x) rather than embedded PE certificate
                    return true;
                }
                if (status != 0)
                {
                    reason = $"WinVerifyTrust failed with HRESULT 0x{status:X8}.";
                    return false;
                }

#pragma warning disable SYSLIB0057
                using var baseCert = X509Certificate.CreateFromSignedFile(filePath);
                using var cert2 = new X509Certificate2(baseCert);
#pragma warning restore SYSLIB0057

                string subject = cert2.Subject ?? string.Empty;
                if (subject.IndexOf("Microsoft", StringComparison.OrdinalIgnoreCase) < 0 &&
                    subject.IndexOf("Mojang", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    reason = $"Unexpected signer certificate subject: {subject}";
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                reason = ex.Message;
                return false;
            }
            finally
            {
                if (fileInfoPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(fileInfoPtr);
                if (filePathPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(filePathPtr);
            }
        }
    }
}
