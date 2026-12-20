using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Intake.Api.Persistence.Migrations;

[DbContext(typeof(IntakeDbContext))]
[Migration("20261217000100_InitialSchema")]
public sealed class InitialSchema : Migration
{
    // Frozen SQL Server DDL, run by EF's versioned migration job, never by API replicas.
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE [dbo].[Corporations] (
            [CorporationId] bigint IDENTITY(1,1) NOT NULL,
            [Name] nvarchar(120) NOT NULL,
            [WebhookUrl] nvarchar(2048) NULL,
            [LastIntakeSeq] bigint NOT NULL CONSTRAINT [DF_Corporations_LastIntakeSeq] DEFAULT 0,
            CONSTRAINT [PK_Corporations] PRIMARY KEY ([CorporationId]),
            CONSTRAINT [CK_Corporations_LastIntakeSeq] CHECK ([LastIntakeSeq] >= 0)
        );

        CREATE TABLE [dbo].[ApiKeys] (
            [KeyDigest] binary(32) NOT NULL,
            [CorporationId] bigint NOT NULL,
            [IsEnabled] bit NOT NULL,
            CONSTRAINT [PK_ApiKeys] PRIMARY KEY ([KeyDigest]),
            CONSTRAINT [FK_ApiKeys_Corporations] FOREIGN KEY ([CorporationId]) REFERENCES [dbo].[Corporations] ([CorporationId])
        );
        CREATE INDEX [IX_ApiKeys_CorporationId] ON [dbo].[ApiKeys] ([CorporationId]);

        CREATE TABLE [dbo].[Countries] (
            [CountryCode] nvarchar(2) COLLATE Latin1_General_100_BIN2 NOT NULL,
            [Currency] nvarchar(3) COLLATE Latin1_General_100_BIN2 NOT NULL,
            [ExpertThreshold] decimal(28,2) NOT NULL,
            CONSTRAINT [PK_Countries] PRIMARY KEY ([CountryCode]),
            CONSTRAINT [CK_Countries_ExpertThreshold] CHECK ([ExpertThreshold] > 0),
            CONSTRAINT [CK_Countries_CountryCode] CHECK ([CountryCode] LIKE N'[A-Z][A-Z]'),
            CONSTRAINT [CK_Countries_Currency] CHECK ([Currency] LIKE N'[A-Z][A-Z][A-Z]')
        );

        CREATE TABLE [dbo].[CorporationCountries] (
            [CorporationId] bigint NOT NULL,
            [CountryCode] nvarchar(2) COLLATE Latin1_General_100_BIN2 NOT NULL,
            [IsEnabled] bit NOT NULL,
            [ExpertThresholdOverride] decimal(28,2) NULL,
            CONSTRAINT [PK_CorporationCountries] PRIMARY KEY ([CorporationId], [CountryCode]),
            CONSTRAINT [FK_CorporationCountries_Corporations] FOREIGN KEY ([CorporationId]) REFERENCES [dbo].[Corporations] ([CorporationId]),
            CONSTRAINT [FK_CorporationCountries_Countries] FOREIGN KEY ([CountryCode]) REFERENCES [dbo].[Countries] ([CountryCode]),
            CONSTRAINT [CK_CorporationCountries_ExpertThresholdOverride] CHECK ([ExpertThresholdOverride] IS NULL OR [ExpertThresholdOverride] > 0)
        );
        CREATE INDEX [IX_CorporationCountries_CountryCode] ON [dbo].[CorporationCountries] ([CountryCode]);

        CREATE TABLE [dbo].[CorporationExpertDamageTypes] (
            [CorporationId] bigint NOT NULL,
            [DamageType] nvarchar(32) COLLATE Latin1_General_100_BIN2 NOT NULL,
            CONSTRAINT [PK_CorporationExpertDamageTypes] PRIMARY KEY ([CorporationId], [DamageType]),
            CONSTRAINT [FK_CorporationExpertDamageTypes_Corporations] FOREIGN KEY ([CorporationId]) REFERENCES [dbo].[Corporations] ([CorporationId])
        );

