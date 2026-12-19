# UNA Phase 7 — Traceable Readiness Report (Prototype Demonstration & Evaluation Prep)

**System:** UNA — Unified Network Assistance (DSWD Field Office XI — Community-Based Services Section)  
**Scope:** Phase 7 — Prototype Demonstration Packaging, End-to-End Automated Rehearsal, Live Desktop WebView2 Verification, Usability Evaluation Materials, and Readiness Assessment  
**Constraint Notice:** Fictional prototype records only. Application was **not** published, CBSS was **not** contacted, no external sign-off was entered, and formal CBSS User Acceptance Testing remains **not marked complete**.

---

## 1. Environment, Build & Tooling Telemetry

| Field | Verified Value |
| :--- | :--- |
| **Test Execution Timestamp** | `2026-12-19 15:05:19 +08:00` |
| **Windows OS Version** | `Windows 10 Home Single Language 26H2 Build 26300.10251` |
| **.NET SDK** | `10.0.401` |
| **WebView2 Runtime** | `159.0.4402.55` |
| **SQLite Runtime (`Microsoft.Data.Sqlite`)** | `3.53.3` |
| **Display Resolution & Scaling** | `1920x1080` at `96 DPI (100%)` |
| **Executable Built** | `bin\Debug\net10.0-windows10.0.19041.0\win-x64\UNAFinal.exe` (`2026-12-19T07:04:46.7874187Z`) |
| **Executable SHA-256** | `0ED2A4EEBCA9F97F21673BDFD82487EA87F75F0931315E1046DB19656870E019` |
| **Repository Automated Tests (`UNAFinal.Tests`)** | `80 Passed`, `0 Failed`, `0 Skipped`, `0 Warnings`, `0 Errors` |
| **Windows MAUI App Build (`net10.0-windows10.0.19041.0`)** | Succeeded (`0 Warnings`, `0 Errors`) |
| **Demo Fixture Prep Tool (`UnaDemoPrep`) Build** | Succeeded (`0 Warnings`, `0 Errors`) |

---

## 2. Phase 7 Deliverable Inventory

| Deliverable | File / Location | Purpose |
| :--- | :--- | :--- |
| **Isolated Demo Launcher** | [`scripts/launch-una-demo.ps1`](../scripts/launch-una-demo.ps1) | Spawns isolated `UNAFinal.exe` with per-run `UNA_DB_PATH`, `UNA_ML_ARTIFACT_DIR`, `UNA_EXPORT_DIR` (optional `-NativeSaveDialog` unset), `WEBVIEW2_USER_DATA_FOLDER`, `-ReopenRun` persistence verification, and production AppData protection. |
| **Fixture & Schema Verifier** | [`Tools/UnaDemoPrep/Program.cs`](../Tools/UnaDemoPrep/Program.cs) | Seeds disposable fictional DBs, prints non-credential fixture summary, executes `PRAGMA integrity_check` & `PRAGMA foreign_key_check`, and supports `--verify-only`. |
| **Automated Phase 7 Rehearsal** | [`Tests/Phase7RehearsalAndReadinessTests.cs`](../Tests/Phase7RehearsalAndReadinessTests.cs) | Executes full cold-restart/resume & cross-module rehearsal (`Phase7_FullDemonstrationRehearsal_RestartResumeWorkflowExportsAndAnalyticsIsolation`). |
| **Demo Guide, Script & Policy Tracker** | [`docs/PHASE7_DEMO_AND_USER_GUIDE.md`](./PHASE7_DEMO_AND_USER_GUIDE.md) | Presentation laptop commands, recovery steps, role-based guide, timed 8-minute panel script, and 11 `PendingCbssConfirmations`. |
| **Usability Evaluation Pack** | [`docs/PHASE7_USABILITY_EVALUATION_PACK.md`](./PHASE7_USABILITY_EVALUATION_PACK.md) | Independent Focal/Admin task cards (no coaching prompts), blank observer log, and blank feedback form. |
| **Traceable Readiness Report** | [`docs/PHASE7_READINESS_REPORT.md`](./PHASE7_READINESS_REPORT.md) | Consolidated evidence matrix, defect log, manual laptop verification protocol, and separate readiness determinations. |

---

## 3. Traceable Phase 7 Verification Matrix

Evidence channels are reported separately below: **Automated Service / Rehearsal Tests (`AT`)**, **Desktop Process / Launcher Execution (`LP`)**, **Code / Razor Markup Verification (`CV`)**, **Interactive Desktop WebView2 UI (`UI`)**, and **Live Usability Session (`US`)**.

