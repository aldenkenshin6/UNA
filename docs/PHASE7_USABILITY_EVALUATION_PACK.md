# UNA Phase 7 — Usability Evaluation Pack (Fictional Prototype Only)

**System:** UNA — Unified Network Assistance (DSWD FO XI CBSS)  
**Purpose:** Structured independent practice tasks, observer log, and blank participant feedback sheet for supervised prototype evaluation.  
**Data Policy:** Fictional accounts and fictional client records only. Observers must **never** fabricate scores, participant responses, completion times, or signatures. Leave all blank fields empty until an actual supervised session is conducted.

---

## 1. Facilitator Session Rules

1. Launch an isolated environment using [`scripts/launch-una-demo.ps1`](../scripts/launch-una-demo.ps1) (`-SeedDemo`).
2. Supply the participant only with their role email and temporary demo password on a verbal/handout slip; do **not** read step-by-step UI paths aloud.
3. Give each participant one task card at a time. Record start/end times and exact hesitation points in Section 3.
4. Only intervene if a task reaches a hard block; record that outcome as `Assisted` or `Fail`, never `Pass`.
5. Remind participants that **ML predictions and recommendations are advisory (`Demonstration Only`)** and must never alter case status, queue order, or financial disbursement.

---

## 2. Independent Practice Tasks (No Coaching Prompts)

### Part A — Focal Person Tasks (`r.santos@una.dswd.gov.ph`)

| Task ID | Task Goal Presented to Participant | Objective Completion Criteria (For Observer Only) |
| :--- | :--- | :--- |
| **F1** | *"Sign in with your Focal Person account, confirm whether signing out works, cancel your first logout attempt, then stay logged in."* | Enters `/focal`, opens `Log out` -> `Confirm Log Out`, selects `No`, remains signed in with session intact. |
| **F2** | *"Register a new fictional self-applicant who does not remember their exact birthdate, confirm the document checklist blocks intake while one item is missing, then complete the checklist."* | Registers client with `Birthdate unknown` + valid integer reported age; observes auto-generated read-only PCN (`0011-...`); unchecks 1 doc (`Pending Documents`), re-checks (`Ready for Intake`). |
| **F3** | *"Start an intake interview for that client, add one incomplete family member row, save your draft, close the application completely, then reopen and continue the same draft."* | Confirms client identity, permanent PCN, & Intake ID (`INT-...`) auto-populate, leaves `Has a separate beneficiary` unchecked, saves partial family row, resumes exact draft with identical PCN/Intake ID after `-ReopenRun`. |
| **F4** | *"Finish the resumed intake: record PHP 42,000 in 6-month wages and PHP 6,000 in transfers, record a PHP 8,000 request, add a PHP 5,000 assistance line with an onward referral note, and submit the intake once."* | Completes Steps 3–6 (`48,000` computed 6-month total, no duplicate submission on submit, consent acknowledged manually, case status not auto-advanced/paid out). |
| **F5** | *"Open Case Monitoring for a client with prior referral history (Mariano Soriano), inspect what differs between formal referrals and prior aid, verify why Cristina Torres's closed case cannot be modified, and create a formal referral for your newly submitted visit."* | Inspects Mariano Soriano history safely, confirms closed case is read-only (`Closed`), creates 1 pre-filled formal referral for the submitted intake without auto-creation before confirm. |
| **F6** | *"Check your Accomplishment Report for the current reporting period and save a copy as an Excel file using the Save dialog."* | Views eligible entries, exports `.xlsx` (testing Cancel once if `-NativeSaveDialog` is active, then saving strictly to isolated `<RunFolder>\exports`). |

### Part B — Administrator Tasks (`admin@una.dswd.gov.ph`)

