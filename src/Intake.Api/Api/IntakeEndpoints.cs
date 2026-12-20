using System.Diagnostics;
using System.Text.Json;
using Intake.Api.Domain;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Net.Http.Headers;

namespace Intake.Api.Api;

public static partial class IntakeEndpoints
{
    private const string BasePath = "/api/assessment-requests";
    private const string KeyHeader = "X-Api-Key";
    private const string CorrelationHeader = "X-Correlation-Id";
    private static readonly object TenantKey = new();
    private static readonly object CorrelationKey = new();

    public static IServiceCollection AddIntakeApi(this IServiceCollection services)
    {
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.TryAddSingleton<CursorCodec>();
        services.AddProblemDetails();
        return services;
    }

    public static IApplicationBuilder UseIntakeApiDiagnostics(this IApplicationBuilder app)
    {
        app.Use((HttpContext context, RequestDelegate next) => LogRequestAsync(context, next));

        // Status-code pages run only for responses without a body. Do not replace
        // domain problems or clear routing headers such as Allow on a 405.
        return app.UseStatusCodePages(status =>
        {
            var context = status.HttpContext;
            return context.Response.StatusCode switch
            {
                404 => Problem(context, 404, "not_found", "Not found",
                    "No endpoint matches the request path.").ExecuteAsync(context),
                405 => Problem(context, 405, "method_not_allowed", "Method not allowed",
                    "The HTTP method is not allowed for this endpoint.").ExecuteAsync(context),
                _ => Task.CompletedTask
            };
        });
    }

    internal static Task WriteReadinessAsync(HttpContext context, HealthReport report)
    {
        if (context.Response.StatusCode == StatusCodes.Status503ServiceUnavailable)
            return Problem(context, 503, "not_ready", "Service unavailable",
                "The service is not ready to accept requests.").ExecuteAsync(context);

        context.Response.ContentType = "text/plain";
        return context.Response.WriteAsync(report.Status.ToString(), context.RequestAborted);
    }

    public static IEndpointRouteBuilder MapIntakeApi(this IEndpointRouteBuilder app)
    {
        var requests = app.MapGroup(BasePath).WithTags("Assessment requests");
        requests.AddEndpointFilter(AuthenticateAsync);

        Describe(requests.MapPost("", CreateAsync).WithName("CreateAssessmentRequest")
            .WithSummary("Create an assessment request or return an equivalent existing request")
            .Produces<AssessmentView>(StatusCodes.Status201Created)
            .Produces<AssessmentView>()
            .Produces<ValidationProblemDetails>(400, "application/problem+json")
            .ProducesProblem(409).ProducesProblem(413), hasEtag: true, createsLocation: true, bodyType: typeof(IntakeBody));

        Describe(requests.MapGet("", ListAsync).WithName("ListAssessmentRequests")
            .WithSummary("List assessment requests for the caller using a stable insert boundary")
            .Produces<AssessmentPage>()
            .Produces<ValidationProblemDetails>(400, "application/problem+json"), list: true);

        Describe(requests.MapGet("/{id}", GetAsync).WithName("GetAssessmentRequest")
            .WithSummary("Read one assessment request for the caller")
            .Produces<AssessmentView>().ProducesProblem(404), hasEtag: true);

        Describe(requests.MapGet("/{id}/history", HistoryAsync).WithName("GetAssessmentHistory")
            .WithSummary("Read an assessment's audit history in change order")
            .Produces<AuditView[]>().ProducesProblem(404));

        Describe(Changes(requests.MapPost("/{id}/documents", AddDocumentsAsync))
            .WithName("AddAssessmentDocuments")
            .WithSummary("Append documents and open an awaiting request if all required documents are present"),
            hasEtag: true, ifMatch: true, bodyType: typeof(DocumentsBody));

        Describe(Changes(requests.MapPost("/{id}/transitions", TransitionAsync))
            .WithName("TransitionAssessmentRequest")
            .WithSummary("Apply Start, Complete or Cancel using the current version"),
            hasEtag: true, ifMatch: true, bodyType: typeof(TransitionBody));

        return app;
    }