        CREATE TABLE [dbo].[AssessmentRequests] (
            [Id] uniqueidentifier NOT NULL,
            [CorporationId] bigint NOT NULL,
            [IntakeSeq] bigint NOT NULL,
            [Revision] bigint NOT NULL,
            [Version] rowversion NOT NULL,
            [ExternalOrderId] nvarchar(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
            [CountryCode] nvarchar(2) COLLATE Latin1_General_100_BIN2 NOT NULL,
            [Currency] nvarchar(3) COLLATE Latin1_General_100_BIN2 NOT NULL,
            [EstimatedDamageAmount] decimal(28,2) NOT NULL,
            [DamageType] nvarchar(32) COLLATE Latin1_General_100_BIN2 NOT NULL,
            [IncidentDate] date NOT NULL,
            [IsEmergency] bit NOT NULL,
            [InitialDocumentsMask] tinyint NOT NULL,
            [DocumentsJson] nvarchar(max) NOT NULL,
            [Status] nvarchar(32) COLLATE Latin1_General_100_BIN2 NOT NULL,
            [Route] nvarchar(32) COLLATE Latin1_General_100_BIN2 NOT NULL,
            [RoutingReason] nvarchar(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
            [CreatedAtUtc] datetime2(7) NOT NULL,
            [UpdatedAtUtc] datetime2(7) NOT NULL,
            CONSTRAINT [PK_AssessmentRequests] PRIMARY KEY ([Id]),
            CONSTRAINT [AK_AssessmentRequests_CorporationId_Id] UNIQUE ([CorporationId], [Id]),
            CONSTRAINT [FK_AssessmentRequests_Corporations] FOREIGN KEY ([CorporationId]) REFERENCES [dbo].[Corporations] ([CorporationId]),
            CONSTRAINT [CK_AssessmentRequests_IntakeSeq] CHECK ([IntakeSeq] >= 1),
            CONSTRAINT [CK_AssessmentRequests_Revision] CHECK ([Revision] >= 1),
            CONSTRAINT [CK_AssessmentRequests_Amount] CHECK ([EstimatedDamageAmount] > 0),
            CONSTRAINT [CK_AssessmentRequests_InitialDocumentsMask] CHECK ([InitialDocumentsMask] <= 15),
            CONSTRAINT [CK_AssessmentRequests_DocumentsJson] CHECK (ISJSON([DocumentsJson], ARRAY) = 1)
        );
        CREATE UNIQUE INDEX [UX_AssessmentRequests_Corporation_Order] ON [dbo].[AssessmentRequests] ([CorporationId], [ExternalOrderId]);
        CREATE UNIQUE INDEX [UX_AssessmentRequests_Corporation_Seq] ON [dbo].[AssessmentRequests] ([CorporationId], [IntakeSeq]);
        CREATE INDEX [IX_AssessmentRequests_List] ON [dbo].[AssessmentRequests] ([CorporationId], [CreatedAtUtc] DESC, [IntakeSeq] DESC);

        CREATE TABLE [dbo].[AssessmentAudits] (
            [CorporationId] bigint NOT NULL,
            [RequestId] uniqueidentifier NOT NULL,
            [Revision] bigint NOT NULL,
            [OccurredAtUtc] datetime2(7) NOT NULL,
            [Trigger] nvarchar(32) COLLATE Latin1_General_100_BIN2 NOT NULL,
            [StatusBefore] nvarchar(32) COLLATE Latin1_General_100_BIN2 NULL,
            [StatusAfter] nvarchar(32) COLLATE Latin1_General_100_BIN2 NOT NULL,
            [RouteBefore] nvarchar(32) COLLATE Latin1_General_100_BIN2 NULL,
            [RouteAfter] nvarchar(32) COLLATE Latin1_General_100_BIN2 NOT NULL,
            CONSTRAINT [PK_AssessmentAudits] PRIMARY KEY ([CorporationId], [RequestId], [Revision]),
            CONSTRAINT [FK_AssessmentAudits_AssessmentRequests] FOREIGN KEY ([CorporationId], [RequestId])
                REFERENCES [dbo].[AssessmentRequests] ([CorporationId], [Id])
        );

        CREATE TABLE [dbo].[OutboxEvents] (
            [EventId] uniqueidentifier NOT NULL,
            [CorporationId] bigint NOT NULL,
            [RequestId] uniqueidentifier NOT NULL,
            [Revision] bigint NOT NULL,
            [OccurredAtUtc] datetime2(7) NOT NULL,
            [EventType] nvarchar(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
            [PayloadJson] nvarchar(max) NOT NULL,
            [TargetUrl] nvarchar(2048) NULL,
            [State] nvarchar(24) COLLATE Latin1_General_100_BIN2 NOT NULL,
            [FailureCount] int NOT NULL,
            [NextAttemptAtUtc] datetime2(7) NULL,
            [LeaseToken] uniqueidentifier NULL,
            [LeaseUntilUtc] datetime2(7) NULL,
            [DeliveredAtUtc] datetime2(7) NULL,
            [LastErrorCode] nvarchar(64) NULL,
            CONSTRAINT [PK_OutboxEvents] PRIMARY KEY ([EventId]),
            CONSTRAINT [FK_OutboxEvents_AssessmentAudits] FOREIGN KEY ([CorporationId], [RequestId], [Revision])
                REFERENCES [dbo].[AssessmentAudits] ([CorporationId], [RequestId], [Revision]),
            CONSTRAINT [CK_OutboxEvents_FailureCount] CHECK ([FailureCount] BETWEEN 0 AND 5),
            CONSTRAINT [CK_OutboxEvents_State] CHECK ([State] IN (N'Pending', N'Sending', N'Delivered', N'Failed', N'NotApplicable'))
        );
        CREATE UNIQUE INDEX [IX_OutboxEvents_CorporationId_RequestId_Revision] ON [dbo].[OutboxEvents] ([CorporationId], [RequestId], [Revision]);
        CREATE INDEX [IX_OutboxEvents_Due] ON [dbo].[OutboxEvents] ([State], [NextAttemptAtUtc], [CorporationId]);
        CREATE INDEX [IX_OutboxEvents_Lease] ON [dbo].[OutboxEvents] ([State], [LeaseUntilUtc], [CorporationId]);
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        DROP TABLE [dbo].[OutboxEvents];
        DROP TABLE [dbo].[AssessmentAudits];
        DROP TABLE [dbo].[AssessmentRequests];
        DROP TABLE [dbo].[CorporationExpertDamageTypes];
        DROP TABLE [dbo].[CorporationCountries];
        DROP TABLE [dbo].[Countries];
        DROP TABLE [dbo].[ApiKeys];
        DROP TABLE [dbo].[Corporations];
        """);
}
