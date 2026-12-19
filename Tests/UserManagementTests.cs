using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UNAFinal.Core;
using UNAFinal.Core.Common;
using UNAFinal.Core.Data;
using UNAFinal.Core.Domain;
using UNAFinal.Core.Services;

namespace UNAFinal.Tests;

/// <summary>
/// End-to-end tests for Focal Person User Management: creation, duplicate username/email validation,
/// cryptographic temporary password issuance, first-login mandatory change, password reset &amp; session
/// invalidation, single-sector DSWD assignments (FHONA..PLHIV including SC &amp; YNSP), deactivation with
/// controlled reassignment, historical staff attribution preservation, reactivation, role restrictions,
/// and non-sensitive Audit Trail logging.
/// </summary>
public class UserManagementTests
{
    private static ServiceProvider BuildIndependentHost(string dbPath, FakeClock clock)
    {
        var services = new ServiceCollection();
        services.AddUnaCore(dbPath);
        services.AddSingleton<IClock>(clock);
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task Create_DuplicateChecks_FirstLoginPasswordChange_And_FullTargetSectorPropagation()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginAdminAsync();

        // 1. Create a Focal Person assigned to Senior Citizens (SC)
        var createRes = await host.UserManagement.CreateAsync(new CreateFocalPersonRequest
        {
            FirstName = "Elena",
            MiddleName = "Dizon",
            LastName = "Corpuz",
            Suffix = "III",
            Username = "e.corpuz",
            Email = "e.corpuz@una.dswd.gov.ph",
            ContactNumber = "+639171234567",
            Position = "Social Welfare Officer II",
            Sector = "SC",
            IsActive = true
        });
        Assert.True(createRes.Success, createRes.Message);

        var created = createRes.Value!;
        Assert.StartsWith("STF-", created.Account.StaffId);
        Assert.Equal("Elena Dizon Corpuz III", created.Account.FullName);
        Assert.Equal("e.corpuz", created.Account.Username);
        Assert.Equal("e.corpuz@una.dswd.gov.ph", created.Account.Email);
        Assert.Equal("09171234567".Length + 2, created.Account.ContactNumber.Length); // normalized +639171234567
        Assert.Equal("Senior Citizens", created.Account.Sector);
        Assert.True(created.Account.IsActive);
        Assert.True(created.Account.RequiresPasswordChange);
        Assert.True(created.TemporaryPassword.Length >= 12);

        // 2. Duplicate username and duplicate email rejected (case-insensitive)
        var dupUsername = await host.UserManagement.CreateAsync(new CreateFocalPersonRequest
        {
            FirstName = "Other",
            LastName = "User",
            Username = "E.CORPUZ",
            Email = "unique@una.dswd.gov.ph",
            ContactNumber = "09171119999",
            Sector = "FHONA"
        });
        Assert.False(dupUsername.Success);
        Assert.Equal(ErrorCode.Conflict, dupUsername.Code);

        var dupEmail = await host.UserManagement.CreateAsync(new CreateFocalPersonRequest
        {
            FirstName = "Other",
            LastName = "User",
            Username = "other.user",
            Email = "E.CORPUZ@UNA.DSWD.GOV.PH",
            ContactNumber = "09171119999",
            Sector = "FHONA"
        });
        Assert.False(dupEmail.Success);
        Assert.Equal(ErrorCode.Conflict, dupEmail.Code);

        // 3. Stored password hash is never plaintext, and temp password does not appear in audit logs
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            var entity = await db.Users.SingleAsync(u => u.Id == created.Account.Id);
            Assert.NotEqual(created.TemporaryPassword, entity.PasswordHash);
            Assert.True(PasswordHasher.Verify(created.TemporaryPassword, entity.PasswordHash));

            var audits = await db.AuditEntries.AsNoTracking().ToListAsync();
            Assert.All(audits, a => Assert.DoesNotContain(created.TemporaryPassword, a.Description ?? ""));
        }

        // 4. First login via Username routes to mandatory password change and blocks operational modules until changed
        await host.Auth.LogoutAsync();
        var loginRes = await host.Auth.LoginAsync("e.corpuz", created.TemporaryPassword);
        Assert.True(loginRes.Success, loginRes.Message);
        Assert.True(loginRes.Value!.RequiresPasswordChange);
        Assert.Equal("/focal/change-password", AuthService.HomeRoute(loginRes.Value));