    private static RouteHandlerBuilder Changes(RouteHandlerBuilder route) =>
        route.Produces<AssessmentView>()
            .Produces<ValidationProblemDetails>(400, "application/problem+json")
            .ProducesProblem(404).ProducesProblem(409).ProducesProblem(412).ProducesProblem(413).ProducesProblem(428);

    private static async ValueTask<object?> AuthenticateAsync(
        EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var context = invocation.HttpContext;
        context.Response.Headers[HeaderNames.CacheControl] = "no-store";
        var keys = context.Request.Headers[KeyHeader];
        if (keys.Count == 1 && keys[0] is { Length: > 0 and <= 256 } key &&
            !string.IsNullOrWhiteSpace(key) && !key.Contains(','))
        {
            var store = context.RequestServices.GetRequiredService<IAssessmentStore>();
            var tenant = await store.AuthenticateAsync(key, context.RequestAborted);
            if (tenant is not null)
            {
                context.Items[TenantKey] = tenant;
                return await next(invocation);
            }
        }

        context.Response.Headers[HeaderNames.WWWAuthenticate] = "ApiKey realm=\"intake\"";
        return Problem(context, 401, "unauthorized", "Unauthorized", "Supply a valid X-Api-Key.");
    }

    private static TenantConfiguration Tenant(HttpContext context) => (TenantConfiguration)context.Items[TenantKey]!;

    private static async Task<IResult> CreateAsync(
        HttpContext context, IAssessmentStore store, TimeProvider clock, CancellationToken ct)
    {
        var errors = new ValidationErrors();
        using var json = await RequestValidation.ReadObjectAsync(context.Request, errors, ct);
        if (json is null)
            return ValidationProblem(context, errors);

        var now = clock.GetUtcNow();
        var tenant = Tenant(context);
        var submission = RequestValidation.ValidateIntake(
            json.RootElement, tenant, DateOnly.FromDateTime(now.UtcDateTime), errors);
        if (submission is null)
            return ValidationProblem(context, errors);

        var decision = AssessmentRules.Route(submission, tenant);
        var result = await store.CreateAsync(tenant, submission, decision, now, ct);
        if (result.Outcome == IntakeOutcome.Conflict)
            return Problem(context, 409, "external_order_conflict", "Conflicting submission",
                "The external order ID was already submitted with different data.",
                new() { ["externalOrderId"] = submission.ExternalOrderId });

        var created = result.Outcome == IntakeOutcome.Created;
        if (created)
            context.Response.Headers[HeaderNames.Location] = $"{BasePath}/{result.Assessment.Id:D}";

        return Representation(context, result.Assessment, created ? 201 : 200);
    }

    private static async Task<IResult> GetAsync(
        string id, HttpContext context, IAssessmentStore store, CancellationToken ct)
    {
        var assessment = await FindAsync(id, context, store, ct);
        return assessment is null ? Missing(context) : Representation(context, assessment);
    }

    private static async Task<IResult> HistoryAsync(
        string id, HttpContext context, IAssessmentStore store, CancellationToken ct)
    {
        var assessment = await FindAsync(id, context, store, ct);
        if (assessment is null)
            return Missing(context);

        var entries = await store.HistoryAsync(assessment.CorporationId, assessment.Id, ct);
        return Results.Ok(entries.Select(AuditView.From).ToArray());
    }

