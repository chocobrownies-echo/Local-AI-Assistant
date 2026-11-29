using System;

namespace UnityLocalAssistant
{
    public enum ProposedChangeType
    {
        Modify,
        Create,
        Delete
    }

    public enum ProposalValidationStatus
    {
        Valid,
        Invalid
    }

    public enum ProposalApprovalStatus
    {
        AwaitingReview,
        Approved,
        Rejected
    }

    /// <summary>
    /// Stage 2 application lifecycle. Approval and application remain separate
    /// operations: only an explicit "Apply Approved Change" click in the review
    /// panel may move a proposal into Applying, and nothing ever auto-applies
    /// after a domain reload (approved proposals are demoted back to Pending).
    /// </summary>
    public enum ProposalAppState
    {
        Pending,
        Approved,
        Applying,
        Applied,
        Failed,
        RollingBack,
        RolledBack,
        RollbackFailed,
        Rejected,
        Discarded
    }

    /// <summary>
    /// A single code-change proposal. Stage 1 registered in-memory proposals
    /// only; Stage 2 adds the controlled application service (backup → write →
    /// verify → compile watch → rollback on failure). The model can never
    /// apply, approve or reject — those are panel actions exclusively.
    /// </summary>
    public sealed class ChangeProposal
    {
        public const int MaxContentChars = 262144;   // 256 KB per content side
        public const int MaxSummaryChars = 300;
        public const int MaxPathChars = 200;

        public string Id;                            // short readable id, e.g. "PROP-1a2b3c4d"
        public string FilePath;                      // project-relative, always under Assets/Script/
        public ProposedChangeType ChangeType;
        public string OriginalContent;               // null for Create; disk content for Modify/Delete
        public string OriginalHash;                  // SHA-1 (12-char prefix) of the original content at capture time
        public string ProposedContent;               // empty for Delete
        public string Summary;
        public DateTime CreatedUtc;
        public ProposalValidationStatus Validation;
        public string ValidationNotes;               // warnings (e.g. "delete is preview-only")
        public ProposalApprovalStatus Approval;

        // ---- Stage 2 application state ----
        public ProposalAppState State = ProposalAppState.Pending;
        public string BackupPath;                    // absolute path of the verified backup (null until backed up)
        public string BackupHash;                    // full 40-char SHA-1 of the backup content
        public DateTime AppliedUtc;                  // Unix epoch seconds when the write was verified (0 = not applied)
        public string CompileStatus;                 // "n/a" | "pending" | "clean" | "errors" | "timeout" | "restored"
        public string RollbackStatus;                // "none" | "success" | "failed"
        public string ApplicationNotes;              // failure/recovery details surfaced in the panel

        /// <summary>True once the proposal is in a terminal (no further transition) state.</summary>
        public bool IsTerminal
        {
            get
            {
                return State == ProposalAppState.Applied || State == ProposalAppState.Failed ||
                       State == ProposalAppState.RolledBack || State == ProposalAppState.RollbackFailed ||
                       State == ProposalAppState.Rejected || State == ProposalAppState.Discarded;
            }
        }

        public bool IsInFlight
        {
            get
            {
                return State == ProposalAppState.Applying || State == ProposalAppState.RollingBack;
            }
        }

        public override string ToString()
        {
            return Id + " [" + ChangeType + "] " + FilePath + " (" + State + ")";
        }
    }
}
