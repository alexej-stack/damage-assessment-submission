using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Intake.Api.Api;

public static partial class IntakeEndpoints
{
    private static void Describe(
        RouteHandlerBuilder endpoint, bool hasEtag = false, bool createsLocation = false, bool ifMatch = false,
        bool list = false, Type? bodyType = null)
    {
        endpoint.ProducesProblem(401).ProducesProblem(500);
        endpoint.AddOpenApiOperationTransformer(async (operation, context, ct) =>
        {
            // Do not attach IAcceptsMetadata: routing can otherwise return 415 before tenant auth.
            if (bodyType is not null)
            {
                var schema = await context.GetOrCreateSchemaAsync(bodyType, null, ct);
                operation.RequestBody = new OpenApiRequestBody
                {
                    Required = true,
                    Content = new Dictionary<string, OpenApiMediaType>
                    {
                        ["application/json"] = new() { Schema = schema }
                    }
                };
            }

            operation.Parameters ??= [];
            operation.Parameters.Add(Parameter(KeyHeader, ParameterLocation.Header,
                "The calling corporation's API key.", true));

            if (ifMatch)
                operation.Parameters.Add(Parameter("If-Match", ParameterLocation.Header,
                    "Exactly one strong, quoted ETag from the current assessment. Weak tags, lists and * do not match.",
                    true));

            if (list)
            {
                operation.Parameters.Add(Parameter("status", ParameterLocation.Query,
                    "Exact: AwaitingDocuments, Open, InReview, Completed, or Cancelled."));
                operation.Parameters.Add(Parameter("route", ParameterLocation.Query,
                    "Exact: ExpertReview, AutomaticReview, or ManualReview."));
                operation.Parameters.Add(Parameter("countryCode", ParameterLocation.Query,
                    "Exact uppercase country code associated with the caller."));
                operation.Parameters.Add(Parameter("createdFrom", ParameterLocation.Query, "Inclusive UTC ISO 8601 timestamp."));
                operation.Parameters.Add(Parameter("createdTo", ParameterLocation.Query, "Exclusive UTC ISO 8601 timestamp."));
                operation.Parameters.Add(Parameter("pageSize", ParameterLocation.Query, "From 1 to 100. Defaults to 50.",
                    schemaType: JsonSchemaType.Integer));
                operation.Parameters.Add(Parameter("cursor", ParameterLocation.Query, "Opaque cursor returned by the previous page."));
            }

            foreach (var (status, response) in operation.Responses ?? [])
            {
                if (response is not OpenApiResponse concrete)
                    continue;

                concrete.Headers ??= new Dictionary<string, IOpenApiHeader>();
                concrete.Headers[CorrelationHeader] = new OpenApiHeader
                {
                    Description = "Correlation identifier for the HTTP exchange.",
                    Schema = new OpenApiSchema { Type = JsonSchemaType.String }
                };
                if (hasEtag && status is "200" or "201")
                    concrete.Headers["ETag"] = new OpenApiHeader
                    {
                        Description = "Strong, quoted version of this assessment.",
                        Schema = new OpenApiSchema { Type = JsonSchemaType.String }
                    };
                if (createsLocation && status == "201")
                    concrete.Headers["Location"] = new OpenApiHeader
                    {
                        Description = "Relative URI of the created assessment request.",
                        Schema = new OpenApiSchema { Type = JsonSchemaType.String }
                    };
            }

        });
    }

    private static OpenApiParameter Parameter(
        string name, ParameterLocation location, string description, bool required = false,
        JsonSchemaType schemaType = JsonSchemaType.String) =>
        new()
        {
            Name = name,
            In = location,
            Description = description,
            Required = required,
            Schema = new OpenApiSchema { Type = schemaType }
        };
}
