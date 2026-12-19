-- ============================================================================
-- UNA - Unified Network for Assistance (DSWD CBSS Field Office XI)
-- Complete Microsoft SQL Server Schema Creation & Upgrade Script for SSMS
-- Target Database: UNA_DB (Idempotent: 20261219092716_InitialSqlServer +
--                  20261219110021_BCryptRolesAndPrefixedKeys)
-- ============================================================================

IF DB_ID(N'UNA_DB') IS NULL
BEGIN
    CREATE DATABASE [UNA_DB];
END;
GO

USE [UNA_DB];
GO
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
GO
IF OBJECT_ID(N'[__EFMigrationsHistory]') IS NULL
BEGIN
    CREATE TABLE [__EFMigrationsHistory] (
        [MigrationId] nvarchar(150) NOT NULL,
        [ProductVersion] nvarchar(32) NOT NULL,
        CONSTRAINT [PK___EFMigrationsHistory] PRIMARY KEY ([MigrationId])
    );
END;
GO

BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE TABLE [AuditEntries] (
        [Id] uniqueidentifier NOT NULL,
        [Timestamp] datetime2 NOT NULL,
        [UserId] int NULL,
        [UserName] nvarchar(250) NOT NULL,
        [Role] nvarchar(50) NOT NULL,
        [Action] nvarchar(100) NOT NULL,
        [EntityType] nvarchar(64) NOT NULL,
        [EntityId] nvarchar(128) NOT NULL,
        [Description] nvarchar(max) NOT NULL,
        [ClientId] int NULL,
        [PreviousState] nvarchar(max) NULL,
        [NewState] nvarchar(max) NULL,
        CONSTRAINT [PK_AuditEntries] PRIMARY KEY ([Id])
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE TABLE [Users] (
        [Id] int NOT NULL IDENTITY,
        [StaffId] nvarchar(32) NOT NULL,
        [Username] nvarchar(64) NOT NULL,
        [FirstName] nvarchar(100) NOT NULL,
        [MiddleName] nvarchar(100) NOT NULL,
        [LastName] nvarchar(100) NOT NULL,
        [Suffix] nvarchar(30) NOT NULL,
        [Name] nvarchar(350) NOT NULL,
        [Email] nvarchar(200) NOT NULL,
        [ContactNumber] nvarchar(32) NOT NULL,
        [PasswordHash] nvarchar(256) NOT NULL,
        [Role] nvarchar(32) NOT NULL,
        [Position] nvarchar(150) NOT NULL,
        [Sector] nvarchar(150) NULL,
        [IsActive] bit NOT NULL,
        [RequiresPasswordChange] bit NOT NULL,
        [LastLoginAt] datetime2 NULL,
        [PasswordChangedAt] datetime2 NULL,
        [DeactivatedAt] datetime2 NULL,
        [SessionVersion] int NOT NULL,
        [CreatedAt] datetime2 NOT NULL,
        CONSTRAINT [PK_Users] PRIMARY KEY ([Id])
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE TABLE [Clients] (
        [Id] int NOT NULL IDENTITY,
        [Pcn] nvarchar(64) NOT NULL,
        [FirstName] nvarchar(100) NOT NULL,
        [MiddleName] nvarchar(100) NOT NULL,
        [LastName] nvarchar(100) NOT NULL,
        [Extension] nvarchar(30) NOT NULL,
        [FullName] nvarchar(350) NOT NULL,
        [DateOfBirth] date NULL,
        [BirthdateUnknown] bit NOT NULL,
        [Age] int NOT NULL,
        [Sex] nvarchar(20) NOT NULL,
        [CivilStatus] nvarchar(30) NOT NULL,
        [Address] nvarchar(500) NOT NULL,
        [HouseNumberStreet] nvarchar(200) NOT NULL,
        [Barangay] nvarchar(150) NOT NULL,
        [CityMunicipality] nvarchar(150) NOT NULL,
        [ProvinceDistrict] nvarchar(150) NOT NULL,
        [Region] nvarchar(100) NOT NULL,
        [ContactNumber] nvarchar(32) NOT NULL,
        [Sector] nvarchar(150) NOT NULL,
        [Concern] nvarchar(500) NOT NULL,
        [RegisteredDate] date NOT NULL,
        [AssignedFocalPersonId] int NOT NULL,
        [Status] nvarchar(50) NOT NULL,
        [ConfirmedDate] date NULL,
        [ClosedDate] date NULL,
        [CaseNotes] nvarchar(max) NOT NULL,
        [ServiceHours] float NOT NULL,
        [AccomplishmentRemarks] nvarchar(max) NOT NULL,
        [RepresentativeName] nvarchar(250) NOT NULL,
        [CreatedAt] datetime2 NOT NULL,
        CONSTRAINT [PK_Clients] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_Clients_Users_AssignedFocalPersonId] FOREIGN KEY ([AssignedFocalPersonId]) REFERENCES [Users] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE TABLE [MlModelArtifacts] (
        [Id] int NOT NULL IDENTITY,
        [ModelKey] nvarchar(100) NOT NULL,
        [ModelName] nvarchar(200) NOT NULL,
        [Algorithm] nvarchar(100) NOT NULL,
        [TargetVariable] nvarchar(100) NOT NULL,
        [FeatureSchemaVersion] nvarchar(64) NOT NULL,
        [ArtifactVersion] nvarchar(64) NOT NULL,
        [DatasetSource] nvarchar(200) NOT NULL,
        [DatasetVersion] nvarchar(64) NOT NULL,
        [ValidationStatus] nvarchar(64) NOT NULL,
        [IsActive] bit NOT NULL,
        [TrainedAtUtc] datetime2 NOT NULL,
        [TrainedByUserId] int NULL,
        [TrainedByName] nvarchar(250) NOT NULL,
        [TrainingRecordCount] int NOT NULL,
        [TestingRecordCount] int NOT NULL,
        [RandomSeed] int NULL,
        [ParametersJson] nvarchar(max) NOT NULL,
        [BaselineSummary] nvarchar(1000) NOT NULL,
        [EvaluationMetricsJson] nvarchar(max) NOT NULL,
        [KnownLimitations] nvarchar(2000) NOT NULL,
        [ArtifactFilePath] nvarchar(500) NOT NULL,
        [ArtifactChecksum] nvarchar(128) NOT NULL,
        [SerializedPayloadJson] nvarchar(max) NOT NULL,
        CONSTRAINT [PK_MlModelArtifacts] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_MlModelArtifacts_Users_TrainedByUserId] FOREIGN KEY ([TrainedByUserId]) REFERENCES [Users] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE TABLE [Reports] (
        [Id] int NOT NULL IDENTITY,
        [FocalPersonId] int NOT NULL,
        [FocalPersonName] nvarchar(250) NOT NULL,
        [Sector] nvarchar(150) NOT NULL,
        [Period] nvarchar(64) NOT NULL,
        [Type] nvarchar(32) NOT NULL,
        [TotalClients] int NOT NULL,
        [TotalServiceHours] float NOT NULL,
        [ClosedCases] int NOT NULL,
        [OverallRemarks] nvarchar(max) NOT NULL,
        [Status] nvarchar(50) NOT NULL,
        [CreatedAt] datetime2 NOT NULL,
        [UpdatedAt] datetime2 NOT NULL,
        [SubmittedAt] datetime2 NULL,
        [ApprovedAt] datetime2 NULL,
        [ApprovedById] int NULL,
        [ApprovedByName] nvarchar(250) NULL,
        CONSTRAINT [PK_Reports] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_Reports_Users_ApprovedById] FOREIGN KEY ([ApprovedById]) REFERENCES [Users] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_Reports_Users_FocalPersonId] FOREIGN KEY ([FocalPersonId]) REFERENCES [Users] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE TABLE [SectorAssignments] (
        [Id] int NOT NULL IDENTITY,
        [UserId] int NOT NULL,
        [Sector] nvarchar(150) NOT NULL,
        [PreviousSector] nvarchar(150) NULL,
        [AssignedById] int NOT NULL,
        [AssignedByName] nvarchar(250) NOT NULL,
        [AssignedAt] datetime2 NOT NULL,
        [IsCurrent] bit NOT NULL,
        CONSTRAINT [PK_SectorAssignments] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_SectorAssignments_Users_AssignedById] FOREIGN KEY ([AssignedById]) REFERENCES [Users] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_SectorAssignments_Users_UserId] FOREIGN KEY ([UserId]) REFERENCES [Users] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE TABLE [CaseStatusHistory] (
        [Id] int NOT NULL IDENTITY,
        [ClientId] int NOT NULL,
        [FromStatus] nvarchar(50) NULL,
        [ToStatus] nvarchar(50) NOT NULL,
        [ChangedById] int NOT NULL,
        [ChangedByName] nvarchar(250) NOT NULL,
        [ChangedAt] datetime2 NOT NULL,
        [Note] nvarchar(1000) NOT NULL,
        CONSTRAINT [PK_CaseStatusHistory] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_CaseStatusHistory_Clients_ClientId] FOREIGN KEY ([ClientId]) REFERENCES [Clients] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_CaseStatusHistory_Users_ChangedById] FOREIGN KEY ([ChangedById]) REFERENCES [Users] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE TABLE [Communications] (
        [Id] int NOT NULL IDENTITY,
        [ClientId] int NOT NULL,
        [Date] date NOT NULL,
        [Type] nvarchar(32) NOT NULL,
        [Notes] nvarchar(2000) NOT NULL,
        [RecordedById] int NOT NULL,
        [RecordedByName] nvarchar(250) NOT NULL,
        [CreatedAt] datetime2 NOT NULL,
        CONSTRAINT [PK_Communications] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_Communications_Clients_ClientId] FOREIGN KEY ([ClientId]) REFERENCES [Clients] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_Communications_Users_RecordedById] FOREIGN KEY ([RecordedById]) REFERENCES [Users] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE TABLE [Documents] (
        [Id] int NOT NULL IDENTITY,
        [ClientId] int NOT NULL,
        [Name] nvarchar(250) NOT NULL,
        [IsComplete] bit NOT NULL,
        [UpdatedAt] datetime2 NULL,
        [UpdatedByName] nvarchar(250) NULL,
        CONSTRAINT [PK_Documents] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_Documents_Clients_ClientId] FOREIGN KEY ([ClientId]) REFERENCES [Clients] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE TABLE [IntakeForms] (
        [Id] int NOT NULL IDENTITY,
        [ClientId] int NOT NULL,
        [IntakeCode] nvarchar(64) NOT NULL,
        [Status] nvarchar(50) NOT NULL,
        [IsCompleted] bit NOT NULL,
        [CompletedAt] datetime2 NULL,
        [SubmittedAt] datetime2 NULL,
        [ReviewedAt] datetime2 NULL,
        [ReviewedById] int NULL,
        [ReviewedByName] nvarchar(250) NULL,
        [EncodedByUserId] int NULL,
        [EncodedByName] nvarchar(250) NOT NULL,
        [UpdatedAt] datetime2 NOT NULL,
        [Visit] nvarchar(max) NOT NULL,
        [Information] nvarchar(max) NOT NULL,
        [Beneficiary] nvarchar(max) NOT NULL,
        [Purpose] nvarchar(max) NOT NULL,
        [Income] nvarchar(max) NOT NULL,
        [Budget] nvarchar(max) NOT NULL,
        [Crisis] nvarchar(max) NOT NULL,
        [Support] nvarchar(max) NOT NULL,
        [External] nvarchar(max) NOT NULL,
        [SelfHelp] nvarchar(max) NOT NULL,
        [Risks] nvarchar(max) NOT NULL,
        [SectorClass] nvarchar(max) NOT NULL,
        [Assessment] nvarchar(max) NOT NULL,
        [Plan] nvarchar(max) NOT NULL,
        [Consent] nvarchar(max) NOT NULL,
        [PreviousAidEntries] nvarchar(max) NOT NULL,
        [AssistanceEntries] nvarchar(max) NOT NULL,
        [SixMonthIncomes] nvarchar(max) NOT NULL,
        CONSTRAINT [PK_IntakeForms] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_IntakeForms_Clients_ClientId] FOREIGN KEY ([ClientId]) REFERENCES [Clients] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE TABLE [AnalyticsPredictions] (
        [Id] int NOT NULL IDENTITY,
        [ModelArtifactId] int NOT NULL,
        [PredictionKind] nvarchar(100) NOT NULL,
        [ForecastHorizon] nvarchar(64) NOT NULL,
        [ForecastPeriodLabel] nvarchar(100) NOT NULL,
        [PredictedAtUtc] datetime2 NOT NULL,
        [ArtifactVersion] nvarchar(64) NOT NULL,
        [FeatureSchemaVersion] nvarchar(64) NOT NULL,
        [RecommendationRuleVersion] nvarchar(100) NOT NULL,
        [IsDemonstration] bit NOT NULL,
        [GeneratedByUserId] int NULL,
        [OutputSummaryJson] nvarchar(max) NOT NULL,
        CONSTRAINT [PK_AnalyticsPredictions] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_AnalyticsPredictions_MlModelArtifacts_ModelArtifactId] FOREIGN KEY ([ModelArtifactId]) REFERENCES [MlModelArtifacts] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_AnalyticsPredictions_Users_GeneratedByUserId] FOREIGN KEY ([GeneratedByUserId]) REFERENCES [Users] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE TABLE [ReportClients] (
        [Id] int NOT NULL IDENTITY,
        [ReportId] int NOT NULL,
        [SourceClientId] int NOT NULL,
        [ClientName] nvarchar(350) NOT NULL,
        [Sector] nvarchar(150) NOT NULL,
        [Concern] nvarchar(500) NOT NULL,
        [StatusAtSubmission] nvarchar(50) NOT NULL,
        [RegisteredDate] date NOT NULL,
        [ServiceHours] float NOT NULL,
        [Remarks] nvarchar(max) NOT NULL,
        CONSTRAINT [PK_ReportClients] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_ReportClients_Clients_SourceClientId] FOREIGN KEY ([SourceClientId]) REFERENCES [Clients] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_ReportClients_Reports_ReportId] FOREIGN KEY ([ReportId]) REFERENCES [Reports] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE TABLE [FamilyMembers] (
        [Id] int NOT NULL IDENTITY,
        [IntakeFormId] int NOT NULL,
        [SortOrder] int NOT NULL,
        [Name] nvarchar(250) NOT NULL,
        [Relationship] nvarchar(100) NOT NULL,
        [Age] int NULL,
        [Occupation] nvarchar(150) NOT NULL,
        [Income] decimal(18,2) NULL,
        CONSTRAINT [PK_FamilyMembers] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_FamilyMembers_IntakeForms_IntakeFormId] FOREIGN KEY ([IntakeFormId]) REFERENCES [IntakeForms] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE TABLE [IncomeSources] (
        [Id] int NOT NULL IDENTITY,
        [IntakeFormId] int NOT NULL,
        [SortOrder] int NOT NULL,
        [Source] nvarchar(200) NOT NULL,
        [Amount] decimal(18,2) NULL,
        CONSTRAINT [PK_IncomeSources] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_IncomeSources_IntakeForms_IntakeFormId] FOREIGN KEY ([IntakeFormId]) REFERENCES [IntakeForms] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE TABLE [Referrals] (
        [Id] int NOT NULL IDENTITY,
        [ClientId] int NOT NULL,
        [IntakeFormId] int NULL,
        [ReceivingOffice] nvarchar(200) NOT NULL,
        [ReferralDate] date NOT NULL,
        [Notes] nvarchar(2000) NOT NULL,
        [CreatedById] int NOT NULL,
        [CreatedByName] nvarchar(250) NOT NULL,
        [CreatedAt] datetime2 NOT NULL,
        CONSTRAINT [PK_Referrals] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_Referrals_Clients_ClientId] FOREIGN KEY ([ClientId]) REFERENCES [Clients] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_Referrals_IntakeForms_IntakeFormId] FOREIGN KEY ([IntakeFormId]) REFERENCES [IntakeForms] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_Referrals_Users_CreatedById] FOREIGN KEY ([CreatedById]) REFERENCES [Users] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_AnalyticsPredictions_GeneratedByUserId] ON [AnalyticsPredictions] ([GeneratedByUserId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_AnalyticsPredictions_ModelArtifactId] ON [AnalyticsPredictions] ([ModelArtifactId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_AnalyticsPredictions_PredictedAtUtc] ON [AnalyticsPredictions] ([PredictedAtUtc]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_AuditEntries_Action] ON [AuditEntries] ([Action]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_AuditEntries_ClientId] ON [AuditEntries] ([ClientId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_AuditEntries_EntityType_EntityId] ON [AuditEntries] ([EntityType], [EntityId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_AuditEntries_Timestamp] ON [AuditEntries] ([Timestamp]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_AuditEntries_UserId] ON [AuditEntries] ([UserId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_CaseStatusHistory_ChangedById] ON [CaseStatusHistory] ([ChangedById]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_CaseStatusHistory_ClientId] ON [CaseStatusHistory] ([ClientId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_Clients_AssignedFocalPersonId] ON [Clients] ([AssignedFocalPersonId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_Clients_FirstName_LastName] ON [Clients] ([FirstName], [LastName]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [IX_Clients_Pcn] ON [Clients] ([Pcn]) WHERE [Pcn] <> N''''');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_Clients_RegisteredDate] ON [Clients] ([RegisteredDate]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_Clients_Sector] ON [Clients] ([Sector]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_Clients_Status] ON [Clients] ([Status]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_Communications_ClientId] ON [Communications] ([ClientId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_Communications_RecordedById] ON [Communications] ([RecordedById]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_Documents_ClientId] ON [Documents] ([ClientId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_FamilyMembers_IntakeFormId] ON [FamilyMembers] ([IntakeFormId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_IncomeSources_IntakeFormId] ON [IncomeSources] ([IntakeFormId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_IntakeForms_ClientId] ON [IntakeForms] ([ClientId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [IX_IntakeForms_IntakeCode] ON [IntakeForms] ([IntakeCode]) WHERE [IntakeCode] <> N''''');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_IntakeForms_Status] ON [IntakeForms] ([Status]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_MlModelArtifacts_ModelKey_IsActive] ON [MlModelArtifacts] ([ModelKey], [IsActive]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_MlModelArtifacts_TrainedByUserId] ON [MlModelArtifacts] ([TrainedByUserId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_Referrals_ClientId] ON [Referrals] ([ClientId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_Referrals_CreatedById] ON [Referrals] ([CreatedById]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_Referrals_IntakeFormId] ON [Referrals] ([IntakeFormId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_ReportClients_ReportId] ON [ReportClients] ([ReportId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_ReportClients_SourceClientId] ON [ReportClients] ([SourceClientId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_Reports_ApprovedById] ON [Reports] ([ApprovedById]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_Reports_FocalPersonId] ON [Reports] ([FocalPersonId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE UNIQUE INDEX [IX_Reports_FocalPersonId_Period] ON [Reports] ([FocalPersonId], [Period]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_Reports_Status_Type] ON [Reports] ([Status], [Type]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_SectorAssignments_AssignedById] ON [SectorAssignments] ([AssignedById]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_SectorAssignments_UserId_IsCurrent] ON [SectorAssignments] ([UserId], [IsCurrent]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    CREATE UNIQUE INDEX [IX_Users_Email] ON [Users] ([Email]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [IX_Users_StaffId] ON [Users] ([StaffId]) WHERE [StaffId] <> N''''');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [IX_Users_Username] ON [Users] ([Username]) WHERE [Username] <> N''''');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219092716_InitialSqlServer'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261219092716_InitialSqlServer', N'10.0.9');
END;

COMMIT;
GO

BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219110021_BCryptRolesAndPrefixedKeys'
)
BEGIN
    SET XACT_ABORT ON; SET QUOTED_IDENTIFIER ON; SET ANSI_NULLS ON;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219110021_BCryptRolesAndPrefixedKeys'
)
BEGIN
    EXEC sp_executesql N'IF EXISTS (
        SELECT 1 FROM [dbo].[Users]
        WHERE LOWER(LTRIM(RTRIM(COALESCE([Role], N'''')))) NOT IN (N''administrator'', N''focalperson'', N''focal person'')
    )
        THROW 51001, N''Migration aborted: unrecognized User Role encountered in dbo.Users. Only Administrator and Focal Person are permitted.'', 1;

    IF EXISTS (SELECT 1 FROM [dbo].[Users] WHERE LEN([PasswordHash]) > 255)
        THROW 51002, N''Migration aborted: existing PasswordHash length exceeds NVARCHAR(255).'', 1;

    IF EXISTS (
        SELECT 1 FROM [dbo].[ReportClients]
        GROUP BY [ReportId], [SourceClientId]
        HAVING COUNT(*) > 1
    )
        THROW 51003, N''Migration aborted: duplicate (ReportId, SourceClientId) pairs detected in dbo.ReportClients.'', 1;

    IF EXISTS (
        SELECT 1 FROM [dbo].[IntakeForms] i
        WHERE i.[ReviewedById] IS NOT NULL
          AND NOT EXISTS (SELECT 1 FROM [dbo].[Users] u WHERE u.[Id] = i.[ReviewedById])
    )
        THROW 51004, N''Migration aborted: orphaned IntakeForms.ReviewedById detected.'', 1;

    IF EXISTS (
        SELECT 1 FROM [dbo].[IntakeForms] i
        WHERE i.[EncodedByUserId] IS NOT NULL
          AND NOT EXISTS (SELECT 1 FROM [dbo].[Users] u WHERE u.[Id] = i.[EncodedByUserId])
    )
        THROW 51005, N''Migration aborted: orphaned IntakeForms.EncodedByUserId detected.'', 1;

    IF OBJECT_ID(N''[dbo].[Roles]'', N''U'') IS NULL
    BEGIN
        CREATE TABLE [dbo].[Roles] (
            [RoleId] varchar(32) NOT NULL,
            [RoleName] nvarchar(50) NOT NULL,
            [Description] nvarchar(255) NULL,
            [CreatedAt] datetime2 NOT NULL,
            CONSTRAINT [PK_Roles] PRIMARY KEY ([RoleId])
        );
    END;

    IF NOT EXISTS (SELECT 1 FROM [dbo].[Roles] WHERE [RoleId] = ''R00001'')
    BEGIN
        INSERT INTO [dbo].[Roles] ([RoleId], [RoleName], [Description], [CreatedAt])
        VALUES (
            ''R00001'',
            N''Administrator'',
            N''System administrator overseeing user management, intake review, consolidated reporting, decision support analytics, and audit oversight.'',
            ''2025-01-01T00:00:00.0000000''
        );
    END;

    IF NOT EXISTS (SELECT 1 FROM [dbo].[Roles] WHERE [RoleId] = ''R00002'')
    BEGIN
        INSERT INTO [dbo].[Roles] ([RoleId], [RoleName], [Description], [CreatedAt])
        VALUES (
            ''R00002'',
            N''Focal Person'',
            N''CBSS focal person assigned to a DSWD target sector managing client intake, document verification, case monitoring, referrals, and accomplishment reports.'',
            ''2025-01-01T00:00:00.0000000''
        );
    END;

    IF OBJECT_ID(N''[dbo].[__UnaMigMap_Req123]'', N''U'') IS NOT NULL
        DROP TABLE [dbo].[__UnaMigMap_Req123];

    CREATE TABLE [dbo].[__UnaMigMap_Req123] (
        [TableName] varchar(64) NOT NULL,
        [OldIntId] int NULL,
        [OldGuidId] uniqueidentifier NULL,
        [SeqNumber] bigint NOT NULL,
        [NewPrefixedId] varchar(32) NOT NULL
    );

    INSERT INTO [dbo].[__UnaMigMap_Req123] ([TableName], [OldIntId], [OldGuidId], [SeqNumber], [NewPrefixedId])
    SELECT ''Users'', [Id], NULL, CAST([Id] AS bigint),
        CASE WHEN [Id] < 100000 THEN ''U'' + RIGHT(''00000'' + CAST([Id] AS varchar(20)), 5) ELSE ''U'' + CAST([Id] AS varchar(20)) END
    FROM [dbo].[Users]
    UNION ALL
    SELECT ''SectorAssignments'', [Id], NULL, CAST([Id] AS bigint),
        CASE WHEN [Id] < 100000 THEN ''SA'' + RIGHT(''00000'' + CAST([Id] AS varchar(20)), 5) ELSE ''SA'' + CAST([Id] AS varchar(20)) END
    FROM [dbo].[SectorAssignments]
    UNION ALL
    SELECT ''Clients'', [Id], NULL, CAST([Id] AS bigint),
        CASE WHEN [Id] < 100000 THEN ''C'' + RIGHT(''00000'' + CAST([Id] AS varchar(20)), 5) ELSE ''C'' + CAST([Id] AS varchar(20)) END
    FROM [dbo].[Clients]
    UNION ALL
    SELECT ''Documents'', [Id], NULL, CAST([Id] AS bigint),
        CASE WHEN [Id] < 100000 THEN ''D'' + RIGHT(''00000'' + CAST([Id] AS varchar(20)), 5) ELSE ''D'' + CAST([Id] AS varchar(20)) END
    FROM [dbo].[Documents]
    UNION ALL
    SELECT ''IntakeForms'', [Id], NULL, CAST([Id] AS bigint),
        CASE WHEN [Id] < 100000 THEN ''IF'' + RIGHT(''00000'' + CAST([Id] AS varchar(20)), 5) ELSE ''IF'' + CAST([Id] AS varchar(20)) END
    FROM [dbo].[IntakeForms]
    UNION ALL
    SELECT ''FamilyMembers'', [Id], NULL, CAST([Id] AS bigint),
        CASE WHEN [Id] < 100000 THEN ''FM'' + RIGHT(''00000'' + CAST([Id] AS varchar(20)), 5) ELSE ''FM'' + CAST([Id] AS varchar(20)) END
    FROM [dbo].[FamilyMembers]
    UNION ALL
    SELECT ''IncomeSources'', [Id], NULL, CAST([Id] AS bigint),
        CASE WHEN [Id] < 100000 THEN ''IS'' + RIGHT(''00000'' + CAST([Id] AS varchar(20)), 5) ELSE ''IS'' + CAST([Id] AS varchar(20)) END
    FROM [dbo].[IncomeSources]
    UNION ALL
    SELECT ''Communications'', [Id], NULL, CAST([Id] AS bigint),
        CASE WHEN [Id] < 100000 THEN ''COM'' + RIGHT(''00000'' + CAST([Id] AS varchar(20)), 5) ELSE ''COM'' + CAST([Id] AS varchar(20)) END
    FROM [dbo].[Communications]
    UNION ALL
    SELECT ''Referrals'', [Id], NULL, CAST([Id] AS bigint),
        CASE WHEN [Id] < 100000 THEN ''RF'' + RIGHT(''00000'' + CAST([Id] AS varchar(20)), 5) ELSE ''RF'' + CAST([Id] AS varchar(20)) END
    FROM [dbo].[Referrals]
    UNION ALL
    SELECT ''CaseStatusHistory'', [Id], NULL, CAST([Id] AS bigint),
        CASE WHEN [Id] < 100000 THEN ''CSH'' + RIGHT(''00000'' + CAST([Id] AS varchar(20)), 5) ELSE ''CSH'' + CAST([Id] AS varchar(20)) END
    FROM [dbo].[CaseStatusHistory]
    UNION ALL
    SELECT ''Reports'', [Id], NULL, CAST([Id] AS bigint),
        CASE WHEN [Id] < 100000 THEN ''RP'' + RIGHT(''00000'' + CAST([Id] AS varchar(20)), 5) ELSE ''RP'' + CAST([Id] AS varchar(20)) END
    FROM [dbo].[Reports]
    UNION ALL
    SELECT ''ReportClients'', [Id], NULL, CAST([Id] AS bigint),
        CASE WHEN [Id] < 100000 THEN ''RC'' + RIGHT(''00000'' + CAST([Id] AS varchar(20)), 5) ELSE ''RC'' + CAST([Id] AS varchar(20)) END
    FROM [dbo].[ReportClients]
    UNION ALL
    SELECT ''MlModelArtifacts'', [Id], NULL, CAST([Id] AS bigint),
        CASE WHEN [Id] < 100000 THEN ''MMA'' + RIGHT(''00000'' + CAST([Id] AS varchar(20)), 5) ELSE ''MMA'' + CAST([Id] AS varchar(20)) END
    FROM [dbo].[MlModelArtifacts]
    UNION ALL
    SELECT ''AnalyticsPredictions'', [Id], NULL, CAST([Id] AS bigint),
        CASE WHEN [Id] < 100000 THEN ''AP'' + RIGHT(''00000'' + CAST([Id] AS varchar(20)), 5) ELSE ''AP'' + CAST([Id] AS varchar(20)) END
    FROM [dbo].[AnalyticsPredictions]
    UNION ALL
    SELECT ''AuditEntries'', NULL, [Id], rn,
        CASE WHEN rn < 100000 THEN ''AU'' + RIGHT(''00000'' + CAST(rn AS varchar(20)), 5) ELSE ''AU'' + CAST(rn AS varchar(20)) END
    FROM (
        SELECT [Id], ROW_NUMBER() OVER (ORDER BY [Timestamp], [Id]) AS rn
        FROM [dbo].[AuditEntries]
    ) AS a;

    CREATE INDEX [IX___UnaMigMap_Int] ON [dbo].[__UnaMigMap_Req123] ([TableName], [OldIntId]);
    CREATE INDEX [IX___UnaMigMap_Guid] ON [dbo].[__UnaMigMap_Req123] ([TableName], [OldGuidId]);';
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219110021_BCryptRolesAndPrefixedKeys'
)
BEGIN
    EXEC sp_executesql N'CREATE TABLE [dbo].[Users_New] (
        [Id] varchar(32) NOT NULL,
        [StaffId] nvarchar(32) NOT NULL,
        [Username] nvarchar(64) NOT NULL,
        [FirstName] nvarchar(100) NOT NULL,
        [MiddleName] nvarchar(100) NOT NULL,
        [LastName] nvarchar(100) NOT NULL,
        [Suffix] nvarchar(30) NOT NULL,
        [Name] nvarchar(350) NOT NULL,
        [Email] nvarchar(200) NOT NULL,
        [ContactNumber] nvarchar(32) NOT NULL,
        [PasswordHash] nvarchar(255) NOT NULL,
        [RoleId] varchar(32) NOT NULL,
        [Position] nvarchar(150) NOT NULL,
        [Sector] nvarchar(150) NULL,
        [IsActive] bit NOT NULL,
        [RequiresPasswordChange] bit NOT NULL,
        [LastLoginAt] datetime2 NULL,
        [PasswordChangedAt] datetime2 NULL,
        [DeactivatedAt] datetime2 NULL,
        [SessionVersion] int NOT NULL,
        [CreatedAt] datetime2 NOT NULL,
        CONSTRAINT [PK_Users_New] PRIMARY KEY ([Id])
    );

    CREATE TABLE [dbo].[SectorAssignments_New] (
        [Id] varchar(32) NOT NULL,
        [UserId] varchar(32) NOT NULL,
        [Sector] nvarchar(150) NOT NULL,
        [PreviousSector] nvarchar(150) NULL,
        [AssignedById] varchar(32) NOT NULL,
        [AssignedByName] nvarchar(250) NOT NULL,
        [AssignedAt] datetime2 NOT NULL,
        [IsCurrent] bit NOT NULL,
        CONSTRAINT [PK_SectorAssignments_New] PRIMARY KEY ([Id])
    );

    CREATE TABLE [dbo].[Clients_New] (
        [Id] varchar(32) NOT NULL,
        [Pcn] nvarchar(64) NOT NULL,
        [FirstName] nvarchar(100) NOT NULL,
        [MiddleName] nvarchar(100) NOT NULL,
        [LastName] nvarchar(100) NOT NULL,
        [Extension] nvarchar(30) NOT NULL,
        [FullName] nvarchar(350) NOT NULL,
        [DateOfBirth] date NULL,
        [BirthdateUnknown] bit NOT NULL,
        [Age] int NOT NULL,
        [Sex] nvarchar(20) NOT NULL,
        [CivilStatus] nvarchar(30) NOT NULL,
        [Address] nvarchar(500) NOT NULL,
        [HouseNumberStreet] nvarchar(200) NOT NULL,
        [Barangay] nvarchar(150) NOT NULL,
        [CityMunicipality] nvarchar(150) NOT NULL,
        [ProvinceDistrict] nvarchar(150) NOT NULL,
        [Region] nvarchar(100) NOT NULL,
        [ContactNumber] nvarchar(32) NOT NULL,
        [Sector] nvarchar(150) NOT NULL,
        [Concern] nvarchar(500) NOT NULL,
        [RegisteredDate] date NOT NULL,
        [AssignedFocalPersonId] varchar(32) NOT NULL,
        [Status] nvarchar(50) NOT NULL,
        [ConfirmedDate] date NULL,
        [ClosedDate] date NULL,
        [CaseNotes] nvarchar(max) NOT NULL,
        [ServiceHours] float NOT NULL,
        [AccomplishmentRemarks] nvarchar(max) NOT NULL,
        [RepresentativeName] nvarchar(250) NOT NULL,
        [CreatedAt] datetime2 NOT NULL,
        CONSTRAINT [PK_Clients_New] PRIMARY KEY ([Id])
    );

    CREATE TABLE [dbo].[Documents_New] (
        [Id] varchar(32) NOT NULL,
        [ClientId] varchar(32) NOT NULL,
        [Name] nvarchar(250) NOT NULL,
        [IsComplete] bit NOT NULL,
        [UpdatedAt] datetime2 NULL,
        [UpdatedByName] nvarchar(250) NULL,
        CONSTRAINT [PK_Documents_New] PRIMARY KEY ([Id])
    );

    CREATE TABLE [dbo].[IntakeForms_New] (
        [Id] varchar(32) NOT NULL,
        [ClientId] varchar(32) NOT NULL,
        [IntakeCode] nvarchar(64) NOT NULL,
        [Status] nvarchar(50) NOT NULL,
        [IsCompleted] bit NOT NULL,
        [CompletedAt] datetime2 NULL,
        [SubmittedAt] datetime2 NULL,
        [ReviewedAt] datetime2 NULL,
        [ReviewedById] varchar(32) NULL,
        [ReviewedByName] nvarchar(250) NULL,
        [EncodedByUserId] varchar(32) NULL,
        [EncodedByName] nvarchar(250) NOT NULL,
        [UpdatedAt] datetime2 NOT NULL,
        [Visit] nvarchar(max) NOT NULL,
        [Information] nvarchar(max) NOT NULL,
        [Beneficiary] nvarchar(max) NOT NULL,
        [Purpose] nvarchar(max) NOT NULL,
        [Income] nvarchar(max) NOT NULL,
        [Budget] nvarchar(max) NOT NULL,
        [Crisis] nvarchar(max) NOT NULL,
        [Support] nvarchar(max) NOT NULL,
        [External] nvarchar(max) NOT NULL,
        [SelfHelp] nvarchar(max) NOT NULL,
        [Risks] nvarchar(max) NOT NULL,
        [SectorClass] nvarchar(max) NOT NULL,
        [Assessment] nvarchar(max) NOT NULL,
        [Plan] nvarchar(max) NOT NULL,
        [Consent] nvarchar(max) NOT NULL,
        [PreviousAidEntries] nvarchar(max) NOT NULL,
        [AssistanceEntries] nvarchar(max) NOT NULL,
        [SixMonthIncomes] nvarchar(max) NOT NULL,
        CONSTRAINT [PK_IntakeForms_New] PRIMARY KEY ([Id])
    );

    CREATE TABLE [dbo].[FamilyMembers_New] (
        [Id] varchar(32) NOT NULL,
        [IntakeFormId] varchar(32) NOT NULL,
        [SortOrder] int NOT NULL,
        [Name] nvarchar(250) NOT NULL,
        [Relationship] nvarchar(100) NOT NULL,
        [Age] int NULL,
        [Occupation] nvarchar(150) NOT NULL,
        [Income] decimal(18,2) NULL,
        CONSTRAINT [PK_FamilyMembers_New] PRIMARY KEY ([Id])
    );

    CREATE TABLE [dbo].[IncomeSources_New] (
        [Id] varchar(32) NOT NULL,
        [IntakeFormId] varchar(32) NOT NULL,
        [SortOrder] int NOT NULL,
        [Source] nvarchar(200) NOT NULL,
        [Amount] decimal(18,2) NULL,
        CONSTRAINT [PK_IncomeSources_New] PRIMARY KEY ([Id])
    );

    CREATE TABLE [dbo].[Communications_New] (
        [Id] varchar(32) NOT NULL,
        [ClientId] varchar(32) NOT NULL,
        [Date] date NOT NULL,
        [Type] nvarchar(32) NOT NULL,
        [Notes] nvarchar(2000) NOT NULL,
        [RecordedById] varchar(32) NOT NULL,
        [RecordedByName] nvarchar(250) NOT NULL,
        [CreatedAt] datetime2 NOT NULL,
        CONSTRAINT [PK_Communications_New] PRIMARY KEY ([Id])
    );

    CREATE TABLE [dbo].[Referrals_New] (
        [Id] varchar(32) NOT NULL,
        [ClientId] varchar(32) NOT NULL,
        [IntakeFormId] varchar(32) NULL,
        [ReceivingOffice] nvarchar(200) NOT NULL,
        [ReferralDate] date NOT NULL,
        [Notes] nvarchar(2000) NOT NULL,
        [CreatedById] varchar(32) NOT NULL,
        [CreatedByName] nvarchar(250) NOT NULL,
        [CreatedAt] datetime2 NOT NULL,
        CONSTRAINT [PK_Referrals_New] PRIMARY KEY ([Id])
    );

    CREATE TABLE [dbo].[CaseStatusHistory_New] (
        [Id] varchar(32) NOT NULL,
        [ClientId] varchar(32) NOT NULL,
        [FromStatus] nvarchar(50) NULL,
        [ToStatus] nvarchar(50) NOT NULL,
        [ChangedById] varchar(32) NOT NULL,
        [ChangedByName] nvarchar(250) NOT NULL,
        [ChangedAt] datetime2 NOT NULL,
        [Note] nvarchar(1000) NOT NULL,
        CONSTRAINT [PK_CaseStatusHistory_New] PRIMARY KEY ([Id])
    );

    CREATE TABLE [dbo].[Reports_New] (
        [Id] varchar(32) NOT NULL,
        [FocalPersonId] varchar(32) NOT NULL,
        [FocalPersonName] nvarchar(250) NOT NULL,
        [Sector] nvarchar(150) NOT NULL,
        [Period] nvarchar(64) NOT NULL,
        [Type] nvarchar(32) NOT NULL,
        [TotalClients] int NOT NULL,
        [TotalServiceHours] float NOT NULL,
        [ClosedCases] int NOT NULL,
        [OverallRemarks] nvarchar(max) NOT NULL,
        [Status] nvarchar(50) NOT NULL,
        [CreatedAt] datetime2 NOT NULL,
        [UpdatedAt] datetime2 NOT NULL,
        [SubmittedAt] datetime2 NULL,
        [ApprovedAt] datetime2 NULL,
        [ApprovedById] varchar(32) NULL,
        [ApprovedByName] nvarchar(250) NULL,
        CONSTRAINT [PK_Reports_New] PRIMARY KEY ([Id])
    );

    CREATE TABLE [dbo].[ReportClients_New] (
        [Id] varchar(32) NOT NULL,
        [ReportId] varchar(32) NOT NULL,
        [SourceClientId] varchar(32) NOT NULL,
        [ClientName] nvarchar(350) NOT NULL,
        [Sector] nvarchar(150) NOT NULL,
        [Concern] nvarchar(500) NOT NULL,
        [StatusAtSubmission] nvarchar(50) NOT NULL,
        [RegisteredDate] date NOT NULL,
        [ServiceHours] float NOT NULL,
        [Remarks] nvarchar(max) NOT NULL,
        CONSTRAINT [PK_ReportClients_New] PRIMARY KEY ([Id])
    );

    CREATE TABLE [dbo].[MlModelArtifacts_New] (
        [Id] varchar(32) NOT NULL,
        [ModelKey] nvarchar(100) NOT NULL,
        [ModelName] nvarchar(200) NOT NULL,
        [Algorithm] nvarchar(100) NOT NULL,
        [TargetVariable] nvarchar(100) NOT NULL,
        [FeatureSchemaVersion] nvarchar(64) NOT NULL,
        [ArtifactVersion] nvarchar(64) NOT NULL,
        [DatasetSource] nvarchar(200) NOT NULL,
        [DatasetVersion] nvarchar(64) NOT NULL,
        [ValidationStatus] nvarchar(64) NOT NULL,
        [IsActive] bit NOT NULL,
        [TrainedAtUtc] datetime2 NOT NULL,
        [TrainedByUserId] varchar(32) NULL,
        [TrainedByName] nvarchar(250) NOT NULL,
        [TrainingRecordCount] int NOT NULL,
        [TestingRecordCount] int NOT NULL,
        [RandomSeed] int NULL,
        [ParametersJson] nvarchar(max) NOT NULL,
        [BaselineSummary] nvarchar(1000) NOT NULL,
        [EvaluationMetricsJson] nvarchar(max) NOT NULL,
        [KnownLimitations] nvarchar(2000) NOT NULL,
        [ArtifactFilePath] nvarchar(500) NOT NULL,
        [ArtifactChecksum] nvarchar(128) NOT NULL,
        [SerializedPayloadJson] nvarchar(max) NOT NULL,
        CONSTRAINT [PK_MlModelArtifacts_New] PRIMARY KEY ([Id])
    );

    CREATE TABLE [dbo].[AnalyticsPredictions_New] (
        [Id] varchar(32) NOT NULL,
        [ModelArtifactId] varchar(32) NOT NULL,
        [PredictionKind] nvarchar(100) NOT NULL,
        [ForecastHorizon] nvarchar(64) NOT NULL,
        [ForecastPeriodLabel] nvarchar(100) NOT NULL,
        [PredictedAtUtc] datetime2 NOT NULL,
        [ArtifactVersion] nvarchar(64) NOT NULL,
        [FeatureSchemaVersion] nvarchar(64) NOT NULL,
        [RecommendationRuleVersion] nvarchar(100) NOT NULL,
        [IsDemonstration] bit NOT NULL,
        [GeneratedByUserId] varchar(32) NULL,
        [OutputSummaryJson] nvarchar(max) NOT NULL,
        CONSTRAINT [PK_AnalyticsPredictions_New] PRIMARY KEY ([Id])
    );

    CREATE TABLE [dbo].[AuditEntries_New] (
        [Id] varchar(32) NOT NULL,
        [Timestamp] datetime2 NOT NULL,
        [UserId] varchar(32) NULL,
        [UserName] nvarchar(250) NOT NULL,
        [Role] nvarchar(50) NOT NULL,
        [Action] nvarchar(100) NOT NULL,
        [EntityType] nvarchar(64) NOT NULL,
        [EntityId] nvarchar(128) NOT NULL,
        [Description] nvarchar(max) NOT NULL,
        [ClientId] varchar(32) NULL,
        [PreviousState] nvarchar(max) NULL,
        [NewState] nvarchar(max) NULL,
        CONSTRAINT [PK_AuditEntries_New] PRIMARY KEY ([Id])
    );';
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219110021_BCryptRolesAndPrefixedKeys'
)
BEGIN
    EXEC sp_executesql N'INSERT INTO [dbo].[Users_New] (
        [Id],[StaffId],[Username],[FirstName],[MiddleName],[LastName],[Suffix],[Name],[Email],
        [ContactNumber],[PasswordHash],[RoleId],[Position],[Sector],[IsActive],[RequiresPasswordChange],
        [LastLoginAt],[PasswordChangedAt],[DeactivatedAt],[SessionVersion],[CreatedAt])
    SELECT
        m.[NewPrefixedId], u.[StaffId], u.[Username], u.[FirstName], u.[MiddleName], u.[LastName], u.[Suffix], u.[Name], u.[Email],
        u.[ContactNumber], u.[PasswordHash],
        CASE WHEN LOWER(LTRIM(RTRIM(u.[Role]))) = N''administrator'' THEN ''R00001'' ELSE ''R00002'' END,
        u.[Position], u.[Sector], u.[IsActive], u.[RequiresPasswordChange],
        u.[LastLoginAt], u.[PasswordChangedAt], u.[DeactivatedAt], u.[SessionVersion], u.[CreatedAt]
    FROM [dbo].[Users] u
    INNER JOIN [dbo].[__UnaMigMap_Req123] m ON m.[TableName] = ''Users'' AND m.[OldIntId] = u.[Id];

    INSERT INTO [dbo].[SectorAssignments_New] (
        [Id],[UserId],[Sector],[PreviousSector],[AssignedById],[AssignedByName],[AssignedAt],[IsCurrent])
    SELECT
        mId.[NewPrefixedId], mU.[NewPrefixedId], s.[Sector], s.[PreviousSector], mBy.[NewPrefixedId],
        s.[AssignedByName], s.[AssignedAt], s.[IsCurrent]
    FROM [dbo].[SectorAssignments] s
    INNER JOIN [dbo].[__UnaMigMap_Req123] mId ON mId.[TableName] = ''SectorAssignments'' AND mId.[OldIntId] = s.[Id]
    INNER JOIN [dbo].[__UnaMigMap_Req123] mU ON mU.[TableName] = ''Users'' AND mU.[OldIntId] = s.[UserId]
    INNER JOIN [dbo].[__UnaMigMap_Req123] mBy ON mBy.[TableName] = ''Users'' AND mBy.[OldIntId] = s.[AssignedById];

    INSERT INTO [dbo].[Clients_New] (
        [Id],[Pcn],[FirstName],[MiddleName],[LastName],[Extension],[FullName],[DateOfBirth],[BirthdateUnknown],
        [Age],[Sex],[CivilStatus],[Address],[HouseNumberStreet],[Barangay],[CityMunicipality],[ProvinceDistrict],
        [Region],[ContactNumber],[Sector],[Concern],[RegisteredDate],[AssignedFocalPersonId],[Status],
        [ConfirmedDate],[ClosedDate],[CaseNotes],[ServiceHours],[AccomplishmentRemarks],[RepresentativeName],[CreatedAt])
    SELECT
        mC.[NewPrefixedId], c.[Pcn], c.[FirstName], c.[MiddleName], c.[LastName], c.[Extension], c.[FullName], c.[DateOfBirth], c.[BirthdateUnknown],
        c.[Age], c.[Sex], c.[CivilStatus], c.[Address], c.[HouseNumberStreet], c.[Barangay], c.[CityMunicipality], c.[ProvinceDistrict],
        c.[Region], c.[ContactNumber], c.[Sector], c.[Concern], c.[RegisteredDate], mF.[NewPrefixedId], c.[Status],
        c.[ConfirmedDate], c.[ClosedDate], c.[CaseNotes], c.[ServiceHours], c.[AccomplishmentRemarks], c.[RepresentativeName], c.[CreatedAt]
    FROM [dbo].[Clients] c
    INNER JOIN [dbo].[__UnaMigMap_Req123] mC ON mC.[TableName] = ''Clients'' AND mC.[OldIntId] = c.[Id]
    INNER JOIN [dbo].[__UnaMigMap_Req123] mF ON mF.[TableName] = ''Users'' AND mF.[OldIntId] = c.[AssignedFocalPersonId];

    INSERT INTO [dbo].[Documents_New] ([Id],[ClientId],[Name],[IsComplete],[UpdatedAt],[UpdatedByName])
    SELECT mD.[NewPrefixedId], mC.[NewPrefixedId], d.[Name], d.[IsComplete], d.[UpdatedAt], d.[UpdatedByName]
    FROM [dbo].[Documents] d
    INNER JOIN [dbo].[__UnaMigMap_Req123] mD ON mD.[TableName] = ''Documents'' AND mD.[OldIntId] = d.[Id]
    INNER JOIN [dbo].[__UnaMigMap_Req123] mC ON mC.[TableName] = ''Clients'' AND mC.[OldIntId] = d.[ClientId];

    INSERT INTO [dbo].[IntakeForms_New] (
        [Id],[ClientId],[IntakeCode],[Status],[IsCompleted],[CompletedAt],[SubmittedAt],[ReviewedAt],
        [ReviewedById],[ReviewedByName],[EncodedByUserId],[EncodedByName],[UpdatedAt],[Visit],[Information],
        [Beneficiary],[Purpose],[Income],[Budget],[Crisis],[Support],[External],[SelfHelp],[Risks],
        [SectorClass],[Assessment],[Plan],[Consent],[PreviousAidEntries],[AssistanceEntries],[SixMonthIncomes])
    SELECT
        mI.[NewPrefixedId], mC.[NewPrefixedId], i.[IntakeCode], i.[Status], i.[IsCompleted], i.[CompletedAt], i.[SubmittedAt], i.[ReviewedAt],
        mRev.[NewPrefixedId], i.[ReviewedByName], mEnc.[NewPrefixedId], i.[EncodedByName], i.[UpdatedAt],
        CASE
            WHEN ISJSON(i.[Visit]) = 1 AND TRY_CAST(JSON_VALUE(i.[Visit], N''$.LinkedFromVisitId'') AS int) IS NOT NULL
                THEN JSON_MODIFY(i.[Visit], N''$.LinkedFromVisitId'', COALESCE(
                    (SELECT [NewPrefixedId] FROM [dbo].[__UnaMigMap_Req123] WHERE [TableName] = ''IntakeForms'' AND [OldIntId] = TRY_CAST(JSON_VALUE(i.[Visit], N''$.LinkedFromVisitId'') AS int)),
                    JSON_VALUE(i.[Visit], N''$.LinkedFromVisitId'')))
            ELSE i.[Visit]
        END,
        i.[Information],
        i.[Beneficiary], i.[Purpose], i.[Income], i.[Budget], i.[Crisis], i.[Support], i.[External], i.[SelfHelp], i.[Risks],
        i.[SectorClass], i.[Assessment], i.[Plan], i.[Consent], i.[PreviousAidEntries], i.[AssistanceEntries], i.[SixMonthIncomes]
    FROM [dbo].[IntakeForms] i
    INNER JOIN [dbo].[__UnaMigMap_Req123] mI ON mI.[TableName] = ''IntakeForms'' AND mI.[OldIntId] = i.[Id]
    INNER JOIN [dbo].[__UnaMigMap_Req123] mC ON mC.[TableName] = ''Clients'' AND mC.[OldIntId] = i.[ClientId]
    LEFT JOIN [dbo].[__UnaMigMap_Req123] mRev ON mRev.[TableName] = ''Users'' AND mRev.[OldIntId] = i.[ReviewedById]
    LEFT JOIN [dbo].[__UnaMigMap_Req123] mEnc ON mEnc.[TableName] = ''Users'' AND mEnc.[OldIntId] = i.[EncodedByUserId];

    INSERT INTO [dbo].[FamilyMembers_New] ([Id],[IntakeFormId],[SortOrder],[Name],[Relationship],[Age],[Occupation],[Income])
    SELECT mF.[NewPrefixedId], mI.[NewPrefixedId], fm.[SortOrder], fm.[Name], fm.[Relationship], fm.[Age], fm.[Occupation], fm.[Income]
    FROM [dbo].[FamilyMembers] fm
    INNER JOIN [dbo].[__UnaMigMap_Req123] mF ON mF.[TableName] = ''FamilyMembers'' AND mF.[OldIntId] = fm.[Id]
    INNER JOIN [dbo].[__UnaMigMap_Req123] mI ON mI.[TableName] = ''IntakeForms'' AND mI.[OldIntId] = fm.[IntakeFormId];

    INSERT INTO [dbo].[IncomeSources_New] ([Id],[IntakeFormId],[SortOrder],[Source],[Amount])
    SELECT mS.[NewPrefixedId], mI.[NewPrefixedId], s.[SortOrder], s.[Source], s.[Amount]
    FROM [dbo].[IncomeSources] s
    INNER JOIN [dbo].[__UnaMigMap_Req123] mS ON mS.[TableName] = ''IncomeSources'' AND mS.[OldIntId] = s.[Id]
    INNER JOIN [dbo].[__UnaMigMap_Req123] mI ON mI.[TableName] = ''IntakeForms'' AND mI.[OldIntId] = s.[IntakeFormId];

    INSERT INTO [dbo].[Communications_New] ([Id],[ClientId],[Date],[Type],[Notes],[RecordedById],[RecordedByName],[CreatedAt])
    SELECT mCom.[NewPrefixedId], mC.[NewPrefixedId], cm.[Date], cm.[Type], cm.[Notes], mU.[NewPrefixedId], cm.[RecordedByName], cm.[CreatedAt]
    FROM [dbo].[Communications] cm
    INNER JOIN [dbo].[__UnaMigMap_Req123] mCom ON mCom.[TableName] = ''Communications'' AND mCom.[OldIntId] = cm.[Id]
    INNER JOIN [dbo].[__UnaMigMap_Req123] mC ON mC.[TableName] = ''Clients'' AND mC.[OldIntId] = cm.[ClientId]
    INNER JOIN [dbo].[__UnaMigMap_Req123] mU ON mU.[TableName] = ''Users'' AND mU.[OldIntId] = cm.[RecordedById];

    INSERT INTO [dbo].[Referrals_New] ([Id],[ClientId],[IntakeFormId],[ReceivingOffice],[ReferralDate],[Notes],[CreatedById],[CreatedByName],[CreatedAt])
    SELECT mR.[NewPrefixedId], mC.[NewPrefixedId], mI.[NewPrefixedId], r.[ReceivingOffice], r.[ReferralDate], r.[Notes], mU.[NewPrefixedId], r.[CreatedByName], r.[CreatedAt]
    FROM [dbo].[Referrals] r
    INNER JOIN [dbo].[__UnaMigMap_Req123] mR ON mR.[TableName] = ''Referrals'' AND mR.[OldIntId] = r.[Id]
    INNER JOIN [dbo].[__UnaMigMap_Req123] mC ON mC.[TableName] = ''Clients'' AND mC.[OldIntId] = r.[ClientId]
    LEFT JOIN [dbo].[__UnaMigMap_Req123] mI ON mI.[TableName] = ''IntakeForms'' AND mI.[OldIntId] = r.[IntakeFormId]
    INNER JOIN [dbo].[__UnaMigMap_Req123] mU ON mU.[TableName] = ''Users'' AND mU.[OldIntId] = r.[CreatedById];

    INSERT INTO [dbo].[CaseStatusHistory_New] ([Id],[ClientId],[FromStatus],[ToStatus],[ChangedById],[ChangedByName],[ChangedAt],[Note])
    SELECT mH.[NewPrefixedId], mC.[NewPrefixedId], h.[FromStatus], h.[ToStatus], mU.[NewPrefixedId], h.[ChangedByName], h.[ChangedAt], h.[Note]
    FROM [dbo].[CaseStatusHistory] h
    INNER JOIN [dbo].[__UnaMigMap_Req123] mH ON mH.[TableName] = ''CaseStatusHistory'' AND mH.[OldIntId] = h.[Id]
    INNER JOIN [dbo].[__UnaMigMap_Req123] mC ON mC.[TableName] = ''Clients'' AND mC.[OldIntId] = h.[ClientId]
    INNER JOIN [dbo].[__UnaMigMap_Req123] mU ON mU.[TableName] = ''Users'' AND mU.[OldIntId] = h.[ChangedById];

    INSERT INTO [dbo].[Reports_New] (
        [Id],[FocalPersonId],[FocalPersonName],[Sector],[Period],[Type],[TotalClients],[TotalServiceHours],
        [ClosedCases],[OverallRemarks],[Status],[CreatedAt],[UpdatedAt],[SubmittedAt],[ApprovedAt],[ApprovedById],[ApprovedByName])
    SELECT
        mRp.[NewPrefixedId], mF.[NewPrefixedId], r.[FocalPersonName], r.[Sector], r.[Period], r.[Type], r.[TotalClients], r.[TotalServiceHours],
        r.[ClosedCases], r.[OverallRemarks], r.[Status], r.[CreatedAt], r.[UpdatedAt], r.[SubmittedAt], r.[ApprovedAt], mAp.[NewPrefixedId], r.[ApprovedByName]
    FROM [dbo].[Reports] r
    INNER JOIN [dbo].[__UnaMigMap_Req123] mRp ON mRp.[TableName] = ''Reports'' AND mRp.[OldIntId] = r.[Id]
    INNER JOIN [dbo].[__UnaMigMap_Req123] mF ON mF.[TableName] = ''Users'' AND mF.[OldIntId] = r.[FocalPersonId]
    LEFT JOIN [dbo].[__UnaMigMap_Req123] mAp ON mAp.[TableName] = ''Users'' AND mAp.[OldIntId] = r.[ApprovedById];

    INSERT INTO [dbo].[ReportClients_New] (
        [Id],[ReportId],[SourceClientId],[ClientName],[Sector],[Concern],[StatusAtSubmission],[RegisteredDate],[ServiceHours],[Remarks])
    SELECT
        mRc.[NewPrefixedId], mRp.[NewPrefixedId], mC.[NewPrefixedId], rc.[ClientName], rc.[Sector], rc.[Concern],
        rc.[StatusAtSubmission], rc.[RegisteredDate], rc.[ServiceHours], rc.[Remarks]
    FROM [dbo].[ReportClients] rc
    INNER JOIN [dbo].[__UnaMigMap_Req123] mRc ON mRc.[TableName] = ''ReportClients'' AND mRc.[OldIntId] = rc.[Id]
    INNER JOIN [dbo].[__UnaMigMap_Req123] mRp ON mRp.[TableName] = ''Reports'' AND mRp.[OldIntId] = rc.[ReportId]
    INNER JOIN [dbo].[__UnaMigMap_Req123] mC ON mC.[TableName] = ''Clients'' AND mC.[OldIntId] = rc.[SourceClientId];

    INSERT INTO [dbo].[MlModelArtifacts_New] (
        [Id],[ModelKey],[ModelName],[Algorithm],[TargetVariable],[FeatureSchemaVersion],[ArtifactVersion],
        [DatasetSource],[DatasetVersion],[ValidationStatus],[IsActive],[TrainedAtUtc],[TrainedByUserId],[TrainedByName],
        [TrainingRecordCount],[TestingRecordCount],[RandomSeed],[ParametersJson],[BaselineSummary],[EvaluationMetricsJson],
        [KnownLimitations],[ArtifactFilePath],[ArtifactChecksum],[SerializedPayloadJson])
    SELECT
        mM.[NewPrefixedId], a.[ModelKey], a.[ModelName], a.[Algorithm], a.[TargetVariable], a.[FeatureSchemaVersion], a.[ArtifactVersion],
        a.[DatasetSource], a.[DatasetVersion], a.[ValidationStatus], a.[IsActive], a.[TrainedAtUtc], mU.[NewPrefixedId], a.[TrainedByName],
        a.[TrainingRecordCount], a.[TestingRecordCount], a.[RandomSeed], a.[ParametersJson], a.[BaselineSummary], a.[EvaluationMetricsJson],
        a.[KnownLimitations], a.[ArtifactFilePath], a.[ArtifactChecksum], a.[SerializedPayloadJson]
    FROM [dbo].[MlModelArtifacts] a
    INNER JOIN [dbo].[__UnaMigMap_Req123] mM ON mM.[TableName] = ''MlModelArtifacts'' AND mM.[OldIntId] = a.[Id]
    LEFT JOIN [dbo].[__UnaMigMap_Req123] mU ON mU.[TableName] = ''Users'' AND mU.[OldIntId] = a.[TrainedByUserId];

    INSERT INTO [dbo].[AnalyticsPredictions_New] (
        [Id],[ModelArtifactId],[PredictionKind],[ForecastHorizon],[ForecastPeriodLabel],[PredictedAtUtc],
        [ArtifactVersion],[FeatureSchemaVersion],[RecommendationRuleVersion],[IsDemonstration],[GeneratedByUserId],[OutputSummaryJson])
    SELECT
        mAp.[NewPrefixedId], mM.[NewPrefixedId], p.[PredictionKind], p.[ForecastHorizon], p.[ForecastPeriodLabel], p.[PredictedAtUtc],
        p.[ArtifactVersion], p.[FeatureSchemaVersion], p.[RecommendationRuleVersion], p.[IsDemonstration], mU.[NewPrefixedId], p.[OutputSummaryJson]
    FROM [dbo].[AnalyticsPredictions] p
    INNER JOIN [dbo].[__UnaMigMap_Req123] mAp ON mAp.[TableName] = ''AnalyticsPredictions'' AND mAp.[OldIntId] = p.[Id]
    INNER JOIN [dbo].[__UnaMigMap_Req123] mM ON mM.[TableName] = ''MlModelArtifacts'' AND mM.[OldIntId] = p.[ModelArtifactId]
    LEFT JOIN [dbo].[__UnaMigMap_Req123] mU ON mU.[TableName] = ''Users'' AND mU.[OldIntId] = p.[GeneratedByUserId];

    INSERT INTO [dbo].[AuditEntries_New] (
        [Id],[Timestamp],[UserId],[UserName],[Role],[Action],[EntityType],[EntityId],[Description],[ClientId],[PreviousState],[NewState])
    SELECT
        mAu.[NewPrefixedId],
        a.[Timestamp],
        mU.[NewPrefixedId],
        a.[UserName],
        CASE WHEN a.[Role] = N''FocalPerson'' THEN N''Focal Person'' ELSE a.[Role] END,
        a.[Action],
        a.[EntityType],
        CASE
            WHEN a.[EntityType] = N''Client'' AND TRY_CAST(a.[EntityId] AS int) IS NOT NULL
                THEN COALESCE((SELECT [NewPrefixedId] FROM [dbo].[__UnaMigMap_Req123] WHERE [TableName] = ''Clients'' AND [OldIntId] = TRY_CAST(a.[EntityId] AS int)), a.[EntityId])
            WHEN a.[EntityType] = N''Document'' AND TRY_CAST(a.[EntityId] AS int) IS NOT NULL
                THEN COALESCE((SELECT [NewPrefixedId] FROM [dbo].[__UnaMigMap_Req123] WHERE [TableName] = ''Documents'' AND [OldIntId] = TRY_CAST(a.[EntityId] AS int)), a.[EntityId])
            WHEN a.[EntityType] = N''Intake'' AND TRY_CAST(a.[EntityId] AS int) IS NOT NULL
                THEN COALESCE(
                    (SELECT [NewPrefixedId] FROM [dbo].[__UnaMigMap_Req123] WHERE [TableName] = ''IntakeForms'' AND [OldIntId] = TRY_CAST(a.[EntityId] AS int)),
                    (SELECT [NewPrefixedId] FROM [dbo].[__UnaMigMap_Req123] WHERE [TableName] = ''Clients'' AND [OldIntId] = TRY_CAST(a.[EntityId] AS int)),
                    a.[EntityId])
            WHEN a.[EntityType] = N''MlModelArtifact'' AND TRY_CAST(a.[EntityId] AS int) IS NOT NULL
                THEN COALESCE((SELECT [NewPrefixedId] FROM [dbo].[__UnaMigMap_Req123] WHERE [TableName] = ''MlModelArtifacts'' AND [OldIntId] = TRY_CAST(a.[EntityId] AS int)), a.[EntityId])
            WHEN a.[EntityType] = N''Report'' AND TRY_CAST(a.[EntityId] AS int) IS NOT NULL
                THEN COALESCE((SELECT [NewPrefixedId] FROM [dbo].[__UnaMigMap_Req123] WHERE [TableName] = ''Reports'' AND [OldIntId] = TRY_CAST(a.[EntityId] AS int)), a.[EntityId])
            WHEN a.[EntityType] = N''User'' AND TRY_CAST(a.[EntityId] AS int) IS NOT NULL
                THEN COALESCE((SELECT [NewPrefixedId] FROM [dbo].[__UnaMigMap_Req123] WHERE [TableName] = ''Users'' AND [OldIntId] = TRY_CAST(a.[EntityId] AS int)), a.[EntityId])
            WHEN a.[EntityType] = N''Referral'' AND TRY_CAST(a.[EntityId] AS int) IS NOT NULL
                THEN CASE
                    WHEN EXISTS (SELECT 1 FROM [dbo].[Referrals] r WHERE r.[Id] = TRY_CAST(a.[EntityId] AS int) AND (a.[ClientId] IS NULL OR r.[ClientId] = a.[ClientId]))
                        THEN COALESCE((SELECT [NewPrefixedId] FROM [dbo].[__UnaMigMap_Req123] WHERE [TableName] = ''Referrals'' AND [OldIntId] = TRY_CAST(a.[EntityId] AS int)), a.[EntityId])
                    WHEN a.[ClientId] IS NOT NULL AND TRY_CAST(a.[EntityId] AS int) = a.[ClientId]
                        THEN COALESCE((SELECT [NewPrefixedId] FROM [dbo].[__UnaMigMap_Req123] WHERE [TableName] = ''Clients'' AND [OldIntId] = a.[ClientId]), a.[EntityId])
                    ELSE COALESCE((SELECT [NewPrefixedId] FROM [dbo].[__UnaMigMap_Req123] WHERE [TableName] = ''Referrals'' AND [OldIntId] = TRY_CAST(a.[EntityId] AS int)), a.[EntityId])
                END
            ELSE a.[EntityId]
        END,
        a.[Description],
        mC.[NewPrefixedId],
        a.[PreviousState],
        a.[NewState]
    FROM [dbo].[AuditEntries] a
    INNER JOIN [dbo].[__UnaMigMap_Req123] mAu ON mAu.[TableName] = ''AuditEntries'' AND mAu.[OldGuidId] = a.[Id]
    LEFT JOIN [dbo].[__UnaMigMap_Req123] mU ON mU.[TableName] = ''Users'' AND mU.[OldIntId] = a.[UserId]
    LEFT JOIN [dbo].[__UnaMigMap_Req123] mC ON mC.[TableName] = ''Clients'' AND mC.[OldIntId] = a.[ClientId];';
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219110021_BCryptRolesAndPrefixedKeys'
)
BEGIN
    EXEC sp_executesql N'DECLARE @dropFkSql nvarchar(max) = N'''';
    SELECT @dropFkSql += N''ALTER TABLE [dbo].'' + QUOTENAME(OBJECT_NAME(parent_object_id)) +
        N'' DROP CONSTRAINT '' + QUOTENAME(name) + N'';'' + CHAR(10)
    FROM sys.foreign_keys
    WHERE schema_id = SCHEMA_ID(''dbo'')
      AND OBJECT_NAME(parent_object_id) NOT LIKE ''%_New''
      AND OBJECT_NAME(parent_object_id) <> ''Roles'';
    IF LEN(@dropFkSql) > 0 EXEC sp_executesql @dropFkSql;

    DROP TABLE [dbo].[AnalyticsPredictions];
    DROP TABLE [dbo].[AuditEntries];
    DROP TABLE [dbo].[CaseStatusHistory];
    DROP TABLE [dbo].[Communications];
    DROP TABLE [dbo].[Documents];
    DROP TABLE [dbo].[FamilyMembers];
    DROP TABLE [dbo].[IncomeSources];
    DROP TABLE [dbo].[Referrals];
    DROP TABLE [dbo].[ReportClients];
    DROP TABLE [dbo].[SectorAssignments];
    DROP TABLE [dbo].[MlModelArtifacts];
    DROP TABLE [dbo].[IntakeForms];
    DROP TABLE [dbo].[Reports];
    DROP TABLE [dbo].[Clients];
    DROP TABLE [dbo].[Users];

    EXEC sp_rename N''[dbo].[Users_New]'', N''Users'';
    EXEC sp_rename N''[dbo].[PK_Users_New]'', N''PK_Users'', N''OBJECT'';
    EXEC sp_rename N''[dbo].[SectorAssignments_New]'', N''SectorAssignments'';
    EXEC sp_rename N''[dbo].[PK_SectorAssignments_New]'', N''PK_SectorAssignments'', N''OBJECT'';
    EXEC sp_rename N''[dbo].[Clients_New]'', N''Clients'';
    EXEC sp_rename N''[dbo].[PK_Clients_New]'', N''PK_Clients'', N''OBJECT'';
    EXEC sp_rename N''[dbo].[Documents_New]'', N''Documents'';
    EXEC sp_rename N''[dbo].[PK_Documents_New]'', N''PK_Documents'', N''OBJECT'';
    EXEC sp_rename N''[dbo].[IntakeForms_New]'', N''IntakeForms'';
    EXEC sp_rename N''[dbo].[PK_IntakeForms_New]'', N''PK_IntakeForms'', N''OBJECT'';
    EXEC sp_rename N''[dbo].[FamilyMembers_New]'', N''FamilyMembers'';
    EXEC sp_rename N''[dbo].[PK_FamilyMembers_New]'', N''PK_FamilyMembers'', N''OBJECT'';
    EXEC sp_rename N''[dbo].[IncomeSources_New]'', N''IncomeSources'';
    EXEC sp_rename N''[dbo].[PK_IncomeSources_New]'', N''PK_IncomeSources'', N''OBJECT'';
    EXEC sp_rename N''[dbo].[Communications_New]'', N''Communications'';
    EXEC sp_rename N''[dbo].[PK_Communications_New]'', N''PK_Communications'', N''OBJECT'';
    EXEC sp_rename N''[dbo].[Referrals_New]'', N''Referrals'';
    EXEC sp_rename N''[dbo].[PK_Referrals_New]'', N''PK_Referrals'', N''OBJECT'';
    EXEC sp_rename N''[dbo].[CaseStatusHistory_New]'', N''CaseStatusHistory'';
    EXEC sp_rename N''[dbo].[PK_CaseStatusHistory_New]'', N''PK_CaseStatusHistory'', N''OBJECT'';
    EXEC sp_rename N''[dbo].[Reports_New]'', N''Reports'';
    EXEC sp_rename N''[dbo].[PK_Reports_New]'', N''PK_Reports'', N''OBJECT'';
    EXEC sp_rename N''[dbo].[ReportClients_New]'', N''ReportClients'';
    EXEC sp_rename N''[dbo].[PK_ReportClients_New]'', N''PK_ReportClients'', N''OBJECT'';
    EXEC sp_rename N''[dbo].[MlModelArtifacts_New]'', N''MlModelArtifacts'';
    EXEC sp_rename N''[dbo].[PK_MlModelArtifacts_New]'', N''PK_MlModelArtifacts'', N''OBJECT'';
    EXEC sp_rename N''[dbo].[AnalyticsPredictions_New]'', N''AnalyticsPredictions'';
    EXEC sp_rename N''[dbo].[PK_AnalyticsPredictions_New]'', N''PK_AnalyticsPredictions'', N''OBJECT'';
    EXEC sp_rename N''[dbo].[AuditEntries_New]'', N''AuditEntries'';
    EXEC sp_rename N''[dbo].[PK_AuditEntries_New]'', N''PK_AuditEntries'', N''OBJECT'';';
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219110021_BCryptRolesAndPrefixedKeys'
)
BEGIN
    EXEC sp_executesql N'CREATE UNIQUE INDEX [IX_Roles_RoleName] ON [dbo].[Roles] ([RoleName]);
    CREATE UNIQUE INDEX [IX_Users_Email] ON [dbo].[Users] ([Email]);
    CREATE UNIQUE INDEX [IX_Users_StaffId] ON [dbo].[Users] ([StaffId]) WHERE [StaffId] <> N'''';
    CREATE UNIQUE INDEX [IX_Users_Username] ON [dbo].[Users] ([Username]) WHERE [Username] <> N'''';
    CREATE INDEX [IX_Users_RoleId] ON [dbo].[Users] ([RoleId]);

    CREATE INDEX [IX_SectorAssignments_UserId_IsCurrent] ON [dbo].[SectorAssignments] ([UserId], [IsCurrent]);
    CREATE INDEX [IX_SectorAssignments_AssignedById] ON [dbo].[SectorAssignments] ([AssignedById]);

    CREATE INDEX [IX_Clients_AssignedFocalPersonId] ON [dbo].[Clients] ([AssignedFocalPersonId]);
    CREATE INDEX [IX_Clients_Sector] ON [dbo].[Clients] ([Sector]);
    CREATE UNIQUE INDEX [IX_Clients_Pcn] ON [dbo].[Clients] ([Pcn]) WHERE [Pcn] <> N'''';
    CREATE INDEX [IX_Clients_Status] ON [dbo].[Clients] ([Status]);
    CREATE INDEX [IX_Clients_RegisteredDate] ON [dbo].[Clients] ([RegisteredDate]);
    CREATE INDEX [IX_Clients_FirstName_LastName] ON [dbo].[Clients] ([FirstName], [LastName]);

    CREATE INDEX [IX_Documents_ClientId] ON [dbo].[Documents] ([ClientId]);

    CREATE INDEX [IX_IntakeForms_ClientId] ON [dbo].[IntakeForms] ([ClientId]);
    CREATE UNIQUE INDEX [IX_IntakeForms_IntakeCode] ON [dbo].[IntakeForms] ([IntakeCode]) WHERE [IntakeCode] <> N'''';
    CREATE INDEX [IX_IntakeForms_ReviewedById] ON [dbo].[IntakeForms] ([ReviewedById]);
    CREATE INDEX [IX_IntakeForms_EncodedByUserId] ON [dbo].[IntakeForms] ([EncodedByUserId]);
    CREATE INDEX [IX_IntakeForms_Status] ON [dbo].[IntakeForms] ([Status]);

    CREATE INDEX [IX_FamilyMembers_IntakeFormId] ON [dbo].[FamilyMembers] ([IntakeFormId]);
    CREATE INDEX [IX_IncomeSources_IntakeFormId] ON [dbo].[IncomeSources] ([IntakeFormId]);

    CREATE INDEX [IX_Communications_ClientId] ON [dbo].[Communications] ([ClientId]);
    CREATE INDEX [IX_Communications_RecordedById] ON [dbo].[Communications] ([RecordedById]);

    CREATE INDEX [IX_Referrals_ClientId] ON [dbo].[Referrals] ([ClientId]);
    CREATE INDEX [IX_Referrals_IntakeFormId] ON [dbo].[Referrals] ([IntakeFormId]);
    CREATE INDEX [IX_Referrals_CreatedById] ON [dbo].[Referrals] ([CreatedById]);

    CREATE INDEX [IX_CaseStatusHistory_ClientId] ON [dbo].[CaseStatusHistory] ([ClientId]);
    CREATE INDEX [IX_CaseStatusHistory_ChangedById] ON [dbo].[CaseStatusHistory] ([ChangedById]);

    CREATE UNIQUE INDEX [IX_Reports_FocalPersonId_Period] ON [dbo].[Reports] ([FocalPersonId], [Period]);
    CREATE INDEX [IX_Reports_FocalPersonId] ON [dbo].[Reports] ([FocalPersonId]);
    CREATE INDEX [IX_Reports_ApprovedById] ON [dbo].[Reports] ([ApprovedById]);
    CREATE INDEX [IX_Reports_Status_Type] ON [dbo].[Reports] ([Status], [Type]);

    CREATE INDEX [IX_ReportClients_ReportId] ON [dbo].[ReportClients] ([ReportId]);
    CREATE INDEX [IX_ReportClients_SourceClientId] ON [dbo].[ReportClients] ([SourceClientId]);
    CREATE UNIQUE INDEX [IX_ReportClients_ReportId_SourceClientId] ON [dbo].[ReportClients] ([ReportId], [SourceClientId]);

    CREATE INDEX [IX_AuditEntries_Timestamp] ON [dbo].[AuditEntries] ([Timestamp]);
    CREATE INDEX [IX_AuditEntries_Action] ON [dbo].[AuditEntries] ([Action]);
    CREATE INDEX [IX_AuditEntries_UserId] ON [dbo].[AuditEntries] ([UserId]);
    CREATE INDEX [IX_AuditEntries_ClientId] ON [dbo].[AuditEntries] ([ClientId]);
    CREATE INDEX [IX_AuditEntries_EntityType_EntityId] ON [dbo].[AuditEntries] ([EntityType], [EntityId]);

    CREATE INDEX [IX_MlModelArtifacts_ModelKey_IsActive] ON [dbo].[MlModelArtifacts] ([ModelKey], [IsActive]);
    CREATE INDEX [IX_MlModelArtifacts_TrainedByUserId] ON [dbo].[MlModelArtifacts] ([TrainedByUserId]);

    CREATE INDEX [IX_AnalyticsPredictions_ModelArtifactId] ON [dbo].[AnalyticsPredictions] ([ModelArtifactId]);
    CREATE INDEX [IX_AnalyticsPredictions_GeneratedByUserId] ON [dbo].[AnalyticsPredictions] ([GeneratedByUserId]);
    CREATE INDEX [IX_AnalyticsPredictions_PredictedAtUtc] ON [dbo].[AnalyticsPredictions] ([PredictedAtUtc]);

    ALTER TABLE [dbo].[Users] ADD CONSTRAINT [FK_Users_Roles_RoleId] FOREIGN KEY ([RoleId]) REFERENCES [dbo].[Roles] ([RoleId]);
    ALTER TABLE [dbo].[SectorAssignments] ADD CONSTRAINT [FK_SectorAssignments_Users_UserId] FOREIGN KEY ([UserId]) REFERENCES [dbo].[Users] ([Id]);
    ALTER TABLE [dbo].[SectorAssignments] ADD CONSTRAINT [FK_SectorAssignments_Users_AssignedById] FOREIGN KEY ([AssignedById]) REFERENCES [dbo].[Users] ([Id]);
    ALTER TABLE [dbo].[Clients] ADD CONSTRAINT [FK_Clients_Users_AssignedFocalPersonId] FOREIGN KEY ([AssignedFocalPersonId]) REFERENCES [dbo].[Users] ([Id]);
    ALTER TABLE [dbo].[Documents] ADD CONSTRAINT [FK_Documents_Clients_ClientId] FOREIGN KEY ([ClientId]) REFERENCES [dbo].[Clients] ([Id]);
    ALTER TABLE [dbo].[IntakeForms] ADD CONSTRAINT [FK_IntakeForms_Clients_ClientId] FOREIGN KEY ([ClientId]) REFERENCES [dbo].[Clients] ([Id]);
    ALTER TABLE [dbo].[IntakeForms] ADD CONSTRAINT [FK_IntakeForms_Users_ReviewedById] FOREIGN KEY ([ReviewedById]) REFERENCES [dbo].[Users] ([Id]);
    ALTER TABLE [dbo].[IntakeForms] ADD CONSTRAINT [FK_IntakeForms_Users_EncodedByUserId] FOREIGN KEY ([EncodedByUserId]) REFERENCES [dbo].[Users] ([Id]);
    ALTER TABLE [dbo].[FamilyMembers] ADD CONSTRAINT [FK_FamilyMembers_IntakeForms_IntakeFormId] FOREIGN KEY ([IntakeFormId]) REFERENCES [dbo].[IntakeForms] ([Id]);
    ALTER TABLE [dbo].[IncomeSources] ADD CONSTRAINT [FK_IncomeSources_IntakeForms_IntakeFormId] FOREIGN KEY ([IntakeFormId]) REFERENCES [dbo].[IntakeForms] ([Id]);
    ALTER TABLE [dbo].[Communications] ADD CONSTRAINT [FK_Communications_Clients_ClientId] FOREIGN KEY ([ClientId]) REFERENCES [dbo].[Clients] ([Id]);
    ALTER TABLE [dbo].[Communications] ADD CONSTRAINT [FK_Communications_Users_RecordedById] FOREIGN KEY ([RecordedById]) REFERENCES [dbo].[Users] ([Id]);
    ALTER TABLE [dbo].[Referrals] ADD CONSTRAINT [FK_Referrals_Clients_ClientId] FOREIGN KEY ([ClientId]) REFERENCES [dbo].[Clients] ([Id]);
    ALTER TABLE [dbo].[Referrals] ADD CONSTRAINT [FK_Referrals_IntakeForms_IntakeFormId] FOREIGN KEY ([IntakeFormId]) REFERENCES [dbo].[IntakeForms] ([Id]);
    ALTER TABLE [dbo].[Referrals] ADD CONSTRAINT [FK_Referrals_Users_CreatedById] FOREIGN KEY ([CreatedById]) REFERENCES [dbo].[Users] ([Id]);
    ALTER TABLE [dbo].[CaseStatusHistory] ADD CONSTRAINT [FK_CaseStatusHistory_Clients_ClientId] FOREIGN KEY ([ClientId]) REFERENCES [dbo].[Clients] ([Id]);
    ALTER TABLE [dbo].[CaseStatusHistory] ADD CONSTRAINT [FK_CaseStatusHistory_Users_ChangedById] FOREIGN KEY ([ChangedById]) REFERENCES [dbo].[Users] ([Id]);
    ALTER TABLE [dbo].[Reports] ADD CONSTRAINT [FK_Reports_Users_FocalPersonId] FOREIGN KEY ([FocalPersonId]) REFERENCES [dbo].[Users] ([Id]);
    ALTER TABLE [dbo].[Reports] ADD CONSTRAINT [FK_Reports_Users_ApprovedById] FOREIGN KEY ([ApprovedById]) REFERENCES [dbo].[Users] ([Id]);
    ALTER TABLE [dbo].[ReportClients] ADD CONSTRAINT [FK_ReportClients_Reports_ReportId] FOREIGN KEY ([ReportId]) REFERENCES [dbo].[Reports] ([Id]);
    ALTER TABLE [dbo].[ReportClients] ADD CONSTRAINT [FK_ReportClients_Clients_SourceClientId] FOREIGN KEY ([SourceClientId]) REFERENCES [dbo].[Clients] ([Id]);
    ALTER TABLE [dbo].[MlModelArtifacts] ADD CONSTRAINT [FK_MlModelArtifacts_Users_TrainedByUserId] FOREIGN KEY ([TrainedByUserId]) REFERENCES [dbo].[Users] ([Id]);
    ALTER TABLE [dbo].[AnalyticsPredictions] ADD CONSTRAINT [FK_AnalyticsPredictions_MlModelArtifacts_ModelArtifactId] FOREIGN KEY ([ModelArtifactId]) REFERENCES [dbo].[MlModelArtifacts] ([Id]);
    ALTER TABLE [dbo].[AnalyticsPredictions] ADD CONSTRAINT [FK_AnalyticsPredictions_Users_GeneratedByUserId] FOREIGN KEY ([GeneratedByUserId]) REFERENCES [dbo].[Users] ([Id]);

    DECLARE @seqSpecs TABLE ([TableName] varchar(64), [SeqName] varchar(128), [MinStart] bigint);
    INSERT INTO @seqSpecs VALUES
        (''Roles'', ''Seq_Roles'', 3),
        (''Users'', ''Seq_Users'', 1),
        (''SectorAssignments'', ''Seq_SectorAssignments'', 1),
        (''Clients'', ''Seq_Clients'', 1),
        (''Documents'', ''Seq_Documents'', 1),
        (''IntakeForms'', ''Seq_IntakeForms'', 1),
        (''FamilyMembers'', ''Seq_FamilyMembers'', 1),
        (''IncomeSources'', ''Seq_IncomeSources'', 1),
        (''Communications'', ''Seq_Communications'', 1),
        (''Referrals'', ''Seq_Referrals'', 1),
        (''CaseStatusHistory'', ''Seq_CaseStatusHistory'', 1),
        (''Reports'', ''Seq_Reports'', 1),
        (''ReportClients'', ''Seq_ReportClients'', 1),
        (''MlModelArtifacts'', ''Seq_MlModelArtifacts'', 1),
        (''AnalyticsPredictions'', ''Seq_AnalyticsPredictions'', 1),
        (''AuditEntries'', ''Seq_AuditEntries'', 1);

    DECLARE @tName varchar(64), @sName varchar(128), @minStart bigint, @maxSeq bigint, @nextSeq bigint, @seqSql nvarchar(500);
    DECLARE seqCur CURSOR LOCAL FAST_FORWARD FOR SELECT [TableName], [SeqName], [MinStart] FROM @seqSpecs;
    OPEN seqCur;
    FETCH NEXT FROM seqCur INTO @tName, @sName, @minStart;
    WHILE @@FETCH_STATUS = 0
    BEGIN
        SELECT @maxSeq = ISNULL(MAX([SeqNumber]), 0) FROM [dbo].[__UnaMigMap_Req123] WHERE [TableName] = @tName;
        SET @nextSeq = CASE WHEN (@maxSeq + 1) > @minStart THEN (@maxSeq + 1) ELSE @minStart END;
        IF EXISTS (SELECT 1 FROM sys.sequences WHERE name = @sName AND schema_id = SCHEMA_ID(''dbo''))
        BEGIN
            SET @seqSql = N''DROP SEQUENCE [dbo].'' + QUOTENAME(@sName) + N'';'';
            EXEC sp_executesql @seqSql;
        END;
        SET @seqSql = N''CREATE SEQUENCE [dbo].'' + QUOTENAME(@sName) + N'' AS bigint START WITH '' + CAST(@nextSeq AS nvarchar(30)) + N'' INCREMENT BY 1;'';
        EXEC sp_executesql @seqSql;
        FETCH NEXT FROM seqCur INTO @tName, @sName, @minStart;
    END;
    CLOSE seqCur;
    DEALLOCATE seqCur;';
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219110021_BCryptRolesAndPrefixedKeys'
)
BEGIN
    EXEC sp_executesql N'IF (SELECT COUNT(*) FROM [dbo].[Users] WHERE [RoleId] NOT IN (''R00001'', ''R00002'')) > 0
        THROW 51006, N''Migration verification failed: invalid Users.RoleId detected after migration.'', 1;

    IF (SELECT COUNT(*) FROM [dbo].[Roles]) <> 2
        THROW 51007, N''Migration verification failed: dbo.Roles must contain Administrator and Focal Person seed rows.'', 1;

    IF OBJECT_ID(N''[dbo].[__UnaMigMap_Req123]'', N''U'') IS NOT NULL
        DROP TABLE [dbo].[__UnaMigMap_Req123];

    CREATE TABLE #fkViolations (
        [TableName] nvarchar(256),
        [ConstraintName] nvarchar(256),
        [WhereClause] nvarchar(max)
    );
    INSERT INTO #fkViolations EXEC (N''DBCC CHECKCONSTRAINTS WITH ALL_CONSTRAINTS;'');
    IF EXISTS (SELECT 1 FROM #fkViolations)
        THROW 51008, N''Migration verification failed: DBCC CHECKCONSTRAINTS reported violations.'', 1;
    DROP TABLE #fkViolations;';
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219110021_BCryptRolesAndPrefixedKeys'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261219110021_BCryptRolesAndPrefixedKeys', N'10.0.9');
END;

COMMIT;
GO


