namespace Intake.Api.Domain;

public sealed record ListFilter(
    string? Status, string? Route, string? CountryCode, DateTimeOffset? CreatedFrom, DateTimeOffset? CreatedTo);

public sealed record PageKey(DateTimeOffset CreatedAtUtc, long IntakeSeq);