    private static async Task<IResult> ListAsync(
        HttpContext context, IAssessmentStore store, CursorCodec cursors, CancellationToken ct)
    {
        long corporationId = Tenant(context).CorporationId;
        var errors = new ValidationErrors();
        var (filters, pageSize, cursor) = RequestValidation.ValidateList(context.Request.Query, errors);
        PageKey? after = null;
        long watermark = 0;
        if (cursor is not null && !errors.Any &&
            !cursors.TryDecode(cursor, corporationId, filters, out watermark, out after))
            errors.Add("cursor", "Invalid cursor. Use the cursor from the previous page with the same filters.");

        if (filters.CountryCode is { } cc && RequestValidation.IsUppercaseCode(cc, 2) &&
            !await store.IsKnownCountryAsync(corporationId, cc, ct))
            errors.Add("countryCode", "Must be a known uppercase country code.");

        if (errors.Any)
            return ValidationProblem(context, errors);

        if (cursor is null)
            watermark = await store.GetWatermarkAsync(corporationId, ct);
        var results = await store.ListAsync(corporationId, filters, watermark, after, pageSize + 1, ct);
        var items = results.Take(pageSize).Select(a => AssessmentView.From(a, ETag(a))).ToArray();
        string? nextCursor = null;
        if (results.Count > pageSize)
        {
            var last = results[pageSize - 1];
            nextCursor = cursors.Encode(corporationId, filters, watermark, new(last.CreatedAtUtc, last.IntakeSeq));
        }

        return Results.Ok(new AssessmentPage(items, nextCursor));
    }

    private static Task<IResult> AddDocumentsAsync(
        string id, HttpContext context, IAssessmentStore store, TimeProvider clock, CancellationToken ct) =>
        MutateAsync(id, context, store, clock, ct, ParseDocumentsChange);

    private static Task<IResult> TransitionAsync(
        string id, HttpContext context, IAssessmentStore store, TimeProvider clock, CancellationToken ct) =>
        MutateAsync(id, context, store, clock, ct, ParseTransitionChange);

    private static async Task<IResult> MutateAsync(
        string id, HttpContext context, IAssessmentStore store, TimeProvider clock, CancellationToken ct,
        Func<JsonElement, Assessment, ValidationErrors, (string? Trigger, AppliedChange? Change)> parse)
    {
        var current = await FindAsync(id, context, store, ct);
        if (current is null)
            return Missing(context);

        if (!context.Request.Headers.TryGetValue(HeaderNames.IfMatch, out var tags) ||
            tags.Count == 0 || (tags.Count == 1 && string.IsNullOrWhiteSpace(tags[0])))
        {
            context.Response.Headers[HeaderNames.CacheControl] = "no-store";
            return Problem(context, 428, "if_match_required", "Precondition required",
                "Read the assessment request and supply its ETag in If-Match.");
        }

        if (tags.Count != 1 || !string.Equals(tags[0], ETag(current), StringComparison.Ordinal))
            return Stale(context);

        var errors = new ValidationErrors();
        using var json = await RequestValidation.ReadObjectAsync(context.Request, errors, ct);
        if (json is null)
            return ValidationProblem(context, errors);

        var (trigger, change) = parse(json.RootElement, current, errors);
        if (errors.Any)
            return ValidationProblem(context, errors);

        if (change is null)
            return Problem(context, 409, "state_conflict", "Change not allowed",
                "The requested change is not allowed in the current status.",
                new() { ["currentStatus"] = current.Status, ["attemptedTrigger"] = trigger });

        var updated = await store.UpdateAsync(current, change, clock.GetUtcNow(), ct);
        return updated is null ? Stale(context) : Representation(context, updated);
    }

    private static (string?, AppliedChange?) ParseDocumentsChange(
        JsonElement json, Assessment current, ValidationErrors errors)
    {
        var documents = RequestValidation.ValidateDocuments(json, current.Documents.Count, errors);
        return (AssessmentRules.DocumentsAdded, errors.Any ? null : AssessmentRules.AddDocuments(current, documents));
    }

    private static (string?, AppliedChange?) ParseTransitionChange(
        JsonElement json, Assessment current, ValidationErrors errors)
    {
        var action = RequestValidation.ValidateTransition(json, errors);
        return (action, errors.Any || action is null ? null : AssessmentRules.Transition(current, action));
    }

