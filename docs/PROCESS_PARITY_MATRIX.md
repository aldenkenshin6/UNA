# UNA — Process-Parity Matrix (Specification to .NET MAUI Blazor Hybrid)

> **Source Note:** The React/Vite prototype directory was not present in the workspace (`c:\Users\alden\source\repos\UNAFinal\UNAFinal`). Accordingly, this matrix maps every functional, visual, workflow, privacy, calculation, validation, reporting, export, and testing requirement from the authoritative UNA system specification to its exact .NET MAUI Blazor Hybrid implementation. Any UI layout or reference-list details not pinned by the specification (such as exact visual card grid breakpoints, default required document titles, and standard dropdown items) are explicitly documented as **Specification-Derived Defaults**.

---

## 1. Architecture & Core Infrastructure

| Area | Authoritative Requirement | MAUI Blazor Implementation | Status |
|---|---|---|---|
| Runtime & UI | .NET MAUI Blazor Hybrid, C#, Razor components | `UNAFinal.csproj` (`net10.0-windows10.0.19041.0` + mobile targets), `Components/` | Implemented & Built (0 errors, 0 warnings) |
| Persistence | EF Core + SQLite persistent prototype data | `Core/Data/UnaDbContext.cs`, `FileSystem.AppDataDirectory/una_cbss.db` | Implemented & Verified in Tests |
| Seeding | Admin, Rosa Mae Santos (45+ clients), 4 other Focals, reports, audit | `Core/Data/DatabaseSeeder.cs` | Implemented & Verified in Tests |
| DI & Services | Dependency injection & scoped/singleton app services | `Core/ServiceCollectionExtensions.cs`, `MauiProgram.cs` | Implemented & Wired |
| Charts | Chart.js via dedicated JS interop service | `wwwroot/lib/chartjs/chart.umd.min.js`, `wwwroot/js/una-charts.js`, `Services/Charts/ChartService.cs`, `Components/Shared/ChartCanvas.razor` | Implemented (JS syntax checked; desktop WebView render requires manual launch) |
| Exports | Real Excel (`.xlsx`) and readable PDF | `Core/Services/ExportService.cs` (ClosedXML + QuestPDF) + `FileSaveService` | Implemented & Verified (ClosedXML + PdfPig) |

---

## 2. Authentication, Session & Navigation (§2, §4)

| Feature | Specification Requirement | MAUI Blazor Equivalent | Notes / Assumptions |
|---|---|---|---|
| Login Screen | Email & password required, clear generic error, PBKDF2 verification | `Components/Pages/Login.razor` + `AuthService.LoginAsync` | Constant-time PBKDF2 verification; timing-safe dummy hash check |
| Role Routing | Admin → `/admin`, Focal Person → `/focal` | `AuthService.HomeRoute`, `Home.razor`, `Login.razor` | Unauthenticated users redirected to `/login` |
| Route Guard | Prevent accessing pages outside role | `Components/Shared/AccessGuard.razor` + `Navigation.CanAccess` | Enforced in UI guard AND in every C# service |
| Logout | Clear session, selected client/report state, audit, go to `/login` | `MainLayout.razor` logout button → `AuthService.LogoutAsync` + `SessionContext.SignOut` | Clears `SelectedClientId`, `SelectedReportPeriod`, `SelectedReportId` |
| App Shell | UNA branding, user identity, role, sidebar, breadcrumbs, main area, logout | `Components/Layout/MainLayout.razor`, `NavMenu.razor`, `Services/BreadcrumbService.cs` | Navy (`#0B2A5B`) & Crimson (`#C8102E`) DSWD visual theme |
| Focal Sidebar | Dashboard, New Client, Case Monitoring, Accomplishment Report | `Navigation.Focal` in `Core/Services/Navigation.cs` | History keeps Accomplishment Report active (§4.3) |
| Admin Sidebar | Admin Dashboard, Assign Focal Person, All Clients, Consolidated Reports, Decision Support, Audit Trail | `Navigation.Admin` in `Core/Services/Navigation.cs` | — |
| Breadcrumbs | Role hierarchy, clickable parents, masked names for Admin, full for Focal | `MainLayout.razor` + `BreadcrumbService` | History: `Dashboard > Accomplishment Report > Accomplishment History` |

---

## 3. Authorization & Privacy (§3, §20, §25)

| Feature | Specification Requirement | MAUI Blazor Equivalent | Notes |
|---|---|---|---|
| Focal Caseload Scope | Access only clients directly assigned OR in current sector | `AccessService.Scope` in `Core/Services/Access.cs` | Applied in every DB query (`ClientService`, `DashboardService`, `ReportService`) |
| IDOR Prevention | Block manual ID entry, direct service calls, query params, exports | `ClientService.GetAsync`, `LoadForFocalAsync`, `ReportService.GetDetailAsync` | Returns `Forbidden` even if ID exists in DB |
| Admin Name Masking | `Soledad Martinez` → `S•••••• M•••••••` in all UI, breadcrumbs, modals, exports, aria-labels, titles, audit | `NameMasker.Mask` + `AccessService.DisplayName` | Applied at service boundary; Admin `ClientDetail` sets raw contact/address/rep to `null` |
| Admin Search Privacy | Search must not leak unmasked names | `ClientService.ListAsync` filters against `DisplayName` (already masked for Admin) | Prevents probing full names via search box |

---

## 4. Focal Person Lifecycle (§5 – §17)

