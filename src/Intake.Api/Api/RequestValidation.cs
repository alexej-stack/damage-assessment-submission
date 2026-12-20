using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Intake.Api.Domain;

namespace Intake.Api.Api;

internal sealed class ValidationErrors
{
    private readonly Dictionary<string, List<string>> _items = new(StringComparer.Ordinal);

    public bool Any => _items.Count != 0;

    public void Add(string field, string message)
    {
        if (!_items.TryGetValue(field, out var messages))
            _items[field] = messages = [];
        messages.Add(message);
    }

    public Dictionary<string, string[]> ToDictionary() =>
        _items.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray(), StringComparer.Ordinal);
}

internal static partial class RequestValidation
{
    private static readonly string[] IntakeFields =
    [
        "externalOrderId", "countryCode", "currency", "estimatedDamageAmount", "damageType",
        "incidentDate", "isEmergency", "documents"
    ];

    public static async Task<JsonDocument?> ReadObjectAsync(HttpRequest request, ValidationErrors errors, CancellationToken ct)
    {
        try
        {
            var document = await JsonDocument.ParseAsync(request.Body, cancellationToken: ct);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                try
                {
                    // JsonDocument can defer Unicode decoding until a property is accessed.
                    foreach (var property in document.RootElement.EnumerateObject())
                        _ = property.Name;
                    return document;
                }
                catch (InvalidOperationException)
                {
                    document.Dispose();
                    errors.Add("$", "The request body contains an invalid JSON property name.");
                    return null;
                }
            }

            document.Dispose();
            errors.Add("$", "The request body must be a JSON object.");
        }
        catch (JsonException)
        {
            errors.Add("$", "The request body must contain valid JSON.");
        }

