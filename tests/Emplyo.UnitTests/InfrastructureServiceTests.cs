using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Emplyo.Application.Common.Interfaces;
using Emplyo.Domain.Enums;
using Emplyo.Infrastructure.Services;
using Emplyo.UnitTests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Emplyo.UnitTests;

public class EmailOutboxServiceTests
{
    private static readonly DateTime Now = new(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);

    private static EmailOutboxService Create(Emplyo.Infrastructure.Persistence.AppDbContext db,
        IAppEmailSender sender, FakeClock clock, EmailOutboxOptions? options = null)
        => new(db, sender, clock, new EfTransactionRunner(db), options ?? new EmailOutboxOptions(),
            NullLogger<EmailOutboxService>.Instance);

    [Fact]
    public async Task Enqueue_persists_a_pending_message()
    {
        using var db = TestDb.Create();
        var service = Create(db, new FakeEmailSender { IsEnabled = true }, new FakeClock { UtcNow = Now });

        await service.EnqueueAsync("to@test.local", "Subject", "<p>Body</p>");

        var message = Assert.Single(db.EmailOutboxMessages);
        Assert.Equal(EmailOutboxStatus.Pending, message.Status);
        Assert.Equal(Now, message.NextAttemptAtUtc);
        Assert.Equal(0, message.Attempts);
    }

    [Fact]
    public async Task Processor_sends_pending_messages_and_marks_them_sent()
    {
        using var db = TestDb.Create();
        var sender = new FakeEmailSender { IsEnabled = true };
        var clock = new FakeClock { UtcNow = Now };
        var service = Create(db, sender, clock);
        await service.EnqueueAsync("to@test.local", "Subject", "<p>Body</p>");

        var sent = await service.ProcessPendingAsync();

        Assert.Equal(1, sent);
        var message = Assert.Single(db.EmailOutboxMessages);
        Assert.Equal(EmailOutboxStatus.Sent, message.Status);
        Assert.Equal(1, message.Attempts);
        Assert.Equal(Now, message.SentAtUtc);
        var delivered = Assert.Single(sender.Sent);
        Assert.Equal("to@test.local", delivered.To);
    }

    [Fact]
    public async Task Processor_does_nothing_when_email_is_disabled()
    {
        using var db = TestDb.Create();
        var sender = new FakeEmailSender { IsEnabled = false };
        var service = Create(db, sender, new FakeClock { UtcNow = Now });
        await service.EnqueueAsync("to@test.local", "Subject", "Body");

        Assert.Equal(0, await service.ProcessPendingAsync());
        Assert.Equal(EmailOutboxStatus.Pending, (await Task.FromResult(db.EmailOutboxMessages.Single())).Status);
    }

    [Fact]
    public async Task Failed_delivery_reschedules_with_backoff_and_eventually_fails()
    {
        using var db = TestDb.Create();
        var sender = new FailingOnceSender();
        var clock = new FakeClock { UtcNow = Now };
        var options = new EmailOutboxOptions { MaxAttempts = 2, BaseRetryDelaySeconds = 60 };
        var service = Create(db, sender, clock, options);
        await service.EnqueueAsync("to@test.local", "Subject", "Body");

        // First attempt fails: stays Pending with exponential backoff.
        Assert.Equal(0, await service.ProcessPendingAsync());
        var message = db.EmailOutboxMessages.Single();
        Assert.Equal(EmailOutboxStatus.Pending, message.Status);
        Assert.Equal(1, message.Attempts);
        Assert.Equal(Now.AddSeconds(60), message.NextAttemptAtUtc);
        Assert.Contains("SMTP down", message.LastError);

        // Before the retry window it is not picked up again.
        Assert.Equal(0, await service.ProcessPendingAsync());

        // After the backoff window the retry succeeds.
        clock.UtcNow = Now.AddSeconds(61);
        Assert.Equal(1, await service.ProcessPendingAsync());
        message = db.EmailOutboxMessages.Single();
        Assert.Equal(EmailOutboxStatus.Sent, message.Status);
        Assert.Equal(2, message.Attempts);
    }

    [Fact]
    public async Task Permanently_failing_message_is_marked_failed_after_max_attempts()
    {
        using var db = TestDb.Create();
        var sender = new FakeEmailSender { IsEnabled = true, ThrowOnSend = new InvalidOperationException("boom") };
        var clock = new FakeClock { UtcNow = Now };
        var options = new EmailOutboxOptions { MaxAttempts = 1 };
        var service = Create(db, sender, clock, options);
        await service.EnqueueAsync("to@test.local", "Subject", "Body");

        Assert.Equal(0, await service.ProcessPendingAsync());

        var message = db.EmailOutboxMessages.Single();
        Assert.Equal(EmailOutboxStatus.Failed, message.Status);
        Assert.Equal(1, message.Attempts);
        Assert.Equal(Now, message.ProcessedAtUtc);
    }

    private sealed class FailingOnceSender : IAppEmailSender
    {
        public bool IsEnabled => true;
        public int Calls { get; private set; }

        public Task SendAsync(string toEmail, string subject, string htmlBody, CancellationToken ct = default)
        {
            Calls++;
            if (Calls == 1) throw new InvalidOperationException("SMTP down");
            return Task.CompletedTask;
        }
    }
}

public class EfTransactionRunnerTests
{
    [Fact]
    public async Task Committed_work_is_persisted_and_returns_the_result()
    {
        using var db = TestDb.Create();
        var runner = new EfTransactionRunner(db);

        var id = await runner.ExecuteAsync(async ct =>
        {
            var type = new Emplyo.Domain.Entities.LeaveType { Name = "Annual", IsPaid = true, IsActive = true };
            db.LeaveTypes.Add(type);
            await db.SaveChangesAsync(ct);
            return type.Id;
        });

        Assert.True(id > 0);
        Assert.Equal(1, await Task.FromResult(db.LeaveTypes.Count()));
    }

