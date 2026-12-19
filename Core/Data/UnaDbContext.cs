using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using UNAFinal.Core.Common;
using UNAFinal.Core.Domain;

namespace UNAFinal.Core.Data;

public class UnaDbContext : DbContext
{
    public UnaDbContext(DbContextOptions<UnaDbContext> options) : base(options) { }

    public DbSet<Role> Roles => Set<Role>();
    public DbSet<User> Users => Set<User>();
    public DbSet<SectorAssignment> SectorAssignments => Set<SectorAssignment>();
    public DbSet<Client> Clients => Set<Client>();
    public DbSet<DocumentItem> Documents => Set<DocumentItem>();
    public DbSet<IntakeForm> IntakeForms => Set<IntakeForm>();
    public DbSet<FamilyMember> FamilyMembers => Set<FamilyMember>();
    public DbSet<IncomeSource> IncomeSources => Set<IncomeSource>();
    public DbSet<Communication> Communications => Set<Communication>();
    public DbSet<Referral> Referrals => Set<Referral>();
    public DbSet<CaseStatusHistory> CaseStatusHistory => Set<CaseStatusHistory>();
    public DbSet<AccomplishmentReport> Reports => Set<AccomplishmentReport>();
    public DbSet<AccomplishmentReportClient> ReportClients => Set<AccomplishmentReportClient>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();
    public DbSet<MlModelArtifact> MlModelArtifacts => Set<MlModelArtifact>();
    public DbSet<AnalyticsPredictionLog> AnalyticsPredictions => Set<AnalyticsPredictionLog>();

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = false };
    private static readonly DateTime SeededRoleTimestamp = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        EnforcePrefixedIdIntegrity();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        EnforcePrefixedIdIntegrity();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void EnforcePrefixedIdImmutabilityOrPrefix(EntityEntry entry, string tableName, string pkName)
    {
        var spec = PrefixedIdCatalog.ForTable(tableName);
        var prop = entry.Property(pkName);

        if (entry.State == EntityState.Modified)
        {
            var orig = Convert.ToString(prop.OriginalValue);
            var cur = Convert.ToString(prop.CurrentValue);
            if (prop.IsModified || !string.Equals(orig, cur, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Primary key {tableName}.{pkName} ('{orig}') is immutable and cannot be modified.");
            }
        }
        else if (entry.State == EntityState.Added)
        {
            var cur = Convert.ToString(prop.CurrentValue);
            if (!PrefixedIdRules.IsValid(spec.Prefix, cur))
            {
                throw new InvalidOperationException(
                    $"Primary key {tableName}.{pkName} value '{cur}' violates required format '{spec.Prefix}00001'.");
            }
        }
    }

    private void EnforcePrefixedIdIntegrity()
    {
        foreach (var entry in ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified)) continue;
            var tableName = entry.Metadata.GetTableName();
            if (string.IsNullOrWhiteSpace(tableName) || !PrefixedIdCatalog.Tables.ContainsKey(tableName)) continue;
            var pkName = tableName == "Roles" ? nameof(Role.RoleId) : "Id";
            EnforcePrefixedIdImmutabilityOrPrefix(entry, tableName, pkName);
        }
    }

    private static PropertyBuilder<string> ConfigurePrefixedPk<TGenerator>(PropertyBuilder<string> pb)
        where TGenerator : PrefixedIdValueGenerator
    {
        pb.HasMaxLength(PrefixedIdCatalog.ColumnMaxLength)
          .IsUnicode(false)
          .IsRequired()
          .HasSentinel("")
          .ValueGeneratedOnAdd()
          .HasValueGenerator<TGenerator>();
        return pb;
    }

    private static PropertyBuilder<string> ConfigurePrefixedFk(PropertyBuilder<string> pb) =>
        pb.HasMaxLength(PrefixedIdCatalog.ColumnMaxLength).IsUnicode(false).IsRequired();

    private static PropertyBuilder<string?> ConfigureNullablePrefixedFk(PropertyBuilder<string?> pb) =>
        pb.HasMaxLength(PrefixedIdCatalog.ColumnMaxLength).IsUnicode(false);

    private static PropertyBuilder<T> AsJson<T>(PropertyBuilder<T> pb, bool isSqlServer) where T : class, new()
    {
        pb.HasConversion(
            v => JsonSerializer.Serialize(v, JsonOpts),
            v => string.IsNullOrWhiteSpace(v) ? new T() : (JsonSerializer.Deserialize<T>(v, JsonOpts) ?? new T()),
            new ValueComparer<T>(
                (a, b) => JsonSerializer.Serialize(a, JsonOpts) == JsonSerializer.Serialize(b, JsonOpts),
                v => JsonSerializer.Serialize(v, JsonOpts).GetHashCode(),
                v => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(v, JsonOpts), JsonOpts)!));
        pb.HasColumnType(isSqlServer ? "nvarchar(max)" : "TEXT");
        return pb;
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        var isSqlServer = Database.IsSqlServer();
        var dateType = isSqlServer ? "date" : null;
        var dt2Type = isSqlServer ? "datetime2" : null;

        if (isSqlServer)
        {
            foreach (var spec in PrefixedIdCatalog.Tables.Values.OrderBy(t => t.TableName, StringComparer.Ordinal))
            {
                b.HasSequence<long>(spec.SequenceName, PrefixedIdCatalog.SequenceSchema)
                 .StartsAt(spec.DefaultStartAt)
                 .IncrementsBy(1);
            }
        }

        b.Entity<Role>(e =>
        {
            e.ToTable("Roles");
            e.HasKey(x => x.RoleId);
            ConfigurePrefixedPk<RolesPrefixedIdGenerator>(e.Property(x => x.RoleId));
            e.Property(x => x.RoleName).HasMaxLength(50).IsRequired();
            e.Property(x => x.Description).HasMaxLength(255);
            if (dt2Type is not null) e.Property(x => x.CreatedAt).HasColumnType(dt2Type);

            e.HasIndex(x => x.RoleName).IsUnique();
            e.HasData(RoleCatalog.SeedRoles.Select(r => new Role
            {
                RoleId = r.RoleId,
                RoleName = r.RoleName,
                Description = r.Description,
                CreatedAt = SeededRoleTimestamp
            }));
        });

        b.Entity<User>(e =>
        {
            e.HasKey(x => x.Id);
            ConfigurePrefixedPk<UsersPrefixedIdGenerator>(e.Property(x => x.Id));
            ConfigurePrefixedFk(e.Property(x => x.RoleId));
            e.Property(x => x.StaffId).HasMaxLength(32);
            e.Property(x => x.Username).HasMaxLength(64);
            e.Property(x => x.FirstName).HasMaxLength(100);
            e.Property(x => x.MiddleName).HasMaxLength(100);
            e.Property(x => x.LastName).HasMaxLength(100);
            e.Property(x => x.Suffix).HasMaxLength(30);
            e.Property(x => x.Name).HasMaxLength(350);
            e.Property(x => x.Email).HasMaxLength(200);
            e.Property(x => x.ContactNumber).HasMaxLength(32);
            e.Property(x => x.PasswordHash).HasMaxLength(255).IsRequired();
            e.Property(x => x.Position).HasMaxLength(150);
            e.Property(x => x.Sector).HasMaxLength(150);
            if (dt2Type is not null)
            {
                e.Property(x => x.LastLoginAt).HasColumnType(dt2Type);
                e.Property(x => x.PasswordChangedAt).HasColumnType(dt2Type);
                e.Property(x => x.DeactivatedAt).HasColumnType(dt2Type);
                e.Property(x => x.CreatedAt).HasColumnType(dt2Type);
            }

            e.HasIndex(x => x.Email).IsUnique();
            e.HasIndex(x => x.StaffId).IsUnique().HasFilter(isSqlServer ? "[StaffId] <> N''" : "\"StaffId\" <> ''");
            e.HasIndex(x => x.Username).IsUnique().HasFilter(isSqlServer ? "[Username] <> N''" : "\"Username\" <> ''");
            e.HasIndex(x => x.RoleId);
            e.HasOne(x => x.RoleNavigation)
                .WithMany(r => r.Users)
                .HasForeignKey(x => x.RoleId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<SectorAssignment>(e =>
        {
            e.HasKey(x => x.Id);
            ConfigurePrefixedPk<SectorAssignmentsPrefixedIdGenerator>(e.Property(x => x.Id));
            ConfigurePrefixedFk(e.Property(x => x.UserId));
            ConfigurePrefixedFk(e.Property(x => x.AssignedById));
            e.Property(x => x.Sector).HasMaxLength(150);
            e.Property(x => x.PreviousSector).HasMaxLength(150);
            e.Property(x => x.AssignedByName).HasMaxLength(250);
            if (dt2Type is not null) e.Property(x => x.AssignedAt).HasColumnType(dt2Type);

            e.HasIndex(x => new { x.UserId, x.IsCurrent });
            e.HasIndex(x => x.AssignedById);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.AssignedById).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Client>(e =>
        {
            e.HasKey(x => x.Id);
            ConfigurePrefixedPk<ClientsPrefixedIdGenerator>(e.Property(x => x.Id));
            ConfigurePrefixedFk(e.Property(x => x.AssignedFocalPersonId));
            e.Property(x => x.Pcn).HasMaxLength(64);
            e.Property(x => x.FirstName).HasMaxLength(100);
            e.Property(x => x.MiddleName).HasMaxLength(100);
            e.Property(x => x.LastName).HasMaxLength(100);
            e.Property(x => x.Extension).HasMaxLength(30);
            e.Property(x => x.FullName).HasMaxLength(350);
            e.Property(x => x.Sex).HasMaxLength(20);
            e.Property(x => x.CivilStatus).HasMaxLength(30);
            e.Property(x => x.Address).HasMaxLength(500);
            e.Property(x => x.HouseNumberStreet).HasMaxLength(200);
            e.Property(x => x.Barangay).HasMaxLength(150);
            e.Property(x => x.CityMunicipality).HasMaxLength(150);
            e.Property(x => x.ProvinceDistrict).HasMaxLength(150);
            e.Property(x => x.Region).HasMaxLength(100);
            e.Property(x => x.ContactNumber).HasMaxLength(32);
            e.Property(x => x.Sector).HasMaxLength(150);
            e.Property(x => x.Concern).HasMaxLength(500);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(50);
            e.Property(x => x.RepresentativeName).HasMaxLength(250);
            if (dateType is not null)
            {
                e.Property(x => x.DateOfBirth).HasColumnType(dateType);
                e.Property(x => x.RegisteredDate).HasColumnType(dateType);
                e.Property(x => x.ConfirmedDate).HasColumnType(dateType);
                e.Property(x => x.ClosedDate).HasColumnType(dateType);
            }
            if (dt2Type is not null) e.Property(x => x.CreatedAt).HasColumnType(dt2Type);

            e.HasIndex(x => x.AssignedFocalPersonId);
            e.HasIndex(x => x.Sector);
            e.HasIndex(x => x.Pcn).IsUnique().HasFilter(isSqlServer ? "[Pcn] <> N''" : "\"Pcn\" <> ''");
            if (isSqlServer)
            {
                e.HasIndex(x => x.Status);
                e.HasIndex(x => x.RegisteredDate);
                e.HasIndex(x => new { x.FirstName, x.LastName });
            }
            e.HasOne<User>().WithMany().HasForeignKey(x => x.AssignedFocalPersonId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Documents).WithOne().HasForeignKey(x => x.ClientId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Intakes).WithOne().HasForeignKey(x => x.ClientId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Communications).WithOne().HasForeignKey(x => x.ClientId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Referrals).WithOne().HasForeignKey(x => x.ClientId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.StatusHistory).WithOne().HasForeignKey(x => x.ClientId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<DocumentItem>(e =>
        {
            e.HasKey(x => x.Id);
            ConfigurePrefixedPk<DocumentsPrefixedIdGenerator>(e.Property(x => x.Id));
            ConfigurePrefixedFk(e.Property(x => x.ClientId));
            e.Property(x => x.Name).HasMaxLength(250);
            e.Property(x => x.UpdatedByName).HasMaxLength(250);
            if (dt2Type is not null) e.Property(x => x.UpdatedAt).HasColumnType(dt2Type);
            e.HasIndex(x => x.ClientId);
        });

        b.Entity<FamilyMember>(e =>
        {
            e.HasKey(x => x.Id);
            ConfigurePrefixedPk<FamilyMembersPrefixedIdGenerator>(e.Property(x => x.Id));
            ConfigurePrefixedFk(e.Property(x => x.IntakeFormId));
            e.Property(x => x.Name).HasMaxLength(250);
            e.Property(x => x.Relationship).HasMaxLength(100);
            e.Property(x => x.Occupation).HasMaxLength(150);
            e.Property(x => x.Income).HasPrecision(18, 2);
            e.HasIndex(x => x.IntakeFormId);
        });

        b.Entity<IncomeSource>(e =>
        {
            e.HasKey(x => x.Id);
            ConfigurePrefixedPk<IncomeSourcesPrefixedIdGenerator>(e.Property(x => x.Id));
            ConfigurePrefixedFk(e.Property(x => x.IntakeFormId));
            e.Property(x => x.Source).HasMaxLength(200);
            e.Property(x => x.Amount).HasPrecision(18, 2);
            e.HasIndex(x => x.IntakeFormId);
        });

        b.Entity<Referral>(e =>
        {
            e.HasKey(x => x.Id);
            ConfigurePrefixedPk<ReferralsPrefixedIdGenerator>(e.Property(x => x.Id));
            ConfigurePrefixedFk(e.Property(x => x.ClientId));
            ConfigureNullablePrefixedFk(e.Property(x => x.IntakeFormId));
            ConfigurePrefixedFk(e.Property(x => x.CreatedById));
            e.Property(x => x.ReceivingOffice).HasMaxLength(200);
            e.Property(x => x.Notes).HasMaxLength(2000);
            e.Property(x => x.CreatedByName).HasMaxLength(250);
            if (dateType is not null) e.Property(x => x.ReferralDate).HasColumnType(dateType);
            if (dt2Type is not null) e.Property(x => x.CreatedAt).HasColumnType(dt2Type);

            e.HasIndex(x => x.ClientId);
            e.HasIndex(x => x.IntakeFormId);
            e.HasIndex(x => x.CreatedById);
            e.HasOne<IntakeForm>()
                .WithMany()
                .HasForeignKey(x => x.IntakeFormId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne<User>()
                .WithMany()
                .HasForeignKey(x => x.CreatedById)
                .OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<IntakeForm>(e =>
        {
            e.HasKey(x => x.Id);
            ConfigurePrefixedPk<IntakeFormsPrefixedIdGenerator>(e.Property(x => x.Id));
            ConfigurePrefixedFk(e.Property(x => x.ClientId));
            ConfigureNullablePrefixedFk(e.Property(x => x.ReviewedById));
            ConfigureNullablePrefixedFk(e.Property(x => x.EncodedByUserId));
            e.Property(x => x.IntakeCode).HasMaxLength(64);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(50);
            e.Property(x => x.ReviewedByName).HasMaxLength(250);
            e.Property(x => x.EncodedByName).HasMaxLength(250);
            if (dt2Type is not null)
            {
                e.Property(x => x.CompletedAt).HasColumnType(dt2Type);
                e.Property(x => x.SubmittedAt).HasColumnType(dt2Type);
                e.Property(x => x.ReviewedAt).HasColumnType(dt2Type);
                e.Property(x => x.UpdatedAt).HasColumnType(dt2Type);
            }

            e.HasIndex(x => x.ClientId);
            e.HasIndex(x => x.IntakeCode).IsUnique().HasFilter(isSqlServer ? "[IntakeCode] <> N''" : "\"IntakeCode\" <> ''");
            e.HasIndex(x => x.ReviewedById);
            e.HasIndex(x => x.EncodedByUserId);
            if (isSqlServer) e.HasIndex(x => x.Status);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.ReviewedById).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.EncodedByUserId).OnDelete(DeleteBehavior.Restrict);

            AsJson(e.Property(x => x.Visit), isSqlServer);
            AsJson(e.Property(x => x.Information), isSqlServer);
            AsJson(e.Property(x => x.Beneficiary), isSqlServer);
            AsJson(e.Property(x => x.Purpose), isSqlServer);
            AsJson(e.Property(x => x.Income), isSqlServer);
            AsJson(e.Property(x => x.Budget), isSqlServer);
            AsJson(e.Property(x => x.Crisis), isSqlServer);
            AsJson(e.Property(x => x.Support), isSqlServer);
            AsJson(e.Property(x => x.External), isSqlServer);
            AsJson(e.Property(x => x.SelfHelp), isSqlServer);
            AsJson(e.Property(x => x.Risks), isSqlServer);
            AsJson(e.Property(x => x.SectorClass), isSqlServer);
            AsJson(e.Property(x => x.Assessment), isSqlServer);
            AsJson(e.Property(x => x.Plan), isSqlServer);
            AsJson(e.Property(x => x.Consent), isSqlServer);
            AsJson(e.Property(x => x.PreviousAidEntries), isSqlServer);
            AsJson(e.Property(x => x.AssistanceEntries), isSqlServer);
            AsJson(e.Property(x => x.SixMonthIncomes), isSqlServer);
            e.HasMany(x => x.FamilyMembers).WithOne().HasForeignKey(x => x.IntakeFormId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.IncomeSources).WithOne().HasForeignKey(x => x.IntakeFormId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Communication>(e =>
        {
            e.HasKey(x => x.Id);
            ConfigurePrefixedPk<CommunicationsPrefixedIdGenerator>(e.Property(x => x.Id));
            ConfigurePrefixedFk(e.Property(x => x.ClientId));
            ConfigurePrefixedFk(e.Property(x => x.RecordedById));
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(32);
            e.Property(x => x.Notes).HasMaxLength(2000);
            e.Property(x => x.RecordedByName).HasMaxLength(250);
            if (dateType is not null) e.Property(x => x.Date).HasColumnType(dateType);
            if (dt2Type is not null) e.Property(x => x.CreatedAt).HasColumnType(dt2Type);

            e.HasIndex(x => x.ClientId);
            e.HasIndex(x => x.RecordedById);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.RecordedById).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<CaseStatusHistory>(e =>
        {
            e.HasKey(x => x.Id);
            ConfigurePrefixedPk<CaseStatusHistoryPrefixedIdGenerator>(e.Property(x => x.Id));
            ConfigurePrefixedFk(e.Property(x => x.ClientId));
            ConfigurePrefixedFk(e.Property(x => x.ChangedById));
            e.Property(x => x.FromStatus).HasConversion<string>().HasMaxLength(50);
            e.Property(x => x.ToStatus).HasConversion<string>().HasMaxLength(50);
            e.Property(x => x.ChangedByName).HasMaxLength(250);
            e.Property(x => x.Note).HasMaxLength(1000);
            if (dt2Type is not null) e.Property(x => x.ChangedAt).HasColumnType(dt2Type);

            e.HasIndex(x => x.ClientId);
            e.HasIndex(x => x.ChangedById);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.ChangedById).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<AccomplishmentReport>(e =>
        {
            e.HasKey(x => x.Id);
            ConfigurePrefixedPk<ReportsPrefixedIdGenerator>(e.Property(x => x.Id));
            ConfigurePrefixedFk(e.Property(x => x.FocalPersonId));
            ConfigureNullablePrefixedFk(e.Property(x => x.ApprovedById));
            e.Property(x => x.FocalPersonName).HasMaxLength(250);
            e.Property(x => x.Sector).HasMaxLength(150);
            e.Property(x => x.Period).HasMaxLength(64);
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(32);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(50);
            e.Property(x => x.ApprovedByName).HasMaxLength(250);
            if (dt2Type is not null)
            {
                e.Property(x => x.CreatedAt).HasColumnType(dt2Type);
                e.Property(x => x.UpdatedAt).HasColumnType(dt2Type);
                e.Property(x => x.SubmittedAt).HasColumnType(dt2Type);
                e.Property(x => x.ApprovedAt).HasColumnType(dt2Type);
            }

            e.HasIndex(x => new { x.FocalPersonId, x.Period }).IsUnique();
            e.HasIndex(x => x.FocalPersonId);
            e.HasIndex(x => x.ApprovedById);
            if (isSqlServer) e.HasIndex(x => new { x.Status, x.Type });
            e.HasOne<User>().WithMany().HasForeignKey(x => x.FocalPersonId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.ApprovedById).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Clients).WithOne().HasForeignKey(x => x.ReportId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<AccomplishmentReportClient>(e =>
        {
            e.HasKey(x => x.Id);
            ConfigurePrefixedPk<ReportClientsPrefixedIdGenerator>(e.Property(x => x.Id));
            ConfigurePrefixedFk(e.Property(x => x.ReportId));
            ConfigurePrefixedFk(e.Property(x => x.SourceClientId));
            e.Property(x => x.ClientName).HasMaxLength(350);
            e.Property(x => x.Sector).HasMaxLength(150);
            e.Property(x => x.Concern).HasMaxLength(500);
            e.Property(x => x.StatusAtSubmission).HasConversion<string>().HasMaxLength(50);
            if (dateType is not null) e.Property(x => x.RegisteredDate).HasColumnType(dateType);

            e.HasIndex(x => x.ReportId);
            e.HasIndex(x => x.SourceClientId);
            e.HasIndex(x => new { x.ReportId, x.SourceClientId }).IsUnique();
            e.HasOne<Client>().WithMany().HasForeignKey(x => x.SourceClientId).OnDelete(DeleteBehavior.Restrict);
        });

        // AuditEntries stays intentionally independent of operational FKs so historical logs
        // remain readable even when accounts or cases change state.
        b.Entity<AuditEntry>(e =>
        {
            e.HasKey(x => x.Id);
            ConfigurePrefixedPk<AuditEntriesPrefixedIdGenerator>(e.Property(x => x.Id));
            ConfigureNullablePrefixedFk(e.Property(x => x.UserId));
            ConfigureNullablePrefixedFk(e.Property(x => x.ClientId));
            e.Property(x => x.UserName).HasMaxLength(250);
            e.Property(x => x.Role).HasMaxLength(50);
            e.Property(x => x.Action).HasMaxLength(100);
            e.Property(x => x.EntityType).HasMaxLength(64);
            e.Property(x => x.EntityId).HasMaxLength(128);
            if (dt2Type is not null) e.Property(x => x.Timestamp).HasColumnType(dt2Type);

            e.HasIndex(x => x.Timestamp);
            e.HasIndex(x => x.Action);
            e.HasIndex(x => x.UserId);
            e.HasIndex(x => x.ClientId);
            if (isSqlServer) e.HasIndex(x => new { x.EntityType, x.EntityId });
        });

        b.Entity<MlModelArtifact>(e =>
        {
            e.HasKey(x => x.Id);
            ConfigurePrefixedPk<MlModelArtifactsPrefixedIdGenerator>(e.Property(x => x.Id));
            ConfigureNullablePrefixedFk(e.Property(x => x.TrainedByUserId));
            e.Property(x => x.ModelKey).HasMaxLength(100);
            e.Property(x => x.ModelName).HasMaxLength(200);
            e.Property(x => x.Algorithm).HasMaxLength(100);
            e.Property(x => x.TargetVariable).HasMaxLength(100);
            e.Property(x => x.FeatureSchemaVersion).HasMaxLength(64);
            e.Property(x => x.ArtifactVersion).HasMaxLength(64);
            e.Property(x => x.DatasetSource).HasMaxLength(200);
            e.Property(x => x.DatasetVersion).HasMaxLength(64);
            e.Property(x => x.ValidationStatus).HasMaxLength(64);
            e.Property(x => x.TrainedByName).HasMaxLength(250);
            e.Property(x => x.BaselineSummary).HasMaxLength(1000);
            e.Property(x => x.KnownLimitations).HasMaxLength(2000);
            e.Property(x => x.ArtifactFilePath).HasMaxLength(500);
            e.Property(x => x.ArtifactChecksum).HasMaxLength(128);
            if (dt2Type is not null) e.Property(x => x.TrainedAtUtc).HasColumnType(dt2Type);

            e.HasIndex(x => new { x.ModelKey, x.IsActive });
            e.HasIndex(x => x.TrainedByUserId);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.TrainedByUserId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<AnalyticsPredictionLog>(e =>
        {
            e.HasKey(x => x.Id);
            ConfigurePrefixedPk<AnalyticsPredictionsPrefixedIdGenerator>(e.Property(x => x.Id));
            ConfigurePrefixedFk(e.Property(x => x.ModelArtifactId));
            ConfigureNullablePrefixedFk(e.Property(x => x.GeneratedByUserId));
            e.Property(x => x.PredictionKind).HasMaxLength(100);
            e.Property(x => x.ForecastHorizon).HasMaxLength(64);
            e.Property(x => x.ForecastPeriodLabel).HasMaxLength(100);
            e.Property(x => x.ArtifactVersion).HasMaxLength(64);
            e.Property(x => x.FeatureSchemaVersion).HasMaxLength(64);
            e.Property(x => x.RecommendationRuleVersion).HasMaxLength(100);
            if (dt2Type is not null) e.Property(x => x.PredictedAtUtc).HasColumnType(dt2Type);

            e.HasIndex(x => x.ModelArtifactId);
            e.HasIndex(x => x.GeneratedByUserId);
            e.HasIndex(x => x.PredictedAtUtc);
            e.HasOne<MlModelArtifact>().WithMany().HasForeignKey(x => x.ModelArtifactId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.GeneratedByUserId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
