using System.Collections.Concurrent;
using System.Net.Sockets;
using ODS.Core.Protocol;

namespace ODS.Client.Services;

/// <summary>
/// 장치 연결 관리 (README 3.3 시퀀스, 3.4 타임아웃·재연결, 3.5 비정상 메시지, 4장 상태).
/// <code>
/// Connect → [Connecting] TCP 연결 (3초)
///         → [Handshaking] HELLO / HELLO_ACK (2초), protocol 확인
///         → [Idle] Heartbeat 시작, 이전 CONFIG·START 복원
///         → 세션 종료 대기
///         → 끊기면 [Reconnecting] 1, 2, 4, 8, 10초 백오프 후 다시 Connecting
/// </code>
/// </summary>
public sealed class DeviceConnectionService : IDeviceConnectionService
{
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan HeartbeatTimeout = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan MaxReconnectDelay = TimeSpan.FromSeconds(10);

    private const string ClientName = "ODS.Client";

    private readonly object _lock = new();
    private readonly SequenceGenerator _seq = new();
    private readonly ConcurrentDictionary<long, TaskCompletionSource<AckPayload>> _pendingAcks = new();

    private ConnectionState _state = ConnectionState.Disconnected;
    private CancellationTokenSource? _runCts;
    private Task? _runTask;
    private ConnectionSession? _session;
    private TaskCompletionSource<HelloAckPayload>? _helloAck;
    private volatile bool _autoReconnect = true;
    private volatile HelloAckPayload? _deviceInfo;
    private int _parseErrorCount;
    private int _reconnectCount;
    private int _statusMismatchCount; // 수신 스레드에서만 접근

    // 재연결 성공 시 복원할 상태 (README 3.4)
    private volatile ConfigPayload? _desiredConfig;
    private volatile bool _desiredStreaming;

    public event EventHandler<ConnectionState>? StateChanged;

    public event EventHandler<HelloAckPayload>? DeviceInfoReceived;

    public event EventHandler<DetectionFrame>? DetectionReceived;

    public event EventHandler<StatusPayload>? StatusReceived;

    public event EventHandler<ErrorPayload>? DeviceErrorReceived;

    public event EventHandler<int>? ParseErrorOccurred;

    public event EventHandler<int>? ReconnectScheduled;

    public event EventHandler<LogEntry>? LogEmitted;

    public ConnectionState State
    {
        get
        {
            lock (_lock)
            {
                return _state;
            }
        }
    }

    public HelloAckPayload? DeviceInfo => _deviceInfo;

    public bool AutoReconnect
    {
        get => _autoReconnect;
        set => _autoReconnect = value;
    }

    // ───────────────────────── 공개 API ─────────────────────────

    public void Connect(string host, int port)
    {
        lock (_lock)
        {
            if (_runCts is not null)
            {
                return;
            }

            // 사용자가 새로 연결하면 이전 복원 상태는 버린다
            _desiredConfig = null;
            _desiredStreaming = false;

            var cts = new CancellationTokenSource();
            _runCts = cts;
            _runTask = Task.Run(() => RunAsync(host, port, cts));
        }
    }

    public async Task DisconnectAsync()
    {
        CancellationTokenSource? cts;
        Task? runTask;
        lock (_lock)
        {
            cts = _runCts;
            runTask = _runTask;
        }

        if (cts is null || runTask is null)
        {
            return;
        }

        Log(LogLevel.Info, "사용자 연결 해제");
        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 그 사이 RunAsync가 스스로 끝난 경우
        }

        Volatile.Read(ref _session)?.Close("사용자 연결 해제");

