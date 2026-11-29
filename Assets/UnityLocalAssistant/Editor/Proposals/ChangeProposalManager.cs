using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace UnityLocalAssistant
{
    /// <summary>
    /// Registry of change proposals (Stage 1 + Stage 2). Registration,
    /// approval, rejection and discard are guarded state transitions; the
    /// application service performs the disk work.
    ///
    /// Session persistence (Stage 2): the store is serialized to
    /// <see cref="SessionState"/> after every mutation so a domain reload
    /// (e.g. the recompile triggered by an application) cannot silently lose
    /// an in-flight application. On restore, Pending/Approved proposals are
    /// DEMOTED to Pending — an approval never survives a reload, and nothing
    /// is ever auto-applied after Unity restarts (SessionState is cleared
    /// when the Editor process exits, so a fresh session starts empty).
    /// </summary>
    public sealed class ChangeProposalManager
    {
        public const int MaxActiveProposals = 20;
        private const string SessionKey = "UnityLocalAssistant.ProposalStore.V2";

        public static ChangeProposalManager Instance { get; } = new ChangeProposalManager();

        private readonly List<ChangeProposal> _proposals = new List<ChangeProposal>();
        private int _counter;
        private bool _restored;

        private ChangeProposalManager() { }

        public int Count { get { return _proposals.Count; } }

        /// <summary>
        /// Registers an already-validated proposal. Duplicate proposals for the
        /// same target file are rejected unless the earlier one was discarded.
        /// </summary>
        public bool TryRegister(ChangeProposal draft, out ChangeProposal registered, out string error)
        {
            registered = null;
            error = null;

            if (_proposals.Count >= MaxActiveProposals)
            {
                error = "proposal store is full (" + MaxActiveProposals + ") — discard or reject some first";
                return false;
            }

            foreach (ChangeProposal existing in _proposals)
            {
                if (string.Equals(existing.FilePath, draft.FilePath, StringComparison.OrdinalIgnoreCase))
                {
                    error = "an active proposal already exists for " + draft.FilePath +
                            " (" + existing.Id + ") — discard it first to propose a replacement";
                    return false;
                }
            }

            _counter++;
            draft.Id = "PROP-" + _counter.ToString("D3") + "-" + Guid.NewGuid().ToString("N").Substring(0, 4);
            draft.CreatedUtc = DateTime.UtcNow;
            draft.State = ProposalAppState.Pending;
            draft.Approval = ProposalApprovalStatus.AwaitingReview;
            draft.CompileStatus = "n/a";
            draft.RollbackStatus = "none";
            _proposals.Add(draft);
            registered = draft;
            Persist();
            return true;
        }

        public IReadOnlyList<ChangeProposal> All { get { return _proposals; } }

        public ChangeProposal GetById(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            return _proposals.Find(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Records a review decision. Approve: Pending → Approved. Reject:
        /// Pending or Approved → Rejected (an approved proposal may still be
        /// rejected before it is applied). Approval and application remain
        /// separate — approving never writes to disk.
        /// </summary>
        public bool SetApproval(string id, bool approved, out string error)
        {
            ChangeProposal p = GetById(id);
            if (p == null) { error = "unknown proposal id: " + id; return false; }

            if (approved)
            {
                if (!TryTransition(p, ProposalAppState.Approved, out error)) return false;
                p.Approval = ProposalApprovalStatus.Approved;
                p.State = ProposalAppState.Approved;
            }
            else
            {
                if (!TryTransition(p, ProposalAppState.Rejected, out error)) return false;
                p.Approval = ProposalApprovalStatus.Rejected;
                p.State = ProposalAppState.Rejected;
            }
            Persist();
            return true;
        }

        /// <summary>
        /// Removes a proposal from the store entirely. In-flight proposals
        /// (Applying/RollingBack) cannot be discarded until they settle.
        /// </summary>
        public bool Discard(string id, out string error)
        {
            ChangeProposal p = GetById(id);
            if (p == null) { error = "unknown proposal id: " + id; return false; }
            if (p.IsInFlight)
            {
                error = "proposal is " + p.State + " — wait for the application to settle before discarding";
                return false;
            }
            p.State = ProposalAppState.Discarded;
            _proposals.Remove(p);
            Persist();
            error = null;
            return true;
        }

        /// <summary>
        /// Validates a state transition against the Stage 2 lifecycle. Any
        /// invalid transition is refused with a human-readable error, so
        /// duplicate application and out-of-order moves are impossible.
        /// </summary>
        public bool TryTransition(ChangeProposal p, ProposalAppState target, out string error)
        {
            // Assigned up front: the many `return true` paths below leave it null.
            error = null;
            if (p == null) { error = "proposal is empty"; return false; }

            switch (p.State)
            {
                case ProposalAppState.Pending:
                    if (target == ProposalAppState.Approved || target == ProposalAppState.Rejected ||
                        target == ProposalAppState.Discarded) return true;
                    break;

                case ProposalAppState.Approved:
                    // Failed covers pre-write refusals (stale file, missing
                    // target, backup failure): the proposal cannot be applied
                    // and must not stay approved.
                    if (target == ProposalAppState.Applying || target == ProposalAppState.Rejected ||
                        target == ProposalAppState.Discarded || target == ProposalAppState.Failed) return true;
                    if (target == ProposalAppState.Approved) { error = "proposal is already approved"; return false; }
                    break;

                case ProposalAppState.Applying:
                    if (target == ProposalAppState.Applied || target == ProposalAppState.Failed ||
                        target == ProposalAppState.RollingBack) return true;
                    break;

                case ProposalAppState.Applied:
                    if (target == ProposalAppState.Discarded) return true;
                    if (target == ProposalAppState.Applying) { error = "proposal was already applied — applying again is not allowed"; return false; }
                    break;

                case ProposalAppState.Failed:
                case ProposalAppState.RolledBack:
                case ProposalAppState.RollbackFailed:
                    if (target == ProposalAppState.Discarded) return true;
                    break;

                case ProposalAppState.RollingBack:
                    if (target == ProposalAppState.RolledBack || target == ProposalAppState.RollbackFailed) return true;
                    break;

                case ProposalAppState.Rejected:
                    if (target == ProposalAppState.Discarded) return true;
                    break;

                case ProposalAppState.Discarded:
                    break; // removed from the store; nothing transitions out of Discarded
            }

            error = "invalid state transition: " + p.State + " → " + target;
            return false;
        }

        /// <summary>Applies an already-validated transition (used by the applier service).</summary>
        public void ForceTransition(ChangeProposal p, ProposalAppState target)
        {
            p.State = target;
            Persist();
        }

        /// <summary>
        /// Serializes the store into SessionState (survives domain reloads,
        /// dies with the Editor process). This is recovery metadata only —
        /// restoring never executes anything.
        /// </summary>
        public void Persist()
        {
            try
            {
                var records = new List<ProposalRecord>(_proposals.Count);
                foreach (ChangeProposal p in _proposals) records.Add(ProposalRecord.From(p));
                var wrapper = new ProposalRecordList { items = records.ToArray() };
                SessionState.SetString(SessionKey, JsonUtility.ToJson(wrapper));
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogWarning("[UnityLocalAssistant] proposal store persistence failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Rebuilds the store after a domain reload. Non-terminal reviewable
        /// states (Pending/Approved) are demoted to Pending with a note, so
        /// approval never survives a reload and nothing auto-applies.
        /// In-flight states are kept verbatim so the application service can
        /// resume and settle them.
        /// </summary>
        public void RestoreFromSession()
        {
            if (_restored) return;
            _restored = true;

            string json = SessionState.GetString(SessionKey, null);
            if (string.IsNullOrEmpty(json)) return;

            try
            {
                var wrapper = JsonUtility.FromJson<ProposalRecordList>(json);
                if (wrapper == null || wrapper.items == null) return;

                foreach (ProposalRecord r in wrapper.items)
                {
                    ChangeProposal p = r.ToProposal();
                    if (p == null || GetById(p.Id) != null) continue;

                    if (p.State == ProposalAppState.Pending || p.State == ProposalAppState.Approved)
                    {
                        p.State = ProposalAppState.Pending;
                        p.Approval = ProposalApprovalStatus.AwaitingReview;
                        p.ApplicationNotes = "approval cleared by domain reload — review and approve again to apply";
                    }
                    else if (p.IsInFlight)
                    {
                        p.ApplicationNotes = (p.ApplicationNotes ?? "") +
                            " [recovered after domain reload — application result pending]";
                    }
                    _proposals.Add(p);

                    // Keep the id counter ahead of every restored id.
                    if (p.Id != null && p.Id.StartsWith("PROP-", StringComparison.Ordinal))
                    {
                        string num = p.Id.Substring(5);
                        int dash = num.IndexOf('-');
                        if (dash > 0 && int.TryParse(num.Substring(0, dash), out int n) && n > _counter) _counter = n;
                    }
                }
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogWarning("[UnityLocalAssistant] proposal store restore failed: " + ex.Message);
            }
        }

        // ---- SessionState serialization DTOs (JsonUtility-friendly) ----

        [Serializable]
        internal class ProposalRecord
        {
            public string id;
            public string filePath;
            public string changeType;
            public string originalContent;
            public string originalHash;
            public string proposedContent;
            public string summary;
            public long createdUtcTicks;
            public string validation;
            public string validationNotes;
            public string approval;
            public string state;
            public string backupPath;
            public string backupHash;
            public long appliedUtcTicks;
            public string compileStatus;
            public string rollbackStatus;
            public string applicationNotes;

            public static ProposalRecord From(ChangeProposal p)
            {
                return new ProposalRecord
                {
                    id = p.Id,
                    filePath = p.FilePath,
                    changeType = p.ChangeType.ToString(),
                    originalContent = p.OriginalContent,
                    originalHash = p.OriginalHash,
                    proposedContent = p.ProposedContent,
                    summary = p.Summary,
                    createdUtcTicks = p.CreatedUtc.Ticks,
                    validation = p.Validation.ToString(),
                    validationNotes = p.ValidationNotes,
                    approval = p.Approval.ToString(),
                    state = p.State.ToString(),
                    backupPath = p.BackupPath,
                    backupHash = p.BackupHash,
                    appliedUtcTicks = p.AppliedUtc.Ticks,
                    compileStatus = p.CompileStatus,
                    rollbackStatus = p.RollbackStatus,
                    applicationNotes = p.ApplicationNotes
                };
            }

            public ChangeProposal ToProposal()
            {
                try
                {
                    // JsonUtility serializes null strings as ""; normalize the
                    // nullable ones back so "never backed up" stays null and
                    // cannot be mistaken for a real (short) value downstream.
                    var p = new ChangeProposal
                    {
                        Id = string.IsNullOrEmpty(id) ? null : id,
                        FilePath = string.IsNullOrEmpty(filePath) ? null : filePath,
                        OriginalHash = string.IsNullOrEmpty(originalHash) ? null : originalHash,
                        ProposedContent = string.IsNullOrEmpty(proposedContent) ? null : proposedContent,
                        Summary = string.IsNullOrEmpty(summary) ? null : summary,
                        ValidationNotes = string.IsNullOrEmpty(validationNotes) ? null : validationNotes,
                        BackupPath = string.IsNullOrEmpty(backupPath) ? null : backupPath,
                        BackupHash = string.IsNullOrEmpty(backupHash) ? null : backupHash,
                        CompileStatus = string.IsNullOrEmpty(compileStatus) ? "n/a" : compileStatus,
                        RollbackStatus = string.IsNullOrEmpty(rollbackStatus) ? "none" : rollbackStatus,
                        ApplicationNotes = string.IsNullOrEmpty(applicationNotes) ? null : applicationNotes
                    };
                    if (appliedUtcTicks != 0) p.AppliedUtc = new DateTime(appliedUtcTicks, DateTimeKind.Utc);
                    if (createdUtcTicks != 0) p.CreatedUtc = new DateTime(createdUtcTicks, DateTimeKind.Utc);

                    Enum.TryParse(changeType, out p.ChangeType);
                    Enum.TryParse(validation, out p.Validation);
                    Enum.TryParse(approval, out p.Approval);
                    if (!Enum.TryParse(state, out p.State)) p.State = ProposalAppState.Pending;
                    // Content-less records (safety trim) restore as metadata only.
                    if (p.ChangeType == ProposedChangeType.Modify && string.IsNullOrEmpty(p.ProposedContent) &&
                        !p.IsTerminal && !p.IsInFlight)
                    {
                        p.Validation = ProposalValidationStatus.Invalid;
                        p.ValidationNotes = (p.ValidationNotes ?? "") + " [content trimmed by session persistence — re-propose to apply]";
                    }
                    return p;
                }
                catch
                {
                    return null;
                }
            }
        }

        [Serializable]
        internal class ProposalRecordList
        {
            public ProposalRecord[] items;
        }
    }
}
