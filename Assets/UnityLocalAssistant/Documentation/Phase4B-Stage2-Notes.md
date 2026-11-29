# Unity Local AI Assistant — Phase 4B Stage 2 Notes (2026-11-22)

Controlled **application** of approved proposals: verified backup → write → verify →
compile watch → automatic rollback on failure. Builds on the Stage 1 proposal
engine (registration, validation, diff preview, approval gate) — nothing about
how proposals are *created* changed.

## Architecture

| File | Responsibility |
|---|---|
| `Editor/Proposals/ProposalApplier.cs` | The application service: `BeginApply`, compile watching (`EditorApplication.update` poll of `isCompiling`/`isUpdating`), rollback, recovery reporting, SessionState record + `[InitializeOnLoad]` resume. Also `TestHook_SetBusyRecord`/`TestHook_ClearBusyRecord` (test-only). |
| `Editor/Proposals/ProposalBackup.cs` | Timestamped, byte-exact backups under `C:\Users\NITRO\EastJavaRacingBackups\LocalAssistant\` with mandatory post-copy verification. Never overwrites an existing backup. |
| `Editor/Proposals/ChangeProposal.cs` | + `ProposalAppState` (Pending → Approved → Applying → Applied/RollingBack → RolledBack/RollbackFailed, plus Failed/Rejected/Discarded), backup/compile/rollback fields, `IsTerminal`/`IsInFlight`. |
| `Editor/Proposals/ChangeProposalManager.cs` | + transition table (`TryTransition`), `ForceTransition`, session persistence (`SessionState`, survives domain reloads, dies with the Editor process) and `RestoreFromSession`. |
| `Editor/Proposals/ChangeProposalValidator.cs` | + `ValidatePathOnly` (the path firewall, reusable by the applier), `ComputeHashFull` (40-char SHA-1), `ShortHash` (safe display). |
| `Editor/Tools/ConsoleAnalyzer.cs` | + `CountErrors` (exact, uncapped error count for delta checks). |
| `Editor/UI/AssistantWindow.cs` | Proposal items now show state/approval/hash/backup/compile/rollback/notes; per-state buttons incl. **Apply Approved Change** with a confirmation dialog naming the exact target file. |
| `Editor/Proposals/Stage2SelfTest.cs` | The phased self-test runner (below). |

## Application sequence (spec §4)

1. Refuse unless one operation at a time, the proposal exists and is **Approved**
   (approval = panel-only; the model has no apply/reject/approve path — `propose_change`
   only registers).
2. Refuse Create/Delete — Stage 2 applies **modify of one existing `.cs` under
   `Assets/Script/`** only (no file creation, no deletion).
3. Revalidate the path independently (`ValidatePathOnly`) — a stored proposal can
   never smuggle a path past registration.
4. Target must exist; Editor must not be mid-compile/import.
5. **Stale check**: SHA-1 of the on-disk content must still match the hash captured
   at proposal creation; mismatch → `Failed` with a STALE note.
6. Console error baseline captured (`CountErrors`).
7. **Backup**: byte copy of the original to
   `<root>\<yyyyMMdd-HHmmss-fff>\Assets\Script\…\File.cs` (relative path + extension
   preserved), verified afterwards (exists + full SHA-1 of the text equals the
   original's, prefix-matching the capture hash). Any backup failure → `Failed`,
   **nothing written**.
8. Write proposed content (UTF-8, original BOM state preserved) → read back → must
   equal the proposal exactly; mismatch → rollback.
9. `AssetDatabase.ImportAsset` + `Refresh` → compile.
10. Compile watched on update ticks; the proposal is **Applied only when BOTH the
    write verification and the compile check succeeded**.

## Compilation judgement (spec §5)

- Poll `EditorApplication.isCompiling || isUpdating`; evaluate after 3 idle ticks,
  only after at least one observed activity cycle. Never blocks the main thread.
- Two failure signals for the apply cycle: (a) **fresh errors** captured via
  `Application.logMessageReceived` during the current cycle, (b) console
  error-count delta vs the pre-apply baseline. Both are filtered for assistant
  and editor-infrastructure noise (`[UnityLocalAssistant]`, `[Unity Open MCP Bridge]`).
- The rollback cycle is judged by **fresh errors only** — the console accumulates
  stale entries across recompiles regardless of Clear-on-Recompile, so a count
  delta cannot distinguish a failed rollback compile from leftover noise.
- Timeout (15 min) → `Failed` with full recovery notes; **never** an automatic
  rollback on timeout (outcome unknown ≠ failed).

## Rollback (spec §6)

- Triggered automatically on compile failure or write-verification failure.
- `File.Copy(backup → target, overwrite)` → verify restored text SHA-1 against the
  captured original hash → reimport → watch the rollback compile → `RolledBack`.
- Exactly **one** rollback attempt. If anything in that chain fails →
  `RollbackFailed` + a full report (target path, backup path, original hash,
  current hash, step-by-step manual recovery) to the panel and the console.
  No repeated writes, ever.

## State machine + persistence safety (spec §8)

- Transitions are validated in `TryTransition`; invalid moves are refused with a
  readable error (duplicate application is impossible: `Applied → Applying` is
  explicitly rejected).
- The store and the in-flight apply record are persisted to `SessionState`
  (survives domain reloads; **cleared when the Editor exits** — a fresh session
  starts empty, so nothing can auto-execute after a Unity restart).
- After a reload: Pending/Approved proposals are **demoted to Pending** ("approval
  cleared by domain reload") — an approval never survives a reload, and nothing is
  ever auto-applied. In-flight records are kept so the applier can settle them.

## UI (spec §7)

Proposal items show summary, target file, original SHA-1, backup path + verified
hash, compile status, rollback status and application notes. Buttons per state:
Review / Approve / **Apply Approved Change** / Reject / Discard; Apply is enabled
only for Valid+Approved proposals while no other application is in flight, and
opens a confirmation dialog naming the exact file before `BeginApply`.

## Self-test (spec §9) — `[UA-4B2]`, 22 checks, all PASS

`Window > Unity Local AI Assistant Phase 4B Stage 2 Self-Test`. Applying a script
compiles and reloads the domain, so the runner is **phased across reloads**
(phase number in `SessionState`, `[InitializeOnLoad]` resume; only the harness
auto-resumes — it never auto-applies). Isolated fixtures under
`Assets/Script/AssistantTestFixtures/`, deleted at the end; production scripts
are never touched. Coverage: approval gating (pending/rejected/discarded),
deleted target, path/extension firewall, backup-fault injection (a file parked at
the backup-root path — no hooks), stale original, backup structure + SHA-1,
valid apply → Applied + content + compile-clean, re-apply refusal, reload
demotion + no auto-apply, one-at-a-time guard, invalid-content apply → automatic
rollback + restored hash, read-only-target rollback failure → full recovery
report, fixture cleanup, and the Phase 4A + Stage 1 regression menus re-run.
Phase 3's menu (which makes a live Ollama model call) was exercised in the
preflight instead of inside the run.

## Bugs found by the test runs (all fixed)

1. `SetApproval` validated transitions but only set the `Approval` field — the
   state machine never moved. Approve/reject now set both fields.
2. `JsonUtility` round-trips null strings as `""` — restored proposals had
   `BackupPath = ""` (non-null) and a UI `Substring(0,12)` on the empty
   `BackupHash` crashed the panel. Fix: normalize empty → null on restore;
   `ShortHash` guard everywhere.
3. The MCP bridge logs an *error* on every domain reload in this session
   ("Failed to start listener …"), which the fresh-error capture mistook for a
   compile error and rolled back a valid apply. Fix: filter
   `[Unity Open MCP Bridge]` noise (the rollback itself had restored the content
   correctly — hashes matched — only the verdict was wrong).

## Documented limits

| Limit | Value |
|---|---|
| Applyable change type | Modify of one existing `.cs` under `Assets/Script/` only |
| Backup root | `C:\Users\NITRO\EastJavaRacingBackups\LocalAssistant\` (outside Assets) |
| Compile wait | 15 min soft cap → `Failed(timeout)`, no auto-rollback |
| Fresh-error capture | 200 entries per cycle |
| Unrelated compile errors during the apply window | counted as failure (conservative) — do not edit other scripts while an apply is settling |
| Editor-restart mid-apply | record lost (by design, SessionState) — the written file stays; recover manually from the backup (path in the panel/console) |

## Session environment note

The unity-open-mcp bridge (v1.6.0) fails to re-bind its port after EVERY domain
reload in this Unity session (in-process recovery 5/5 → "Failed to start
listener"); only a full Editor restart restores it. This is an environment issue,
not an assistant defect — the Stage 2 machinery uses no bridge. Test output was
read from `Logs/Editor.log` for the same reason.