        return null;
    }

    public static IntakeSubmission? ValidateIntake(
        JsonElement json, TenantConfiguration tenant, DateOnly today, ValidationErrors errors)
    {
        CheckDuplicateKeys(json, IntakeFields, errors);

        var order = RequiredString(json, "externalOrderId", errors)?.Trim();
        if (order is not null && (order.Length is < 1 or > 64))
            errors.Add("externalOrderId", "Must contain 1 to 64 characters after trimming.");

        var country = RequiredString(json, "countryCode", errors);
        CountryPolicy? policy = null;
        if (country is not null)
        {
            if (!IsUppercaseCode(country, 2) ||
                !tenant.Countries.TryGetValue(country, out policy))
                errors.Add("countryCode", "Must be an uppercase country code configured for this corporation.");
        }

        var currency = RequiredString(json, "currency", errors);
        if (currency is not null &&
            (!IsUppercaseCode(currency, 3) || (policy is not null && currency != policy.Currency)))
            errors.Add("currency", "Must be the exact uppercase currency of the selected country.");

        decimal amount = 0;
        var amountValue = Get(json, "estimatedDamageAmount");
        if (IsMissing(amountValue))
            errors.Add("estimatedDamageAmount", "This field is required.");
        else if (!TryReadMoney(amountValue, out amount))
            errors.Add("estimatedDamageAmount",
                "Must be a positive number with up to 26 integer digits and two decimal places.");

        var damage = RequiredString(json, "damageType", errors);
        if (damage is not null && !AssessmentRules.IsDamageType(damage))
            errors.Add("damageType", "Must be Water, Fire, Storm, Glass or Other.");

        var dateText = RequiredString(json, "incidentDate", errors);
        DateOnly incidentDate = default;
        if (dateText is not null)
        {
            if (!DateOnly.TryParseExact(dateText, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out incidentDate))
                errors.Add("incidentDate", "Must use a valid yyyy-MM-dd date.");
            else if (incidentDate < today.AddYears(-3) || incidentDate > today)
                errors.Add("incidentDate", "Must be between three years ago and today (UTC), inclusive.");
        }

        var emergencyToken = Get(json, "isEmergency");
        var emergency = emergencyToken.ValueKind == JsonValueKind.True;
        if (!IsMissing(emergencyToken) && emergencyToken.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            errors.Add("isEmergency", "Must be a boolean.");

        var documents = ReadDocuments(json, errors, false, 0);
        return errors.Any ? null : new(order!, country!, currency!, amount, damage!, incidentDate, emergency, documents);
    }

    public static IReadOnlyList<string> ValidateDocuments(
        JsonElement json, int existingCount, ValidationErrors errors)
    {
        CheckDuplicateKeys(json, ["documents"], errors);
        return ReadDocuments(json, errors, true, existingCount);
    }

    public static string? ValidateTransition(JsonElement json, ValidationErrors errors)
    {
        CheckDuplicateKeys(json, ["action"], errors);
        var action = RequiredString(json, "action", errors);
        if (action is not null && !AssessmentRules.IsAction(action))
            errors.Add("action", "Must be Start, Complete or Cancel.");
        return action;
    }

    private static IReadOnlyList<string> ReadDocuments(
        JsonElement json, ValidationErrors errors, bool required, int existingCount)
    {
        var items = Get(json, "documents");
        if (IsMissing(items))
        {
            if (required)
                errors.Add("documents", "At least one document is required.");
            return [];
        }

        if (items.ValueKind != JsonValueKind.Array)
        {
            errors.Add("documents", "Must be an array.");
            return [];
        }

        int count = items.GetArrayLength();
        if (required && count == 0)
            errors.Add("documents", "At least one document is required.");
        if (count > AssessmentRules.MaxDocuments - existingCount)
            errors.Add("documents", "A request may contain at most 20 documents in total, including duplicates.");

        var documents = new List<string>(Math.Min(count, AssessmentRules.MaxDocuments));
        int index = 0;
        foreach (var item in items.EnumerateArray())
        {
            if (StringValue(item) is { } document && AssessmentRules.IsDocument(document))
            {
                if (documents.Count < AssessmentRules.MaxDocuments)
                    documents.Add(document);
            }
            else
                errors.Add($"documents[{index}]", "Must be Invoice, CostEstimate, DamagePhoto or Other.");
            index++;
        }

        return documents;
    }

    private static string? RequiredString(JsonElement json, string field, ValidationErrors errors)
    {
        var value = Get(json, field);
        if (IsMissing(value))
            errors.Add(field, "This field is required.");
        else if (StringValue(value) is { } text)
            return text;
        else
            errors.Add(field, "Must be a string.");
        return null;
    }

    private static void CheckDuplicateKeys(JsonElement json, string[] known, ValidationErrors errors)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var reported = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in json.EnumerateObject())
        {
            var key = known.FirstOrDefault(name => property.NameEquals(name));
            if (key is not null && !seen.Add(key) && reported.Add(key))
                errors.Add(key, "Must not occur more than once.");
        }
    }

    private static string? StringValue(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String)
            return null;

        try
        {
            return value.GetString();
        }
        catch (InvalidOperationException)
        {
            // A syntactically valid JSON string can contain an unpaired UTF-16 surrogate escape.
            return null;
        }
    }

    private static JsonElement Get(JsonElement json, string name) =>
        json.TryGetProperty(name, out var value) ? value : default;

    private static bool IsMissing(JsonElement value) =>
        value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined;

    public static bool IsUppercaseCode(string code, int length) =>
        code.Length == length && code.All(c => c is >= 'A' and <= 'Z');

    private const decimal MaximumAmount = 99999999999999999999999999.99m;

    private static bool TryReadMoney(JsonElement value, out decimal amount)
    {
        amount = 0;
        if (value.ValueKind != JsonValueKind.Number)
            return false;

        // Validate effective scale before TryGetDecimal: its parse may otherwise round a number.
        ReadOnlySpan<char> raw = value.GetRawText();
        int e = raw.IndexOfAny('e', 'E');
        int end = e >= 0 ? e : raw.Length;
        int dot = raw[..end].IndexOf('.');
        int exponent = 0;
        if (e >= 0 && !int.TryParse(raw[(e + 1)..], NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out exponent))
            return false;
        int fractionalDigits = dot >= 0 ? end - dot - 1 : 0;
        if ((long)fractionalDigits - exponent > 2)
            return false;

        return value.TryGetDecimal(out amount) && amount > 0 && amount <= MaximumAmount;
    }

    public static (ListFilter Filter, int PageSize, string? Cursor) ValidateList(
        IQueryCollection query, ValidationErrors errors)
    {
        string? Read(string field)
        {
            if (!query.TryGetValue(field, out var values))
                return null;
            if (values.Count != 1 || string.IsNullOrEmpty(values[0]))
            {
                errors.Add(field, "Supply one nonempty value.");
                return null;
            }
            return values[0];
        }

        DateTimeOffset? ReadUtc(string field)
        {
            var value = Read(field);
            if (value is null)
                return null;

            if (value.Length <= 33 && UtcTimestamp().IsMatch(value) &&
                DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                return parsed.ToUniversalTime();

            errors.Add(field, "Must be an ISO 8601 UTC timestamp (Z or +00:00).");
            return null;
        }

        var status = Read("status");
        if (status is not null && !AssessmentRules.IsStatus(status))
            errors.Add("status", "Unknown status.");
        var route = Read("route");
        if (route is not null && !AssessmentRules.IsRoute(route))
            errors.Add("route", "Unknown route.");
        var country = Read("countryCode");
        if (country is not null && !IsUppercaseCode(country, 2))
            errors.Add("countryCode", "Must be a known uppercase country code.");

        var from = ReadUtc("createdFrom");
        var to = ReadUtc("createdTo");
        if (from > to)
            errors.Add("createdTo", "Must not precede createdFrom.");

        int pageSize = 50;
        var size = Read("pageSize");
        if (size is not null && (size.Length > 3 ||
            !int.TryParse(size, NumberStyles.None, CultureInfo.InvariantCulture, out pageSize) ||
            pageSize is < 1 or > 100))
            errors.Add("pageSize", "Must be an integer from 1 to 100.");

        return (new(status, route, country, from, to), pageSize, Read("cursor"));
    }

    [GeneratedRegex(@"\A[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]{1,7})?(?:Z|\+00:00)\z",
        RegexOptions.CultureInvariant)]
    private static partial Regex UtcTimestamp();
}
