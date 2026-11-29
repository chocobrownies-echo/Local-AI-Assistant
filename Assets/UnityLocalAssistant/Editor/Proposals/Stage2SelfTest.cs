using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace UnityLocalAssistant
{
    /// <summary>
    /// Phase 4B Stage 2 self-test (spec §9): exercises the full application
    /// pipeline — approval gating, backup, write verification, compile watch,
    /// rollback and rollback failure — against ISOLATED FIXTURE FILES under
    /// Assets/Script/AssistantTestFixtures/ (never production scripts).
    ///
    /// Applying a script change compiles and reloads the domain, which would
    /// kill a single synchronous test run, so the runner is PHASED: the phase
    /// number lives in SessionState and [InitializeOnLoad] resumes the run
    /// after each reload until the final cleanup phase. Only the harness
    /// auto-resumes; nothing here auto-applies — every BeginApply in the test
    /// is exactly what a user's "Apply Approved Change" click would do.
    ///
    /// Phases: 1 create fixtures → 2 refusal tests + successful apply of
    /// fixture A → 3 post-reload assertions + apply INVALID content to
    /// fixture B → 4 rollback assertions + rollback-failure test + cleanup →
    /// 5 create-proposal tests (valid create apply → reload → assertions;
    /// invalid create apply → rollback deletes the file → reload) +
    /// regression menus + summary.
    /// </summary>
    [InitializeOnLoad]
    internal static class Stage2SelfTest
    {
        private const string PhaseKey = "UnityLocalAssistant.Stage2Test.Phase";
        private const string PassKey = "UnityLocalAssistant.Stage2Test.Pass";
        private const string FailKey = "UnityLocalAssistant.Stage2Test.Fail";
        private const string IndexKey = "UnityLocalAssistant.Stage2Test.Index";
        private const string SubStateKey = "UnityLocalAssistant.Stage2Test.SubState";
        private const string IdAKey = "UnityLocalAssistant.Stage2Test.IdA";
        private const string IdBKey = "UnityLocalAssistant.Stage2Test.IdB";
        private const string IdBInvalidKey = "UnityLocalAssistant.Stage2Test.IdBInvalid";
        private const string IdDKey = "UnityLocalAssistant.Stage2Test.IdD";
        private const string BaselineAKey = "UnityLocalAssistant.Stage2Test.BaselineA";
        private const string HashBKey = "UnityLocalAssistant.Stage2Test.HashB";

        private const string FixtureDir = "Assets/Script/AssistantTestFixtures";
        private const string FixtureA = FixtureDir + "/ProposalApplierFixtureA.cs";
        private const string FixtureB = FixtureDir + "/ProposalApplierFixtureB.cs";
        private const string FixtureC = FixtureDir + "/ProposalApplierFixtureC.cs";
        // D never exists on disk as a fixture: it is created and (on rollback
        // tests) deleted by the apply pipeline itself.
        private const string FixtureD = FixtureDir + "/ProposalApplierFixtureD.cs";

        private const string FixtureContentA =
            "// Created by the UnityLocalAssistant Stage 2 self-test — safe to delete.\n" +
            "static class ProposalApplierFixtureA { public const int Version = 1; }\n";

        private const string ProposedContentA =
            "// Created by the UnityLocalAssistant Stage 2 self-test — safe to delete.\n" +
            "static class ProposalApplierFixtureA { public const int Version = 2; }\n";

        private const string FixtureContentB =
            "// Created by the UnityLocalAssistant Stage 2 self-test — safe to delete.\n" +
            "static class ProposalApplierFixtureB { public const int Version = 1; }\n";

        private const string ProposedContentB =
            "// Created by the UnityLocalAssistant Stage 2 self-test — safe to delete.\n" +
            "static class ProposalApplierFixtureB { public const int Version = 2; }\n";

        // Deliberately INVALID C#: the compile-failure rollback test needs real
        // compiler errors, and only the fixture is damaged (never production).
        private const string InvalidContentB =
            "static class ProposalApplierFixtureB { this is not valid csharp !!! }\n";

        private const string FixtureContentC =
            "// Created by the UnityLocalAssistant Stage 2 self-test — safe to delete.\n" +
            "static class ProposalApplierFixtureC { public const int Version = 1; }\n";

        private const string ProposedContentC =
            "// Created by the UnityLocalAssistant Stage 2 self-test — safe to delete.\n" +
            "static class ProposalApplierFixtureC { public const int Version = 2; }\n";

        private const string CreateContentD =
            "// Created by the UnityLocalAssistant Stage 2 self-test — safe to delete.\n" +
            "static class ProposalApplierFixtureD { public const int Version = 1; }\n";

        // Deliberately INVALID C#: the create compile-failure rollback test
        // needs real compiler errors, and only the created fixture is damaged.
        private const string InvalidCreateContentD =
            "static class ProposalApplierFixtureD { this is not valid csharp !!! }\n";

        private const double WaitTimeoutSeconds = 300;

        static Stage2SelfTest()
        {
            int phase = SessionState.GetInt(PhaseKey, 0);
            if (phase > 0)
            {
                EditorApplication.delayCall += () =>
                {
                    if (phase == 8) FinalizeAfterCleanup(); // post-cleanup reload marker
                    else RunPhase(phase);
                };
            }
        }

        /// <summary>Entry point: starts the run at phase 1 or reports the current phase.</summary>
        public static void StartOrResume()
        {
            int phase = SessionState.GetInt(PhaseKey, 0);
            if (phase > 0)
            {
                Debug.Log("[UA-4B2] run already in progress at phase " + phase + " — resuming.");
                RunPhase(phase);
                return;
            }

            SessionState.SetInt(PassKey, 0);
            SessionState.SetInt(FailKey, 0);
            SessionState.SetInt(IndexKey, 0);
            SessionState.SetInt(PhaseKey, 1);
            Debug.Log("[UA-4B2] === Phase 4B Stage 2 self-test start (phased across domain reloads) ===");
            Debug.LogWarning("[UA-4B2] Do not edit scripts or press Refresh while the run is in progress.");
            RunPhase(1);
        }

        private static void RunPhase(int phase)
        {
            switch (phase)
            {
                case 1: Phase1_CreateFixtures(); break;
                case 2: Phase2_RefusalsAndApply(); break;
                case 3: Phase3_PostApplyAssertions(); break;
                case 4: Phase4_RollbackAndCleanup(); break;
                case 5: Phase5_CreateApply(); break;
                case 6: Phase6_CreateRollback(); break;
                case 7: Phase7_Final(); break;
                default:
                    FailAbort("unknown phase " + phase);
                    break;
            }
        }

        // ---- Phase 1: isolated fixture files (never production scripts) ----

        private static void Phase1_CreateFixtures()
        {
            try
            {
                // Remove leftovers from an aborted earlier run.
                if (AssetDatabase.IsValidFolder(FixtureDir))
                {
                    AssetDatabase.DeleteAsset(FixtureDir);
                    AssetDatabase.Refresh();
                }
                if (!AssetDatabase.IsValidFolder(FixtureDir))
                    AssetDatabase.CreateFolder("Assets/Script", "AssistantTestFixtures");

                File.WriteAllText(GetFull(FixtureA), FixtureContentA);
                File.WriteAllText(GetFull(FixtureB), FixtureContentB);
                File.WriteAllText(GetFull(FixtureC), FixtureContentC);
                AssetDatabase.ImportAsset(FixtureA);
                AssetDatabase.ImportAsset(FixtureB);
                AssetDatabase.ImportAsset(FixtureC);

                Debug.Log("[UA-4B2] phase 1: fixtures created — refresh triggers their first compile; phase 2 follows the reload.");
                SessionState.SetInt(PhaseKey, 2);
                AssetDatabase.Refresh();
            }
            catch (Exception ex)
            {
                FailAbort("phase 1 failed: " + ex.Message);
            }
        }

        // ---- Phase 2: refusal tests + the successful apply of fixture A ----

        private static void Phase2_RefusalsAndApply()
        {
            try
            {
                ChangeProposalManager manager = ChangeProposalManager.Instance;
                CleanupFixtureProposals(manager);

                // --- T2/T3/T4: approval gating (fixture C) ---
                ChangeProposal c1 = Register(FixtureC, ProposedContentC, "self-test c1: approval gate", out string regError);
                if (c1 == null) { FailAbort("c1 registration failed: " + regError); return; }

                bool t2Refused = !ProposalApplier.BeginApply(c1.Id, out string t2Error);
                Check(t2Refused && t2Error != null && t2Error.Contains("only an explicitly approved") &&
                      c1.State == ProposalAppState.Pending,
                      "apply without approval is refused", t2Error);

                manager.SetApproval(c1.Id, false, out _);
                bool t3Refused = !ProposalApplier.BeginApply(c1.Id, out string t3Error);
                Check(t3Refused && c1.State == ProposalAppState.Rejected,
                      "applying a rejected proposal is refused", t3Error);

                manager.Discard(c1.Id, out _);
                bool t4Refused = !ProposalApplier.BeginApply(c1.Id, out string t4Error);
                Check(t4Refused && t4Error != null && t4Error.Contains("unknown proposal"),
                      "applying a discarded proposal is refused", t4Error);

                // --- T7: target file deleted before application (fixture C) ---
                ChangeProposal c2 = Register(FixtureC, ProposedContentC, "self-test c2: deleted target", out regError);
                if (c2 == null) { FailAbort("c2 registration failed: " + regError); return; }
                manager.SetApproval(c2.Id, true, out _);
                File.Delete(GetFull(FixtureC)); // filesystem only — no refresh, no reload mid-phase
                bool t7Refused = !ProposalApplier.BeginApply(c2.Id, out string t7Error);
                Check(t7Refused && c2.State == ProposalAppState.Failed &&
                      (c2.ApplicationNotes ?? "").Contains("no longer exists"),
                      "deleted target file refuses the apply", t7Error ?? c2.ApplicationNotes);
                manager.Discard(c2.Id, out _);
                File.WriteAllText(GetFull(FixtureC), FixtureContentC); // restore for the rollback-failure test

                // --- T8/T9: invalid path / extension (hand-crafted drafts — the
                // applier must revalidate independently of registration) ---
                var badPath = new ChangeProposal
                {
                    FilePath = "Assets/Editor/Evil.cs",
                    ChangeType = ProposedChangeType.Modify,
                    ProposedContent = "class Evil {}"
                };
                manager.TryRegister(badPath, out ChangeProposal badRegistered, out _);
                manager.SetApproval(badRegistered.Id, true, out _);
                bool t8Refused = !ProposalApplier.BeginApply(badRegistered.Id, out string t8Error);
                Check(t8Refused && badRegistered.State == ProposalAppState.Failed &&
                      (t8Error ?? "").Contains("restricted"),
                      "invalid target path refuses the apply", t8Error);
                manager.Discard(badRegistered.Id, out _);

                var badExt = new ChangeProposal
                {
                    FilePath = "Assets/Script/notes.txt",
                    ChangeType = ProposedChangeType.Modify,
                    ProposedContent = "hello"
                };
                manager.TryRegister(badExt, out ChangeProposal extRegistered, out _);
                manager.SetApproval(extRegistered.Id, true, out _);
                bool t9Refused = !ProposalApplier.BeginApply(extRegistered.Id, out string t9Error);
                Check(t9Refused && extRegistered.State == ProposalAppState.Failed &&
                      (t9Error ?? "").Contains(".cs"),
                      "invalid extension refuses the apply", t9Error);
                manager.Discard(extRegistered.Id, out _);

                // --- T12: backup failure prevents writing (fixture A) ---
                ChangeProposal a1 = Register(FixtureA, ProposedContentA, "self-test a1: backup fault", out regError);
                if (a1 == null) { FailAbort("a1 registration failed: " + regError); return; }
                manager.SetApproval(a1.Id, true, out _);
                string aBefore = File.ReadAllText(GetFull(FixtureA));
                string aBeforeHash = ChangeProposalValidator.ComputeHashFull(aBefore);
                ParkBackupRootAsFile(out string parkedDir);
                bool t12Refused = !ProposalApplier.BeginApply(a1.Id, out string t12Error);
                string aAfter12 = File.ReadAllText(GetFull(FixtureA));
                Check(t12Refused && a1.State == ProposalAppState.Failed &&
                      (a1.ApplicationNotes ?? "").Contains("backup failed") &&
                      ChangeProposalValidator.ComputeHashFull(aAfter12) == aBeforeHash,
                      "backup failure prevents writing", t12Error ?? a1.ApplicationNotes);
                UnparkBackupRoot(parkedDir);
                manager.Discard(a1.Id, out _);

                // --- T6: original file changed after proposal creation ---
                ChangeProposal a2 = Register(FixtureA, ProposedContentA, "self-test a2: stale original", out regError);
                if (a2 == null) { FailAbort("a2 registration failed: " + regError); return; }
                manager.SetApproval(a2.Id, true, out _);
                File.AppendAllText(GetFull(FixtureA), "// touched after proposal creation\n");
                bool t6Refused = !ProposalApplier.BeginApply(a2.Id, out string t6Error);
                Check(t6Refused && a2.State == ProposalAppState.Failed &&
                      (a2.ApplicationNotes ?? "").Contains("STALE"),
                      "stale original refuses the apply", t6Error ?? a2.ApplicationNotes);
                manager.Discard(a2.Id, out _);

                // --- fixture B: approved NOW, must survive the reload WITHOUT
                // being applied (T19) ---
                ChangeProposal b1 = Register(FixtureB, ProposedContentB, "self-test b1: approval must not survive reload", out regError);
                if (b1 == null) { FailAbort("b1 registration failed: " + regError); return; }
                manager.SetApproval(b1.Id, true, out _);
                SessionState.SetString(IdBKey, b1.Id);
                SessionState.SetString(HashBKey, ChangeProposalValidator.ComputeHashFull(File.ReadAllText(GetFull(FixtureB))));

                // --- the successful apply of fixture A (T1/T10/T11/T13/T14) ---
                ChangeProposal a3 = Register(FixtureA, ProposedContentA, "self-test a3: valid apply", out regError);
                if (a3 == null) { FailAbort("a3 registration failed: " + regError); return; }
                manager.SetApproval(a3.Id, true, out _);

                ConsoleAnalyzer.CountErrors(out int baseline, out _);
                SessionState.SetInt(BaselineAKey, baseline);
                SessionState.SetString(IdAKey, a3.Id);
                string aBeforeApply = File.ReadAllText(GetFull(FixtureA));
                string aBeforeApplyHash = ChangeProposalValidator.ComputeHashFull(aBeforeApply);

                SessionState.SetInt(PhaseKey, 3); // the compile reload resumes into phase 3
                bool applied = ProposalApplier.BeginApply(a3.Id, out string applyError);
                if (!applied)
                {
                    FailAbort("valid apply of fixture A was refused: " + applyError);
                    return;
                }

                // Backup assertions (the backup exists already — the write and
                // import completed before BeginApply returned).
                Check(a3.BackupPath != null && File.Exists(a3.BackupPath) &&
                      a3.BackupPath.Replace('/', '\\').EndsWith(
                          FixtureDir.Replace('/', '\\') + "\\ProposalApplierFixtureA.cs", StringComparison.OrdinalIgnoreCase),
                      "backup created with preserved relative path + extension",
                      a3.BackupPath ?? "(no path)");
                string backupHash = ChangeProposalValidator.ComputeHashFull(File.ReadAllText(a3.BackupPath));
                Check(backupHash == aBeforeApplyHash && a3.BackupHash == aBeforeApplyHash,
                      "backup SHA-1 matches the original content",
                      "backup " + backupHash.Substring(0, 12) + " vs original " + aBeforeApplyHash.Substring(0, 12));
                Check(a3.State == ProposalAppState.Applying && a3.CompileStatus == "pending",
                      "proposal is Applying with compile pending", a3.State + " / " + a3.CompileStatus);

                Debug.Log("[UA-4B2] phase 2 complete — fixture A written; compile reload leads to phase 3.");
                // No phase write here: already set to 3 BEFORE BeginApply.
            }
            catch (Exception ex)
            {
                FailAbort("phase 2 failed: " + ex);
            }
        }

        // ---- Phase 3: post-reload assertions for fixture A, then apply invalid content to B ----

        private static void Phase3_PostApplyAssertions()
        {
            try
            {
                string idA = SessionState.GetString(IdAKey, null);
                ChangeProposal a3 = ChangeProposalManager.Instance.GetById(idA);
                if (a3 == null) { FailAbort("phase 3: proposal " + idA + " did not survive the reload"); return; }

                WaitUntil(
                    () => a3.IsTerminal || !a3.IsInFlight,
                    () =>
                    {
                        // --- T1/T13/T14: valid approved modification, write
                        // verification, compilation success ---
                        Check(a3.State == ProposalAppState.Applied,
                            "valid approved modification ends Applied", a3.State + " / " + a3.CompileStatus);
                        string aNow = File.ReadAllText(GetFull(FixtureA));
                        Check(string.Equals(aNow, ProposedContentA, StringComparison.Ordinal),
                            "written content matches the proposal exactly", "len " + aNow.Length + " vs " + ProposedContentA.Length);
                        ConsoleAnalyzer.CountErrors(out int nowErrors, out _);
                        int baseline = SessionState.GetInt(BaselineAKey, int.MinValue);
                        Check(a3.CompileStatus == "clean" && nowErrors <= baseline,
                            "compilation succeeded (no new console errors)",
                            "compile " + a3.CompileStatus + ", errors " + nowErrors + " vs baseline " + baseline);

                        // --- T5: duplicate application prevention (state gate) ---
                        bool t5Refused = !ProposalApplier.BeginApply(a3.Id, out string t5Error);
                        Check(t5Refused && (t5Error ?? "").Contains("already applied"),
                            "re-applying an applied proposal is refused", t5Error);

                        // --- T19: the reload neither applied nor kept the approval ---
                        string idB = SessionState.GetString(IdBKey, null);
                        ChangeProposal b1 = ChangeProposalManager.Instance.GetById(idB);
                        string bNow = File.ReadAllText(GetFull(FixtureB));
                        string bHash = ChangeProposalValidator.ComputeHashFull(bNow);
                        bool bUntouched = bHash == SessionState.GetString(HashBKey, "");
                        Check(b1 != null && b1.State == ProposalAppState.Pending &&
                              b1.Approval == ProposalApprovalStatus.AwaitingReview && bUntouched,
                            "domain reload demotes approval and never auto-applies",
                            b1 == null ? "proposal lost" : b1.State + " / untouched=" + bUntouched);

                        // --- T18: one application at a time (busy guard) ---
                        ProposalApplier.TestHook_SetBusyRecord("FAKE-BUSY");
                        ChangeProposal c3 = Register(FixtureC, ProposedContentC, "self-test c3: busy guard", out string c3RegError);
                        bool t18Refused = false;
                        string t18Error = "registration failed: " + c3RegError;
                        if (c3 != null)
                        {
                            ChangeProposalManager.Instance.SetApproval(c3.Id, true, out _);
                            t18Refused = !ProposalApplier.BeginApply(c3.Id, out t18Error);
                            ProposalApplier.TestHook_ClearBusyRecord();
                            ChangeProposalManager.Instance.Discard(c3.Id, out _);
                        }
                        else
                        {
                            ProposalApplier.TestHook_ClearBusyRecord();
                        }
                        Check(t18Refused && (t18Error ?? "").Contains("another application is in progress"),
                            "concurrent application is refused (one at a time)", t18Error);

                        // --- fixture B: approved + applied with INVALID content ---
                        ChangeProposalManager.Instance.SetApproval(b1.Id, false, out _);
                        ChangeProposalManager.Instance.Discard(b1.Id, out _);
                        ChangeProposal b2 = Register(FixtureB, InvalidContentB, "self-test b2: compile failure must roll back", out string regError);
                        if (b2 == null) { FailAbort("b2 registration failed: " + regError); return; }
                        ChangeProposalManager.Instance.SetApproval(b2.Id, true, out _);
                        SessionState.SetString(IdBInvalidKey, b2.Id);

                        SessionState.SetInt(PhaseKey, 4); // the failing compile reload resumes into phase 4
                        bool appliedB = ProposalApplier.BeginApply(b2.Id, out string applyErrorB);
                        if (!appliedB)
                        {
                            FailAbort("invalid-content apply of fixture B was refused: " + applyErrorB);
                            return;
                        }
                        Debug.Log("[UA-4B2] phase 3 complete — invalid content written to fixture B; expecting compile failure + auto-rollback.");
                    },
                    WaitTimeoutSeconds, "fixture A compile settle");
            }
            catch (Exception ex)
            {
                FailAbort("phase 3 failed: " + ex);
            }
        }

        // ---- Phase 4: rollback assertions, rollback-failure handling, cleanup ----

        private static void Phase4_RollbackAndCleanup()
        {
            try
            {
                string idB2 = SessionState.GetString(IdBInvalidKey, null);
                ChangeProposal b2 = ChangeProposalManager.Instance.GetById(idB2);
                if (b2 == null) { FailAbort("phase 4: proposal " + idB2 + " did not survive the reload"); return; }

                WaitUntil(
                    () => b2.IsTerminal || !b2.IsInFlight,
                    () =>
                    {
                        // --- T15/T16: compile failure triggers rollback + hash check ---
                        string bNow = File.ReadAllText(GetFull(FixtureB));
                        string bHash = ChangeProposalValidator.ComputeHashFull(bNow);
                        Check(b2.State == ProposalAppState.RolledBack && b2.RollbackStatus == "success",
                            "compile failure triggers automatic rollback",
                            b2.State + " / rollback " + b2.RollbackStatus + " / " + (b2.ApplicationNotes ?? "").Split('\n')[0]);
                        Check(bHash == SessionState.GetString(HashBKey, "") &&
                              string.Equals(bNow, FixtureContentB, StringComparison.Ordinal) &&
                              b2.CompileStatus == "restored",
                            "rolled-back content matches the original SHA-1",
                            "restored " + bHash.Substring(0, 12) + " vs captured " + SessionState.GetString(HashBKey, "").Substring(0, Math.Min(12, SessionState.GetString(HashBKey, "").Length)));

                        // --- T17: rollback failure handling (read-only target) ---
                        RunRollbackFailureTest();

                        ChangeProposalManager.Instance.Discard(b2.Id, out _);
                        ChangeProposalManager.Instance.Discard(SessionState.GetString(IdAKey, ""), out _);

                        // --- the create-proposal tests run in the same session
                        // (no reload needed between them); the create apply sets
                        // its own phase marker before the compile it triggers ---
                        Debug.Log("[UA-4B2] phase 4 complete — starting the create-proposal tests.");
                        Phase5_CreateApply();
                    },
                    WaitTimeoutSeconds, "fixture B rollback settle");
            }
            catch (Exception ex)
            {
                FailAbort("phase 4 failed: " + ex);
            }
        }

        /// <summary>
        /// T17: forces a REAL rollback failure without touching any other file:
        /// the target is made read-only so the write fails and the backup
        /// restore (File.Copy over a read-only target) fails too. The runner
        /// asserts the full recovery report, then cleans up.
        /// </summary>
        private static void RunRollbackFailureTest()
        {
            ChangeProposalManager manager = ChangeProposalManager.Instance;
            ChangeProposal c4 = Register(FixtureC, ProposedContentC, "self-test c4: rollback failure", out string regError);
            if (c4 == null) { FailAbort("c4 registration failed: " + regError); return; }
            manager.SetApproval(c4.Id, true, out _);

            string cBefore = File.ReadAllText(GetFull(FixtureC));
            string cBeforeHash = ChangeProposalValidator.ComputeHashFull(cBefore);

            File.SetAttributes(GetFull(FixtureC), FileAttributes.ReadOnly);
            bool refused = !ProposalApplier.BeginApply(c4.Id, out string applyError);
            string notes = c4.ApplicationNotes ?? "";
            bool ok = refused && c4.State == ProposalAppState.RollbackFailed &&
                      c4.RollbackStatus == "failed" &&
                      notes.Contains("ROLLBACK FAILED") &&
                      notes.Contains("Target file:") && notes.Contains("Backup file:") &&
                      notes.Contains("Original SHA-1:") && notes.Contains("Current SHA-1:") &&
                      notes.Contains("Recovery:") &&
                      ChangeProposalValidator.ComputeHashFull(File.ReadAllText(GetFull(FixtureC))) == cBeforeHash;
            Check(ok, "rollback failure reports paths + hashes + recovery instructions",
                applyError ?? notes.Split('\n')[0]);

            File.SetAttributes(GetFull(FixtureC), FileAttributes.Normal);
            manager.Discard(c4.Id, out _);
        }

        // ---- Phase 5: create-proposal tests (valid create apply) ----

        private static void Phase5_CreateApply()
        {
            try
            {
                CleanupFixtureProposals(ChangeProposalManager.Instance);

                // --- refusal: apply a create proposal without approval ---
                ChangeProposal d1 = RegisterCreate(FixtureD, CreateContentD, "self-test d1: approval gate", out string regError);
                if (d1 == null) { FailAbort("d1 registration failed: " + regError); return; }
                bool t21Refused = !ProposalApplier.BeginApply(d1.Id, out string t21Error);
                Check(t21Refused && t21Error != null && t21Error.Contains("only an explicitly approved") &&
                      d1.State == ProposalAppState.Pending,
                      "create apply without approval is refused", t21Error);

                // --- refusal: create target already exists ---
                ChangeProposalManager manager = ChangeProposalManager.Instance;
                manager.Discard(d1.Id, out _);
                File.WriteAllText(GetFull(FixtureD), "temp file planted to block a create\n");
                ChangeProposal d2 = RegisterCreate(FixtureD, CreateContentD, "self-test d2: existing target", out regError);
                Check(d2 == null && regError != null && regError.Contains("already exists"),
                      "create proposal for an existing file is refused at registration", regError);
                File.Delete(GetFull(FixtureD));

                // --- delete is still preview-only (refusal at the applier) ---
                ChangeProposal del = new ChangeProposal
                {
                    FilePath = FixtureA,
                    ChangeType = ProposedChangeType.Delete
                };
                if (ChangeProposalValidator.ValidateAndFill(del, out string delError, out _) &&
                    manager.TryRegister(del, out ChangeProposal delRegistered, out _))
                {
                    manager.SetApproval(delRegistered.Id, true, out _);
                    bool delRefused = !ProposalApplier.BeginApply(delRegistered.Id, out string delApplyError);
                    Check(delRefused && delApplyError != null && delApplyError.Contains("cannot be applied"),
                          "delete proposals cannot be applied", delApplyError);
                    manager.Discard(delRegistered.Id, out _);
                }
                else
                {
                    Check(false, "delete fixture registered for the preview-only refusal test", delError);
                }

                // --- the successful create apply: fixture D (T22/T23/T24) ---
                ChangeProposal d3 = RegisterCreate(FixtureD, CreateContentD, "self-test d3: valid create apply", out regError);
                if (d3 == null) { FailAbort("d3 registration failed: " + regError); return; }
                manager.SetApproval(d3.Id, true, out _);
                SessionState.SetString(IdDKey, d3.Id);

                ConsoleAnalyzer.CountErrors(out int baselineD, out _);
                SessionState.SetInt(BaselineAKey, baselineD); // reuse the baseline slot

                SessionState.SetInt(PhaseKey, 6); // the compile reload resumes into phase 6
                bool created = ProposalApplier.BeginApply(d3.Id, out string createError);
                if (!created)
                {
                    FailAbort("valid create apply of fixture D was refused: " + createError);
                    return;
                }

                // The write happened synchronously: the file must exist on disk
                // now and match the proposal exactly (create = no backup).
                Check(File.Exists(GetFull(FixtureD)),
                      "created file exists on disk after apply", GetFull(FixtureD));
                Check(string.Equals(File.ReadAllText(GetFull(FixtureD)), CreateContentD, StringComparison.Ordinal),
                      "created content matches the proposal exactly", "");
                Check(string.IsNullOrEmpty(d3.BackupPath),
                      "create proposals carry no backup (rollback deletes the file)", d3.BackupPath ?? "(none)");

                Debug.Log("[UA-4B2] phase 5 complete — fixture D created; compile reload leads to phase 6.");
            }
            catch (Exception ex)
            {
                FailAbort("phase 5 failed: " + ex);
            }
        }

        // ---- Phase 6: post-create assertions + invalid create rollback ----

        private static void Phase6_CreateRollback()
        {
            try
            {
                string idD = SessionState.GetString(IdDKey, null);
                ChangeProposal d3 = ChangeProposalManager.Instance.GetById(idD);
                if (d3 == null) { FailAbort("phase 6: proposal " + idD + " did not survive the reload"); return; }

                WaitUntil(
                    () => d3.IsTerminal || !d3.IsInFlight,
                    () =>
                    {
                        Check(d3.State == ProposalAppState.Applied,
                              "valid approved create ends Applied", d3.State + " / " + d3.CompileStatus);
                        Check(File.Exists(GetFull(FixtureD)) &&
                              string.Equals(File.ReadAllText(GetFull(FixtureD)), CreateContentD, StringComparison.Ordinal),
                              "created file survives the compile", "");
                        Check(d3.CompileStatus == "clean",
                              "create compilation succeeded (no compiler diagnostics)", d3.CompileStatus);
                        ChangeProposalManager.Instance.Discard(d3.Id, out _);

                        // --- invalid create: compile failure must roll back by
                        // DELETING the new file (T25/T26) ---
                        ChangeProposal d4 = RegisterCreate(FixtureD, InvalidCreateContentD, "self-test d4: invalid create rolls back", out string regError);
                        if (d4 == null) { FailAbort("d4 registration failed: " + regError); return; }
                        ChangeProposalManager.Instance.SetApproval(d4.Id, true, out _);
                        SessionState.SetString(IdDKey, d4.Id);

                        SessionState.SetInt(PhaseKey, 7); // the failing compile reload resumes into phase 7
                        bool appliedD = ProposalApplier.BeginApply(d4.Id, out string applyError);
                        if (!appliedD)
                        {
                            FailAbort("invalid create apply of fixture D was refused: " + applyError);
                            return;
                        }
                        Debug.Log("[UA-4B2] phase 6 complete — invalid content written to fixture D; expecting compile failure + rollback (file deletion).");
                    },
                    WaitTimeoutSeconds, "fixture D create settle");
            }
            catch (Exception ex)
            {
                FailAbort("phase 6 failed: " + ex);
            }
        }

        // ---- Phase 7: rollback assertions + cleanup + regressions + summary ----

        private static void Phase7_Final()
        {
            try
            {
                string idD = SessionState.GetString(IdDKey, null);
                ChangeProposal d4 = ChangeProposalManager.Instance.GetById(idD);
                if (d4 == null) { FailAbort("phase 7: proposal " + idD + " did not survive the reload"); return; }

                WaitUntil(
                    () => d4.IsTerminal || !d4.IsInFlight,
                    () =>
                    {
                        Check(d4.State == ProposalAppState.RolledBack && d4.RollbackStatus == "success",
                              "create compile failure triggers automatic rollback (file deletion)",
                              d4.State + " / rollback " + d4.RollbackStatus + " / " + (d4.ApplicationNotes ?? "").Split('\n')[0]);
                        Check(!File.Exists(GetFull(FixtureD)),
                              "rolled-back create leaves no file behind", GetFull(FixtureD));

                        ChangeProposalManager.Instance.Discard(d4.Id, out _);

                        // --- cleanup: delete the fixtures (triggers final reload) ---
                        SessionState.SetInt(PhaseKey, 8); // nothing runs at 8; final cleanup asserts on reload are skipped
                        Debug.Log("[UA-4B2] phase 7 complete — deleting fixtures; final summary runs on the next load.");
                        SessionState.SetInt(SubStateKey, 1);
                        AssetDatabase.DeleteAsset(FixtureDir);
                        AssetDatabase.Refresh();
                    },
                    WaitTimeoutSeconds, "fixture D rollback settle");
            }
            catch (Exception ex)
            {
                FailAbort("phase 7 failed: " + ex);
            }
        }

        /// <summary>
        /// Runs from [InitializeOnLoad] after the phase-7 cleanup reload:
        /// final assertions (no leftovers), regression menus, summary.
        /// </summary>
        private static void FinalizeAfterCleanup()
        {
            if (SessionState.GetInt(PhaseKey, 0) != 8 || SessionState.GetInt(SubStateKey, 0) != 1) return;

            try
            {
                bool fixturesGone = !AssetDatabase.IsValidFolder(FixtureDir) && !File.Exists(GetFull(FixtureD));
                Check(fixturesGone, "fixture cleanup complete (no test files left in Assets/Script)", "");

                CleanupFixtureProposals(ChangeProposalManager.Instance);
                CleanupSessionKeys();

                // --- regression menus (Phase 3 / 4A / 4B Stage 1) ---
                bool regressionsOk = true;
                try
                {
                    EditorApplication.ExecuteMenuItem("Window/Unity Local AI Assistant Phase 4A Self-Test");
                    EditorApplication.ExecuteMenuItem("Window/Unity Local AI Assistant Phase 4B Self-Test");
                }
                catch (Exception ex)
                {
                    regressionsOk = false;
                    Debug.LogError("[UA-4B2] regression menu failed: " + ex.Message);
                }
                Check(regressionsOk, "Phase 4A + Stage 1 regression menus executed (see [UA-4A]/[UA-4B] log lines)", "");

                int pass = SessionState.GetInt(PassKey, 0);
                int fail = SessionState.GetInt(FailKey, 0);
                Debug.Log($"[UA-4B2] === Phase 4B Stage 2 self-test COMPLETE: {pass} pass / {fail} fail ===");
                if (fail == 0) Debug.Log("[UA-4B2] ALL STAGE 2 CHECKS PASSED (modify + create).");

                SessionState.SetInt(PhaseKey, 0);
                SessionState.SetInt(SubStateKey, 0);
            }
            catch (Exception ex)
            {
                Debug.LogError("[UA-4B2] finalization failed: " + ex);
                SessionState.SetInt(PhaseKey, 0);
                SessionState.SetInt(SubStateKey, 0);
            }
        }

        // ---- helpers ----

        private static string GetFull(string assetPath)
        {
            return Path.GetFullPath(assetPath);
        }

        private static ChangeProposal Register(string path, string content, string summary, out string error)
        {
            var draft = new ChangeProposal
            {
                FilePath = path,
                ChangeType = ProposedChangeType.Modify,
                ProposedContent = content,
                Summary = summary
            };
            if (!ChangeProposalValidator.ValidateAndFill(draft, out error, out _)) return null;
            if (!ChangeProposalManager.Instance.TryRegister(draft, out ChangeProposal registered, out error)) return null;
            return registered;
        }

        private static ChangeProposal RegisterCreate(string path, string content, string summary, out string error)
        {
            var draft = new ChangeProposal
            {
                FilePath = path,
                ChangeType = ProposedChangeType.Create,
                ProposedContent = content,
                Summary = summary
            };
            if (!ChangeProposalValidator.ValidateAndFill(draft, out error, out _)) return null;
            if (!ChangeProposalManager.Instance.TryRegister(draft, out ChangeProposal registered, out error)) return null;
            return registered;
        }

        private static void CleanupFixtureProposals(ChangeProposalManager manager)
        {
            for (int i = manager.All.Count - 1; i >= 0; i--)
            {
                ChangeProposal p = manager.All[i];
                if (p.FilePath != null && p.FilePath.StartsWith(FixtureDir, StringComparison.OrdinalIgnoreCase) &&
                    !p.IsInFlight)
                {
                    manager.Discard(p.Id, out _);
                }
            }
        }

        private static void CleanupSessionKeys()
        {
            SessionState.EraseString(IdAKey);
            SessionState.EraseString(IdBKey);
            SessionState.EraseString(IdBInvalidKey);
            SessionState.EraseString(IdDKey);
            SessionState.EraseString(BaselineAKey);
            SessionState.EraseString(HashBKey);
        }

        /// <summary>
        /// T12 fault injection WITHOUT hooks: the backup root is moved aside
        /// (only the assistant's own backup dir — nothing user-owned) and a
        /// file is planted at its path, so Directory.CreateDirectory fails and
        /// the apply is refused before any write.
        /// </summary>
        private static void ParkBackupRootAsFile(out string parkedDir)
        {
            parkedDir = null;
            string root = ProposalBackup.Root;
            if (Directory.Exists(root))
            {
                parkedDir = root + ".parked-" + DateTime.UtcNow.ToString("HHmmssfff");
                Directory.Move(root, parkedDir);
            }
            File.WriteAllText(root, "temp file parked by the Stage 2 self-test — removed automatically");
        }

        private static void UnparkBackupRoot(string parkedDir)
        {
            try
            {
                string root = ProposalBackup.Root;
                if (File.Exists(root)) File.Delete(root);
                if (!string.IsNullOrEmpty(parkedDir) && Directory.Exists(parkedDir))
                    Directory.Move(parkedDir, root);
            }
            catch (Exception ex)
            {
                Debug.LogError("[UA-4B2] backup-root unpark failed — restore manually: " + ex.Message);
            }
        }

        private static void WaitUntil(Func<bool> condition, Action onDone, double timeoutSeconds, string what)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            EditorApplication.CallbackFunction tick = null;
            tick = () =>
            {
                bool done;
                try { done = condition(); }
                catch (Exception ex) { EditorApplication.update -= tick; FailAbort("wait '" + what + "' threw: " + ex.Message); return; }

                if (done)
                {
                    EditorApplication.update -= tick;
                    try { onDone(); }
                    catch (Exception ex) { FailAbort("wait '" + what + "' continuation threw: " + ex); }
                    return;
                }
                if (watch.Elapsed.TotalSeconds > timeoutSeconds)
                {
                    EditorApplication.update -= tick;
                    FailAbort("timeout (" + timeoutSeconds + "s) waiting for '" + what + "'");
                }
            };
            EditorApplication.update += tick;
        }

        private static void Check(bool pass, string name, string detail)
        {
            int idx = SessionState.GetInt(IndexKey, 0) + 1;
            SessionState.SetInt(IndexKey, idx);
            if (pass) SessionState.SetInt(PassKey, SessionState.GetInt(PassKey, 0) + 1);
            else SessionState.SetInt(FailKey, SessionState.GetInt(FailKey, 0) + 1);

            string line = "[UA-4B2] " + idx + ") " + name + " → " + (pass ? "PASS" : "FAIL") +
                          (string.IsNullOrEmpty(detail) ? "" : "  | " + detail);
            if (pass) Debug.Log(line);
            else Debug.LogError(line);
        }

        /// <summary>Best-effort abort: report, clean up what is safe, stop the run.</summary>
        private static void FailAbort(string reason)
        {
            int phase = SessionState.GetInt(PhaseKey, 0);
            Debug.LogError("[UA-4B2] RUN ABORTED at phase " + phase + ": " + reason);
            try
            {
                string root = ProposalBackup.Root;
                if (File.Exists(root) && !Directory.Exists(root)) File.Delete(root);
                string rootParent = Path.GetDirectoryName(root) ?? "";
                foreach (string parked in Directory.GetDirectories(rootParent, Path.GetFileName(root) + ".parked-*"))
                {
                    Directory.Move(parked, root);
                    break;
                }
            }
            catch { /* best effort */ }
            try { CleanupFixtureProposals(ChangeProposalManager.Instance); } catch { }
            SessionState.SetInt(PhaseKey, 0);
            int pass = SessionState.GetInt(PassKey, 0);
            int fail = SessionState.GetInt(FailKey, 0);
            Debug.LogError($"[UA-4B2] aborted run totals: {pass} pass / {fail} fail. " +
                           "The fixtures may remain under " + FixtureDir + "; re-run the self-test to clean them up.");
        }
    }
}