        var blockedList = await host.Clients.ListAsync(new ClientQuery());
        Assert.False(blockedList.Success);
        Assert.Equal(ErrorCode.Forbidden, blockedList.Code);

        var blockedDash = await host.Dashboards.GetFocalAsync();
        Assert.False(blockedDash.Success);
        Assert.Equal(ErrorCode.Forbidden, blockedDash.Code);

        // Reject reusing the temporary password or weak passwords
        var reuseRes = await host.Auth.ChangePasswordAsync(created.TemporaryPassword, created.TemporaryPassword, created.TemporaryPassword);
        Assert.False(reuseRes.Success);
        var weakRes = await host.Auth.ChangePasswordAsync(created.TemporaryPassword, "weak", "weak");
        Assert.False(weakRes.Success);

        // 5. Valid password change unlocks operational access and updates LastLogin + PasswordChanged
        const string permanentPw = "Elena@2026!Strong";
        var cpRes = await host.Auth.ChangePasswordAsync(created.TemporaryPassword, permanentPw, permanentPw);
        Assert.True(cpRes.Success, cpRes.Message);
        Assert.False(cpRes.Value!.RequiresPasswordChange);
        Assert.Equal("/focal", AuthService.HomeRoute(cpRes.Value));

        // 6. SC sector assignment propagates to Registration, Intake (auto TargetSector "SC"), Case Monitoring, Referrals, Reports & Dashboards
        var regSc = await host.Clients.RegisterAsync(new RegisterClientRequest
        {
            FirstName = "Teodoro",
            LastName = "SeniorTest",
            DateOfBirth = new DateTime(1955, 4, 10),
            Sex = "Male",
            CivilStatus = "Widowed",
            Address = "Matina, Davao City, Davao del Sur, Region XI",
            ContactNumber = "09172223344",
            Sector = "SC",
            Concern = "Medical assistance",
            RegisteredDate = host.Clock.Today
        });
        Assert.True(regSc.Success, regSc.Message);

        var docs = (await host.Documents.GetChecklistAsync(regSc.Value!)).Value!;
        foreach (var d in docs)
            Assert.True((await host.Documents.SetCompleteAsync(regSc.Value!, d.Id, true)).Success);

        var scIntake = (await host.Intakes.GetAsync(regSc.Value!)).Value!;
        Assert.Contains("SC", scIntake.SectorClass.TargetSectors);
        scIntake.Information.HasPreviousDswdAssistance = false;
        scIntake.Purpose.Diagnosis = "Senior health checkup";
        scIntake.Assessment.ProblemPresented = "Senior medical aid.";
        scIntake.Assessment.SocialWorkerAssessment = "Verified senior citizen aid need.";
        scIntake.AssistanceEntries.Add(new AssistanceEntry { SortOrder = 0, Purpose = "Medical", Amount = 2500m, FundSource = "CBSS GRANTS" });
        scIntake.Consent.PrintedName = "Teodoro SeniorTest";
        scIntake.Consent.ConsentAcknowledged = true;
        scIntake.Consent.VerificationMethod = "Signature";
        scIntake.Consent.InterviewerName = "Elena Dizon Corpuz III";
        var savedSc = await host.Intakes.SaveVisitAsync(scIntake, submitForReview: true);
        Assert.True(savedSc.Success, savedSc.Message);

        Assert.True((await host.Referrals.CreateForVisitAsync(regSc.Value!, "OSCA Davao", host.Clock.Today, "Senior referral", savedSc.Value!.Id)).Success);
        Assert.True((await host.Cases.AdvanceAsync(regSc.Value!, CaseStatus.InProgress)).Success);
        Assert.True((await host.Clients.UpdateServiceHoursAsync(regSc.Value!, 3.0)).Success);
        Assert.True((await host.Cases.AdvanceAsync(regSc.Value!, CaseStatus.Confirmed)).Success);

        var period = host.Clock.Today.ToString("MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture);
        var focalRep = (await host.Reports.GetReportAsync(period)).Value!;
        Assert.Single(focalRep.Entries, e => e.ClientId == regSc.Value! && e.Sector == "Senior Citizens");
        var focalDash = (await host.Dashboards.GetFocalAsync()).Value!;
        Assert.Equal(1, focalDash.TotalClients);

        // Unauthorized access check: Elena (SC) cannot view Rosa's FHONA client
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            var fhonaClient = await db.Clients.FirstAsync(c => c.Sector == Lists.Sectors[0]);
            var forbidden = await host.Clients.GetAsync(fhonaClient.Id);
            Assert.False(forbidden.Success);
            Assert.Equal(ErrorCode.Forbidden, forbidden.Code);
        }

