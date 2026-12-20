namespace Intake.Api.Domain;

public enum IntakeOutcome { Created, Equivalent, Conflict }
public sealed record IntakeResult(IntakeOutcome Outcome, Assessment Assessment);