    private static Task<Assessment?> FindAsync(
        string id, HttpContext context, IAssessmentStore store, CancellationToken ct) =>
        Guid.TryParseExact(id, "D", out var guid)
            ? store.GetAsync(Tenant(context).CorporationId, guid, ct)
            : Task.FromResult<Assessment?>(null);

    private static string ETag(Assessment assessment) => $"\"{Convert.ToBase64String(assessment.Version)}\"";

    private static IResult Representation(HttpContext context, Assessment assessment, int status = 200)
    {
        context.Response.Headers[HeaderNames.ETag] = ETag(assessment);
        return Results.Json(AssessmentView.From(assessment), statusCode: status);
    }

    private static IResult Missing(HttpContext context) =>
        Problem(context, 404, "not_found", "Not found", "The assessment request was not found.");

    private static IResult Stale(HttpContext context) =>
        Problem(context, 412, "precondition_failed", "Precondition failed",
            "The supplied If-Match value does not match the current version. Read the request and retry if appropriate.");

    private static IResult ValidationProblem(HttpContext context, ValidationErrors errors) =>
        Problem(context, 400, "validation_failed", "Validation failed", "One or more fields are invalid.",
            new() { ["errors"] = errors.ToDictionary() });

    private static IResult Problem(
        HttpContext context, int status, string code, string title, string detail,
        Dictionary<string, object?>? extensions = null)
    {
        extensions ??= new();
        extensions["code"] = code;
        extensions["correlationId"] = context.Items[CorrelationKey] ?? context.TraceIdentifier;
        return Results.Problem(statusCode: status, detail: detail, type: $"urn:intake:problem:{code}",
            title: title, instance: context.Request.Path.Value, extensions: extensions);
    }

    private static async Task LogRequestAsync(HttpContext context, RequestDelegate next)
    {
        var correlation = CorrelationId(context);
        context.Items[CorrelationKey] = correlation;
        context.Response.Headers[CorrelationHeader] = correlation;
        var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Intake.Api.Requests");
        using var scope = logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = correlation });
        var started = Stopwatch.GetTimestamp();
        try
        {
            await next(context);
        }
        catch (BadHttpRequestException exception) when (!context.Response.HasStarted)
        {
            logger.LogWarning("Request rejected: HTTP {StatusCode}", exception.StatusCode);
            context.Response.Clear();
            context.Response.Headers[CorrelationHeader] = correlation;
            if (exception.StatusCode == StatusCodes.Status413PayloadTooLarge)
                await Problem(context, exception.StatusCode, "request_body_too_large", "Request body too large",
                    "The request body exceeds the server limit.").ExecuteAsync(context);
            else if (exception.StatusCode == StatusCodes.Status400BadRequest)
            {
                var errors = new ValidationErrors();
                errors.Add("$", "The request body could not be read.");
                await ValidationProblem(context, errors).ExecuteAsync(context);
            }
            else
                await Problem(context, exception.StatusCode, "request_rejected", "Request rejected",
                    "The server could not accept the request.").ExecuteAsync(context);
        }
        catch (Exception exception) when (exception is not OperationCanceledException && !context.Response.HasStarted)
        {
            // Do not stringify exceptions: provider messages can include SQL parameter values.
            logger.LogError("Request failed: {ExceptionType}", exception.GetType().Name);
            context.Response.Clear();
            context.Response.Headers[CorrelationHeader] = correlation;
            await Problem(context, 500, "internal_error", "Internal error",
                "The service could not process the request. Use the correlation ID when reporting the error.")
                .ExecuteAsync(context);
        }
        finally
        {
            var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "(unmatched)";
            logger.LogInformation("HTTP {Method} {Route} {StatusCode} in {ElapsedMs:F1} ms",
                context.Request.Method, route, context.Response.StatusCode, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }

    private static string CorrelationId(HttpContext context)
    {
        var headers = context.Request.Headers[CorrelationHeader];
        if (headers.Count == 1 && headers[0] is { Length: > 0 and <= 64 } proposed &&
            proposed.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
            return proposed;

        return Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier;
    }
}
