using Intake.Api.Domain;
using NUnit.Framework;

namespace Intake.Tests;

public sealed class AssessmentRuleTests
{
    private static readonly DateTimeOffset FixedUtc = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static IEnumerable<TestCaseData> Transitions()
    {
        foreach (var status in new[] { "AwaitingDocuments", "Open", "InReview", "Completed", "Cancelled" })
        {
            foreach (var action in new[] { "Start", "Complete", "Cancel", "Unknown" })
            {
                var expected = (status, action) switch
                {
                    ("Open", "Start") => "InReview",
                    ("InReview", "Complete") => "Completed",
                    ("AwaitingDocuments" or "Open" or "InReview", "Cancel") => "Cancelled",
                    _ => null
                };
                yield return new TestCaseData(status, action, expected)
                    .SetName($"Transition_{status}_{action}_returns_{expected ?? "conflict"}");
            }
        }
    }

    [TestCaseSource(nameof(Transitions))]
    public void Transition_table_permits_only_defined_status_action_pairs(string status, string action, string? expected)
    {
        var request = new Assessment(
            Guid.Parse("d79a4cc9-7c62-4747-862e-5fa4dd7de9fb"), 1, 1, 1,
            [0, 0, 0, 0, 0, 0, 0, 1], "TABLE", "DE", "EUR", 4200.50m,
            "Water", new DateOnly(2026, 11, 18), false, ["Invoice", "DamagePhoto"], status,
            "AutomaticReview", "RequiredDocumentsPresent", FixedUtc, FixedUtc);

        var changed = AssessmentRules.Transition(request, action);
        if (expected is null)
        {
            Assert.That(changed, Is.Null);
        }
        else
        {
            Assert.That(changed!.Status, Is.EqualTo(expected));
            Assert.That(changed.Trigger, Is.EqualTo(action));
            Assert.That(changed.Route, Is.EqualTo(request.Route));
            Assert.That(changed.RoutingReason, Is.EqualTo(request.RoutingReason));
            Assert.That(changed.Documents, Is.EqualTo(request.Documents));
        }
    }

    [Test]
    public void Document_fingerprint_ignores_order_and_duplicates_but_not_different_types()
    {
        var original = AssessmentRules.DocumentMask(["DamagePhoto", "Invoice"]);
        Assert.That(AssessmentRules.DocumentMask(["Invoice", "DamagePhoto", "Invoice"]), Is.EqualTo(original));
        Assert.That(AssessmentRules.DocumentMask(["CostEstimate", "DamagePhoto"]), Is.Not.EqualTo(original));
    }
}
