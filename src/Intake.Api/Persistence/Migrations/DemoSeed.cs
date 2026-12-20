using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Intake.Api.Persistence.Migrations;

[DbContext(typeof(IntakeDbContext))]
[Migration("20261217000200_DemoSeed")]
public sealed class DemoSeed : Migration
{
    protected override void Up(MigrationBuilder migration)
    {
        // These are demo keys printed in the README, never production credentials.
        byte[] keyA = SHA256.HashData(Encoding.UTF8.GetBytes("demo-corporation-a-assessment-2026"));
        byte[] keyB = SHA256.HashData(Encoding.UTF8.GetBytes("demo-corporation-b-assessment-2026"));

        migration.Sql("""
            SET IDENTITY_INSERT [dbo].[Corporations] ON;
            INSERT INTO [dbo].[Corporations] ([CorporationId], [Name], [WebhookUrl]) VALUES
                (1, N'A', N'http://receiver:8080/hooks/a'),
                (2, N'B', N'http://receiver:8080/hooks/b');
            SET IDENTITY_INSERT [dbo].[Corporations] OFF;

            INSERT INTO [dbo].[Countries] ([CountryCode], [Currency], [ExpertThreshold]) VALUES
                (N'DE', N'EUR', 10000.00),
                (N'AU', N'AUD', 12000.00),
                (N'US', N'USD', 15000.00);

            INSERT INTO [dbo].[CorporationCountries] ([CorporationId], [CountryCode], [IsEnabled], [ExpertThresholdOverride]) VALUES
                (1, N'DE', 1, NULL), (1, N'AU', 1, NULL), (1, N'US', 1, NULL),
                (2, N'DE', 1, 5000.00), (2, N'AU', 1, NULL), (2, N'US', 1, NULL);

            INSERT INTO [dbo].[CorporationExpertDamageTypes] ([CorporationId], [DamageType]) VALUES
                (1, N'Fire'), (2, N'Fire'), (2, N'Storm');
            """);

        migration.InsertData(
            schema: "dbo",
            table: "ApiKeys",
            columns: ["KeyDigest", "CorporationId", "IsEnabled"],
            columnTypes: ["binary(32)", "bigint", "bit"],
            values: new object[,] { { keyA, 1L, true }, { keyB, 2L, true } });
    }

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        DELETE FROM [dbo].[CorporationExpertDamageTypes] WHERE ([CorporationId] = 1 AND [DamageType] = N'Fire')
            OR ([CorporationId] = 2 AND [DamageType] IN (N'Fire', N'Storm'));
        DELETE FROM [dbo].[CorporationCountries] WHERE [CorporationId] IN (1, 2) AND [CountryCode] IN (N'DE', N'AU', N'US');
        DELETE FROM [dbo].[ApiKeys] WHERE [CorporationId] IN (1, 2);
        DELETE FROM [dbo].[Countries] WHERE [CountryCode] IN (N'DE', N'AU', N'US');
        DELETE FROM [dbo].[Corporations] WHERE [CorporationId] IN (1, 2);
        """);
}