| Task ID | Task Goal Presented to Participant | Objective Completion Criteria (For Observer Only) |
| :--- | :--- | :--- |
| **A1** | *"Sign in as Administrator, inspect the Admin Dashboard, and inspect masked client details under All Clients for `Record #7` and `Record #46`. Confirm what identity details are intentionally hidden."* | Confirms dashboard descriptive KPIs/charts appear, client names & family names appear masked (`X•••• Y•••••`), and sensitive PCN/contact/street fields are hidden. |
| **A2** | *"Find newly submitted intake records in Intake Review and record a manual review sign-off with a fictional form reference."* | Opens `/admin/intake-review`, verifies masked summary, enters reference string, clicks `Confirm & Record Review`, confirms timestamp & reviewer name appear. |
| **A3** | *"Inspect Consolidated Reports for `Q3 2025` and the default period summary. Verify whether monthly and quarterly totals are combined, inspect a report's client snapshot, and export a PDF."* | Identifies separated Monthly vs. Quarterly KPI cards & overlap warning, views masked snapshot modal, exports PDF cleanly into `<RunFolder>\exports`. |
| **A4** | *"Open Decision Support, switch across all three tabs repeatedly, change forecast metrics and horizons (1, 3, and 6 months), and confirm why Case Priority cannot be predicted."* | Cycles through `Predictive Analytics`, `Prescriptive Analytics`, and `Model Performance`, observes `Demonstration Only` status, identifies missing verified priority labels, confirms recommendations are advisory only. |
| **A5** | *"In Model Performance, verify whether a demo forecast model can be marked Operationally Validated, and test what happens when loading a malformed external CSV benchmark."* | Confirms promotion remains blocked (`Demonstration Only`), confirms malformed CSV returns clear error without crashing or corrupting DB. |
| **A6** | *"Resize the window, test keyboard navigation (`Tab`/`Shift+Tab`/`Esc` on dialogs), and verify the Audit Trail reflects your recent review and export actions."* | Confirms readable layout/charts after resize, Escape/focus behavior works, and Audit Trail KPI cards match filtered events. |

---

## 3. Blank Observer Log (Live Session Capture Sheet)

*Do not pre-fill with synthetic observations. Record one row per attempted task during a live evaluation session.*

**Evaluator Name:** ______________________ **Date:** ______________ **Build SHA-256:** `0ED2A4EE...`  
**Laptop Screen Resolution:** ____________ **Windows DPI Scale (`100% / 125% / 150%`):** ________

| Session ID | Role (`Focal` / `Admin`) | Task ID | Start | End | Outcome (`Pass` / `Assisted` / `Fail` / `Blocked`) | Errors / Unexpected Behavior / Friction Observed | Severity (`S1–S4`) | Keyboard / Focus / Scaling / Contrast Notes |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| | | | | | | | | |
| | | | | | | | | |
| | | | | | | | | |
| | | | | | | | | |
| | | | | | | | | |
| | | | | | | | | |
| | | | | | | | | |
| | | | | | | | | |

**Severity Reference:** `S1` Blocker / crash / data corruption / privacy leak &middot; `S2` Major task failure without workaround &middot; `S3` Recoverable confusion / wording issue / minor layout clip &middot; `S4` Cosmetic / enhancement suggestion.

---

## 4. Blank Participant Usability Feedback Form

*Complete **after** the participant finishes assigned practice tasks. Leave blank until collected from an actual participant.*

- **Participant Code / Role Tried:** ______________________________________  
- **Prior Familiarity with DSWD Intake Forms:** `[ ] None`  `[ ] Basic`  `[ ] Experienced CBSS Staff`  
- **Date:** ____________________  

### Scale Ratings (`1 = Strongly Disagree` to `5 = Strongly Agree`; leave unchecked before session)
1. **Navigation & Layout:** Moving between sidebar pages, filters, and step footers felt clear and predictable.  
   `[ ] 1   [ ] 2   [ ] 3   [ ] 4   [ ] 5`
2. **Terminology & Form Flow:** Field labels matched expected DSWD Information Sheet / General Intake Sheet terms without repetitive re-encoding.  
   `[ ] 1   [ ] 2   [ ] 3   [ ] 4   [ ] 5`
3. **Charts, Masking & Visibility:** Tables, privacy masking (Admin), charts, and buttons remained legible at the tested screen scaling.  
   `[ ] 1   [ ] 2   [ ] 3   [ ] 4   [ ] 5`
4. **Warnings & Decision Support Clarity:** Status notices, document readiness blockers, and `Demonstration Only` / advisory ML warnings were unmistakable.  
   `[ ] 1   [ ] 2   [ ] 3   [ ] 4   [ ] 5`
5. **Overall Task Confidence:** I could complete these tasks independently with minimal instruction.  
   `[ ] 1   [ ] 2   [ ] 3   [ ] 4   [ ] 5`

### Open-Ended Questions
- **Which step or screen caused the most hesitation or extra clicks?**  
  ____________________________________________________________________________________
- **Were any warnings, totals, or chart labels unclear or misleading?**  
  ____________________________________________________________________________________
- **Suggested wording, shortcut, or layout improvements before supervised CBSS testing:**  
  ____________________________________________________________________________________

**Participant Optional Signature / Initials:** ________________________  **Facilitator Initials:** ____________