    [Fact]
    public async Task Thrown_exception_rolls_back_and_is_propagated()
    {
        using var db = TestDb.Create();
        var runner = new EfTransactionRunner(db);

        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.ExecuteAsync(async ct =>
        {
            db.LeaveTypes.Add(new Emplyo.Domain.Entities.LeaveType { Name = "Rollback", IsPaid = true, IsActive = true });
            await db.SaveChangesAsync(ct);
            throw new InvalidOperationException("abort");
        }));

        db.ChangeTracker.Clear();
        Assert.Equal(0, await Task.FromResult(db.LeaveTypes.Count()));
    }

    [Fact]
    public async Task Non_generic_overload_executes_the_action()
    {
        using var db = TestDb.Create();
        var runner = new EfTransactionRunner(db);
        var ran = false;

        await runner.ExecuteAsync(_ => { ran = true; return Task.CompletedTask; });

        Assert.True(ran);
    }
}

public class ClamAvMalwareScannerTests
{
    private static readonly byte[] Eicar = "X5O!P%@AP[4\\PZX54(P^)7CC)7}$EICAR-STANDARD-ANTIVIRUS-TEST-FILE!$H+H*"u8.ToArray();

    [Fact]
    public async Task Disabled_scanner_returns_clean_without_connecting()
    {
        var scanner = new ClamAvMalwareScanner(new MalwareScanningOptions { Enabled = false, Host = "127.0.0.1", Port = 1 },
            NullLogger<ClamAvMalwareScanner>.Instance);
        var result = await scanner.ScanAsync(new MemoryStream("hello"u8.ToArray()), "file.txt");
        Assert.True(result.IsClean);
    }

    [Fact]
    public async Task Scanner_streams_content_and_accepts_clean_response()
    {
        await using var server = new FakeClamdServer("stream: OK\0");
        var scanner = new ClamAvMalwareScanner(new MalwareScanningOptions
        {
            Enabled = true,
            Host = "127.0.0.1",
            Port = server.Port,
            TimeoutSeconds = 5
        }, NullLogger<ClamAvMalwareScanner>.Instance);

        var result = await scanner.ScanAsync(new MemoryStream("safe bytes"u8.ToArray()), "safe.txt");

        Assert.True(result.IsClean);
        Assert.Equal("safe bytes"u8.ToArray(), server.ReceivedPayload);
        Assert.Equal("zINSTREAM\0", Encoding.ASCII.GetString(server.ReceivedCommand));
    }

    [Fact]
    public async Task Scanner_maps_found_response_to_infected_result()
    {
        await using var server = new FakeClamdServer("stream: Eicar-Test-Signature FOUND\0");
        var scanner = new ClamAvMalwareScanner(new MalwareScanningOptions
        {
            Enabled = true,
            Host = "127.0.0.1",
            Port = server.Port,
            TimeoutSeconds = 5
        }, NullLogger<ClamAvMalwareScanner>.Instance);

        var result = await scanner.ScanAsync(new MemoryStream(Eicar), "eicar.txt");

        Assert.False(result.IsClean);
        Assert.Contains("Eicar", result.ThreatName);
    }

    [Fact]
    public async Task Scanner_throws_on_unexpected_response()
    {
        await using var server = new FakeClamdServer("UNKNOWN\0");
        var scanner = new ClamAvMalwareScanner(new MalwareScanningOptions
        {
            Enabled = true,
            Host = "127.0.0.1",
            Port = server.Port,
            TimeoutSeconds = 5
        }, NullLogger<ClamAvMalwareScanner>.Instance);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scanner.ScanAsync(new MemoryStream("x"u8.ToArray()), "x.bin"));
    }

    private sealed class FakeClamdServer : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loop;
        private readonly string _response;

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public byte[] ReceivedCommand { get; private set; } = Array.Empty<byte>();
        public byte[] ReceivedPayload { get; private set; } = Array.Empty<byte>();

        public FakeClamdServer(string response)
        {
            _response = response;
            _listener.Start();
            _loop = Task.Run(ServeOneAsync);
        }

        private async Task ServeOneAsync()
        {
            try
            {
                using var client = await _listener.AcceptTcpClientAsync(_cts.Token);
                var stream = client.GetStream();

                var command = await ReadExactAsync(stream, 10, _cts.Token); // "zINSTREAM\0"
                ReceivedCommand = command;

                using var payload = new MemoryStream();
                while (true)
                {
                    var lengthBytes = await ReadExactAsync(stream, 4, _cts.Token);
                    var length = BinaryPrimitives.ReadInt32BigEndian(lengthBytes);
                    if (length == 0) break;
                    payload.Write(await ReadExactAsync(stream, length, _cts.Token));
                }
                ReceivedPayload = payload.ToArray();

                await stream.WriteAsync(Encoding.UTF8.GetBytes(_response), _cts.Token);
                await stream.FlushAsync(_cts.Token);
            }
            catch (OperationCanceledException)
            {
            }
            catch (IOException)
            {
            }
        }

        private static async Task<byte[]> ReadExactAsync(NetworkStream stream, int count, CancellationToken ct)
        {
            var buffer = new byte[count];
            var offset = 0;
            while (offset < count)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(offset, count - offset), ct);
                if (read == 0) throw new EndOfStreamException();
                offset += read;
            }
            return buffer;
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            _listener.Stop();
            try { await _loop; } catch { }
            _cts.Dispose();
        }
    }
}
