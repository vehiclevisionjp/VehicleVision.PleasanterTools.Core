using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace VehicleVision.PleasanterTools.Core.Mail.Tests;

public sealed class MailOutboxWorkerTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task 送れたら完了にして行を消す()
    {
        var f = new Fixture();
        f.Outbox.Queue.Enqueue(Fixture.Claimed());

        Assert.Equal(MailSendOutcome.Sent, await f.Worker().SendOnceAsync());

        Assert.Single(f.Transport.Sent);
        Assert.Single(f.Outbox.Completed);
        Assert.Empty(f.Outbox.Rescheduled);
    }

    [Fact]
    public async Task 空なら何もしない()
    {
        var f = new Fixture();

        Assert.Equal(MailSendOutcome.Idle, await f.Worker().SendOnceAsync());
    }

    [Fact]
    public async Task 確保には設定のワーカー名とロック期間を渡す()
    {
        var f = new Fixture { Options = new MailSenderOptions { WorkerName = "w1", LockDuration = TimeSpan.FromMinutes(7) } };

        await f.Worker().SendOnceAsync();

        Assert.Equal(("w1", TimeSpan.FromMinutes(7)), f.Outbox.ClaimArgs.Single());
    }

    [Fact]
    public async Task 一時的な失敗は再送待ちへ戻し基準の待ちを置く()
    {
        var f = new Fixture();
        f.Outbox.Queue.Enqueue(Fixture.Claimed(retry: 0));
        f.Transport.Failure = new MailDeliveryException("busy", isTransient: true);

        Assert.Equal(MailSendOutcome.Rescheduled, await f.Worker().SendOnceAsync());

        var r = Assert.Single(f.Outbox.Rescheduled);
        Assert.Equal(Start + TimeSpan.FromSeconds(30), r.At);
        Assert.Equal("busy", r.Error);
    }

    [Theory]
    [InlineData(0, 30)]
    [InlineData(1, 60)]
    [InlineData(2, 120)]
    [InlineData(3, 240)]
    [InlineData(6, 1920)]
    [InlineData(7, 3600)]
    [InlineData(10, 3600)]
    [InlineData(1000, 3600)]
    public void 再送の待ちは倍々に伸びて上限で止まる(int retryCount, int expectedSeconds)
    {
        var next = new MailSenderOptions().NextAttemptAt(Start, retryCount);

        Assert.Equal(Start + TimeSpan.FromSeconds(expectedSeconds), next);
    }

    [Fact]
    public async Task 再送の待ちは時計の進みに従う()
    {
        var f = new Fixture();
        f.Time.Advance(TimeSpan.FromHours(5));
        f.Outbox.Queue.Enqueue(Fixture.Claimed(retry: 2));
        f.Transport.Failure = new MailDeliveryException("busy", isTransient: true);

        await f.Worker().SendOnceAsync();

        Assert.Equal(Start + TimeSpan.FromHours(5) + TimeSpan.FromSeconds(120), f.Outbox.Rescheduled.Single().At);
    }

    [Fact]
    public async Task 再送の上限に届いたらデッドレターへ回す()
    {
        var f = new Fixture { Options = new MailSenderOptions { MaxRetryCount = 3 } };
        f.Outbox.Queue.Enqueue(Fixture.Claimed(retry: 3));
        f.Transport.Failure = new MailDeliveryException("busy", isTransient: true);

        Assert.Equal(MailSendOutcome.DeadLettered, await f.Worker().SendOnceAsync());

        Assert.Empty(f.Outbox.Rescheduled);
        Assert.Contains("再送の上限", Assert.Single(f.Outbox.DeadLettered).Error);
    }

    [Fact]
    public async Task 上限の手前ならまだ再送する()
    {
        var f = new Fixture { Options = new MailSenderOptions { MaxRetryCount = 3 } };
        f.Outbox.Queue.Enqueue(Fixture.Claimed(retry: 2));
        f.Transport.Failure = new MailDeliveryException("busy", isTransient: true);

        Assert.Equal(MailSendOutcome.Rescheduled, await f.Worker().SendOnceAsync());
    }

    [Fact]
    public async Task 恒久的な失敗はすぐデッドレターへ回す()
    {
        var f = new Fixture();
        f.Outbox.Queue.Enqueue(Fixture.Claimed());
        f.Transport.Failure = new MailDeliveryException("no such user", isTransient: false);

        Assert.Equal(MailSendOutcome.DeadLettered, await f.Worker().SendOnceAsync());

        Assert.Equal("no such user", Assert.Single(f.Outbox.DeadLettered).Error);
    }

    [Fact]
    public async Task 復号できない行はデッドレターへ回し送らない()
    {
        var f = new Fixture();
        f.Protector.Result = null;
        f.Outbox.Queue.Enqueue(Fixture.Claimed());

        Assert.Equal(MailSendOutcome.DeadLettered, await f.Worker().SendOnceAsync());

        Assert.Empty(f.Transport.Sent);
    }

    [Fact]
    public async Task 想定外の例外は再送待ちへ戻す()
    {
        var f = new Fixture();
        f.Outbox.Queue.Enqueue(Fixture.Claimed());
        f.Transport.Unexpected = new InvalidOperationException("boom");

        Assert.Equal(MailSendOutcome.Rescheduled, await f.Worker().SendOnceAsync());
    }

    [Fact]
    public async Task 取り消しは再送へ回さず伝える()
    {
        var f = new Fixture();
        f.Outbox.Queue.Enqueue(Fixture.Claimed());
        using var cts = new CancellationTokenSource();
        f.Transport.OnSend = cts.Cancel;
        f.Transport.Unexpected = new OperationCanceledException(cts.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Worker().SendOnceAsync(cts.Token));

        Assert.Empty(f.Outbox.Rescheduled);
        Assert.Empty(f.Outbox.DeadLettered);
    }

    [Fact]
    public void 送信の間隔は上限から決まり零以下なら制限しない()
    {
        Assert.Equal(TimeSpan.FromSeconds(1), new MailSenderOptions { MaxSendsPerMinute = 60 }.MinSendInterval);
        Assert.Equal(TimeSpan.FromSeconds(6), new MailSenderOptions { MaxSendsPerMinute = 10 }.MinSendInterval);
        Assert.Equal(TimeSpan.Zero, new MailSenderOptions { MaxSendsPerMinute = 0 }.MinSendInterval);
    }

    [Fact]
    public async Task 送信上限は通と通の間隔を空ける()
    {
        var f = new Fixture { Options = new MailSenderOptions { MaxSendsPerMinute = 10 } };
        f.Outbox.Queue.Enqueue(Fixture.Claimed());
        f.Outbox.Queue.Enqueue(Fixture.Claimed());
        var worker = f.Worker();
        var state = new MailOutboxWorker.LoopState(Start);

        await worker.StepAsync(state, CancellationToken.None);
        Assert.Single(f.Transport.Sent);

        // 2 通目は 6 秒たつまで送らない
        var second = worker.StepAsync(state, CancellationToken.None);
        await Task.Delay(50);
        Assert.False(second.IsCompleted);
        Assert.Single(f.Transport.Sent);

        f.Time.Advance(TimeSpan.FromSeconds(5.9));
        await Task.Delay(50);
        Assert.False(second.IsCompleted);

        f.Time.Advance(TimeSpan.FromSeconds(0.2));
        await second.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, f.Transport.Sent.Count);
    }

    [Fact]
    public async Task 空のときは待ちの間隔を置く()
    {
        var f = new Fixture { Options = new MailSenderOptions { MaxSendsPerMinute = 0, IdleDelay = TimeSpan.FromSeconds(10) } };
        var step = f.Worker().StepAsync(new MailOutboxWorker.LoopState(Start), CancellationToken.None);
        await Task.Delay(50);
        Assert.False(step.IsCompleted);

        f.Time.Advance(TimeSpan.FromSeconds(10));
        await step.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task 期限切れの確保は間隔ごとに解放する()
    {
        var f = new Fixture
        {
            Options = new MailSenderOptions
            {
                MaxSendsPerMinute = 0,
                IdleDelay = TimeSpan.Zero,
                ReleaseExpiredLocksInterval = TimeSpan.FromMinutes(1),
            },
        };
        var worker = f.Worker();
        var state = new MailOutboxWorker.LoopState(Start);

        await worker.StepAsync(state, CancellationToken.None);
        Assert.Equal(1, f.Outbox.ReleaseCalls);

        // 間隔の内は呼ばない
        f.Time.Advance(TimeSpan.FromSeconds(59));
        await worker.StepAsync(state, CancellationToken.None);
        Assert.Equal(1, f.Outbox.ReleaseCalls);

        f.Time.Advance(TimeSpan.FromSeconds(1));
        await worker.StepAsync(state, CancellationToken.None);
        Assert.Equal(2, f.Outbox.ReleaseCalls);
    }

    [Fact]
    public async Task 動かさない設定なら送らずに戻る()
    {
        var f = new Fixture { Options = new MailSenderOptions { WorkerEnabled = false } };
        f.Outbox.Queue.Enqueue(Fixture.Claimed());

        await f.Worker().RunAsync(CancellationToken.None);

        Assert.Empty(f.Transport.Sent);
        Assert.Empty(f.Outbox.ClaimArgs);
    }

    [Fact]
    public async Task 実行中の失敗では止まらず続ける()
    {
        var f = new Fixture { Options = new MailSenderOptions { MaxSendsPerMinute = 0, IdleDelay = TimeSpan.FromSeconds(1) } };
        f.Outbox.ReleaseFailure = new InvalidOperationException("db down");
        using var cts = new CancellationTokenSource();
        var run = f.Worker().RunAsync(cts.Token);

        // 失敗 → 待ち → 次の周で解放を再び試す（ReleaseExpiredLocksInterval は失敗した周では進まない）
        await WaitUntilAsync(() => f.Outbox.ReleaseCalls >= 1);
        f.Time.Advance(TimeSpan.FromSeconds(1));
        await WaitUntilAsync(() => f.Outbox.ReleaseCalls >= 2);
        Assert.False(run.IsCompleted);

        await cts.CancelAsync();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void 設定は接頭辞を引数で受けて読む()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["APP_MAIL_SEND_PER_MINUTE"] = "12",
            ["APP_MAIL_WORKER"] = "false",
            ["OTHER_MAIL_SEND_PER_MINUTE"] = "99",
        }).Build();

        var options = MailSenderOptions.FromConfiguration(config, "APP_MAIL_");

        Assert.Equal(12, options.MaxSendsPerMinute);
        Assert.False(options.WorkerEnabled);
    }

    [Fact]
    public void 設定が無ければ既定になる()
    {
        var options = MailSenderOptions.FromConfiguration(new ConfigurationBuilder().Build(), "APP_MAIL_");

        Assert.Equal(60, options.MaxSendsPerMinute);
        Assert.True(options.WorkerEnabled);
    }

    [Theory]
    [InlineData("APP_MAIL_SEND_PER_MINUTE", "0")]
    [InlineData("APP_MAIL_SEND_PER_MINUTE", "abc")]
    [InlineData("APP_MAIL_WORKER", "maybe")]
    public void 読めない値は黙って既定へ落とさず例外にする(string key, string value)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [key] = value }).Build();

        var ex = Assert.Throws<InvalidOperationException>(() => MailSenderOptions.FromConfiguration(config, "APP_MAIL_"));

        Assert.Contains(key, ex.Message);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "条件が満たされなかった");
            await Task.Delay(10);
        }
    }

    private sealed class Fixture
    {
        public FakeTimeProvider Time { get; } = new(Start);

        public FakeOutbox Outbox { get; } = new();

        public FakeTransport Transport { get; } = new();

        public FakeProtector Protector { get; } = new();

        public MailSenderOptions Options { get; init; } = new();

        public MailOutboxWorker Worker() =>
            new(Outbox, Transport, Protector, () => Options, Time, NullLogger<MailOutboxWorker>.Instance);

        public static ClaimedMail Claimed(int retry = 0) => new(Guid.NewGuid(), 1, null, "protected", retry);
    }

    private sealed class FakeOutbox : IMailOutboxSource
    {
        public Queue<ClaimedMail> Queue { get; } = new();

        public List<(string By, TimeSpan Duration)> ClaimArgs { get; } = [];

        public List<Guid> Completed { get; } = [];

        public List<(Guid Id, DateTimeOffset At, string? Error)> Rescheduled { get; } = [];

        public List<(Guid Id, string Error)> DeadLettered { get; } = [];

        public int ReleaseCalls { get; private set; }

        public Exception? ReleaseFailure { get; set; }

        public Task<ClaimedMail?> ClaimAsync(string lockedBy, TimeSpan lockDuration, CancellationToken cancellationToken = default)
        {
            ClaimArgs.Add((lockedBy, lockDuration));
            return Task.FromResult(Queue.TryDequeue(out var mail) ? mail : null);
        }

        public Task CompleteAsync(Guid mailId, CancellationToken cancellationToken = default)
        {
            Completed.Add(mailId);
            return Task.CompletedTask;
        }

        public Task RescheduleAsync(Guid mailId, DateTimeOffset nextAttemptAt, string? error, CancellationToken cancellationToken = default)
        {
            Rescheduled.Add((mailId, nextAttemptAt, error));
            return Task.CompletedTask;
        }

        public Task DeadLetterAsync(Guid mailId, string error, CancellationToken cancellationToken = default)
        {
            DeadLettered.Add((mailId, error));
            return Task.CompletedTask;
        }

        public Task<int> ReleaseExpiredLocksAsync(CancellationToken cancellationToken = default)
        {
            ReleaseCalls++;
            if (ReleaseFailure is { } failure)
            {
                ReleaseFailure = null;
                throw failure;
            }

            return Task.FromResult(0);
        }
    }

    private sealed class FakeTransport : IMailTransport
    {
        public List<OutgoingMail> Sent { get; } = [];

        public MailDeliveryException? Failure { get; set; }

        public Exception? Unexpected { get; set; }

        public Action? OnSend { get; set; }

        public Task SendAsync(OutgoingMail mail, CancellationToken cancellationToken = default)
        {
            OnSend?.Invoke();
            if (Unexpected is not null)
            {
                throw Unexpected;
            }

            if (Failure is not null)
            {
                throw Failure;
            }

            Sent.Add(mail);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeProtector : IMailPayloadProtector
    {
        public OutgoingMail? Result { get; set; } = new("to@example.com", "subject", "body");

        public string Protect(OutgoingMail mail) => "protected";

        public OutgoingMail? Unprotect(string protectedPayload) => Result;
    }
}
