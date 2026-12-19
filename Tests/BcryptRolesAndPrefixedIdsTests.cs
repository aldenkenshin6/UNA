using System.Diagnostics;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UNAFinal.Core.Common;
using UNAFinal.Core.Data;
using UNAFinal.Core.Domain;
using UNAFinal.Core.Services;

namespace UNAFinal.Tests;

public class BcryptRolesAndPrefixedIdsTests
{
    [Fact]
    public void BcryptHasher_UsesWorkFactor12_UniqueSalts_Enforces72Utf8Bytes_AndPreventsDoubleHashing()
    {
        var hasher = new BcryptPasswordHasher();
        Assert.Equal(12, hasher.WorkFactor);

        var h1 = hasher.Hash("Focal@2025!");
        var h2 = hasher.Hash("Focal@2025!");
        Assert.StartsWith("$2", h1, StringComparison.Ordinal);
        Assert.Contains("$12$", h1, StringComparison.Ordinal);
        Assert.NotEqual(h1, h2);
        Assert.True(hasher.Verify("Focal@2025!", h1));
        Assert.True(hasher.Verify("Focal@2025!", h2));
        Assert.False(hasher.Verify("Wrong@2025!", h1));
        Assert.Equal(PasswordVerifyResult.Verified, hasher.VerifyDetailed("Focal@2025!", h1));

        // 72 UTF-8 bytes allowed; 73 bytes (including multi-byte UTF-8 under 72 chars) rejected without silent truncation
        var exact72 = new string('A', 70) + "a1!";
        Assert.True(Encoding.UTF8.GetByteCount(exact72) > 72);
        Assert.Throws<ArgumentException>(() => hasher.Hash(exact72));

        var ok72 = new string('A', 69) + "a1!";
        Assert.Equal(72, Encoding.UTF8.GetByteCount(ok72));
        var h72 = hasher.Hash(ok72);
        Assert.True(hasher.Verify(ok72, h72));
        Assert.Equal(PasswordVerifyResult.Failed, hasher.VerifyDetailed(ok72 + "Z", h72));

        var multiByte75 = new string('é', 36) + "Aa1!"; // 36*2 + 4 = 76 bytes, only 40 chars!
        Assert.True(multiByte75.Length < 72 && Encoding.UTF8.GetByteCount(multiByte75) > 72);
        Assert.Contains(AccountCredentialRules.ValidateNewPassword(multiByte75),
            e => e.Contains("72 UTF-8 bytes", StringComparison.OrdinalIgnoreCase));
        Assert.Throws<ArgumentException>(() => hasher.Hash(multiByte75));

        // Double-hashing of BCrypt or legacy PBKDF2 hashes is explicitly blocked
        Assert.Throws<InvalidOperationException>(() => hasher.Hash(h1));
        var legacyPbkdf2 = PasswordHasher.CreateLegacyPbkdf2HashForUpgradeTesting("Admin@2025");
        Assert.Throws<InvalidOperationException>(() => hasher.Hash(legacyPbkdf2));
    }

    [Fact]
    public async Task Auth_UpgradesSupportedLegacyPbkdf2AfterLogin_AndRejectsUnsupportedHashesForReset()
    {
        await using var host = await TestHost.CreateAsync();

        string focalId;
        string unsupportedEmail = "corrupt.hash@una.dswd.gov.ph";
        var legacyPbkdf2 = PasswordHasher.CreateLegacyPbkdf2HashForUpgradeTesting(DatabaseSeeder.FocalPassword);

        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            var rosa = await db.Users.SingleAsync(u => u.Email == DatabaseSeeder.RosaEmail);
            focalId = rosa.Id;
            rosa.PasswordHash = legacyPbkdf2;

            db.Users.Add(new User
            {
                StaffId = "STF-0098",
                Username = "corrupt.hash",
                FirstName = "Corrupt",
                LastName = "Format",
                Name = "Corrupt Format",
                Email = unsupportedEmail,
                ContactNumber = "09171230098",
                PasswordHash = "PlaintextOrUnsupportedDigest123!",
                RoleId = RoleIds.FocalPerson,
                Position = "Social Welfare Officer I",
                Sector = Lists.Sectors[0],
                IsActive = true,
                CreatedAt = host.Clock.UtcNow
            });
            await db.SaveChangesAsync();
        }