| ID | Phase 7 Verification Item | Evidence Type | Status | Observed Result & Traceable Source |
| :--- | :--- | :--- | :--- | :--- |
| **P7-T01** | Full regression suite + Windows MAUI build + `UnaDemoPrep` offline build | `AT` + Build | **Passed** | `80/80` tests passed; Windows MAUI and `UnaDemoPrep` compiled with `0` warnings and `0` errors (`Microsoft.EntityFrameworkCore.Sqlite` aligned to `10.0.15`). |
| **P7-T02** | Isolated demo launcher (`-SeedDemo`, `-ReopenRun`, `-NativeSaveDialog`, AppData protection, credential-free manifest) | `LP` | **Passed** | Verified against `run-20261219-150520-e1cdf1`: `SQLite=3.53.3`, `Integrity=ok`, `ForeignKeyErrors=0`, `Users=6, Clients=98, Intakes=102, Referrals=75, Reports=25`, `Prod DB: Untouched (Exists=False)`, no plaintext passwords in console/manifest. |
| **P7-T03** | Desktop shell window launch + WebView2 user-data isolation | `LP` | **Passed (Shell Only)** | `UNAFinal.exe` launched cleanly (`PID=25152`, `Responding=True`, `Handle=396584`, `Title=UNA — Unified Network Assistance (DSWD CBSS)`), wrote `WV2_DATA_CONTENTS=3` inside `webview2-data`. |
| **P7-T04** | Interactive WebView2 DOM controls: Login rendering, account switch, Logout `No`/`Yes`, Decision Support 5-cycle tab/metric/horizon & resize check, Escape/focus, `125%/150%` scaling, native `FileSavePicker` Cancel + Save | `UI` | **Blocked** | `msedgewebview2.exe` renderer subprocess blocked in sandboxed test shell (`WebView2Count=0`, `UIATREE Descendants=0`). **Requires pre-flight manual execution on presentation laptop (Section 5).** |
| **P7-T05** | Auto-generated immutable leading-zero PCN (`0011-...`), duplicate/reformatted PCN guard, immutable Intake ID (`INT-...`), checklist remove/restore readiness transition | `AT` | **Passed** | Rehearsed end-to-end in `Phase7_FullDemonstrationRehearsal_RestartResumeWorkflowExportsAndAnalyticsIsolation`, `ClientAndVisitIdentificationTests`, and `Phase2RegistrationAndIntakeTests`. |
| **P7-T06** | Self-applicant vs. represented/separate-beneficiary flows, auto-populated Step 2, partial family row save -> cold restart -> exact draft resume | `AT` | **Passed** | `SimulateAppRestartAsync()` closed and recreated DI/EF Core host against the exact SQLite DB; resumed draft preserved `Noel Magsaysay`, immutable PCN, and IntakeCode. |
| **P7-T07** | 6-month income calculation (`42,000 + 6,000 = 48,000`), request (`8,000`) vs. assistance (`5,000`) separation, concurrent double-submit prevention (`1` win / `1` fail), zero auto-payout | `AT` | **Passed** | Verified via `Task.WhenAll` concurrent submission on identical draft (`Total=48000`, `AmountNeeded=8000`, `AssistanceEntry=5000`, `ReviewedAt=null`, `Status=ReadyForIntake`). |
| **P7-T08** | Focal self-review blocked (`Forbidden`), Admin masked intake review (`•` masking), pre-filled referral (no auto-creation, no duplicate aid conflation), `Closed` read-only protection | `AT` | **Passed** | Verified in `Phase7RehearsalAndReadinessTests` lines 259–325 + `Phase3WorkflowAndReviewTests` + `Phase1IntegrityAndPrivacyRegressionTests`. |
| **P7-T09** | Shared-sector 2-visit client (`Caridad Dizon`): `1` unique client vs. `2` visits, separated monthly/quarterly aggregates, snapshot freeze & Excel/PDF exports | `AT` | **Passed** | `GetConsolidatedAsync("October 2025")` returned `TotalClients=1`, `TotalVisits=2`; default query reported `HasMonthlyAndQuarterlyOverlap=true`; snapshots & exports verified. |
| **P7-T10** | Decision Support 3-tab structure, `Demonstration Only` enforcement, `Case Priority` unavailable without verified labels, `Benchmark Only` CSV guard, advisory recommendations zero DB mutation, Audit KPI match | `AT` + `CV` | **Passed (Service & Markup)** | Confirmed in `DecisionSupport.razor` and `Phase7RehearsalAndReadinessTests` lines 379–390 (`HasValidatedPriorityModel=false`, `DemonstrationOnly`, zero entity status mutations, exact audit count match); interactive chart cycling remains covered by `P7-T04`. |
| **P7-T11** | Exact UI routes, buttons, and confirmation notices in evaluation guides & script | `CV` | **Passed** | Every route, button (`Sign In →`, `Save as Draft`, `Submit Report`, `Approve`, `Confirm & Record Review`, `Confirm Log Out`), and fallback notice verified directly against `.razor` and `IntakeConfig.cs` sources. |
| **P7-T12** | Supervised usability tasks, observer log & participant feedback collection | `US` | **Not Run** | Blank instruments delivered in [`PHASE7_USABILITY_EVALUATION_PACK.md`](./PHASE7_USABILITY_EVALUATION_PACK.md); zero synthetic participant scores or observations recorded. |

---

## 4. Issue Log & Resolution Summary

