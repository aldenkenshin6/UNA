# UNA Phase 7 — Reproducible Demo Launch, Role-Based User Guide & Panel Script

**System:** UNA — Unified Network Assistance (DSWD Field Office XI — Community-Based Services Section)  
**Target Environment:** Windows `.NET MAUI Blazor Hybrid` (`net10.0-windows10.0.19041.0`) — Fictional Prototype Data Only  
**Build Under Verification:** `UNAFinal.exe` (SHA-256 `0ED2A4EEBCA9F97F21673BDFD82487EA87F75F0931315E1046DB19656870E019`)

> **SECURITY & PRIVACY NOTICE**  
> This guide covers an isolated prototype demonstration environment using **fictional records only**. Never connect this launcher to real client files, live DSWD referrals, or operational AppData databases, and never write test account passwords into scripts, manifests, screenshots, or observer logs. Obtain seeded demo credentials from the facilitator sheet immediately before the session.

---

## 1. Reproducible Isolated Demo Launcher

All prototype runs use [`scripts/launch-una-demo.ps1`](../scripts/launch-una-demo.ps1) and [`Tools/UnaDemoPrep/Program.cs`](../Tools/UnaDemoPrep/Program.cs) so every demonstration starts clean and leaves the standard packaged folder (`%LOCALAPPDATA%\Packages\com.companyname.unafinal\LocalState\una_cbss.db`) untouched.

### Isolation Controls Set Per Launch
For the child `UNAFinal.exe` process only:
- `UNA_DB_PATH` -> `<RunFolder>\una-demo.db`
- `UNA_ML_ARTIFACT_DIR` -> `<RunFolder>\ml-artifacts`
- `UNA_EXPORT_DIR` -> `<RunFolder>\exports` *(automatically unset when `-NativeSaveDialog` is specified so Windows `FileSavePicker` opens)*
- `WEBVIEW2_USER_DATA_FOLDER` -> `<RunFolder>\webview2-data`

The launcher writes a credential-free `run-manifest.txt` into `<RunFolder>` and aborts if any target path resolves under `com.companyname.unafinal`.

### Presentation Laptop Commands (PowerShell)

1. **Start a brand-new seeded demo run:**
   ```powershell
   .\scripts\launch-una-demo.ps1 -SeedDemo
   ```
   Use `-Build` the first time on a fresh laptop or after code edits:
   ```powershell
   .\scripts\launch-una-demo.ps1 -Build -SeedDemo
   ```

2. **Close the app and reopen the exact same SQLite folder (Restart & Resume test):**
   Copy the exact `Reopen Cmd` printed by the launcher, or run:
   ```powershell
   .\scripts\launch-una-demo.ps1 -ReopenRun "<RunFolder>"
   ```
   Reopen mode executes `UnaDemoPrep --verify-only`, preserving all drafts, clients, intakes, and audit entries in `<RunFolder>\una-demo.db`.

3. **Test the native Windows Save As picker (isolated):**
   ```powershell
   .\scripts\launch-una-demo.ps1 -ReopenRun "<RunFolder>" -NativeSaveDialog
   ```
   Click `Cancel` first to verify clean abort, then export a fictional `.xlsx`/`.pdf` strictly into `<RunFolder>\exports`.

### Recovery If a Demo Step Misfires Mid-Presentation
- **Minor UI mistake (before Submit):** Navigate back using `← Back`, `Case Monitoring`, or reload the draft; never manually edit SQLite during a live session.
- **Need a clean slate fast:** Close the UNA window (`X` or `Log out` -> `Yes`), wait 2 seconds for SQLite lock cleanup, and launch a fresh isolated folder with `.\scripts\launch-una-demo.ps1 -SeedDemo`. No build step is needed if `UNAFinal.exe` is already compiled.
- **Pre-seeded backup folder tip:** Run `.\scripts\launch-una-demo.ps1 -SeedDemo -NoWait`, close UNA once verified, keep the `Reopen Cmd` path in a sticky note for instant backup recovery during panel Q&A.

---

## 2. Fictional Demo Fixtures (`UnaDemoPrep` Output Summary)

Seeded database baseline: **Users = 6**, **Clients = 98**, **Intakes = 102**, **Referrals = 75**, **Reports = 25** (verified `PRAGMA integrity_check = ok`, `ForeignKeyErrors = 0`).

