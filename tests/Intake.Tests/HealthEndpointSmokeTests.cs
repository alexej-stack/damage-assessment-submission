using System.Net;
using System.Text.Json;
using Intake.Api;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using NUnit.Framework;

namespace Intake.Tests;

public sealed class HealthEndpointSmokeTests
{
    [Test]
    public Task Health_reports_healthy_for_a_started_host() =>
        WithStartedHostAsync(async (client, ct) =>
        {
            using var response = await client.GetAsync("/health", ct);
            await AssertHealthyAsync(response, ct);
        });

    [Test]
    public Task Ready_retains_healthy_plain_text_when_all_checks_pass() =>
        WithStartedHostAsync(async (client, ct) =>
        {
            using var response = await client.GetAsync("/ready", ct);
            await AssertHealthyAsync(response, ct);
        }, services =>
        {
            services.Configure<HealthCheckServiceOptions>(options => options.Registrations.Clear());
            services.AddHealthChecks().AddCheck("ready-smoke", () => HealthCheckResult.Healthy());
        });

    [TestCase("GET", "/missing", HttpStatusCode.NotFound, "not_found")]
    [TestCase("PUT", "/api/assessment-requests", HttpStatusCode.MethodNotAllowed, "method_not_allowed")]
    [TestCase("GET", "/ready", HttpStatusCode.ServiceUnavailable, "not_ready")]
    public Task Host_errors_return_correlated_problem_details(
        string method, string path, HttpStatusCode status, string code) =>
        WithStartedHostAsync(async (client, ct) =>
        {
            const string correlation = "host-error-smoke";
            using var request = new HttpRequestMessage(new HttpMethod(method), path);
            request.Headers.Add("X-Correlation-Id", correlation);
            using var response = await client.SendAsync(request, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            Assert.Multiple(() =>
            {
                Assert.That(response.StatusCode, Is.EqualTo(status));
                Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/problem+json"));
                Assert.That(response.Headers.TryGetValues("X-Correlation-Id", out var returned), Is.True);
                Assert.That(returned?.Single(), Is.EqualTo(correlation));
                if (status == HttpStatusCode.MethodNotAllowed)
                    Assert.That(response.Content.Headers.Allow, Does.Contain("GET").And.Contain("POST"));
            });

            using var problem = JsonDocument.Parse(body);
            Assert.Multiple(() =>
            {
                Assert.That(problem.RootElement.GetProperty("type").GetString(), Is.EqualTo($"urn:intake:problem:{code}"));
                Assert.That(problem.RootElement.GetProperty("status").GetInt32(), Is.EqualTo((int)status));
                Assert.That(problem.RootElement.GetProperty("code").GetString(), Is.EqualTo(code));
                Assert.That(problem.RootElement.GetProperty("correlationId").GetString(), Is.EqualTo(correlation));
                Assert.That(problem.RootElement.GetProperty("instance").GetString(), Is.EqualTo(path));
            });
        });

    [Test]
    public Task OpenApi_documents_body_size_rejections() =>
        WithStartedHostAsync(async (client, ct) =>
        {
            using var response = await client.GetAsync("/openapi/v1.json", ct);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var paths = document.RootElement.GetProperty("paths");
            foreach (var path in new[] { "/api/assessment-requests", "/api/assessment-requests/{id}/documents", "/api/assessment-requests/{id}/transitions" })
                Assert.That(paths.GetProperty(path).GetProperty("post").GetProperty("responses").TryGetProperty("413", out _), Is.True, path);
        });

    [TestCase("not-base64", TestName = "Startup_rejects_malformed_cursor_key")]
    [TestCase("AQIDBA==", TestName = "Startup_rejects_short_cursor_key")]
    public void Startup_rejects_invalid_cursor_key(string key)
    {
        var exception = Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await using var app = IntakeApp.Build(
                ["--urls", "http://127.0.0.1:0", "--ConnectionStrings:IntakeDb=", $"--Pagination:SigningKey={key}"]);
        });
        Assert.That(exception!.Message, Does.Contain("Pagination:SigningKey"));
    }

    private static async Task AssertHealthyAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var body = await response.Content.ReadAsStringAsync(ct);
        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("text/plain"));
            Assert.That(body, Is.EqualTo("Healthy"));
        });
    }

    private static async Task WithStartedHostAsync(
        Func<HttpClient, CancellationToken, Task> test,
        Action<IServiceCollection>? configureServices = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var app = IntakeApp.Build(
            ["--urls", "http://127.0.0.1:0", "--ConnectionStrings:IntakeDb="], configureServices);
        await app.StartAsync(timeout.Token);

        try
        {
            using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            await test(client, timeout.Token);
        }
        finally
        {
            using var stopTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await app.StopAsync(stopTimeout.Token);
        }
    }
}
