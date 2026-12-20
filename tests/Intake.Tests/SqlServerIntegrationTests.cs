using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Intake.Api;
using Intake.Api.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Intake.Tests;

[TestFixture]
[Category("SqlIntegration")]
[NonParallelizable]
public sealed partial class SqlServerIntegrationTests
{
    private const string Api = "/api/assessment-requests";
    private const string KeyA = "demo-corporation-a-assessment-2026";
    private const string KeyB = "demo-corporation-b-assessment-2026";
    private const string TestSqlVariable = "INTAKE_TEST_SQL";
    private const string TestImageVariable = "INTAKE_TEST_SQL_IMAGE";
    private const string SqlImage = "mcr.microsoft.com/mssql/server:2022-CU27-GDR2-ubuntu-22.04";
    private static readonly DateTimeOffset FixedUtc = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private IContainer? _container;
    private string _masterConnection = null!;
    private string _applicationConnection = null!;
    private string? _allocatedCatalog;
    private readonly List<WebApplication> _hosts = [];
    private readonly List<HttpClient> _clients = [];
    private HttpClient _client = null!;
    private TestClock _clock = null!;
    private string _cursorSigningKey = null!;

    [OneTimeSetUp]
    public async Task StartSqlServer()
    {
        var local = Environment.GetEnvironmentVariable(TestSqlVariable);
        if (!string.IsNullOrWhiteSpace(local))
        {
            var connection = new SqlConnectionStringBuilder(local)
            {
                InitialCatalog = "master",
                FailoverPartner = string.Empty
            };
            Assert.That(IsLocalSqlServer(connection.DataSource), Is.True,
                $"Only a dedicated local test SQL Server is supported by {TestSqlVariable}.");
            _masterConnection = connection.ConnectionString;
            await WaitForSqlAsync(TimeSpan.FromSeconds(15));
            return;
        }

        // Docker CLI's local Windows pipe URI has four slashes. Docker.DotNet
        // recognizes the same local pipe in its two-slash form.
        const string cliLocalPrefix = "npipe:////./pipe/";
        var dockerHost = OperatingSystem.IsWindows() ? Environment.GetEnvironmentVariable("DOCKER_HOST") : null;
        var normalizeHost = dockerHost is not null && Regex.IsMatch(dockerHost,
            @"\Anpipe:////\./pipe/[a-zA-Z0-9_.-]+\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        try
        {
            if (normalizeHost)
            {
                Environment.SetEnvironmentVariable("DOCKER_HOST", $"npipe://./pipe/{dockerHost![cliLocalPrefix.Length..]}");
            }
            var image = Environment.GetEnvironmentVariable(TestImageVariable) ?? SqlImage;
            var sqlTestPassword = $"Local-Test_9Z-{Guid.NewGuid():N}";
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(6));
            _container = new ContainerBuilder(image)
                .WithEnvironment("ACCEPT_EULA", "Y")
                .WithEnvironment("MSSQL_PID", "Developer")
                .WithEnvironment("MSSQL_SA_PASSWORD", sqlTestPassword)
                .WithPortBinding(1433, true)
                .WithCreateParameterModifier(parameters =>
                    parameters.HostConfig!.PortBindings!["1433/tcp"].Single().HostIP = "127.0.0.1")
                .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(1433))
                .Build();
            await _container.StartAsync(timeout.Token);
            _masterConnection = new SqlConnectionStringBuilder
            {
                DataSource = $"{_container.Hostname},{_container.GetMappedPublicPort(1433)}",
                InitialCatalog = "master",
                UserID = "sa",
                Password = sqlTestPassword,
                Encrypt = SqlConnectionEncryptOption.Mandatory,
                TrustServerCertificate = true,
                ConnectTimeout = 3
            }.ConnectionString;
            await WaitForSqlAsync(TimeSpan.FromSeconds(40));
        }
        catch (Exception ex)
        {
            var cause = ex.GetBaseException();
            var diagnostic = cause.Message == "The endpoint is not a npipe URI."
                ? "Docker rejected the local named-pipe URI; use npipe://./pipe/<name> or leave DOCKER_HOST unset."
                : $"Startup error {cause.GetType().Name} (0x{cause.HResult:X8}) in {cause.TargetSite?.DeclaringType?.Name ?? "the runtime"}.";
            Assert.Fail($"SQL integration requires a working local Docker engine with Linux containers, "
                + $"or {TestSqlVariable} pointing to a dedicated local SQL Server with CREATE DATABASE rights. "
                + $"No in-memory fallback is used. {diagnostic}");
        }
        finally
        {
            if (normalizeHost)
            {
                Environment.SetEnvironmentVariable("DOCKER_HOST", dockerHost);
            }
        }
    }

    [OneTimeTearDown]
    public async Task StopSqlServer()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }

    [SetUp]
    public async Task SetUpSqlAndHost()
    {
        _clock = new TestClock(FixedUtc);
        _cursorSigningKey = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        var catalog = $"IntakeTests_{Guid.NewGuid():N}";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using (var sql = new SqlConnection(_masterConnection))
        {
            await sql.OpenAsync(timeout.Token);
            await using var command = sql.CreateCommand();
            // The catalog name is derived solely from this test's server-generated GUID.
            command.CommandText = $"CREATE DATABASE [{catalog}]";
            await command.ExecuteNonQueryAsync(timeout.Token);
            _allocatedCatalog = catalog;
        }

        _applicationConnection = new SqlConnectionStringBuilder(_masterConnection)
        {
            InitialCatalog = catalog
        }.ConnectionString;
        try
        {
            await using var migrationHost = BuildHost();
            await using (var scope = migrationHost.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<IntakeDbContext>();
                await db.Database.MigrateAsync(timeout.Token);
            }
            (_client, _) = await StartHostAsync();
        }
        catch
        {
            await TearDownSqlAndHost();
            throw;
        }
    }

    [TearDown]
    public async Task TearDownSqlAndHost()
    {
        try
        {
            foreach (var client in _clients)
            {
                client.Dispose();
            }
            foreach (var host in _hosts)
            {
                await host.DisposeAsync();
            }
        }
        finally
        {
            _hosts.Clear();
            _clients.Clear();
        }

        if (_allocatedCatalog is not { } catalog)
        {
            return;
        }
        if (!Regex.IsMatch(catalog, "^IntakeTests_[a-f0-9]{32}$", RegexOptions.CultureInvariant))
        {
            throw new InvalidOperationException("The generated test catalog name is invalid.");
        }

        // Clear only the test catalog's pool, not unrelated pools in the test process.
        using (var applicationConnection = new SqlConnection(_applicationConnection))
        {
            SqlConnection.ClearPool(applicationConnection);
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var sql = new SqlConnection(_masterConnection);
        await sql.OpenAsync(timeout.Token);
        await using var command = sql.CreateCommand();
        command.CommandText = $"ALTER DATABASE [{catalog}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{catalog}]";
        await command.ExecuteNonQueryAsync(timeout.Token);
        _allocatedCatalog = null;
    }

    private WebApplication BuildHost(Action<IServiceCollection>? configure = null)
    {
        return IntakeApp.Build(
            ["--urls=http://127.0.0.1:0",
             $"--ConnectionStrings:IntakeDb={_applicationConnection}",
             $"--Pagination:SigningKey={_cursorSigningKey}",
             "--Notifications:Enabled=false"],
            services =>
            {
                services.AddSingleton<TimeProvider>(_clock);
                configure?.Invoke(services);
            });
    }

    private async Task<(HttpClient Client, WebApplication Host)> StartHostAsync(
        Action<IServiceCollection>? configure = null)
    {
        var host = BuildHost(configure);
        _hosts.Add(host);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await host.StartAsync(timeout.Token);
        var client = new HttpClient
        {
            BaseAddress = new Uri(host.Urls.Single()),
            Timeout = TimeSpan.FromSeconds(30)
        };
        _clients.Add(client);
        return (client, host);
    }

    private async Task<T> ReadDbAsync<T>(Func<IntakeDbContext, Task<T>> query)
    {
        await using var scope = _hosts[0].Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<IntakeDbContext>());
    }

    private async Task WaitForSqlAsync(TimeSpan budget)
    {
        using var timeout = new CancellationTokenSource(budget);
        SqlException? last = null;
        while (!timeout.IsCancellationRequested)
        {
            try
            {
                await using var sql = new SqlConnection(_masterConnection);
                await sql.OpenAsync(timeout.Token);
                return;
            }
            catch (SqlException ex)
            {
                last = ex;
            }

            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(350), timeout.Token);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                break;
            }
        }
        throw new TimeoutException("Local SQL Server did not accept connections in the startup window.", last);
    }

    private static bool IsLocalSqlServer(string source)
    {
        if (source.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase))
        {
            source = source[4..];
        }
        var host = source.Split(',', '\\')[0].Trim('[', ']');
        return host is "." or "(local)" or "(localdb)"
            || host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || (IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address));
    }

    private static Dictionary<string, object?> Order(string id, params string[] documents) => new()
    {
        ["externalOrderId"] = id,
        ["countryCode"] = "DE",
        ["currency"] = "EUR",
        ["estimatedDamageAmount"] = 4200.50m,
        ["damageType"] = "Water",
        ["incidentDate"] = "2026-11-18",
        ["isEmergency"] = false,
        ["documents"] = documents
    };

    private static async Task<ApiResponse> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body = null,
        string? key = KeyA,
        string? etag = null,
        string bodyMediaType = "application/json")
    {
        using var request = new HttpRequestMessage(method, path);
        if (key is not null)
        {
            request.Headers.Add("X-Api-Key", key);
        }
        if (etag is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", etag);
        }
        if (body is not null)
        {
            request.Content = new StringContent(body is string raw ? raw : JsonSerializer.Serialize(body),
                Encoding.UTF8, bodyMediaType);
        }

        using var response = await client.SendAsync(request);
        var rawText = await response.Content.ReadAsStringAsync();
        JsonElement document = default;
        if (!string.IsNullOrWhiteSpace(rawText)
            && response.Content.Headers.ContentType?.MediaType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true)
        {
            using var parsed = JsonDocument.Parse(rawText);
            document = parsed.RootElement.Clone();
        }
        var correlationId = response.Headers.TryGetValues("X-Correlation-Id", out var ids) ? ids.Single() : null;
        return new ApiResponse(response.StatusCode, document, response.Headers.ETag?.ToString(),
            response.Headers.Location?.OriginalString, response.Content.Headers.ContentType?.MediaType, correlationId, rawText);
    }

    private static async Task<T[]> RaceAsync<T>(int count, Func<int, Task<T>> call)
    {
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = Enumerable.Range(0, count).Select(async index =>
        {
            await start.Task;
            return await call(index);
        }).ToArray();
        start.SetResult();
        return await Task.WhenAll(pending);
    }

    private static string[] Values(JsonElement array) =>
        array.EnumerateArray().Select(value => value.GetString()!).ToArray();

    private static void Status(ApiResponse result, HttpStatusCode expected) =>
        Assert.That(result.Status, Is.EqualTo(expected), result.Raw);

    private static void Problem(ApiResponse result, HttpStatusCode expected, string code)
    {
        Status(result, expected);
        Assert.That(result.ContentType, Is.EqualTo("application/problem+json"));
        Assert.That(result.Body.GetProperty("status").GetInt32(), Is.EqualTo((int)expected));
        Assert.That(result.Body.GetProperty("code").GetString(), Is.EqualTo(code));
        Assert.That(result.CorrelationId, Is.Not.Null.And.Not.Empty);
        Assert.That(result.Body.GetProperty("correlationId").GetString(), Is.EqualTo(result.CorrelationId));
    }

    private sealed record ApiResponse(HttpStatusCode Status, JsonElement Body, string? ETag,
        string? Location, string? ContentType, string? CorrelationId, string Raw)
    {
        public Guid Id => Body.GetProperty("id").GetGuid();
        public string Get(string field) => Body.GetProperty(field).GetString()!;
        public DateTimeOffset Created => Body.GetProperty("createdAtUtc").GetDateTimeOffset();
        public string[] GetArray(string field) => Values(Body.GetProperty(field));
    }

    private sealed class TestClock(DateTimeOffset initial) : TimeProvider
    {
        private long _utcTicks = initial.UtcTicks;
        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _utcTicks), TimeSpan.Zero);
        public void Advance(TimeSpan by) => Interlocked.Add(ref _utcTicks, by.Ticks);
    }
}