| Feature | Specification Requirement | MAUI Blazor Equivalent | Notes / Assumptions |
|---|---|---|---|
| Focal Dashboard | KPIs (Total, Active, Confirmed, Closed, Hours), 5 descriptive Chart.js charts, indicators, table alt | `Components/Pages/Focal/FocalDashboard.razor` + `DashboardService.GetFocalAsync` | Descriptive only; no risk scoring or AI predictions |
| New Client | Identity, age, sex, civil status, address, contact, sector, concern, date, representative/beneficiary split, double-submit guard | `Components/Pages/Focal/NewClient.razor` + `ClientService.RegisterAsync` | **Default:** Philippine mobile regex `(09\|\+639)\d{9}`; routes to Document Checklist on save |
| Document Checklist | Toggle required docs, audit, Pending Documents → Ready for Intake when all complete | `Components/Pages/Focal/DocumentChecklist.razor` + `DocumentService.SetCompleteAsync` | **Default:** 5 standard DSWD AICS/CBSS documents (`Lists.RequiredDocuments`) |
| Intake Interview | All 14 sections (§8.2–§8.15), family rows, income sources, partial save + validated complete | `Components/Pages/Focal/IntakeInterview.razor` + `IntakeService` | Sectioned/tabbed form; validates required fields on completion |
| Referral | Receiving office, date, notes; requires Ready for Intake + completed intake; sets `Referred` | `Components/Pages/Focal/CreateReferral.razor` + `ReferralService.CreateAsync` | Returns to Case Details after saving |
| Case Monitoring | Authorized caseload table, search, status/sector filters, 10-row pagination, page reset/clamp, keyboard rows | `Components/Pages/Focal/CaseMonitoring.razor` + `ClientService.ListAsync` | Clicking/Enter/Space opens `/focal/cases/{id}` |
| Case Details & Work | Demographics, docs, intake, referral, append-only communications (Call/Viber/Telephone), notes, hours, transitions, close | `Components/Pages/Focal/CaseDetails.razor` + `CaseService` | Close Case opens `UnaModal` confirmation, routes to `/focal/report` without auto-submitting |
| Accomplishment Report | Monthly/Quarterly periods, summary totals, passive `Remarks Added`/`Missing Remarks`, filters not affecting totals/exports, client remarks modal, overall remarks, Cancel / Save as Draft / Submit Report | `Components/Pages/Focal/AccomplishmentReport.razor` + `ReportService` | Upsert by `(FocalPersonId, Period)`; submitted/approved reports are read-only snapshots |
| Focal Exports | Real `.xlsx` (Summary + Clients Served) & readable PDF with all report clients regardless of UI filters | `ExportService.ExportFocalReportExcelAsync`, `ExportFocalReportPdfAsync` + `FileSaveService` | Opens native Windows Save picker / platform share |
| Accomplishment History | `History` & `View History` links, 4 summary cards (unfiltered), filters, 10-row always-visible pagination (`0–0 of 0`), Enter/Space rows, read-only snapshot modal with 10-row client pagination | `Components/Pages/Focal/AccomplishmentHistory.razor` | Keeps `Accomplishment Report` sidebar item active |

---

## 5. Administrator Lifecycle (§18 – §25)

| Feature | Specification Requirement | MAUI Blazor Equivalent | Notes |
|---|---|---|---|
| Admin Dashboard | System KPIs, Chart.js charts (Sector, Status, Report Status), masked recent clients, indicators | `Components/Pages/Admin/AdminDashboard.razor` + `DashboardService.GetAdminAsync` | Reactive to client, assignment, and report changes |
| Assign Focal Person | Focal list, position, current sector, selector, `UnaModal` confirmation, immediate scope update, audit | `Components/Pages/Admin/AssignFocalPerson.razor` + `AssignmentService` | Updates `User.Sector` and `SectorAssignment` history |
| All Clients | Masked client list, search, sector/status/focal filters, 10-row pagination, masked detail & breadcrumb | `Components/Pages/Admin/AllClients.razor`, `AdminClientDetails.razor` | Page `<PageTitle>`, heading, breadcrumb, aria-labels all use masked name |
| Consolidated Reports | Draft/Submitted/Approved reports, filters affecting summary & exports, View Clients modal (masked snapshot, 10-row pagination), Approve confirmation modal | `Components/Pages/Admin/ConsolidatedReports.razor` + `ReportService` | Blocks Draft & repeat approval; reloads state on approve |
| Consolidated Exports | Real `.xlsx` (Summary, Reports, Masked Client Appendix) & PDF matching filtered report set | `ExportService.ExportConsolidatedExcelAsync`, `ExportConsolidatedPdfAsync` | Masked client names throughout |
| Decision Support | Descriptive Chart.js analytics, Focal Person workload table, masked recent completions; no predictive/prescriptive features | `Components/Pages/Admin/DecisionSupport.razor` + `DashboardService.GetDecisionSupportAsync` | Strictly descriptive totals & counts |
| Audit Trail | Search, action/role/date filters, 10-row pagination, masked client names, no secrets | `Components/Pages/Admin/AuditTrail.razor` + `AuditService.QueryAsync` | `{client}` token resolved & masked at read time |

---

## 6. Shared Components (§26 – §28)

| Component | Specification Requirement | MAUI Blazor Equivalent |
|---|---|---|
| Shared Modal | Single reusable modal: navy header, crimson accent, comfortable spacing, close btn, backdrop, Escape key, focus management, `role="dialog"`, scrollable body, body scroll lock, responsive width, reduced-motion | `Components/Shared/UnaModal.razor` + `wwwroot/js/una-ui.js` + `wwwroot/css/una-app.css` |
| Shared Pagination | 10-row default, page calc, clamping, range text, `10 rows per page`, numbered buttons, Prev/Next disabled states, keyboard accessible, `0–0 of 0` empty | `Components/Shared/PaginationBar.razor` + `Core/Common/Common.cs` (`PageInfo`, `Paging`) |
| Shared Filter Reset | Reset page to 1 on filter change, preserve unrelated filters, clear-all button | Enforced in every list page |