| Role / Fixture | Account Email / Display ID | Purpose in Demo / Rehearsal |
| :--- | :--- | :--- |
| **Administrator** | `admin@una.dswd.gov.ph` | Admin Dashboard, Masked Client Review, Consolidated Reports, Decision Support, Audit Trail |
| **Focal Person 1 (Primary)** | `r.santos@una.dswd.gov.ph` (`Families in Need or at Risk`) | Registration, Checklist, 6-Step Intake, Self-applicant & Represented cases, Referrals, Accomplishment Report |
| **Focal Person 2 (Shared Sector)** | `m.villanueva@una.dswd.gov.ph` (`Women in Especially Difficult Circumstances`, shared-sector assignment) | Cross-user isolation, shared-sector viewing vs. reporting ownership separation |
| **Self-Applicant (Ready)** | Alfredo Torres (`PCN 0033-8507-2317`) | Ready for intake self-applicant inspection |
| **Represented Client w/ History** | Mariano Soriano (Rep: Maribel Soriano, 1 Visit, 1 Referral) | Representative / separate beneficiary & prior referral history check |
| **Closed Case** | Cristina Torres (`Closed`) | Demonstrates read-only closed-record protection |
| **Shared-Sector Client** | Record `#46` / Maria Lourdes Villanueva (`Families in Need or at Risk`) | Shared-sector visibility + non-duplicated reporting attribution |
| **Submitted Sample Report** | `Q3 2025` (`Quarterly`, Owner: Rosa Mae Santos, 6 Clients, 52.5 Hours, 4 Closed, `Submitted`) | Snapshot integrity & Admin approval workflow |

*(Test account passwords are excluded from this file by policy; obtain them from the facilitator setup sheet.)*

---

## 3. Role-Based User Guide (Observed Code Labels & Routes)

> **Interactive Desktop Verification Tag**  
> Items marked **`[Verify interactively on presentation laptop]`** were verified at service, database, and Razor markup levels in automated tests (`80/80` passed), while live WebView2 mouse/keyboard rendering was blocked inside the test sandbox. Confirm those interactions during laptop pre-flight before the live panel.

### 3.1 Authentication & Shell (All Roles)
1. Launch opens `/login` in maximized desktop window titled **UNA — Unified Network Assistance (DSWD CBSS)** `[Verify scaling at 100%, 125%, 150%]`.
2. Enter **Email Address** and **Password** (optional eye toggle: `Show password` / `Hide password`) and click **`Sign In →`** `[Verify typing/submit in WebView2]`.
3. Top bar provides current role badge and **`Log out`**:
   - Click **`Log out`** -> `Confirm Log Out` dialog opens -> click **`No`** to remain signed in, or **`Yes`** to clear session/client/report state and return to `/login` `[Verify Escape/focus in WebView2]`.

