using System;
using System.IO;
using System.Security.Cryptography;
using UnityEditor;
using UnityEngine;

namespace UnityLocalAssistant
{
    /// <summary>
    /// Validation rules for change proposals (Stage 1). Everything is checked
    /// before a proposal is registered; model-provided paths are never trusted.
    /// The only IO performed here is READING the target file's current content
    /// into memory for Modify/Delete proposals — nothing is ever written.
    /// </summary>
    public static class ChangeProposalValidator
    {
        public const string AllowedRoot = "Assets/Script/";

        /// <summary>
        /// The path firewall, usable on its own: normalizes a proposal path and
        /// enforces every structural rule (Assets/Script/ root, .cs extension,
        /// no traversal, no absolute path, no colon, length cap). The applier
        /// re-runs this on Apply so a stored proposal can never smuggle in a
        /// path that was not validated.
        /// </summary>
        public static bool ValidatePathOnly(string rawPath, out string normalized, out string error)
        {
            normalized = null;
            error = null;

            if (string.IsNullOrWhiteSpace(rawPath)) { error = "file path is required"; return false; }

            string path = rawPath.Trim().Replace('\\', '/').TrimEnd('/');
            if (path.Length == 0 || path.Contains("//")) { error = "malformed file path"; return false; }
            if (path.Contains("..")) { error = "path traversal is not allowed"; return false; }
            if (path.StartsWith("/") || (path.Length >= 2 && path[1] == ':')) { error = "absolute paths are not allowed"; return false; }
            if (path.Contains(':')) { error = "unexpected ':' in path"; return false; }
            if (!path.StartsWith(AllowedRoot, StringComparison.OrdinalIgnoreCase))
            {
                error = "proposals are restricted to " + AllowedRoot + " (got: " + path + ")";
                return false;
            }
            if (!path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) { error = "only .cs files can be proposed"; return false; }
            if (path.Length > ChangeProposal.MaxPathChars) { error = "path exceeds " + ChangeProposal.MaxPathChars + " characters"; return false; }

            normalized = path;
            return true;
        }

        /// <summary>
        /// Validates a draft proposal in place: normalizes the path, fills the
        /// original content/hash for Modify/Delete, and caps the summary.
        /// Returns false with an error when the proposal must be rejected.
        /// </summary>
        public static bool ValidateAndFill(ChangeProposal p, out string error, out string warning)
        {
            error = null;
            warning = null;

            if (p == null) { error = "proposal is empty"; return false; }

            if (!ValidatePathOnly(p.FilePath, out string path, out error)) return false;

            p.FilePath = path;

            if (!Enum.IsDefined(typeof(ProposedChangeType), p.ChangeType)) { error = "unknown change type"; return false; }

            // Content limits (documented in Phase4B-Notes.md).
            if (p.ChangeType != ProposedChangeType.Delete)
            {
                if (string.IsNullOrWhiteSpace(p.ProposedContent)) { error = "proposed content is empty"; return false; }
                if (p.ProposedContent.Length > ChangeProposal.MaxContentChars)
                {
                    error = "proposed content exceeds " + ChangeProposal.MaxContentChars + " characters (" + p.ProposedContent.Length + ")";
                    return false;
                }
            }
            else if (!string.IsNullOrEmpty(p.ProposedContent))
            {
                error = "delete proposals carry no content";
                return false;
            }

            if (p.Summary == null) p.Summary = string.Empty;
            if (p.Summary.Length > ChangeProposal.MaxSummaryChars)
                p.Summary = p.Summary.Substring(0, ChangeProposal.MaxSummaryChars) + "…";

            string guid = AssetDatabase.AssetPathToGUID(p.FilePath);
            // Create checks the filesystem directly: a file that exists on
            // disk but is not in the asset database yet (no .meta, e.g. just
            // written by an external editor) would be destroyed by a create,
            // so it must count as "exists". Modify/Delete keep the combined
            // check (the file must be a known, existing asset).
            bool exists = p.ChangeType == ProposedChangeType.Create
                ? File.Exists(Path.GetFullPath(p.FilePath))
                : (!string.IsNullOrEmpty(guid) && File.Exists(Path.GetFullPath(p.FilePath)));

            switch (p.ChangeType)
            {
                case ProposedChangeType.Modify:
                    if (!exists) { error = "cannot modify: file does not exist (" + p.FilePath + ")"; return false; }
                    ReadOriginal(p, out warning);
                    if (p.Validation == ProposalValidationStatus.Invalid)
                    {
                        error = warning;
                        return false;
                    }
                    break;

                case ProposedChangeType.Create:
                    if (exists) { error = "cannot create: file already exists (" + p.FilePath + ")"; return false; }
                    p.OriginalContent = null;
                    p.OriginalHash = null;
                    break;

                case ProposedChangeType.Delete:
                    if (!exists) { error = "cannot delete: file does not exist (" + p.FilePath + ")"; return false; }
                    ReadOriginal(p, out warning);
                    if (p.Validation == ProposalValidationStatus.Invalid)
                    {
                        error = warning;
                        return false;
                    }
                    warning = "delete proposals cannot be applied in Stage 1 (preview only)";
                    break;

                default:
                    error = "unknown change type";
                    return false;
            }

            if (p.ChangeType == ProposedChangeType.Modify &&
                string.Equals(p.OriginalContent, p.ProposedContent, StringComparison.Ordinal))
            {
                error = "proposed content is identical to the current file";
                return false;
            }

            p.Validation = ProposalValidationStatus.Valid;
            return true;
        }

