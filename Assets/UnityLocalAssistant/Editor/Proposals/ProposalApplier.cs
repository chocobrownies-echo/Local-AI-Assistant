using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace UnityLocalAssistant
{
    /// <summary>
    /// Controlled application of an APPROVED modify or create proposal
    /// (Phase 4B Stage 2).
    ///
    /// Sequence (spec §4): validate status → confirm explicit approval →
    /// revalidate path/extension → confirm the target state (modify: the file
    /// exists; create: it does not) → recalculate the original SHA-1 (stale
    /// check, modify only) → create and verify a backup (modify only — a
    /// create has no original, its rollback deletes the new file) → write the
    /// proposed content → read it back and verify → refresh/reimport → wait
    /// for compilation → record the result. Any failure before the write
    /// refuses the operation; a failure after the write rolls back (restore
    /// the verified backup, or delete the newly created file) — exactly one
    /// rollback attempt, no repeated writes.
    ///
    /// Compilation is observed with EditorApplication.isCompiling /
    /// EditorApplication.isUpdating on update ticks (never blocking the main
    /// thread). The compile of an applied script causes a domain reload that
    /// destroys this class's static state, so the in-flight record lives in
    /// SessionState (survives reloads, cleared when the Editor exits — hence
    /// nothing can ever auto-execute after a Unity restart) and
    /// <see cref="ResumeIfNeeded"/> re-subscribes the watcher after a reload.
    /// A proposal is marked Applied only when BOTH the write verification and
    /// the compilation check succeeded.
    ///
    /// The applier is reachable ONLY from the review panel (plus tests). No
    /// model-facing tool can apply, approve or reject a proposal.
    /// </summary>
    public static class ProposalApplier
    {
        private const string RecordKey = "UnityLocalAssistant.ApplyRecord.V2";
        private const int IdleTicksBeforeEvaluate = 3;            // settle margin against flag flicker
        private const double MaxCompileWaitMinutes = 15;          // soft cap; timeout never auto-rolls back

        /// <summary>Fires after every state change so the review panel can refresh.</summary>
        public static event Action StateChanged;

        private enum RecordPhase { Idle, WaitingCompile, WaitingRollbackCompile }

        [Serializable]
        private class ApplyRecord
        {
            public string phase;            // RecordPhase name
            public string proposalId;
            public string assetPath;
            public string originalHashFull; // 40-char SHA-1 of the pre-apply content
            public string backupPath;
            public int errorCountBefore;    // console errors before the apply
            public long startedUtcTicks;
        }

        private static ApplyRecord _record;

        // Errors logged during the CURRENT compile cycle (since BeginApply, or
        // since the rollback refresh). The console itself accumulates entries
        // across recompiles, so a raw count delta cannot distinguish "the
        // rollback compile failed" from "stale errors from the failed compile
        // are still listed" — per-cycle collection via logMessageReceived can.
        private static readonly List<string> _freshErrors = new List<string>();
        private static readonly object _freshErrorsLock = new object();

        /// <summary>True while an application (or its rollback) is in flight.</summary>
        public static bool IsBusy
        {
            get
            {
                if (_record != null && _record.phase != RecordPhase.Idle.ToString()) return true;
                // The record can outlive the statics across a reload; only
                // report busy when a live proposal is actually in flight.
                return false;
            }
        }

        /// <summary>The proposal id currently being applied (or null).</summary>
        public static string BusyProposalId
        {
            get { return IsBusy && _record != null ? _record.proposalId : null; }
        }

        static ProposalApplier()
        {
            ReadRecord();
        }

        /// <summary>
        /// Called once after every domain reload: re-reads the SessionState
        /// record and, when an application was in flight, re-subscribes the
        /// compile watcher so the reload-triggered compile gets evaluated.
        /// </summary>
        public static void ResumeIfNeeded()
        {
            ReadRecord();
            if (_record == null || _record.phase == RecordPhase.Idle.ToString()) return;

            ChangeProposal p = ChangeProposalManager.Instance.GetById(_record.proposalId);
            if (p == null || !p.IsInFlight)
            {
                string lostId = _record.proposalId;
                string lostPath = _record.assetPath;
                string lostBackup = _record.backupPath;
                ClearRecord();
                Debug.LogError("[UnityLocalAssistant] an application record survived a reload without its proposal " +
                               "(" + lostId + ", " + lostPath + "). If the file was already " +
                               "written, recover manually from the backup: " + lostBackup);
                NotifyChanged();
                return;
            }

            SubscribeWatcher();
            // A script-triggered domain reload is itself the evidence that the
            // compile cycle ran (Unity compiles everything requested BEFORE
            // reloading), so the resumed watcher may evaluate as soon as the
            // flags settle instead of waiting for fresh activity.
            _sawActivity = true;
            SubscribeLogCapture();
            NotifyChanged();
        }

        /// <summary>
        /// Applies an approved modify proposal. Every pre-write failure refuses
        /// the operation without touching disk; only an explicit user action on
        /// an explicitly approved proposal can reach the write step.
        /// </summary>
        public static bool BeginApply(string proposalId, out string error)
        {
            error = null;
            ChangeProposalManager manager = ChangeProposalManager.Instance;

            // 1-2. One operation at a time; proposal must exist and be approved.
            if (IsBusy)
            {
                error = "another application is in progress (" + BusyProposalId + ") — wait for it to settle";
                return false;
            }

            ChangeProposal p = manager.GetById(proposalId);
            if (p == null)
            {
                error = "unknown proposal id: " + proposalId;
                return false;
            }
            if (p.State == ProposalAppState.Applied)
            {
                error = "proposal was already applied — applying again is not allowed";
                return false;
            }
            if (p.State != ProposalAppState.Approved || p.Approval != ProposalApprovalStatus.Approved)
            {
                error = "proposal is " + p.State + " — only an explicitly approved proposal can be applied " +
                        "(approve it first, then use Apply Approved Change)";
                return false;
            }

            // Stage 2 applies modifications of existing files and creation of
            // new ones. Deletion is preview-only (its undo is not restorable
            // from the asset database once confirmed).
            if (p.ChangeType != ProposedChangeType.Modify && p.ChangeType != ProposedChangeType.Create)
            {
                error = p.ChangeType + " proposals cannot be applied in Stage 2 — only modifications of an existing .cs file or creation of a new one";
                return false;
            }

            // 3. Revalidate path and extension independently of the stored proposal.
            if (!ChangeProposalValidator.ValidatePathOnly(p.FilePath, out string path, out error))
            {
                manager.ForceTransition(p, ProposalAppState.Failed);
                p.ApplicationNotes = "invalid target path: " + error;
                NotifyChanged();
                return false;
            }
            p.FilePath = path;

            // 4. Confirm the target state still holds. Modify: the file must
            // still exist. Create: it must still NOT exist (a file created in
            // the meantime is exactly the kind of conflict the stale check
            // guards against for modifications).
            string fullPath = Path.GetFullPath(p.FilePath);
            bool isCreate = p.ChangeType == ProposedChangeType.Create;
            if (isCreate && File.Exists(fullPath))
            {
                manager.ForceTransition(p, ProposalAppState.Failed);
                p.ApplicationNotes = "STALE: the file already exists now (" + p.FilePath + ") — it was created " +
                                     "after the proposal; discard and re-propose";
                NotifyChanged();
                return false;
            }
            if (!isCreate && !File.Exists(fullPath))
            {
                manager.ForceTransition(p, ProposalAppState.Failed);
                p.ApplicationNotes = "target file no longer exists: " + p.FilePath;
                NotifyChanged();
                return false;
            }

            // Never fight an in-flight compile; the watcher would race it.
            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                error = "the editor is compiling or importing — wait for it to finish, then apply again";
                return false;
            }

            // 5-6. Stale check (modify only): the on-disk content must still
            // match the hash captured when the proposal was created. A create
            // has no original — its captured hash stays null.
            string currentContent;
            if (isCreate)
            {
                currentContent = null;
            }
            else
            {
                try { currentContent = File.ReadAllText(fullPath); }
                catch (Exception ex)
                {
                    manager.ForceTransition(p, ProposalAppState.Failed);
                    p.ApplicationNotes = "could not read the target file: " + ex.Message;
                    NotifyChanged();
                    return false;
                }
            }
            string currentHashFull = isCreate ? "(none)" : ChangeProposalValidator.ComputeHashFull(currentContent);
            if (!isCreate && !string.IsNullOrEmpty(p.OriginalHash) && !currentHashFull.StartsWith(p.OriginalHash, StringComparison.Ordinal))
            {
                manager.ForceTransition(p, ProposalAppState.Failed);
                p.ApplicationNotes = "STALE: the file changed since the proposal was created (captured " + p.OriginalHash +
                                     ", now " + ChangeProposalValidator.ShortHash(currentHashFull) + ") — discard and re-propose";
                NotifyChanged();
                return false;
            }

            // Baseline for the compile check: errors BEFORE any modification.
            if (!ConsoleAnalyzer.CountErrors(out int errorCountBefore, out string countError))
            {
                error = "cannot read the console error count: " + countError;
                return false; // refused before anything happened; proposal stays Approved
            }

            // 7. Create and verify the backup (byte copy, outside Assets).
            // A create proposal has no original file — there is nothing to
            // back up; its rollback simply deletes the new file, so no
            // backup path is recorded.
            string backupPath = null;
            string backupHashFull = null;
            if (!isCreate &&
                !ProposalBackup.Create(p.FilePath, currentContent, p.OriginalHash,
                    out backupPath, out backupHashFull, out error))
            {
                manager.ForceTransition(p, ProposalAppState.Failed);
                p.ApplicationNotes = error + " — nothing was written";
                NotifyChanged();
                return false;
            }
            p.BackupPath = backupPath;
            p.BackupHash = backupHashFull;

            // The write is the point of no return: from here on any failure
            // rolls back (restore the verified backup, or delete the new file).
            manager.ForceTransition(p, ProposalAppState.Applying);
            p.CompileStatus = "pending";
            SubscribeLogCapture();

            _record = new ApplyRecord
            {
                phase = RecordPhase.WaitingCompile.ToString(),
                proposalId = p.Id,
                assetPath = p.FilePath,
                originalHashFull = currentHashFull,
                backupPath = backupPath,
                errorCountBefore = errorCountBefore,
                startedUtcTicks = DateTime.UtcNow.Ticks
            };
            WriteRecord();

            bool writeOk;
            try
            {
                // For a create the parent folder may not exist yet — create
                // it as part of the write.
                if (isCreate)
                {
                    string parentDir = Path.GetDirectoryName(fullPath);
                    if (!string.IsNullOrEmpty(parentDir) && !Directory.Exists(parentDir))
                        Directory.CreateDirectory(parentDir);
                }

                // 8. Write the proposed content, preserving the original BOM state.
                bool hadBom = FileHasUtf8Bom(fullPath);
                Encoding encoding = new UTF8Encoding(hadBom);
                File.WriteAllText(fullPath, p.ProposedContent ?? string.Empty, encoding);

                // 9-10. Read the written file back and verify it matches the proposal.
                string written = File.ReadAllText(fullPath);
                writeOk = string.Equals(written, p.ProposedContent ?? string.Empty, StringComparison.Ordinal);
                if (!writeOk) error = "write verification failed: the file on disk does not match the proposed content";
            }
            catch (Exception ex)
            {
                writeOk = false;
                error = "write failed: " + ex.Message;
            }

            if (!writeOk)
            {
                p.CompileStatus = "n/a";
                BeginRollback(p, error + " — initiating rollback", manager);
                return false;
            }

            // 11. Refresh/reimport so Unity picks the change up and compiles it.
            try
            {
                AssetDatabase.ImportAsset(p.FilePath, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
                AssetDatabase.Refresh();
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[UnityLocalAssistant] import after write failed (" + ex.Message +
                                 ") — the watcher will still evaluate the compile when it happens.");
            }

            // 12. Watch compilation on update ticks (and across the reload it causes).
            SubscribeWatcher();
            NotifyChanged();
            return true;
        }

        // ---- rollback ----

    /// <summary>
    /// Restores the verified backup over the target file (modify) or deletes
    /// the newly created file (create), verifies the resulting state against
    /// the original hash / absence, then refreshes and watches the recompile.
    /// Exactly ONE rollback attempt is made; if it fails the full recovery
    /// report goes to the panel and the console.
    /// </summary>
    private static void BeginRollback(ChangeProposal p, string reason, ChangeProposalManager manager)
        {
            manager.ForceTransition(p, ProposalAppState.RollingBack);
            p.RollbackStatus = "pending";
            p.ApplicationNotes = reason;
            Debug.LogWarning("[UnityLocalAssistant] " + p.Id + ": " + reason);

            // The rollback compile is a fresh evaluation cycle: errors logged
            // by the failed compile before it must not count against it.
            lock (_freshErrorsLock) _freshErrors.Clear();

            if (_record == null)
            {
                _record = new ApplyRecord
                {
                    phase = RecordPhase.WaitingRollbackCompile.ToString(),
                    proposalId = p.Id,
                    assetPath = p.FilePath,
                    backupPath = p.BackupPath,
                    startedUtcTicks = DateTime.UtcNow.Ticks
                };
            }
            _record.phase = RecordPhase.WaitingRollbackCompile.ToString();

            if (p.ChangeType == ProposedChangeType.Create)
            {
                // A create has no original to restore: the correct end state
                // is that the file (and any folder created just for it) is
                // gone again.
                string fullPath = Path.GetFullPath(p.FilePath);
                try
                {
                    if (File.Exists(fullPath)) File.Delete(fullPath);
                }
                catch (Exception ex)
                {
                    FailRollback(p, "could not delete the newly created file during rollback: " + ex.Message, manager);
                    return;
                }
                if (File.Exists(fullPath))
                {
                    FailRollback(p, "rollback could not remove the created file: " + fullPath, manager);
                    return;
                }

                // Best effort: remove parent folders created for this file,
                // newest first, only while EMPTY (never touch a folder that
                // holds user files).
                string dir = Path.GetDirectoryName(fullPath);
                string assetsRoot = Path.GetFullPath("Assets");
                while (!string.IsNullOrEmpty(dir) && dir.StartsWith(assetsRoot, StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        if (!Directory.Exists(dir)) break;
                        if (Directory.GetFileSystemEntries(dir).Length > 0) break;
                        Directory.Delete(dir);
                        dir = Path.GetDirectoryName(dir);
                    }
                    catch { break; }
                }

                // The file is gone — a plain refresh picks up the deletion;
                // ImportAsset would fail on a missing path.
                try
                {
                    AssetDatabase.Refresh();
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[UnityLocalAssistant] refresh after create-rollback failed (" + ex.Message + ").");
                }

                WriteRecord();
                SubscribeWatcher();
                NotifyChanged();
                return;
            }

            // Modify: restore the verified backup over the target file.
            if (string.IsNullOrEmpty(p.BackupPath) || !File.Exists(p.BackupPath))
            {
                FailRollback(p, "backup file is missing: " + p.BackupPath, manager);
                return;
            }

            try
            {
                string fullPath = Path.GetFullPath(p.FilePath);
                File.Copy(p.BackupPath, fullPath, overwrite: true);
            }
            catch (Exception ex)
            {
                FailRollback(p, "could not restore the backup over the target file: " + ex.Message, manager);
                return;
            }

            // Verify the restored content against the original hash.
            string restoredHash;
            try
            {
                restoredHash = ChangeProposalValidator.ComputeHashFull(File.ReadAllText(Path.GetFullPath(p.FilePath)));
            }
            catch (Exception ex)
            {
                FailRollback(p, "could not read the restored file for verification: " + ex.Message, manager);
                return;
            }

            if (!restoredHash.StartsWith(_record.originalHashFull ?? "", StringComparison.Ordinal) &&
                !restoredHash.StartsWith(p.OriginalHash ?? "", StringComparison.Ordinal))
            {
                FailRollback(p, "restored content hash " + ChangeProposalValidator.ShortHash(restoredHash) +
                                " does not match the original hash", manager);
                return;
            }

            try
            {
                AssetDatabase.ImportAsset(p.FilePath, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
                AssetDatabase.Refresh();
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[UnityLocalAssistant] import after rollback failed (" + ex.Message + ").");
            }

            WriteRecord();
            SubscribeWatcher();
            NotifyChanged();
        }

        /// <summary>
        /// Terminal rollback failure: report everything needed for manual
        /// recovery (paths + hashes + instructions) and stop. No retries.
        /// </summary>
        private static void FailRollback(ChangeProposal p, string reason, ChangeProposalManager manager)
        {
            string assetPath = p != null ? p.FilePath : (_record != null ? _record.assetPath : "(unknown)");
            string backupPath = p != null ? p.BackupPath : (_record != null ? _record.backupPath : "(unknown)");
            string originalHash = p != null ? (p.OriginalHash ?? "(unknown)")
                                             : (_record != null ? (_record.originalHashFull != null ? _record.originalHashFull.Substring(0, 12) : "(unknown)") : "(unknown)");

            string currentHash = "(unreadable)";
            try
            {
                if (!string.IsNullOrEmpty(assetPath) && !assetPath.StartsWith("("))
                {
                    string path = Path.GetFullPath(assetPath);
                    if (File.Exists(path))
                        currentHash = ChangeProposalValidator.ShortHash(ChangeProposalValidator.ComputeHashFull(File.ReadAllText(path)));
                }
            }
            catch { /* report path stays "(unreadable)" */ }

            string report = "ROLLBACK FAILED — manual recovery required.\n" +
                            "Target file: " + Path.GetFullPath(assetPath) + "\n" +
                            "Backup file: " + backupPath + "\n" +
                            "Original SHA-1: " + originalHash + "\n" +
                            "Current SHA-1: " + currentHash + "\n" +
                            "Reason: " + reason + "\n" +
                            "Recovery: close Unity, replace the target file's content with the backup file's content " +
                            "(plain text copy), then reopen the project and let it recompile.";

            if (p != null)
            {
                p.RollbackStatus = "failed";
                p.CompileStatus = "unknown";
                p.ApplicationNotes = report;
                manager.ForceTransition(p, ProposalAppState.RollbackFailed);
            }
            ClearRecord();
            Debug.LogError("[UnityLocalAssistant] " + (p != null ? p.Id : "(proposal lost)") + "\n" + report);
            NotifyChanged();
        }

        // ---- compile watching ----

        private static void SubscribeWatcher()
        {
            EditorApplication.update -= TickWatcher; // never double-subscribe
            EditorApplication.update += TickWatcher;
            _idleTicks = 0;
            _sawActivity = false;
        }

        private static void UnsubscribeWatcher()
        {
            EditorApplication.update -= TickWatcher;
        }

        private static void SubscribeLogCapture()
        {
            Application.logMessageReceived -= CaptureLogError; // never double-subscribe
            Application.logMessageReceived += CaptureLogError;
            lock (_freshErrorsLock) _freshErrors.Clear();
        }

        private static void UnsubscribeLogCapture()
        {
            Application.logMessageReceived -= CaptureLogError;
        }

        private static void CaptureLogError(string condition, string stackTrace, LogType type)
        {
            if (type != LogType.Error && type != LogType.Assert && type != LogType.Exception) return;
            if (!IsCompilerDiagnostic(condition)) return;
            lock (_freshErrorsLock)
            {
                if (_freshErrors.Count < 200) _freshErrors.Add(condition ?? "(no message)");
            }
        }

        /// <summary>
        /// The only reliable signature of a project-script compile error: C#
        /// compiler diagnostics always carry an "error CSxxxx" code (e.g.
        /// "Assets\\File.cs(12,34): error CS1002: ; expected"). This session's
        /// environment logs error-severity noise from several subsystems (the
        /// MCP bridge's port rebind, Package Manager access tokens, licensing)
        /// — prefix block-lists kept missing new sources, so the verdict is
        /// keyed to the compiler's own diagnostic format instead. Phase 4C.
        /// </summary>
        private static bool IsCompilerDiagnostic(string message)
        {
            return !string.IsNullOrEmpty(message) && message.Contains(": error CS", StringComparison.Ordinal);
        }

        private static int _idleTicks;
        private static bool _sawActivity;

        private static void TickWatcher()
        {
            if (_record == null || _record.phase == RecordPhase.Idle.ToString())
            {
                UnsubscribeWatcher();
                return;
            }

            bool busy = EditorApplication.isCompiling || EditorApplication.isUpdating;
            if (busy)
            {
                _idleTicks = 0;
                _sawActivity = true;
                return;
            }
            _idleTicks++;

            // Timeout: never auto-rollback on a timeout (the outcome is
            // unknown, not failed); surface everything for manual recovery.
            if ((DateTime.UtcNow.Ticks - _record.startedUtcTicks) / TimeSpan.TicksPerMinute >= MaxCompileWaitMinutes)
            {
                UnsubscribeWatcher();
                ChangeProposal p = ChangeProposalManager.Instance.GetById(_record.proposalId);
                if (p != null)
                {
                    ChangeProposalManager.Instance.ForceTransition(p, ProposalAppState.Failed);
                    p.CompileStatus = "timeout";
                    p.ApplicationNotes = "compilation did not settle within " + MaxCompileWaitMinutes +
                                         " minutes. The file WAS written (" + _record.assetPath + "); backup: " +
                                         _record.backupPath + ". Review the console, then keep or restore the backup manually.";
                    ClearRecord();
                    Debug.LogError("[UnityLocalAssistant] " + p.Id + " compile wait timed out.\n" + p.ApplicationNotes);
                    NotifyChanged();
                }
                return;
            }

            if (_idleTicks < IdleTicksBeforeEvaluate) return;
            if (!_sawActivity) return; // wait until at least one compile/update cycle was observed

            EvaluateAfterCompile();
        }

        /// <summary>
        /// Compile settled (idle after observed activity): the verdict is keyed
        /// to actual C# compiler diagnostics (messages carrying "error CS"
        /// codes) captured DURING the cycle, plus a console scan for any error
        /// that references the target file. Raw console error-count deltas are
        /// report-only — this environment logs error-severity infrastructure
        /// noise (bridge rebind, Package Manager tokens) that poisoned them.
        /// </summary>
        private static void EvaluateAfterCompile()
        {
            UnsubscribeWatcher();
            ChangeProposalManager manager = ChangeProposalManager.Instance;
            ChangeProposal p = manager.GetById(_record.proposalId);

            int freshErrorCount;
            string freshErrorHead;
            lock (_freshErrorsLock)
            {
                freshErrorCount = _freshErrors.Count;
                freshErrorHead = freshErrorCount > 0 ? _freshErrors[0] : null;
            }

            RecordPhase phase;
            Enum.TryParse(_record.phase, out phase);

            if (phase == RecordPhase.WaitingCompile)
            {
                // Belt and braces: scan the console itself for any error that
                // references the applied file (catches diagnostics that could
                // otherwise slip past the streaming capture).
                bool targetReferenced = false;
                var entries = ConsoleAnalyzer.ReadEntries(200, false, out string scanError);
                if (entries != null)
                {
                    foreach (var e in entries)
                    {
                        if (e.Message != null && e.Message.IndexOf(_record.assetPath ?? "\u0000", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            targetReferenced = true;
                            freshErrorHead = e.Message;
                            break;
                        }
                    }
                }

                if (freshErrorCount > 0 || targetReferenced)
                {
                    string why = freshErrorCount > 0
                        ? "compilation logged " + freshErrorCount + " compiler error(s) — first: " + freshErrorHead
                        : "console shows an error referencing the target file — first: " + freshErrorHead;
                    if (p != null)
                    {
                        p.CompileStatus = "errors";
                        BeginRollback(p, why + " — rolling back to the verified backup", manager);
                    }
                    else
                    {
                        string lostBackup = _record.backupPath;
                        ClearRecord();
                        Debug.LogError("[UnityLocalAssistant] compile errors after apply, but the proposal record is gone — " +
                                       "recover manually from the backup: " + lostBackup);
                        NotifyChanged();
                    }
                    return;
                }

                string appliedId = p != null ? p.Id : "?";
                string appliedPath = _record.assetPath;
                ConsoleAnalyzer.CountErrors(out int errorCountNow, out _);
                if (p != null)
                {
                    manager.ForceTransition(p, ProposalAppState.Applied);
                    p.CompileStatus = "clean";
                    p.RollbackStatus = "none";
                    p.AppliedUtc = DateTime.UtcNow;
                    p.ApplicationNotes = null;
                }
                ClearRecord();
                Debug.Log("[UnityLocalAssistant] proposal " + appliedId + " APPLIED and verified " +
                          "(" + appliedPath + "); no compiler diagnostics (" + errorCountNow +
                          " console error(s) incl. known infrastructure noise).");
                NotifyChanged();
                return;
            }

            if (phase == RecordPhase.WaitingRollbackCompile)
            {
                if (freshErrorCount > 0)
                {
                    FailRollback(p, "the rollback recompile still logs " + freshErrorCount +
                                    " compiler error(s) — first: " + freshErrorHead, manager);
                    return;
                }

                string rolledBackId = p != null ? p.Id : "?";
                string rolledBackPath = _record.assetPath;
                if (p != null)
                {
                    manager.ForceTransition(p, ProposalAppState.RolledBack);
                    p.CompileStatus = "restored";
                    p.RollbackStatus = "success";
                    p.ApplicationNotes = "rolled back to the verified backup after compile failure; project recompiled clean";
                }
                ClearRecord();
                Debug.Log("[UnityLocalAssistant] proposal " + rolledBackId + " rolled back successfully " +
                          "(" + rolledBackPath + "); no compiler diagnostics after restore.");
                NotifyChanged();
            }
        }

        // ---- record persistence (SessionState: survives reloads, dies with the Editor) ----

        private static void ReadRecord()
        {
            string json = SessionState.GetString(RecordKey, null);
            if (string.IsNullOrEmpty(json)) { _record = null; return; }
            try { _record = JsonUtility.FromJson<ApplyRecord>(json); }
            catch { _record = null; }
        }

        private static void WriteRecord()
        {
            if (_record == null) SessionState.EraseString(RecordKey);
            else SessionState.SetString(RecordKey, JsonUtility.ToJson(_record));
        }

        private static void ClearRecord()
        {
            _record = null;
            UnsubscribeWatcher();
            UnsubscribeLogCapture();
            lock (_freshErrorsLock) _freshErrors.Clear();
            SessionState.EraseString(RecordKey);
        }

        // ---- helpers ----

        /// <summary>
        /// TEST-ONLY hook: simulates an in-flight application so the self-test
        /// can verify the one-operation-at-a-time guard deterministically.
        /// Production code never calls this; the hook is cleared by the test.
        /// </summary>
        internal static void TestHook_SetBusyRecord(string fakeProposalId)
        {
            _record = new ApplyRecord
            {
                phase = RecordPhase.WaitingCompile.ToString(),
                proposalId = fakeProposalId,
                assetPath = "(test hook)",
                startedUtcTicks = DateTime.UtcNow.Ticks
            };
        }

        /// <summary>TEST-ONLY hook: clears the simulated busy record.</summary>
        internal static void TestHook_ClearBusyRecord()
        {
            if (_record != null && _record.assetPath == "(test hook)")
            {
                ClearRecord();
                UnsubscribeWatcher();
            }
        }

        private static bool FileHasUtf8Bom(string fullPath)
        {
            try
            {
                using (var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read))
                {
                    if (stream.Length < 3) return false;
                    return stream.ReadByte() == 0xEF && stream.ReadByte() == 0xBB && stream.ReadByte() == 0xBF;
                }
            }
            catch
            {
                return false;
            }
        }

        private static void NotifyChanged()
        {
            var handler = StateChanged;
            if (handler != null) handler();
        }
    }

    /// <summary>
    /// Domain-reload entry point: restore the proposal store first, then
    /// resume any application that was in flight. Restoring never applies
    /// anything — approved proposals are demoted to Pending by the manager.
    /// </summary>
    [InitializeOnLoad]
    internal static class ProposalApplierBootstrap
    {
        static ProposalApplierBootstrap()
        {
            ChangeProposalManager.Instance.RestoreFromSession();
            ProposalApplier.ResumeIfNeeded();
        }
    }
}