| Issue ID | Severity | Status | Description & Resolution / Mitigation |
| :--- | :--- | :--- | :--- |
| **P7-01** | `S2` (Build Blocker) | **Resolved** | Floating `<PackageReference Include="Microsoft.EntityFrameworkCore.Sqlite" Version="10.0.*" />` in `Core/UNAFinal.Core.csproj` pulled `10.0.16` during offline tool restore, failing `UNAFinal.csproj` restore due to missing cached Android/iOS `SQLitePCLRaw` `2.1.14` packages. Pinned to `Version="10.0.15"` and aligned offline restore across all projects (`0 Warnings, 0 Errors`, `80/80` tests pass). |
| **P7-02** | `S2` (Env Blocker) | **Open — Laptop Check Required** | Sandboxed test environment prevented `msedgewebview2.exe` subprocess initialization (`WebView2Count=0`, `UIATREE Descendants=0`). Interactive DOM rendering, Chart.js resizing across 5 tab cycles, DPI scaling (`125%`/`150%`), Escape/keyboard focus, and native `FileSavePicker` flows must be signed off manually on the interactive Windows laptop via Section 5 prior to live presentation. |
| **P7-03** | `S3` (Policy) | **Pending CBSS** | All `11` items in `IntakeConfig.PendingCbssConfirmations` (including official sector documentary checklists, internal PCN governance rule, shared-sector report ownership, `AllowDirectAssistanceWithoutReferral`, and closed-case reopening procedure) remain provisional until formally ratified by DSWD FO XI CBSS. |

---

## 5. Mandatory Pre-Presentation Laptop Interactive Checklist (Manual Recovery for `P7-T04`)

Execute these checks once in a normal interactive Windows session on the presentation laptop before going live:

1. Run `.\scripts\launch-una-demo.ps1 -SeedDemo`. Verify login background/logo render at `100%` DPI and login as `r.santos@una.dswd.gov.ph`.
2. Verify **`Log out` -> `No`** keeps the session intact, then **`Log out` -> `Yes`** clears state and returns to `/login`.
3. Log in as **`admin@una.dswd.gov.ph`**. Open `Decision Support`: cycle **5 times** through `Predictive Analytics`, `Prescriptive Analytics`, and `Model Performance`; switch all 4 demand metrics and `1- / 3- / 6-month` horizons; resize, minimize/restore, and maximize the window; verify Chart.js canvases remain crisp with zero duplicated charts or missing legends.
4. Exercise `Tab` / `Shift+Tab` focus order and press `Esc` inside modal dialogs (`Confirm Log Out`, `View Clients`). Switch Windows display scaling to **`125%`** (and **`150%`** if used on the projector) and inspect sidebar/table alignment.
5. Close UNA and test native Windows Save As isolation using:
   ```powershell
   .\scripts\launch-una-demo.ps1 -ReopenRun "<RunFolder>" -NativeSaveDialog
   ```
   Trigger `Export Excel (.xlsx)` -> click **`Cancel`** -> verify no file/error leak -> trigger **`Export PDF`** -> save into `<RunFolder>\exports` -> open exported `.pdf`/`.xlsx` to verify masked Administrator layout cleanly.

---

## 6. Readiness Determinations

### A. Classroom / Controlled Academic Prototype Demonstration — **CONDITIONAL GO**
- **Basis:** Complete core architecture, isolated reproducible launcher (`launch-una-demo.ps1` + `UnaDemoPrep`), offline build (`0 warnings / 0 errors`), `80/80` automated service/workflow/privacy/ML tests, timed 8-minute panel script, and clean demo fixtures (`integrity_check=ok`, zero foreign key violations) are verified and ready.
- **Condition Required Before Presentation:** Presenter completes the 5-step interactive desktop pre-flight above (`P7-T04`) on the presentation laptop to verify live WebView2 rendering, chart responsiveness across DPI scaling (`100%`/`125%`), and native `FileSavePicker` interaction.

### B. Supervised CBSS Field Testing (With DSWD Staff) — **NOT YET READY (NO-GO UNTIL PRE-REQUISITES MET)**
- **Blocking Prerequisites Before Any CBSS Staff Trial:**
  1. Complete and sign off the interactive desktop `WebView2` UI & accessibility/DPI verification (`P7-T04`).
  2. Conduct supervised practice evaluation runs using [`PHASE7_USABILITY_EVALUATION_PACK.md`](./PHASE7_USABILITY_EVALUATION_PACK.md) and confirm no `S1`/`S2` usability defects remain in Observer Logs.
  3. Obtain written CBSS field-office policy confirmation on all `11` open items in `IntakeConfig.PendingCbssConfirmations` (mandatory documentary checklists per sector, official consent retention text, reviewing authority roles, reporting ownership, and case-reopening rules).
  4. Keep all ML forecasting/classification strictly non-operational until an authorized historical CBSS dataset (with verified Case Priority labels) is trained and evaluated separately.

---

*End of Phase 7 Report — Do not proceed to Phase 8 / field deployment or record formal UAT approval until supervised interactive verification and CBSS policy confirmations are completed.*
