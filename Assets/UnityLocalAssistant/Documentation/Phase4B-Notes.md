# Unity Local AI Assistant — Phase 4B Stage 1 Notes (2026-11-22)

Controlled-editing **foundation**: proposal engine, diff preview, approval gate.
**Nothing in this stage writes to disk.** Approval records intent only; application
(backup → apply → rollback) is Stage 2 and requires separate user approval.

## Architecture

- `Editor/Proposals/ChangeProposal.cs` — `ChangeProposal` (Id, FilePath, ChangeType,
  OriginalContent + OriginalHash, ProposedContent, Summary, CreatedUtc, Validation,
  ValidationNotes, Approval) and the change/validation/approval enums.
- `Editor/Proposals/ChangeProposalValidator.cs` — path firewall for proposals:
  `Assets/Script/` only, `.cs` only, no traversal, no absolute paths, no `:`,
  content ≤ 256 KB, path ≤ 200 chars, summary ≤ 300 chars; Modify/Delete read the
  original file **into memory** (SHA-1 short hash stored); Create requires a
  non-existing path; no-op proposals rejected.
- `Editor/Proposals/ChangeProposalManager.cs` — singleton in-memory store
  (max 20 active). Duplicate target paths rejected until the earlier proposal is
  discarded (that is the explicit-replace path; rejected proposals stay listed and
  keep blocking until discarded).
- `Editor/Proposals/DiffPreview.cs` — bounded LCS line diff (`+`/`-` hunks with
  2 context lines, ≤300 emitted lines); files above the LCS budget (1500 lines/side
  or 4M cells) fall back to stats-only.
- `Editor/Tools/ToolRegistry.cs` — new whitelisted tool `propose_change`
  (`modify`/`create`/`delete`). Every call re-validates the path, reads the original
  into memory, registers via the manager, and reports `PROP-xxx` + diff stats.
  **No tool writes to disk.**
- `Editor/UI/AssistantWindow.cs` + `ChatWindow.uxml/.uss` — review panel between the
  model selector and the chat: proposal list, per-proposal Review/Approve/Reject/
  Discard, bounded diff view, persistent "approval records intent only" note.

## Documented limits

| Limit | Value |
|---|---|
| Proposed/original content | 256 KB each |
| propose_change argument payload | 256 KB + 8 KB envelope (other tools stay at 4 KB) |
| NDJSON line cap | 512 KB (raised from 256 KB for proposal chunks; response cap 8 MB unchanged) |
| Path length | 200 chars; summary 300 chars |
| Active proposals | 20 |
| Tool loop | still ≤ 4 turns per question |

## Approval workflow

Proposals can only be created via the whitelisted `propose_change` tool (validated)
and only approved/rejected/discarded via the review panel's buttons. Chat text
("looks good", "yes", …) is never interpreted as approval, and the system prompt
forbids the model from claiming application or approval. The panel note and the
"Approved (not applied — Stage 1)" status make the no-disk-write state explicit.

## Stage 2 plan (proposed, not implemented)

1. Per-proposal backup snapshot (timestamped copy under the assistant folder or an
   external backup directory — never inside `Assets/`).
2. Controlled application: approved proposals only, one at a time, with re-validation
   against the on-disk content (hash must still match; otherwise re-review required).
3. Rollback: restore from the Stage-2 backup + AssetDatabase.Refresh.
4. Optional enablement of Create/Delete application, gated by explicit user setting.
