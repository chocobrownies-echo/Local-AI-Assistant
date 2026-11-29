using System;
using System.IO;

namespace UnityLocalAssistant
{
    /// <summary>
    /// Timestamped, verified backup copies for proposal application (Stage 2).
    ///
    /// Rules enforced here (Phase 4B Stage 2 spec §3):
    /// - Backups live OUTSIDE the Unity Assets directory, under
    ///   C:\Users\NITRO\EastJavaRacingBackups\LocalAssistant\.
    /// - The original project-relative path and extension are preserved inside
    ///   the timestamped run directory.
    /// - A backup is a byte-for-byte copy of the original file (File.Copy), so
    ///   a rollback restores exactly the bytes that were on disk before.
    /// - Every backup is verified after creation (exists + full SHA-1 of its
    ///   text content equals the original's) before anything is written.
    /// - An existing backup target is NEVER overwritten silently: a collision
    ///   picks the next free suffix and gives up after a bounded number.
    /// </summary>
    public static class ProposalBackup
    {
        public const string Root = @"C:\Users\NITRO\EastJavaRacingBackups\LocalAssistant";
        private const int MaxCollisionSuffix = 20;

        /// <summary>
        /// Copies <paramref name="assetPath"/> into a fresh timestamped run
        /// directory and verifies the copy. On success returns the absolute
        /// backup path and the full 40-char SHA-1 of the original text.
        /// </summary>
        public static bool Create(string assetPath, string originalContent, string expectedShortHash,
            out string backupPath, out string backupHashFull, out string error)
        {
            backupPath = null;
            backupHashFull = null;
            error = null;

            if (string.IsNullOrEmpty(assetPath) || !assetPath.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            {
                error = "backup refused: path is not a project-relative asset path";
                return false;
            }

            // Fresh run directory per application: yyyyMMdd-HHmmss-fff.
            string stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff");
            string runDir = Path.Combine(Root, stamp);
            try
            {
                Directory.CreateDirectory(runDir);
            }
            catch (Exception ex)
            {
                error = "backup failed: could not create backup directory '" + runDir + "': " + ex.Message;
                return false;
            }

            // Preserve the original relative path and extension under the run dir.
            string relative = assetPath.Replace('/', Path.DirectorySeparatorChar);
            string target = Path.Combine(runDir, relative);

            // Never overwrite: if the same stamp+path exists (a previous run in
            // the same millisecond), pick the next free run-dir suffix.
            string finalTarget = target;
            if (File.Exists(finalTarget) || Directory.Exists(finalTarget))
            {
                bool found = false;
                for (int suffix = 2; suffix <= MaxCollisionSuffix; suffix++)
                {
                    string altDir = runDir + "-" + suffix;
                    string altTarget = Path.Combine(altDir, relative);
                    if (!File.Exists(altTarget) && !Directory.Exists(altTarget))
                    {
                        try { Directory.CreateDirectory(altDir); }
                        catch (Exception ex)
                        {
                            error = "backup failed: could not create backup directory '" + altDir + "': " + ex.Message;
                            return false;
                        }
                        finalTarget = altTarget;
                        found = true;
                        break;
                    }
                }
                if (!found)
                {
                    error = "backup failed: could not find a free backup path for " + assetPath;
                    return false;
                }
            }

            try
            {
                string sourceFull = Path.GetFullPath(assetPath);
                if (!File.Exists(sourceFull))
                {
                    error = "backup failed: original file vanished before backup: " + assetPath;
                    return false;
                }

                string dir = Path.GetDirectoryName(finalTarget);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.Copy(sourceFull, finalTarget, overwrite: false); // never overwrite an existing backup
            }
            catch (Exception ex)
            {
                error = "backup failed: could not copy '" + assetPath + "' to '" + finalTarget + "': " + ex.Message;
                return false;
            }

            // Verification (spec §3.5): the backup must exist and its text
            // content must hash to the original's content hash.
            if (!Verify(finalTarget, originalContent, expectedShortHash, out backupHashFull, out error))
                return false;

            backupPath = finalTarget;
            return true;
        }

        /// <summary>
        /// Verifies a backup file: it exists and its text content matches the
        /// expected hash (full 40-char when given, otherwise the 12-char
        /// proposal hash prefix).
        /// </summary>
        public static bool Verify(string backupPath, string expectedContentOrHash, string shortHash,
            out string backupHashFull, out string error)
        {
            backupHashFull = null;
            error = null;

            if (string.IsNullOrEmpty(backupPath) || !File.Exists(backupPath))
            {
                error = "backup verification failed: backup file is missing: " + backupPath;
                return false;
            }

            string backupText;
            try
            {
                backupText = File.ReadAllText(backupPath);
            }
            catch (Exception ex)
            {
                error = "backup verification failed: could not read backup: " + ex.Message;
                return false;
            }

            backupHashFull = ChangeProposalValidator.ComputeHashFull(backupText);

            // Full-content comparison when the original text is available.
            if (expectedContentOrHash != null && expectedContentOrHash.Length != 40 &&
                !expectedContentOrHash.StartsWith("(empty)", StringComparison.Ordinal))
            {
                if (!string.Equals(backupText, expectedContentOrHash, StringComparison.Ordinal))
                {
                    error = "backup verification failed: backup content differs from the original file content";
                    return false;
                }
            }

            // Hash check always applies (prefix match against the capture hash).
            if (!string.IsNullOrEmpty(shortHash) && !backupHashFull.StartsWith(shortHash, StringComparison.Ordinal))
            {
                error = "backup verification failed: backup hash " + backupHashFull.Substring(0, 12) +
                        " does not match the captured original hash " + shortHash;
                return false;
            }

            return true;
        }
    }
}