        // Switch to Admin -> verify Admin Dashboard descriptive analytics shows Senior Citizens & Elena workload
        await host.Auth.LogoutAsync();
        await host.LoginAdminAsync();
        var admDash = (await host.Dashboards.GetAdminAsync()).Value!;
        Assert.Contains("Senior Citizens", admDash.SectorDistribution.Labels);
        Assert.Contains(admDash.Workload, w => w.FocalPersonId == created.Account.Id && w.Sector == "Senior Citizens");
    }

    [Fact]
    public async Task PasswordReset_And_AccountDeactivation_InvalidateActiveSessions_And_PreventLogin()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"una-um-sess-{Guid.NewGuid():N}.db");
        var clock = new FakeClock();
        try
        {
            await using (var initHost = BuildIndependentHost(dbPath, clock))
            {
                await DatabaseSeeder.InitializeAsync(initHost.GetRequiredService<IDbContextFactory<UnaDbContext>>());
            }

            await using var adminHost = BuildIndependentHost(dbPath, clock);
            await using var focalHost = BuildIndependentHost(dbPath, clock);

            // Admin creates a Focal Person under YNSP
            Assert.True((await adminHost.GetRequiredService<AuthService>().LoginAsync(DatabaseSeeder.AdminEmail, DatabaseSeeder.AdminPassword)).Success);
            var um = adminHost.GetRequiredService<UserManagementService>();
            var created = (await um.CreateAsync(new CreateFocalPersonRequest
            {
                FirstName = "Rafael",
                LastName = "Pineda",
                Username = "r.pineda",
                Email = "r.pineda@una.dswd.gov.ph",
                ContactNumber = "09173334455",
                Sector = "YNSP",
                IsActive = true
            })).Value!;

            // Focal completes initial password change in focalHost
            var focalAuth = focalHost.GetRequiredService<AuthService>();
            Assert.True((await focalAuth.LoginAsync("r.pineda@una.dswd.gov.ph", created.TemporaryPassword)).Success);
            const string pw1 = "Rafael@2026!One";
            Assert.True((await focalAuth.ChangePasswordAsync(created.TemporaryPassword, pw1, pw1)).Success);
            Assert.True((await focalHost.GetRequiredService<ClientService>().ListAsync(new ClientQuery())).Success);

            // Admin resets password -> invalidates focalHost active session AND old password pw1 immediately
            var resetRes = await um.ResetPasswordAsync(created.Account.Id);
            Assert.True(resetRes.Success, resetRes.Message);
            var resetTemp = resetRes.Value!.TemporaryPassword;

            var staleSessionCall = await focalHost.GetRequiredService<ClientService>().ListAsync(new ClientQuery());
            Assert.False(staleSessionCall.Success);
            Assert.Equal(ErrorCode.Forbidden, staleSessionCall.Code);
            Assert.False(focalHost.GetRequiredService<ISessionContext>().IsAuthenticated);

            var oldPwLogin = await focalAuth.LoginAsync("r.pineda", pw1);
            Assert.False(oldPwLogin.Success);

            // Focal signs in with resetTemp, changes to pw2 -> verifies active session again
            var resetLogin = await focalAuth.LoginAsync("r.pineda", resetTemp);
            Assert.True(resetLogin.Success, resetLogin.Message);
            Assert.True(resetLogin.Value!.RequiresPasswordChange);
            const string pw2 = "Rafael@2026!Two";
            Assert.True((await focalAuth.ChangePasswordAsync(resetTemp, pw2, pw2)).Success);
            Assert.True((await focalHost.GetRequiredService<ClientService>().ListAsync(new ClientQuery())).Success);

            // Admin deactivates account -> invalidates focalHost session AND blocks future logins
            var deactRes = await um.DeactivateAsync(created.Account.Id);
            Assert.True(deactRes.Success, deactRes.Message);

            var postDeactCall = await focalHost.GetRequiredService<ClientService>().ListAsync(new ClientQuery());
            Assert.False(postDeactCall.Success);
            Assert.Equal(ErrorCode.Forbidden, postDeactCall.Code);

            var deactivatedLogin = await focalAuth.LoginAsync("r.pineda", pw2);
            Assert.False(deactivatedLogin.Success);
            Assert.Equal(ErrorCode.Forbidden, deactivatedLogin.Code);

            // Reactivate -> login resumes seamlessly
            var reactRes = await um.ReactivateAsync(created.Account.Id, "YNSP");
            Assert.True(reactRes.Success, reactRes.Message);
            var reactLogin = await focalAuth.LoginAsync("r.pineda", pw2);
            Assert.True(reactLogin.Success, reactLogin.Message);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (File.Exists(dbPath)) File.Delete(dbPath); } catch { }
        }
    }

    [Fact]
    public async Task Deactivation_RequiresControlledReassignment_ForActiveCasesAndDrafts_AndPreservesHistoricalAttribution()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginAdminAsync();

        var departing = (await host.UserManagement.CreateAsync(new CreateFocalPersonRequest
        {
            FirstName = "Clarissa",
            LastName = "Nolan",
            Username = "c.nolan",
            Email = "c.nolan@una.dswd.gov.ph",
            ContactNumber = "09174445566",
            Sector = "PLHIV",
            IsActive = true
        })).Value!;

        var replacement = (await host.UserManagement.CreateAsync(new CreateFocalPersonRequest
        {
            FirstName = "Danilo",
            LastName = "Ramos",
            Username = "d.ramos",
            Email = "d.ramos@una.dswd.gov.ph",
            ContactNumber = "09174445577",
            Sector = "PWD",
            IsActive = true
        })).Value!;

        // Sign in as departing Focal Person, change temporary pw, and create:
        // (1) Closed client, (2) Active case with submitted intake + referral, (3) Active case with unfinished Draft intake
        await host.Auth.LogoutAsync();
        await host.Auth.LoginAsync("c.nolan", departing.TemporaryPassword);
        const string depPw = "Clarissa@2026!";
        Assert.True((await host.Auth.ChangePasswordAsync(departing.TemporaryPassword, depPw, depPw)).Success);

        async Task CompleteDocs(string cid)
        {
            foreach (var d in (await host.Documents.GetChecklistAsync(cid)).Value!)
                Assert.True((await host.Documents.SetCompleteAsync(cid, d.Id, true)).Success);
        }

        // Case 1: Completed/Closed client
        var closedId = (await host.Clients.RegisterAsync(new RegisterClientRequest
        {
            FirstName = "Closed",
            LastName = "History",
            DateOfBirth = new DateTime(1990, 1, 5),
            Sex = "Female",
            CivilStatus = "Single",
            Address = "Davao City",
            ContactNumber = "09170001111",
            Sector = "PLHIV",
            Concern = "Medical assistance",
            RegisteredDate = host.Clock.Today
        })).Value!;
        await CompleteDocs(closedId);
        var closedIntake = (await host.Intakes.GetAsync(closedId)).Value!;
        closedIntake.Information.HasPreviousDswdAssistance = false;
        closedIntake.Purpose.Diagnosis = "Baseline care";
        closedIntake.Assessment.ProblemPresented = "Closed test";
        closedIntake.Assessment.SocialWorkerAssessment = "Eligible";
        closedIntake.AssistanceEntries.Add(new AssistanceEntry { SortOrder = 0, Purpose = "Support", Amount = 2000m, FundSource = "CBSS GRANTS" });
        closedIntake.Consent.PrintedName = "Closed History";
        closedIntake.Consent.ConsentAcknowledged = true;
        closedIntake.Consent.VerificationMethod = "Signature";
        closedIntake.Consent.InterviewerName = departing.Account.FullName;
        var savedClosedIntake = (await host.Intakes.SaveVisitAsync(closedIntake, submitForReview: true)).Value!;
        await host.Referrals.CreateForVisitAsync(closedId, "SPMC HACT", host.Clock.Today, "Done", savedClosedIntake.Id);
        await host.Cases.AdvanceAsync(closedId, CaseStatus.InProgress);
        await host.Cases.AdvanceAsync(closedId, CaseStatus.Confirmed);
        await host.Cases.CloseAsync(closedId);

        // Case 2: Open Draft intake
        var draftId = (await host.Clients.RegisterAsync(new RegisterClientRequest
        {
            FirstName = "Open",
            LastName = "DraftCase",
            DateOfBirth = new DateTime(1992, 6, 12),
            Sex = "Male",
            CivilStatus = "Single",
            Address = "Davao City",
            ContactNumber = "09170002222",
            Sector = "PLHIV",
            Concern = "Food assistance",
            RegisteredDate = host.Clock.Today
        })).Value!;
        var draftIntake = (await host.Intakes.GetAsync(draftId)).Value!;
        draftIntake.Information.Occupation = "Helper";
        var savedDraft = (await host.Intakes.SaveVisitAsync(draftIntake, submitForReview: false)).Value!;

        // Admin inspects impact -> attempting deactivation WITHOUT replacement fails
        await host.Auth.LogoutAsync();
        await host.LoginAdminAsync();

        var impact = (await host.UserManagement.GetDeactivationImpactAsync(departing.Account.Id)).Value!;
        Assert.Equal(1, impact.ActiveCasesCount);
        Assert.Equal(1, impact.ClosedCasesCount);
        Assert.Equal(1, impact.UnfinishedDraftIntakesCount);
        Assert.True(impact.IsOnlyActiveFocalInSector);
        Assert.True(impact.RequiresReassignment);

        var blockedDeact = await host.UserManagement.DeactivateAsync(departing.Account.Id);
        Assert.False(blockedDeact.Success);
        Assert.Equal(ErrorCode.InvalidState, blockedDeact.Code);

        // Controlled deactivation transferring open work to Danilo (PWD sector)
        var controlledDeact = await host.UserManagement.DeactivateAsync(departing.Account.Id, replacement.Account.Id);
        Assert.True(controlledDeact.Success, controlledDeact.Message);
        Assert.Equal(1, controlledDeact.Value!.ClientsTransferredCount);
        Assert.Equal(1, controlledDeact.Value.DraftClientsTransferredCount);

        // Verify historical attribution stays Clarissa Nolan while Danilo gains full access to the transferred draft case
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            var closedClient = await db.Clients.AsNoTracking().SingleAsync(c => c.Id == closedId);
            Assert.Equal(departing.Account.Id, closedClient.AssignedFocalPersonId);

            var transferredClient = await db.Clients.AsNoTracking().SingleAsync(c => c.Id == draftId);
            Assert.Equal(replacement.Account.Id, transferredClient.AssignedFocalPersonId);

            var closedIntakeRow = await db.IntakeForms.AsNoTracking().SingleAsync(i => i.Id == savedClosedIntake.Id);
            Assert.Equal(departing.Account.Id, closedIntakeRow.EncodedByUserId);
            Assert.Equal(departing.Account.FullName, closedIntakeRow.EncodedByName);

            var draftIntakeRow = await db.IntakeForms.AsNoTracking().SingleAsync(i => i.Id == savedDraft.Id);
            Assert.Equal(departing.Account.Id, draftIntakeRow.EncodedByUserId);
            Assert.Equal(departing.Account.FullName, draftIntakeRow.EncodedByName);

            var referralRow = await db.Referrals.AsNoTracking().FirstAsync(r => r.ClientId == closedId);
            Assert.Equal(departing.Account.Id, referralRow.CreatedById);
            Assert.Equal(departing.Account.FullName, referralRow.CreatedByName);
        }

        // Log in as Danilo (different sector) -> verify he can immediately access & resume Clarissa's transferred PLHIV draft while Clarissa remains the recorded original encoder!
        await host.Auth.LogoutAsync();
        await host.Auth.LoginAsync("d.ramos", replacement.TemporaryPassword);
        const string repPw = "Danilo@2026!Pass";
        Assert.True((await host.Auth.ChangePasswordAsync(replacement.TemporaryPassword, repPw, repPw)).Success);

        var resumed = await host.Intakes.GetVisitAsync(savedDraft.Id);
        Assert.True(resumed.Success, resumed.Message);
        Assert.Equal("Helper", resumed.Value!.Information.Occupation);
        Assert.Equal(departing.Account.FullName, resumed.Value.EncodedByName);
    }

    [Fact]
    public async Task RoleRestrictions_EditSectorReassignAuditTrail_PaginationBy12_And_NoAdminEscalation()
    {
        await using var host = await TestHost.CreateAsync();

        // 1. Focal Person cannot access ANY User Management endpoint
        await host.LoginRosaAsync();
        Assert.Equal(ErrorCode.Forbidden, (await host.UserManagement.ListAsync(new FocalUserQuery())).Code);
        Assert.Equal(ErrorCode.Forbidden, (await host.UserManagement.CreateAsync(new CreateFocalPersonRequest
        {
            FirstName = "Bad",
            LastName = "Actor",
            Username = "bad.actor",
            Email = "bad@una.dswd.gov.ph",
            ContactNumber = "09171234567",
            Sector = "FHONA"
        })).Code);
        Assert.Equal(ErrorCode.Forbidden, (await host.UserManagement.ResetPasswordAsync("U00001")).Code);
        Assert.Equal(ErrorCode.Forbidden, (await host.UserManagement.DeactivateAsync("U00002")).Code);

        // 2. Admin can create, filter, paginate by 12, edit, reassign sector, and audit without exposing passwords
        await host.Auth.LogoutAsync();
        await host.LoginAdminAsync();

        // Create 9 more Focal Persons (+5 seeded = 14 -> tests 12-per-page pagination)
        string createdTargetId = "";
        string createdTargetStaffId = "";
        for (var i = 1; i <= 9; i++)
        {
            var r = await host.UserManagement.CreateAsync(new CreateFocalPersonRequest
            {
                FirstName = $"Staff{i:00}",
                LastName = "Test",
                Username = $"staff.{i:00}",
                Email = $"staff.{i:00}@una.dswd.gov.ph",
                ContactNumber = $"091755500{i:00}",
                Sector = i % 2 == 0 ? "FHONA" : "WEDC",
                IsActive = i != 9
            });
            Assert.True(r.Success, r.Message);
            if (i == 1)
            {
                createdTargetId = r.Value!.Account.Id;
                createdTargetStaffId = r.Value.Account.StaffId;
            }
        }

        // Cannot edit/reset/deactivate Admin account (Id = 1)
        var adminUserId = (await host.DbFactory.CreateDbContextAsync()).Users.First(u => u.RoleId == RoleIds.Administrator).Id;
        Assert.Equal(ErrorCode.Forbidden, (await host.UserManagement.ResetPasswordAsync(adminUserId)).Code);
        Assert.Equal(ErrorCode.Forbidden, (await host.UserManagement.DeactivateAsync(adminUserId)).Code);

        // Pagination by 12
        var page1 = (await host.UserManagement.ListAsync(new FocalUserQuery { Page = 1 })).Value!;
        Assert.Equal(12, page1.Rows.Info.PageSize);
        Assert.Equal(12, page1.Rows.Items.Count);
        Assert.Equal(14, page1.Rows.Info.TotalRecords);
        Assert.Equal(2, page1.Rows.Info.TotalPages);

        var page2 = (await host.UserManagement.ListAsync(new FocalUserQuery { Page = 2 })).Value!;
        Assert.Equal(2, page2.Rows.Items.Count);

        // Filter by Inactive status and Search by Username
        var inactiveFiltered = (await host.UserManagement.ListAsync(new FocalUserQuery { IsActive = false })).Value!;
        Assert.Single(inactiveFiltered.Rows.Items, r => r.Username == "staff.09");

        var searchUsername = (await host.UserManagement.ListAsync(new FocalUserQuery { Search = "staff.05" })).Value!;
        Assert.Single(searchUsername.Rows.Items);

        // Edit & Reassign Sector & verify Account Activity + System Audit Trail
        var upd = await host.UserManagement.UpdateAsync(createdTargetId, new UpdateFocalPersonRequest
        {
            FirstName = "StaffOne",
            MiddleName = "Updated",
            LastName = "Test",
            Suffix = "Jr.",
            Username = "staff.01.upd",
            Email = "staff.01.upd@una.dswd.gov.ph",
            ContactNumber = "09176667788",
            Position = "Social Welfare Officer III"
        });
        Assert.True(upd.Success, upd.Message);
        Assert.Equal("StaffOne Updated Test Jr.", upd.Value!.FullName);

        var reSec = await host.UserManagement.AssignSectorAsync(createdTargetId, "PWD");
        Assert.True(reSec.Success, reSec.Message);

        var activity = (await host.UserManagement.GetAccountActivityAsync(createdTargetId)).Value!;
        Assert.Contains(activity.Items, a => a.Action == AuditActions.FocalAccountCreated && a.Description.Contains(createdTargetStaffId));
        Assert.Contains(activity.Items, a => a.Action == AuditActions.FocalAccountUpdated && a.Description.Contains(createdTargetStaffId));
        Assert.Contains(activity.Items, a => a.Action == AuditActions.FocalSectorReassigned && a.NewState == "Persons with Disabilities");

        // Ensure searchable by Staff ID in main Audit Trail too
        var auditSearch = (await host.Audit.QueryAsync(new AuditQuery { Search = createdTargetStaffId, PageSize = 50 })).Value!;
        Assert.True(auditSearch.Items.Count >= 3);
    }

    [Fact]
    public async Task BackwardCompatibleMigration_BackfillsUserIdentities_PreservesExistingCredentials_AndEnforcesUniqueIndexes()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"una-um-mig-{Guid.NewGuid():N}.db");
        var clock = new FakeClock();
        try
        {
            var pwHash = PasswordHasher.Hash("Focal@2025");
            await using (var conn = new SqliteConnection($"Data Source={dbPath}"))
            {
                await conn.OpenAsync();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE "Users" (
                        "Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "Name" TEXT NOT NULL,
                        "Email" TEXT NOT NULL,
                        "PasswordHash" TEXT NOT NULL,
                        "Role" TEXT NOT NULL,
                        "Position" TEXT NOT NULL,
                        "Sector" TEXT NULL,
                        "IsActive" INTEGER NOT NULL,
                        "CreatedAt" TEXT NOT NULL
                    );
                    CREATE TABLE "SectorAssignments" (
                        "Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "UserId" INTEGER NOT NULL,
                        "Sector" TEXT NOT NULL,
                        "AssignedById" INTEGER NOT NULL,
                        "AssignedByName" TEXT NOT NULL,
                        "AssignedAt" TEXT NOT NULL,
                        "IsCurrent" INTEGER NOT NULL
                    );
                    CREATE TABLE "Clients" ("Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, "FirstName" TEXT NOT NULL, "MiddleName" TEXT NOT NULL DEFAULT '', "LastName" TEXT NOT NULL, "FullName" TEXT NOT NULL, "Age" INTEGER NOT NULL, "Sex" TEXT NOT NULL, "CivilStatus" TEXT NOT NULL, "Address" TEXT NOT NULL, "ContactNumber" TEXT NOT NULL, "Sector" TEXT NOT NULL, "Concern" TEXT NOT NULL, "RegisteredDate" TEXT NOT NULL, "AssignedFocalPersonId" INTEGER NOT NULL, "Status" TEXT NOT NULL, "CaseNotes" TEXT NOT NULL DEFAULT '', "ServiceHours" REAL NOT NULL DEFAULT 0.0, "AccomplishmentRemarks" TEXT NOT NULL DEFAULT '', "CreatedAt" TEXT NOT NULL);
                    CREATE TABLE "Documents" ("Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, "ClientId" INTEGER NOT NULL, "Name" TEXT NOT NULL, "IsComplete" INTEGER NOT NULL, "UpdatedAt" TEXT NULL, "UpdatedByName" TEXT NULL);
                    CREATE TABLE "IntakeForms" ("Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, "ClientId" INTEGER NOT NULL, "IsCompleted" INTEGER NOT NULL, "CompletedAt" TEXT NULL, "UpdatedAt" TEXT NOT NULL);
                    CREATE TABLE "FamilyMembers" ("Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, "IntakeFormId" INTEGER NOT NULL, "SortOrder" INTEGER NOT NULL, "Name" TEXT NOT NULL, "Relationship" TEXT NOT NULL, "Age" INTEGER NULL, "Occupation" TEXT NOT NULL, "Income" REAL NULL);
                    CREATE TABLE "IncomeSources" ("Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, "IntakeFormId" INTEGER NOT NULL, "SortOrder" INTEGER NOT NULL, "Source" TEXT NOT NULL, "Amount" REAL NULL);
                    CREATE TABLE "Referrals" ("Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, "ClientId" INTEGER NOT NULL, "ReceivingOffice" TEXT NOT NULL, "ReferralDate" TEXT NOT NULL, "Notes" TEXT NOT NULL, "CreatedById" INTEGER NOT NULL, "CreatedByName" TEXT NOT NULL, "CreatedAt" TEXT NOT NULL);
                    CREATE TABLE "Communications" ("Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, "ClientId" INTEGER NOT NULL, "Date" TEXT NOT NULL, "Type" TEXT NOT NULL, "Notes" TEXT NOT NULL, "RecordedById" INTEGER NOT NULL, "RecordedByName" TEXT NOT NULL, "CreatedAt" TEXT NOT NULL);
                    CREATE TABLE "CaseStatusHistory" ("Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, "ClientId" INTEGER NOT NULL, "FromStatus" TEXT NULL, "ToStatus" TEXT NOT NULL, "ChangedById" INTEGER NOT NULL, "ChangedByName" TEXT NOT NULL, "ChangedAt" TEXT NOT NULL, "Note" TEXT NOT NULL);
                    CREATE TABLE "Reports" ("Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, "FocalPersonId" INTEGER NOT NULL, "FocalPersonName" TEXT NOT NULL, "Sector" TEXT NOT NULL, "Period" TEXT NOT NULL, "Type" TEXT NOT NULL, "TotalClients" INTEGER NOT NULL, "TotalServiceHours" REAL NOT NULL, "ClosedCases" INTEGER NOT NULL, "OverallRemarks" TEXT NOT NULL, "Status" TEXT NOT NULL, "CreatedAt" TEXT NOT NULL, "UpdatedAt" TEXT NOT NULL, "SubmittedAt" TEXT NULL, "ApprovedAt" TEXT NULL, "ApprovedById" INTEGER NULL, "ApprovedByName" TEXT NULL);
                    CREATE TABLE "ReportClients" ("Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, "ReportId" INTEGER NOT NULL, "SourceClientId" INTEGER NOT NULL, "ClientName" TEXT NOT NULL, "Sector" TEXT NOT NULL, "Concern" TEXT NOT NULL, "StatusAtSubmission" TEXT NOT NULL, "RegisteredDate" TEXT NOT NULL, "ServiceHours" REAL NOT NULL, "Remarks" TEXT NOT NULL);
                    CREATE TABLE "AuditEntries" ("Id" TEXT NOT NULL PRIMARY KEY, "Timestamp" TEXT NOT NULL, "UserId" INTEGER NULL, "UserName" TEXT NOT NULL, "Role" TEXT NOT NULL, "Action" TEXT NOT NULL, "EntityType" TEXT NOT NULL, "EntityId" TEXT NOT NULL, "Description" TEXT NOT NULL, "ClientId" INTEGER NULL, "PreviousState" TEXT NULL, "NewState" TEXT NULL);
                    INSERT INTO "Users" ("Id","Name","Email","PasswordHash","Role","Position","Sector","IsActive","CreatedAt")
                    VALUES (1,'Rosa Mae Santos','r.santos@una.dswd.gov.ph',$p,'FocalPerson','SWO II','Families in Need or at Risk',1,'2025-01-01');
                    """;
                cmd.Parameters.AddWithValue("$p", pwHash);
                await cmd.ExecuteNonQueryAsync();
            }

            await using var host = BuildIndependentHost(dbPath, clock);
            var factory = host.GetRequiredService<IDbContextFactory<UnaDbContext>>();
            var report = await DatabaseSeeder.InitializeWithReportAsync(factory);
            Assert.True(report.IntegrityCheckPassed, report.IntegrityMessage);

            await using (var db = await factory.CreateDbContextAsync())
            {
                var rosa = await db.Users.SingleAsync(u => u.Id == "U00001");
                Assert.Equal("STF-0001", rosa.StaffId);
                Assert.Equal("r.santos", rosa.Username);
                Assert.False(rosa.RequiresPasswordChange);

                // Unique username index blocks raw duplicate insert at SQLite level
                db.Users.Add(new User
                {
                    StaffId = "STF-0099",
                    Username = "r.santos",
                    FirstName = "Dup",
                    LastName = "User",
                    Name = "Dup User",
                    Email = "dup@una.dswd.gov.ph",
                    PasswordHash = pwHash,
                    Role = UserRole.FocalPerson,
                    CreatedAt = clock.UtcNow
                });
                await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
                db.ChangeTracker.Clear();
            }

            // Legacy user signs in smoothly with either derived username or email without forced reset
            var login = await host.GetRequiredService<AuthService>().LoginAsync("r.santos", "Focal@2025");
            Assert.True(login.Success, login.Message);
            Assert.False(login.Value!.RequiresPasswordChange);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (File.Exists(dbPath)) File.Delete(dbPath); } catch { }
        }
    }
}
