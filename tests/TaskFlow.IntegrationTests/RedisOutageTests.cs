using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using TaskFlow.IntegrationTests.Infrastructure;

namespace TaskFlow.IntegrationTests;

/// <summary>
/// Redis is a cache and a backplane, not a dependency: when it stops answering, requests fall back to
/// PostgreSQL within the configured timeout instead of waiting on every call.
/// </summary>
public sealed class RedisOutageTests : IntegrationTestBase, IDisposable
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(2);

    private readonly UnresponsiveServer _redis = new();

    public RedisOutageTests(PostgresFixture postgres) : base(postgres)
    {
    }

    protected override IReadOnlyDictionary<string, string?> Settings => new Dictionary<string, string?>
    {
        ["ConnectionStrings:Redis"] = $"127.0.0.1:{_redis.Port}"
    };

    public void Dispose() => _redis.Dispose();

    [SkippableFact]
    public async Task Requests_stay_fast_when_redis_does_not_answer()
    {
        SkipWhenPostgresIsUnavailable();

        // Start the server (migrations, seeding) outside the measured calls.
        using (var anonymous = CreateClient())
            (await anonymous.GetAsync("/health/live")).EnsureSuccessStatusCode();

        var login = await TimedAsync(() => LoginAsync(Sara));
        using var sara = CreateClient(login.AccessToken);
        var workspace = await TimedAsync(() => DemoWorkspaceAsync(sara));
        var web = await TimedAsync(() => ProjectAsync(sara, workspace.Id, "WEB"));

        for (var i = 0; i < 3; i++)
        {
            var board = await TimedAsync(() => BoardAsync(sara, workspace.Id, web.Id));
            board.Columns.Should().NotBeEmpty();

            var created = await TimedAsync(() => CreateTaskAsync(sara, workspace.Id, web.Id, new { title = $"Offline cache {i}" }));
            created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        }

        var ready = await TimedAsync(() => sara.GetAsync("/health/ready"));
        ready.StatusCode.Should().Be(HttpStatusCode.OK, "a missing cache degrades the service but does not take it out of rotation");
        (await ready.Content.ReadAsStringAsync()).Should().Contain("Degraded");
    }

    private static async Task<T> TimedAsync<T>(Func<Task<T>> call)
    {
        var watch = Stopwatch.StartNew();
        var result = await call();
        watch.Elapsed.Should().BeLessThan(Budget);
        return result;
    }

    /// <summary>
    /// Accepts TCP connections and never answers, like a Redis server that hangs.
    /// </summary>
    private sealed class UnresponsiveServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly List<TcpClient> _clients = [];
        private readonly CancellationTokenSource _stop = new();

        public UnresponsiveServer()
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = AcceptAsync();
        }

        public int Port { get; }

        private async Task AcceptAsync()
        {
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                    lock (_clients)
                        _clients.Add(client);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
            {
            }
        }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
            lock (_clients)
            {
                foreach (var client in _clients)
                    client.Dispose();
            }

            _stop.Dispose();
        }
    }
}