        // Legacy PBKDF2 logs in validly AND atomically upgrades stored PasswordHash to BCrypt WF=12
        var legacyLogin = await host.Auth.LoginAsync(DatabaseSeeder.RosaEmail, DatabaseSeeder.FocalPassword);
        Assert.True(legacyLogin.Success, legacyLogin.Message);

        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            var upgradedHash = await db.Users.Where(u => u.Id == focalId).Select(u => u.PasswordHash).SingleAsync();
            Assert.NotEqual(legacyPbkdf2, upgradedHash);
            Assert.True(PasswordHasher.IsBcryptHash(upgradedHash));
            Assert.Contains("$12$", upgradedHash, StringComparison.Ordinal);
        }

        // Second login authenticates cleanly via the upgraded BCrypt hash
        await host.Auth.LogoutAsync();
        Assert.True((await host.Auth.LoginAsync(DatabaseSeeder.RosaEmail, DatabaseSeeder.FocalPassword)).Success);
        await host.Auth.LogoutAsync();

        // Unsupported credential format is rejected cleanly (never verified as plaintext) and cannot leak secrets into Audit
        var badFormatLogin = await host.Auth.LoginAsync(unsupportedEmail, "PlaintextOrUnsupportedDigest123!");
        Assert.False(badFormatLogin.Success);
        Assert.Contains("reset", badFormatLogin.Message, StringComparison.OrdinalIgnoreCase);

        // Administrator reset restores a valid BCrypt hash so account can recover securely
        await host.LoginAdminAsync();
        var corruptUser = await (await host.DbFactory.CreateDbContextAsync()).Users
            .SingleAsync(u => u.Email == unsupportedEmail);
        var reset = await host.UserManagement.ResetPasswordAsync(corruptUser.Id);
        Assert.True(reset.Success, reset.Message);

        await host.Auth.LogoutAsync();
        var recovered = await host.Auth.LoginAsync(unsupportedEmail, reset.Value!.TemporaryPassword);
        Assert.True(recovered.Success, recovered.Message);
        Assert.True(recovered.Value!.RequiresPasswordChange);

        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            var latestHash = await db.Users.Where(u => u.Id == corruptUser.Id).Select(u => u.PasswordHash).SingleAsync();
            Assert.True(PasswordHasher.IsBcryptHash(latestHash));

            var audits = await db.AuditEntries.AsNoTracking().ToListAsync();
            Assert.All(audits, a =>
            {
                Assert.DoesNotContain("$2a$", a.Description, StringComparison.Ordinal);
                Assert.DoesNotContain("$2b$", a.Description, StringComparison.Ordinal);
                Assert.DoesNotContain("PlaintextOrUnsupportedDigest123!", a.Description, StringComparison.Ordinal);
                Assert.DoesNotContain(reset.Value.TemporaryPassword, a.Description, StringComparison.Ordinal);
            });
        }
    }

    [Fact]
    public async Task RolesTable_IsIdempotentlySeeded_RestrictsDelete_AndDropsRedundantUsersRoleColumn()
    {
        await using var host = await TestHost.CreateAsync();

        // Re-running InitializeAsync stays 100% idempotent on Roles
        await DatabaseSeeder.InitializeAsync(host.DbFactory);

        await using var db = await host.DbFactory.CreateDbContextAsync();
        var roles = await db.Roles.AsNoTracking().OrderBy(r => r.RoleId).ToListAsync();
        Assert.Equal(2, roles.Count);
        Assert.Equal(("R00001", "Administrator"), (roles[0].RoleId, roles[0].RoleName));
        Assert.Equal(("R00002", "Focal Person"), (roles[1].RoleId, roles[1].RoleName));

        // Verify Users entity no longer maps a redundant "Role" column
        var userEntity = db.Model.FindEntityType(typeof(User))!;
        Assert.DoesNotContain(userEntity.GetProperties(), p => string.Equals(p.GetColumnName(), "Role", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(userEntity.GetProperties(), p => string.Equals(p.GetColumnName(), "RoleId", StringComparison.Ordinal));

        // Duplicate RoleName blocked by unique index
        db.Roles.Add(new Role
        {
            RoleId = "R00099",
            RoleName = "Administrator",
            Description = "Dup",
            CreatedAt = host.Clock.UtcNow
        });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();

        // Restrict delete blocks deleting a role referenced by Users
        var focalRole = await db.Roles.SingleAsync(r => r.RoleId == RoleIds.FocalPerson);
        db.Roles.Remove(focalRole);
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();

        // Invalid RoleId FK blocked
        db.Users.Add(new User
        {
            StaffId = "STF-0097",
            Username = "bad.role.fk",
            FirstName = "Bad",
            LastName = "Role",
            Name = "Bad Role",
            Email = "badrole@una.dswd.gov.ph",
            ContactNumber = "09170009997",
            PasswordHash = PasswordHasher.Hash("Focal@2025"),
            RoleId = "R99999",
            IsActive = true,
            CreatedAt = host.Clock.UtcNow
        });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task PrefixedIds_FollowCatalogFormat_NeverReuseDeletedIds_AreImmutable_AndEnforceCompositeReportClientUniqueness()
    {
        Assert.Equal(16, PrefixedIdCatalog.Tables.Count);
        Assert.Equal("C00001", PrefixedIdRules.Format("C", 1));
        Assert.Equal("CSH00012", PrefixedIdRules.Format("CSH", 12));
        Assert.Equal("C100000", PrefixedIdRules.Format("C", 100_000));

        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            Assert.All(await db.Roles.AsNoTracking().Select(x => x.RoleId).ToListAsync(), id => Assert.True(PrefixedIdRules.IsValid("R", id)));
            Assert.All(await db.Users.AsNoTracking().Select(x => x.Id).ToListAsync(), id => Assert.True(PrefixedIdRules.IsValid("U", id)));
            Assert.All(await db.Clients.AsNoTracking().Select(x => x.Id).ToListAsync(), id => Assert.True(PrefixedIdRules.IsValid("C", id)));
            Assert.All(await db.IntakeForms.AsNoTracking().Select(x => x.Id).ToListAsync(), id => Assert.True(PrefixedIdRules.IsValid("IF", id)));
            Assert.All(await db.AuditEntries.AsNoTracking().Select(x => x.Id).ToListAsync(), id => Assert.True(PrefixedIdRules.IsValid("AU", id)));
            Assert.All(await db.Reports.AsNoTracking().Select(x => x.Id).ToListAsync(), id => Assert.True(PrefixedIdRules.IsValid("RP", id)));
            Assert.All(await db.ReportClients.AsNoTracking().Select(x => x.Id).ToListAsync(), id => Assert.True(PrefixedIdRules.IsValid("RC", id)));
        }

        // Deleted IDs must NEVER be reused by the sequence allocator
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            var firstDoc = await db.Documents.OrderByDescending(d => d.Id).FirstAsync();
            var clientId = firstDoc.ClientId;
            var docToDelete = new DocumentItem
            {
                ClientId = clientId,
                Name = "Temporary verification doc",
                IsComplete = false
            };
            db.Documents.Add(docToDelete);
            await db.SaveChangesAsync();
            var deletedId = docToDelete.Id;
            Assert.True(PrefixedIdRules.IsValid("D", deletedId));

            db.Documents.Remove(docToDelete);
            await db.SaveChangesAsync();

            var docAfterDelete = new DocumentItem
            {
                ClientId = clientId,
                Name = "Subsequent verification doc",
                IsComplete = false
            };
            db.Documents.Add(docAfterDelete);
            await db.SaveChangesAsync();

            var numDeleted = PrefixedIdRules.ExtractTrailingDigitsOrDefault(deletedId);
            var numNext = PrefixedIdRules.ExtractTrailingDigitsOrDefault(docAfterDelete.Id);
            Assert.Equal(numDeleted + 1, numNext);
        }

        // PK immutability & composite ReportClients (ReportId, SourceClientId) uniqueness
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            var sampleClient = await db.Clients.FirstAsync();
            sampleClient.Id = "C99999";
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
            db.ChangeTracker.Clear();

            var existingRc = await db.ReportClients.AsNoTracking().FirstAsync();
            db.ReportClients.Add(new AccomplishmentReportClient
            {
                ReportId = existingRc.ReportId,
                SourceClientId = existingRc.SourceClientId,
                ClientName = existingRc.ClientName,
                Sector = existingRc.Sector,
                Concern = existingRc.Concern,
                StatusAtSubmission = existingRc.StatusAtSubmission,
                RegisteredDate = existingRc.RegisteredDate,
                ServiceHours = existingRc.ServiceHours,
                Remarks = "Dup"
            });
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }
    }

    [Fact]
    [Trait("Category", "SqlServer")]
    public async Task SqlServer_SequencesRolesAndBcrypt_WorkConcurrentlyAndMatchSchemaContracts()
    {
        await using var host = await TestHost.CreateSqlServerAsync();

        // 1. Verify SQL Server schema metadata: dbo.Roles, no Users.Role column, VARCHAR(32) keys, NVARCHAR(255) PasswordHash, 16 sequences
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            var conn = db.Database.GetDbConnection();
            if (conn.State != System.Data.ConnectionState.Open)
                await conn.OpenAsync();

            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT COUNT(*) FROM INFORMATION_SCHEMA.COLUMNS
                WHERE TABLE_SCHEMA = 'dbo' AND TABLE_NAME = 'Users' AND COLUMN_NAME = 'Role';
                """;
            Assert.Equal(0, Convert.ToInt32(await cmd.ExecuteScalarAsync()));

            cmd.CommandText = """
                SELECT DATA_TYPE, CHARACTER_MAXIMUM_LENGTH FROM INFORMATION_SCHEMA.COLUMNS
                WHERE TABLE_SCHEMA = 'dbo' AND TABLE_NAME = 'Users' AND COLUMN_NAME = 'PasswordHash';
                """;
            await using (var r = await cmd.ExecuteReaderAsync())
            {
                Assert.True(await r.ReadAsync());
                Assert.Equal("nvarchar", r.GetString(0));
                Assert.Equal(255, r.GetInt32(1));
            }

            cmd.CommandText = "SELECT COUNT(*) FROM sys.sequences WHERE SCHEMA_NAME(schema_id) = N'dbo';";
            Assert.Equal(16, Convert.ToInt32(await cmd.ExecuteScalarAsync()));

            var roleCount = await db.Roles.CountAsync();
            Assert.Equal(2, roleCount);
        }

        // 2. Concurrent client registrations allocate strictly unique SQL Server SEQUENCE-backed prefixed C##### keys
        var tasks = Enumerable.Range(1, 8).Select(async idx =>
        {
            using var scope = host.Services.CreateScope();
            var auth = scope.ServiceProvider.GetRequiredService<AuthService>();
            var clients = scope.ServiceProvider.GetRequiredService<ClientService>();
            var login = await auth.LoginAsync(DatabaseSeeder.RosaEmail, DatabaseSeeder.FocalPassword);
            Assert.True(login.Success, login.Message);

            return await clients.RegisterAsync(new RegisterClientRequest
            {
                FirstName = $"SeqUser{idx}",
                LastName = $"Concurrent{idx}",
                DateOfBirth = new DateTime(1990, Math.Min(12, idx), 10),
                Sex = idx % 2 == 0 ? "Female" : "Male",
                CivilStatus = "Single",
                Address = $"{idx} Bonifacio St, Davao City",
                ContactNumber = $"091711100{idx:00}",
                Sector = Lists.Sectors[0],
                Concern = "Medical assistance",
                RegisteredDate = new DateTime(2025, 10, 5)
            });
        });

        var results = await Task.WhenAll(tasks);
        Assert.All(results, r => Assert.True(r.Success, r.Message));
        var ids = results.Select(r => r.Value!).ToList();
        Assert.Equal(8, ids.Distinct(StringComparer.Ordinal).Count());
        Assert.All(ids, id => Assert.True(PrefixedIdRules.IsValid("C", id)));

        // 3. Verify legacy PBKDF2 hash preserved on SQL Server transparently upgrades to BCrypt WF=12 upon successful login
        using (var upgradeScope = host.Services.CreateScope())
        {
            var scopedDb = await upgradeScope.ServiceProvider.GetRequiredService<IDbContextFactory<UnaDbContext>>().CreateDbContextAsync();
            var legacyPw = PasswordHasher.CreateLegacyPbkdf2HashForUpgradeTesting("Admin@2025");
            var admin = await scopedDb.Users.SingleAsync(u => u.Email == DatabaseSeeder.AdminEmail);
            admin.PasswordHash = legacyPw;
            await scopedDb.SaveChangesAsync();

            var auth = upgradeScope.ServiceProvider.GetRequiredService<AuthService>();
            var loginRes = await auth.LoginAsync(DatabaseSeeder.AdminEmail, "Admin@2025");
            Assert.True(loginRes.Success, loginRes.Message);

            await using var verifyDb = await host.DbFactory.CreateDbContextAsync();
            var upgraded = await verifyDb.Users.Include(u => u.RoleNavigation).SingleAsync(u => u.Id == admin.Id);
            Assert.True(PasswordHasher.IsBcryptHash(upgraded.PasswordHash));
            Assert.Equal("Administrator", upgraded.RoleNavigation!.RoleName);
        }

        // 4. Verify BCrypt WF=12 benchmark stays healthy (sanity bound)
        var sw = Stopwatch.StartNew();
        var hash = PasswordHasher.Hash("BenchPass@2025!");
        var hashMs = sw.Elapsed.TotalMilliseconds;
        sw.Restart();
        Assert.True(PasswordHasher.Verify("BenchPass@2025!", hash));
        var verifyMs = sw.Elapsed.TotalMilliseconds;
        Assert.True(hashMs >= 20 && verifyMs >= 20, $"Unexpected sub-20ms timing for WF=12 ({hashMs:0.0}ms / {verifyMs:0.0}ms)");
    }

    [Fact]
    public async Task SqlServer_DatabaseSeederInitialize_DoesNotDeadlockUnderUiSynchronizationContext()
    {
        await using var host = await TestHost.CreateSqlServerAsync(initialize: true);

        var completed = false;
        Exception? captured = null;
        var sta = new Thread(() =>
        {
            var prev = SynchronizationContext.Current;
            var blockedSync = new NonPumpingUiSyncContext();
            SynchronizationContext.SetSynchronizationContext(blockedSync);
            try
            {
                // Mimics MauiProgram.CreateMauiApp() calling startup initialization synchronously
                // while a WinUI DispatcherQueueSynchronizationContext is active and cannot pump.
                completed = Task.Run(() => DatabaseSeeder.InitializeAsync(host.DbFactory))
                    .Wait(TimeSpan.FromSeconds(15));
                Assert.True(completed, "Startup DatabaseSeeder initialization timed out.");

                // Also verify direct ConfigureAwait(false) awaits inside InitializeWithReportAsync
                // do not post continuations onto the blocked SynchronizationContext.
                completed = DatabaseSeeder.InitializeWithReportAsync(host.DbFactory)
                    .Wait(TimeSpan.FromSeconds(15));
            }
            catch (Exception ex)
            {
                captured = ex;
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(prev);
            }
        });
        if (OperatingSystem.IsWindows())
            sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        Assert.True(sta.Join(TimeSpan.FromSeconds(20)));
        Assert.Null(captured);
        Assert.True(completed, "DatabaseSeeder.InitializeAsync deadlocked under a blocked UI SynchronizationContext.");
    }

    private sealed class NonPumpingUiSyncContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
        {
            // Intentionally does not execute while the STA thread is blocked on .GetAwaiter().GetResult()/.Wait(),
            // matching WinUI DispatcherQueueSynchronizationContext behavior.
        }
    }
}