### 3.2 Focal Person Workflow (`r.santos@una.dswd.gov.ph`)
Sidebar Navigation:
- **`Dashboard`** (`/focal`) — Caseload KPI cards (`Total Permitted Caseload` separating directly assigned vs. additional sector records, `Active Cases`, `Intake Pipeline`, `Completed Cases`, `Total Service Hours`), `Key Caseload Indicators`, and descriptive caseload charts.
- **`New Client`** (`/focal/new-client`) — Auto-generates read-only preview of **`PCN` (`0011-YYYYMMDD-NNNN`)** and daily queue sequencing. Fill client details, optional birthdate unknown + reported age, optional authorized representative, sector, and concern; click **`Register Client & Continue to Checklist`** (or **`Cancel`**). If duplicate PCN/name is detected, choose **`Go to Returning Client Search`**, **`Open Returning Client Intake`**, or **`Verified Separate Individual — Register Anyway`**.
- **Document Checklist** (`/focal/cases/{Id}/documents`) — Check or uncheck the required items; displays the fallback notice: *"Checklist Configuration (Pending CBSS Confirmation): Using the standard 5-item CBSS fallback checklist..."*. Removing any required item reverts pre-intake readiness back to `Pending Documents`; restoring all items unlocks intake and **`Open Intake Interview`**. Click **`Back to Case Details`** to inspect the case record.
- **`New Intake`** (`/focal/intake`) — Start hub with **`Register New Client →`**, **`Find Returning Client`** (`Search Client` / `Clear` / `Start New Visit`), and **`View Saved Drafts`** (`Resume`, paginated by 12).
  - Six Sequential Steps:
    1. **Visit Details** (read-only Program Client Number `PCN`, Intake ID `INT-...`, Office, Visit Date `MM/DD/YYYY`, Visit Time, Program, Service Location, Mode of Visit, Encoding Staff).
    2. **Client Verification & Beneficiary** (registered client/representative details shown read-only with **`Edit Information`** / **`Done Editing`**, **`Apply via Representative`** / **`Specify Different Representative`**, and **`Has a separate beneficiary`** unchecked by default for self-applicants).
    3. **Family and Assistance Information** (Previous DSWD Aid dynamic rows, Family Composition dynamic rows supporting 20+ entries, Purpose of Assistance, Amount Needed, conditional Diagnosis / Cause of Death, Mode of Assistance).
    4. **Financial and Crisis Assessment** (GIS Sections I–VII; blank/unset by default).
    5. **Client Classification and Assessment** (Target Sector, 6-Month Income sources automatically summed, separate multiline Problem Presented and Social Worker's Assessment).
    6. **Assistance and Review** (repeatable Assistance Details kept separate from requested amount, Onward Referral fields when checked, `Configurable CBSS Rules Pending Office Confirmation` summary, Consent declaration checkbox, Signature/Thumbmark verification, Interviewer confirmation).
  - Footer Controls: **`← Back`**, **`Next →`**, **`Save Draft`**, **`Review`**, **`Submit for Review`**.
- **`Case Monitoring`** (`/focal/cases`) — Search and filter by `Case Status`, `Intake Status`, and `Sector` (12 rows/page, **`Clear Filters`**). Open a client (`/focal/cases/{Id}`) for full `Visit History`, **`Document Checklist (...)`**, **`Intake Interview (...)`**, **`Start Returning Visit`**, **`Create Referral`** (`/focal/cases/{Id}/referral` -> **`Confirm & Save Formal Referral (Move to Referred)`** or **`Confirm & Save Visit Referral`**), status transitions (**`Move to ...`**, **`Close Case`**), and **`Edit Verified Client Profile`** (PCN read-only). Closed cases enforce read-only locks.
- **`Accomplishment Report`** (`/focal/report`) — Choose **`Reporting Period`**, click **`Save as Draft`** or **`Submit Report`**, add client accomplishment remarks & overall Focal remarks, navigate to **`History`** (`/focal/report/history`), or export via **`Export Excel (.xlsx)`** / **`Export PDF`** `[Verify native picker & opened files interactively]`.

### 3.3 Administrator Workflow (`admin@una.dswd.gov.ph`)
*Privacy Rule: All Administrator screens, modals, search results, review queues, and exports mask client and family member first/last names (`S•••••• M•••••••`) and omit sensitive fields.*
- **`Admin Dashboard`** (`/admin`) — Organization-wide descriptive KPIs (`Total Registered Clients`, `Focal Persons & Reviews`, `Reports Submitted`, `Total Service Hours`), `Operational Indicators`, `Monthly Client & Referral Trends`, `Case-Status Distribution`, `Clients by Sector`, and quick links (**`Decision Support System`**, **`Review Consolidated Reports`**, **`Assign Focal Person`**, **`All Clients`**).
- **`Assign Focal Person`** (`/admin/assign`) — Configure **`Assign Sector`** for Focal Persons (separates sector access from report ownership).
- **`All Clients`** (`/admin/clients`) — 5 summary cards, search/filters, masked 12-row pagination, masked profile detail view (`/admin/clients/{Id}`).
- **`Intake Review`** (`/admin/intake-review`) — 3 KPI cards, masked submitted-intake queue; review summary -> optional **`Optional Signed Review Form Reference`** -> **`Confirm & Record Review`** (self-review by encoding Focal Person is blocked).
- **`Consolidated Reports`** (`/admin/reports`) — 4 KPI cards (`Period Totals (Separated)` keeping monthly and quarterly totals strictly separated with explicit overlap notice), **`View Clients`** masked snapshot modal, **`Approve`** button locking submitted snapshots permanently, **`Export Excel (.xlsx)`**, and **`Export PDF`**.
- **`Decision Support`** (`/admin/decision-support`) — Administrator-only page with **3 tabs** in order:
  1. **`Predictive Analytics`** *(default active tab)* — Linear Regression demand forecasting (`1-`, `3-`, `6-month` horizons across all 4 metrics, showing historical vs. forecasted Chart.js comparison and limitations) + Random Forest research assistance category demo (`Demonstration Only`; `Case Priority` stays unavailable because verified priority labels do not exist in the prototype dataset).
  2. **`Prescriptive Analytics`** — Rule-Based Advisory Recommendations (`Advisory` only; zero automatic changes to queue position, case status, assignments, or financial disbursement).
  3. **`Model Performance`** — Dataset Readiness, Quality/Leakage checks, Classification & Forecast Performance metrics, Benchmark CSV evaluation (`Benchmark Only`), **`Train Research Demo Classifier`**, **`Save Forecast Model`**, and `Prediction History` (`Demonstration Only` models cannot be promoted to `Operationally Validated`).
- **`Audit Trail`** (`/admin/audit`) — 5 KPI summary cards plus filterable/paginated security & workflow event log (`Total Events` exact match to DB).

---

## 4. Timed 8-Minute Panel Demonstration Script

| Time |Presenter / Screen | Actions & Exact Narration Points |
| :--- | :--- | :--- |
| **0:00 – 1:00** | Launch & Login (`/login`) | Run `.\scripts\launch-una-demo.ps1 -SeedDemo` (confirm isolated folder, AppData untouched). Show sign-in error protection, then log in as Focal Person (`r.santos@una.dswd.gov.ph`). Click `Log out` -> click `No` to show cancel guard before proceeding. |
| **1:00 – 2:30** | Registration, Docs & Draft Restart (`/focal/new-client`, `/documents`, `/intake`) | Register a fictional self-applicant: highlight auto-generated read-only `0011-...` Program Client Number (PCN) (attempting manual duplicate PCN stays blocked). Open Document Checklist, note the CBSS 5-item fallback notice, uncheck 1 item (`Pending Documents`), re-check (`Ready for Intake`). Open `New Intake`: point out auto-populated identity, read-only PCN & `INT-...` Intake ID, unchecked `Has a separate beneficiary`, add 1 partial family row, click `Save Draft`, close window completely, relaunch with `-ReopenRun`, and resume exact draft cleanly (retaining original PCN & Intake ID). |
| **2:30 – 3:45** | Finish 6-Step Intake (`/focal/intake`) | Complete Steps 3–6 on the resumed draft: enter `42,000` wages + `6,000` transfers (`48,000` auto-sum in Step 5), set requested amount `8,000` vs. recorded assistance `5,000` (distinct; zero payout released), check `Onward Referral` to `SPMC Malasakit Center`, check consent, sign manually, click `Submit for Review` (double-click protected: single visit created). Contrast briefly with Mariano Soriano (represented client + separate beneficiary). |
| **3:45 – 5:00** | Masked Review, Referral & Closed Lock (`/admin/intake-review`, `/focal/cases`) | Switch account to `admin@una.dswd.gov.ph`. Open `Intake Review`, show masked name (`A•••• M••••••••`), enter optional reference, click `Confirm & Record Review`. Return to Focal Person: open client -> `Create Referral` (pre-filled from Step 6, zero duplicate until confirmed) -> `Confirm & Save Formal Referral`. Contrast Mariano Soriano history (referrals separated from confirmed aid) and open Cristina Torres (`Closed` read-only). |
| **5:00 – 6:15** | Reports, Shared Sector & Exports (`/focal/report`, `/admin/reports`) | Show Maria Villanueva's shared-sector client in `Families in Need or at Risk` (Rosa can view via sector, Maria owns reporting). Switch to Admin -> `Consolidated Reports`: point out unique client vs. multi-visit separation, Monthly vs. Quarterly separated KPI cards, `Q3 2025` snapshot preservation, and run `Export Excel (.xlsx)` / `Export PDF` into isolated exports folder (plus optional `-NativeSaveDialog` demo). |
| **6:15 – 7:30** | Decision Support (`/admin/decision-support`) | Switch across the 3 tabs (`Predictive Analytics`, `Prescriptive Analytics`, `Model Performance`). Show 4 metrics & horizons on Chart.js, emphasize **`Demonstration Only`** badge, show why **`Case Priority`** remains unavailable without verified labels, and confirm Prescriptive recommendations are **advisory only**. Quickly flash `Audit Trail` 5 KPI cards. |
| **7:30 – 8:00** | Pending CBSS Rules & Q&A | Summarize the 11 open items in Section 5 requiring formal CBSS sign-off prior to field pilot and close. |

---

## 5. Pending CBSS Policy & Business-Rule Decisions (`IntakeConfig.PendingCbssConfirmations`)

All items below are currently implemented as configurable defaults or protective fallbacks pending formal DSWD FO XI / CBSS sign-off:
1. Required fields per step and any permitted exceptions (e.g., unknown birthdate, optional middle name/extension).
2. Program Client Number (PCN) format and retention governance for UNA-registered clients *(internal identifier; not linked to PhilSys; prototype auto-generates immutable `0011-YYYYMMDD-NNNN`)*.
3. Allowed/disallowed Target Sector code combinations (`FHONA`, `WEDC`, `PWD`, `CNSP`, `SC`, `YNSP`, `PLHIV`).
4. Exact reporting period for Combined Family Income in GIS Section I.
5. Exact 3-month boundary between *"Recently diagnosed (3 months or less)"* and *"3 months to a year"*.
6. Official office-approved declaration and consent wording and records retention reference format.
7. Designated reviewing/approving authority roles and sign-off workflow after intake submission.
8. Accomplishment reporting ownership when Focal Persons share sector visibility *(currently `AssignedFocalPersonOnly` to prevent double counting)*.
9. Authorized case-reopening workflow and required approvals when a Closed client returns for new assistance *(reopening currently blocked pending confirmation)*.
10. Sector-specific documentary requirements *(currently using the default 5-item CBSS fallback checklist until confirmed per sector)*.
11. Direct assistance transition from `Ready for Intake` to `In Progress` without external referral *(architected via `AllowDirectAssistanceWithoutReferral`; disabled until confirmed by CBSS)*.