        private static void ReadOriginal(ChangeProposal p, out string warning)
        {
            warning = null;
            try
            {
                var info = new FileInfo(Path.GetFullPath(p.FilePath));
                if (info.Length > ChangeProposal.MaxContentChars * 2)
                {
                    // Larger than twice the proposal budget: the diff would be
                    // unwieldy and the in-memory copy wasteful — reject via flag.
                    p.OriginalContent = null;
                    p.OriginalHash = null;
                    p.Validation = ProposalValidationStatus.Invalid;
                    warning = "original file exceeds the in-memory proposal size budget";
                    return;
                }

                p.OriginalContent = File.ReadAllText(info.FullName);
                p.OriginalHash = ComputeHash(p.OriginalContent);
                if (info.Length > ChangeProposal.MaxContentChars)
                    warning = "original file is large (" + info.Length + " bytes) — inline diff may be limited";
            }
            catch (Exception ex)
            {
                p.OriginalContent = null;
                p.OriginalHash = null;
                p.Validation = ProposalValidationStatus.Invalid;
                warning = "could not read original file: " + ex.Message;
            }
        }

        public static string ComputeHash(string content)
        {
            return ComputeHashFull(content).Substring(0, 12); // short display hash
        }

        /// <summary>
        /// Full 40-character SHA-1 over the UTF-8 bytes of the text. Used for
        /// backup verification and stale detection; the 12-char display hash is
        /// its prefix, so prefix comparison against a stored OriginalHash is
        /// exact.
        /// </summary>
        public static string ComputeHashFull(string content)
        {
            if (string.IsNullOrEmpty(content)) return "(empty)";
            using (var sha1 = SHA1.Create())
            {
                byte[] hash = sha1.ComputeHash(System.Text.Encoding.UTF8.GetBytes(content));
                var sb = new System.Text.StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        /// <summary>
        /// Safe display form of a (possibly full, short, or placeholder) hash:
        /// never throws, always bounded.
        /// </summary>
        public static string ShortHash(string fullHash, int length = 12)
        {
            if (string.IsNullOrEmpty(fullHash)) return "(none)";
            return fullHash.Length <= length ? fullHash : fullHash.Substring(0, length);
        }
    }
}