        // RunAsync가 정리를 마치고 Disconnected가 될 때까지 대기
        try
        {
            await runTask;
        }
        catch (Exception ex)
        {
            Log(LogLevel.Error, $"연결 종료 중 오류: {ex.Message}");
        }
    }

    public async Task<CommandResult> StartAsync()
    {
        var result = await SendCommandAsync(MessageTypes.Start, seq => Envelope.Create(MessageTypes.Start, seq));
        if (result.Ok)
        {
            _desiredStreaming = true;
            TrySetState(ConnectionState.Idle, ConnectionState.Streaming);
        }

        return result;
    }

    public async Task<CommandResult> StopAsync()
    {
        var result = await SendCommandAsync(MessageTypes.Stop, seq => Envelope.Create(MessageTypes.Stop, seq));
        if (result.Ok)
        {
            _desiredStreaming = false;
            TrySetState(ConnectionState.Streaming, ConnectionState.Idle);
        }

        return result;
    }

    public async Task<CommandResult> ConfigureAsync(ConfigPayload config)
    {
        var result = await SendCommandAsync(MessageTypes.Config, seq => Envelope.Create(MessageTypes.Config, seq, config));
        if (result.Ok)
        {
            _desiredConfig = config;
        }

        return result;
    }

    // ───────────────────────── 연결 / 재연결 루프 ─────────────────────────

    private async Task RunAsync(string host, int port, CancellationTokenSource runCts)
    {
        var token = runCts.Token;
        int failures = 0;

        try
        {
            while (!token.IsCancellationRequested)
            {
                SetState(ConnectionState.Connecting);
                Log(LogLevel.Info, $"{host}:{port} 연결 시도");

                string reason;
                bool canRetry = true;

                try
                {
                    reason = await RunSessionAsync(host, port, token, onEstablished: () => failures = 0);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
                catch (ProtocolMismatchException ex)
                {
                    // 버전이 다르면 재연결해도 소용없으므로 중단 (README 3.5)
                    Log(LogLevel.Error, ex.Message);
                    reason = ex.Message;
                    canRetry = false;
                }
                catch (TimeoutException ex)
                {
                    reason = ex.Message;
                }
                catch (Exception ex) when (ConnectionSession.IsConnectionException(ex))
                {
                    reason = ex.Message;
                }
                catch (Exception ex)
                {
                    Log(LogLevel.Error, $"예기치 않은 오류: {ex}");
                    reason = "내부 오류";
                }

                if (token.IsCancellationRequested)
                {
                    break;
                }

                Log(LogLevel.Warning, $"연결 끊김: {reason}");

                if (!canRetry || !AutoReconnect)
                {
                    break;
                }

                var delay = GetReconnectDelay(failures++);
                int count = Interlocked.Increment(ref _reconnectCount);
                SetState(ConnectionState.Reconnecting);
                ReconnectScheduled?.Invoke(this, count);
                Log(LogLevel.Info, $"{delay.TotalSeconds:0}초 후 재연결 (누적 {count}회)");

                await Task.Delay(delay, token);
            }
        }
        catch (OperationCanceledException)
        {
            // 재연결 대기 중 사용자 연결 해제
        }
        finally
        {
            lock (_lock)
            {
                if (ReferenceEquals(_runCts, runCts))
                {
                    _runCts = null;
                    _runTask = null;
                }
            }

            runCts.Dispose();
            SetState(ConnectionState.Disconnected);
        }
    }

    /// <summary>1, 2, 4, 8초 다음부터는 10초.</summary>
    private static TimeSpan GetReconnectDelay(int failures)
    {
        double seconds = Math.Pow(2, Math.Min(failures, 10));
        return TimeSpan.FromSeconds(Math.Min(seconds, MaxReconnectDelay.TotalSeconds));
    }

    /// <summary>TCP 연결 하나의 수명. 세션이 끝나면 종료 사유를 반환한다.</summary>
    private async Task<string> RunSessionAsync(string host, int port, CancellationToken token, Action onEstablished)
    {
        var client = await ConnectTcpAsync(host, port, token);
        var session = new ConnectionSession(client, token);
        Volatile.Write(ref _session, session);
        _statusMismatchCount = 0;

        var receiveTask = session.ReceiveLoopAsync(body => HandleFrame(body));
        Task? heartbeatTask = null;

        try
        {
            SetState(ConnectionState.Handshaking);
            var info = await HandshakeAsync(session);

            if (info.Protocol != ProtocolInfo.Version)
            {
                throw new ProtocolMismatchException(
                    $"protocol 버전 불일치: 장치 {info.Protocol}, 클라이언트 {ProtocolInfo.Version}. 연결을 종료합니다.");
            }

            _deviceInfo = info;
            DeviceInfoReceived?.Invoke(this, info);
            Log(LogLevel.Info, $"핸드셰이크 완료: {info.DeviceId} ({info.Model}, fw {info.Fw})");

            SetState(ConnectionState.Idle);
            onEstablished();

            heartbeatTask = HeartbeatLoopAsync(session);
            await RestoreStateAsync();

            return await session.Closed;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && session.Closed.IsCompleted)
        {
            // 핸드셰이크 중 세션이 끊긴 경우: 세션의 종료 사유를 그대로 쓴다
            return await session.Closed;
        }
        finally
        {
            session.Close("세션 정리");
            Interlocked.CompareExchange(ref _session, null, session);
            FailPendingCommands();

            await receiveTask;
            if (heartbeatTask is not null)
            {
                await heartbeatTask;
            }

            session.Dispose();
        }
    }

    private static async Task<TcpClient> ConnectTcpAsync(string host, int port, CancellationToken token)
    {
        var client = new TcpClient { NoDelay = true };

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeoutCts.CancelAfter(ConnectTimeout);

        try
        {
            await client.ConnectAsync(host, port, timeoutCts.Token);
            return client;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            client.Dispose();
            throw new TimeoutException($"연결 시도 타임아웃 ({ConnectTimeout.TotalSeconds:0}초)");
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private async Task<HelloAckPayload> HandshakeAsync(ConnectionSession session)
    {
        var tcs = new TaskCompletionSource<HelloAckPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        Volatile.Write(ref _helloAck, tcs);

        try
        {
            await session.SendAsync(Envelope.Create(
                MessageTypes.Hello, _seq.Next(), new HelloPayload(ClientName, ProtocolInfo.Version)));

            return await tcs.Task.WaitAsync(HandshakeTimeout, session.Token);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException($"HELLO_ACK 대기 타임아웃 ({HandshakeTimeout.TotalSeconds:0}초)");
        }
        finally
        {
            Volatile.Write(ref _helloAck, null);
        }
    }

    /// <summary>재연결 후 마지막 CONFIG와 START 상태를 복원한다.</summary>
    private async Task RestoreStateAsync()
    {
        if (_desiredConfig is { } config)
        {
            var result = await ConfigureAsync(config);
            Log(result.Ok ? LogLevel.Info : LogLevel.Warning, $"CONFIG 복원: {Describe(result)}");
        }

        if (_desiredStreaming)
        {
            var result = await StartAsync();
            Log(result.Ok ? LogLevel.Info : LogLevel.Warning, $"스트리밍 복원: {Describe(result)}");
        }
    }

    /// <summary>
    /// 1초마다 PING을 보내고, 3초 동안 어떤 데이터도 받지 못하면 세션을 끊는다.
    /// PONG만 보지 않는 이유: DETECTION·STATUS가 오고 있다면 장치는 살아 있는 것이다.
    /// </summary>
    private async Task HeartbeatLoopAsync(ConnectionSession session)
    {
        try
        {
            using var timer = new PeriodicTimer(HeartbeatInterval);
            while (await timer.WaitForNextTickAsync(session.Token))
            {
                var silence = session.SinceLastReceived;
                if (silence > HeartbeatTimeout)
                {
                    Log(LogLevel.Warning, $"Heartbeat 타임아웃: {silence.TotalSeconds:0.0}초 동안 수신 없음");
                    session.Close("Heartbeat 타임아웃");
                    return;
                }

                await session.SendAsync(Envelope.Create(MessageTypes.Ping, _seq.Next()));
            }
        }
        catch (Exception ex) when (ConnectionSession.IsConnectionException(ex))
        {
            session.Close($"송신 오류: {ex.Message}");
        }
    }

    // ───────────────────────── 명령 ─────────────────────────

    private async Task<CommandResult> SendCommandAsync(string type, Func<long, Envelope> createEnvelope)
    {
        var session = Volatile.Read(ref _session);
        if (session is null || State is not (ConnectionState.Idle or ConnectionState.Streaming))
        {
            Log(LogLevel.Warning, $"{type} 실패: 연결되어 있지 않음");
            return CommandResult.Fail("NOT_CONNECTED");
        }

        long seq = _seq.Next();
        var tcs = new TaskCompletionSource<AckPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingAcks[seq] = tcs;

        try
        {
            await session.SendAsync(createEnvelope(seq));
            Log(LogLevel.Debug, $"송신 {type} seq={seq}");

            var ack = await tcs.Task.WaitAsync(CommandTimeout, session.Token);
            if (ack.Ok)
            {
                Log(LogLevel.Info, $"{type} 성공");
                return CommandResult.Success;
            }

            Log(LogLevel.Warning, $"{type} 거부: {ack.Error}");
            return CommandResult.Fail(ack.Error ?? "UNKNOWN");
        }
        catch (TimeoutException)
        {
            Log(LogLevel.Warning, $"{type} ACK 타임아웃 ({CommandTimeout.TotalSeconds:0}초)");
            return CommandResult.Timeout;
        }
        catch (Exception ex) when (ConnectionSession.IsConnectionException(ex))
        {
            Log(LogLevel.Warning, $"{type} 실패: 연결 끊김");
            return CommandResult.Fail("DISCONNECTED");
        }
        finally
        {
            _pendingAcks.TryRemove(seq, out _);
        }
    }

    private void FailPendingCommands()
    {
        foreach (var pending in _pendingAcks.Values)
        {
            pending.TrySetCanceled();
        }
    }

    // ───────────────────────── 수신 처리 ─────────────────────────

    private void HandleFrame(byte[] body)
    {
        Envelope envelope;
        try
        {
            envelope = Envelope.Parse(body);
        }
        catch (ProtocolFormatException ex)
        {
            ReportParseError($"프레임 폐기: {ex.Message}");
            return;
        }

        switch (envelope.Type)
        {
            case MessageTypes.HelloAck:
                if (TryGetPayload<HelloAckPayload>(envelope, out var helloAck))
                {
                    Volatile.Read(ref _helloAck)?.TrySetResult(helloAck);
                }

                break;

            case MessageTypes.Ack:
                if (TryGetPayload<AckPayload>(envelope, out var ack))
                {
                    if (_pendingAcks.TryGetValue(ack.RefSeq, out var pending))
                    {
                        pending.TrySetResult(ack);
                    }
                    else
                    {
                        Log(LogLevel.Warning, $"대기 중이 아닌 ACK 수신 (refSeq={ack.RefSeq}, 타임아웃 이후 도착)");
                    }
                }

                break;

            case MessageTypes.Pong:
                // 수신 자체로 생존 확인이 끝났으므로 별도 처리 없음
                break;

            case MessageTypes.Detection:
                HandleDetection(envelope);
                break;

            case MessageTypes.Status:
                if (TryGetPayload<StatusPayload>(envelope, out var status))
                {
                    ReconcileWithDeviceStatus(status);
                    StatusReceived?.Invoke(this, status);
                }

                break;

            case MessageTypes.Error:
                if (TryGetPayload<ErrorPayload>(envelope, out var error))
                {
                    Log(LogLevel.Error, $"장치 오류 {error.Code}: {error.Message}");
                    DeviceErrorReceived?.Invoke(this, error);
                }

                break;

            default:
                // 하위 호환: 모르는 type은 경고만 남기고 무시 (README 3.5)
                Log(LogLevel.Warning, $"알 수 없는 type 무시: {envelope.Type}");
                break;
        }
    }

    /// <summary>
    /// 장치 STATUS와 클라이언트 상태(Idle/Streaming)가 다르면 장치 기준으로 맞춘다.
    /// 예) 응답 지연으로 STOP의 ACK가 타임아웃났지만 장치는 실제로 멈춘 경우.
    /// STATUS와 ACK의 송신 순서가 잠깐 엇갈릴 수 있으므로 2회 연속 불일치일 때만 동기화한다.
    /// </summary>
    private void ReconcileWithDeviceStatus(StatusPayload status)
    {
        var current = State;
        if (current is not (ConnectionState.Idle or ConnectionState.Streaming))
        {
            return;
        }

        bool deviceStreaming = status.State == DeviceStates.Streaming;
        bool clientStreaming = current == ConnectionState.Streaming;

        if (deviceStreaming == clientStreaming)
        {
            _statusMismatchCount = 0;
            return;
        }

        if (++_statusMismatchCount < 2)
        {
            return;
        }

        _statusMismatchCount = 0;
        var next = deviceStreaming ? ConnectionState.Streaming : ConnectionState.Idle;
        if (TrySetState(current, next))
        {
            _desiredStreaming = deviceStreaming;
            Log(LogLevel.Warning, $"장치 상태({status.State})와 클라이언트 상태({current}) 불일치 → 장치 기준으로 동기화");
        }
    }

    private void HandleDetection(Envelope envelope)
    {
        if (!TryGetPayload<DetectionPayload>(envelope, out var detection))
        {
            return;
        }

        var valid = new List<DetectedObject>(detection.Objects.Count);
        foreach (var obj in detection.Objects)
        {
            if (obj is not null && obj.IsValid())
            {
                valid.Add(obj);
            }
        }

        int dropped = detection.Objects.Count - valid.Count;
        if (dropped > 0)
        {
            // 값 범위 오류는 해당 객체만 폐기 (README 3.5)
            Log(LogLevel.Warning, $"DETECTION seq={envelope.Seq}: 값 범위 오류 객체 {dropped}개 폐기");
        }

        DetectionReceived?.Invoke(this, new DetectionFrame(
            detection.FrameId, envelope.Ts, DateTimeOffset.UtcNow, valid, dropped));
    }

    private bool TryGetPayload<T>(Envelope envelope, out T payload)
    {
        try
        {
            payload = envelope.GetPayload<T>();
            return true;
        }
        catch (ProtocolFormatException ex)
        {
            ReportParseError($"{envelope.Type} payload 오류: {ex.Message}");
            payload = default!;
            return false;
        }
    }

    private void ReportParseError(string message)
    {
        int count = Interlocked.Increment(ref _parseErrorCount);
        Log(LogLevel.Warning, message);
        ParseErrorOccurred?.Invoke(this, count);
    }

    // ───────────────────────── 상태 / 로그 ─────────────────────────

    private void SetState(ConnectionState next)
    {
        lock (_lock)
        {
            if (_state == next)
            {
                return;
            }

            _state = next;
        }

        Log(LogLevel.Debug, $"상태 → {next}");
        StateChanged?.Invoke(this, next);
    }

    private bool TrySetState(ConnectionState expected, ConnectionState next)
    {
        lock (_lock)
        {
            if (_state != expected)
            {
                return false;
            }

            _state = next;
        }

        Log(LogLevel.Debug, $"상태 → {next}");
        StateChanged?.Invoke(this, next);
        return true;
    }

    private void Log(LogLevel level, string message) =>
        LogEmitted?.Invoke(this, new LogEntry(DateTime.Now, level, message));

    private static string Describe(CommandResult result) =>
        result.Ok ? "성공" : result.TimedOut ? "ACK 타임아웃" : $"실패 ({result.Error})";

    private sealed class ProtocolMismatchException(string message) : Exception(message);
}
