using System.Net.Sockets;
using ODS.Core.Framing;
using ODS.Core.Protocol;

namespace ODS.DeviceEmulator;

/// <summary>
/// 클라이언트 연결 하나를 담당한다.
/// <list type="bullet">
/// <item>수신 루프: 프레임 조립 → 메시지 처리 (HELLO, START, STOP, CONFIG, PING)</item>
/// <item>스트리밍 루프: START 상태에서 fps 주기로 DETECTION 송신</item>
/// <item>상태 루프: 핸드셰이크 이후 1초마다 STATUS 송신</item>
/// </list>
/// </summary>
internal sealed class DeviceSession
{
    private readonly TcpClient _client;
    private readonly NetworkStream _stream;
    private readonly EmulatorOptions _options;
    private readonly FaultInjector _faults;
    private readonly ConsoleLog _log;
    private readonly CancellationTokenSource _cts;
    private readonly SequenceGenerator _seq = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly DetectionGenerator _generator;

    private volatile bool _handshaken;
    private volatile bool _streaming;
    private volatile ConfigPayload _config;
    private int _closed;

    public DeviceSession(
        TcpClient client,
        int id,
        EmulatorOptions options,
        FaultInjector faults,
        ConsoleLog log,
        CancellationToken serverToken)
    {
        _client = client;
        _client.NoDelay = true;
        _stream = client.GetStream();
        _options = options;
        _faults = faults;
        _log = log;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(serverToken);
        _config = new ConfigPayload(Threshold: 0.5, Classes: options.Classes, Fps: 10);
        _generator = new DetectionGenerator(options.Classes, options.ObjectCount, options.Seed);

        Id = id;
        RemoteEndPoint = client.Client.RemoteEndPoint?.ToString() ?? "unknown";
    }

    public int Id { get; }

    public string RemoteEndPoint { get; }

    public bool IsClosed => Volatile.Read(ref _closed) == 1;

    public string Describe()
    {
        var c = _config;
        return $"세션 #{Id} {RemoteEndPoint} | 핸드셰이크={_handshaken}, 스트리밍={_streaming}, " +
               $"threshold={c.Threshold}, classes=[{string.Join(",", c.Classes)}], fps={c.Fps}";
    }

    public async Task RunAsync()
    {
        var token = _cts.Token;
        _log.Info($"[#{Id}] 연결됨: {RemoteEndPoint}");

        var streamTask = StreamLoopAsync(token);
        var statusTask = StatusLoopAsync(token);
        string reason = "클라이언트가 연결을 종료함";

        try
        {
            await ReceiveLoopAsync(token);
        }
        catch (FrameTooLargeException ex)
        {
            reason = $"프레임 길이 초과로 연결 종료 ({ex.Message})";
        }
        catch (Exception ex) when (IsConnectionException(ex))
        {
            reason = token.IsCancellationRequested ? "세션 종료" : $"수신 오류: {ex.Message}";
        }
        catch (Exception ex)
        {
            _log.Error($"[#{Id}] 예기치 않은 오류: {ex}");
            reason = "내부 오류";
        }
        finally
        {
            Close(reason);
            await Task.WhenAll(streamTask, statusTask);
        }
    }

    /// <summary>연결 종료. 여러 번 호출해도 한 번만 처리된다.</summary>
    /// <param name="abort">true면 RST로 즉시 끊는다 (갑작스러운 연결 종료 재현).</param>
    public void Close(string reason, bool abort = false)
    {
        if (Interlocked.Exchange(ref _closed, 1) == 1)
        {
            return;
        }

        _log.Info($"[#{Id}] 연결 종료: {reason}");
        _cts.Cancel();

        try
        {
            if (abort)
            {
                _client.Client.LingerState = new LingerOption(enable: true, seconds: 0);
            }

            _client.Close();
        }
        catch (Exception ex) when (IsConnectionException(ex))
        {
            // 이미 닫힌 소켓
        }
    }

    // ───────────────────────── 장애 주입 (1회 실행) ─────────────────────────

    /// <summary>JSON 파싱이 실패하는 본문을 정상 길이 헤더로 보낸다. 클라이언트는 프레임만 폐기해야 한다.</summary>
    public Task SendMalformedJsonAsync() =>
        SendRawAsync(FrameCodec.Encode("{\"type\":\"DETECTION\",\"seq\":"u8), _cts.Token);

    /// <summary>값 범위를 벗어난 객체가 섞인 DETECTION. 클라이언트는 해당 객체만 폐기해야 한다.</summary>
    public Task SendOutOfRangeDetectionAsync()
    {
        var payload = new DetectionPayload(-1,
        [
            new DetectedObject(9001, "person", 0.90, new BoundingBox(0.10, 0.10, 0.20, 0.40)), // 정상
            new DetectedObject(9002, "person", 1.50, new BoundingBox(0.40, 0.10, 0.20, 0.40)), // confidence > 1
            new DetectedObject(9003, "ball", 0.80, new BoundingBox(0.95, 0.50, 0.10, 0.10)),   // x + w > 1
        ]);
        return SendFrameAsync(Envelope.Create(MessageTypes.Detection, _seq.Next(), payload), _cts.Token, ignoreFreeze: true);
    }

    /// <summary>규격에 없는 type. 클라이언트는 경고 후 무시해야 한다.</summary>
    public Task SendUnknownTypeAsync() =>
        SendFrameAsync(
            Envelope.Create("FIRMWARE_NOTICE", _seq.Next(), new { version = "2.0.0" }),
            _cts.Token,
            ignoreFreeze: true);

    /// <summary>장치 오류 통보.</summary>
    public Task SendErrorAsync() =>
        SendFrameAsync(
            Envelope.Create(MessageTypes.Error, _seq.Next(), new ErrorPayload(ErrorCodes.SensorFault, "camera timeout")),
            _cts.Token,
            ignoreFreeze: true);

    /// <summary>최대값을 넘는 Length 헤더. 클라이언트는 연결을 끊고 재연결해야 한다.</summary>
    public Task SendInvalidLengthAsync() =>
        SendRawAsync([0xFF, 0xFF, 0xFF, 0xFF, 0x7B, 0x7D], _cts.Token);

    // ───────────────────────── 수신 ─────────────────────────

    private async Task ReceiveLoopAsync(CancellationToken token)
    {
        var buffer = new byte[8192];
        var decoder = new FrameDecoder();

        while (true)
        {
            int read = await _stream.ReadAsync(buffer, token);
            if (read == 0)
            {
                return;
            }

            decoder.Append(buffer.AsSpan(0, read));

            while (decoder.TryReadFrame(out var body))
            {
                await HandleFrameAsync(body, token);
            }
        }
    }

    private async Task HandleFrameAsync(byte[] body, CancellationToken token)
    {
        Envelope message;
        try
        {
            message = Envelope.Parse(body);
        }
        catch (ProtocolFormatException ex)
        {
            _log.Warn($"[#{Id}] 잘못된 프레임 폐기: {ex.Message}");
            return;
        }

        if (message.Type != MessageTypes.Ping)
        {
            _log.Info($"[#{Id}] 수신 {message.Type} seq={message.Seq}");
        }

        switch (message.Type)
        {
            case MessageTypes.Hello:
                await HandleHelloAsync(message, token);
                break;

            case MessageTypes.Ping:
                await ReplyAsync(Envelope.Create(MessageTypes.Pong, _seq.Next(), new PongPayload(message.Seq)), token);
                break;

            case MessageTypes.Start:
            case MessageTypes.Stop:
            case MessageTypes.Config:
                await HandleCommandAsync(message, token);
                break;

            default:
                _log.Warn($"[#{Id}] 알 수 없는 type 무시: {message.Type}");
                break;
        }
    }

    private async Task HandleHelloAsync(Envelope message, CancellationToken token)
    {
        HelloPayload hello;
        try
        {
            hello = message.GetPayload<HelloPayload>();
        }
        catch (ProtocolFormatException ex)
        {
            _log.Warn($"[#{Id}] HELLO payload 오류: {ex.Message}");
            return;
        }

        // 버전 판단은 클라이언트가 HELLO_ACK를 보고 한다. 장치는 자기 버전을 알려 줄 뿐.
        if (hello.Protocol != ProtocolInfo.Version)
        {
            _log.Warn($"[#{Id}] 클라이언트 protocol={hello.Protocol}, 장치 protocol={ProtocolInfo.Version}");
        }

        _handshaken = true;
        var ack = new HelloAckPayload(
            _options.DeviceId, _options.Model, _options.Firmware, ProtocolInfo.Version, _options.Classes);
        await ReplyAsync(Envelope.Create(MessageTypes.HelloAck, _seq.Next(), ack), token);
    }

    private async Task HandleCommandAsync(Envelope message, CancellationToken token)
    {
        if (!_handshaken)
        {
            await ReplyAckAsync(message.Seq, ErrorCodes.InvalidState, token);
            return;
        }

        switch (message.Type)
        {
            case MessageTypes.Start:
                _streaming = true;
                _log.Info($"[#{Id}] 스트리밍 시작");
                await ReplyAckAsync(message.Seq, null, token);
                break;

            case MessageTypes.Stop:
                _streaming = false;
                _log.Info($"[#{Id}] 스트리밍 중지");
                await ReplyAckAsync(message.Seq, null, token);
                break;

            case MessageTypes.Config:
                ConfigPayload config;
                try
                {
                    config = message.GetPayload<ConfigPayload>();
                }
                catch (ProtocolFormatException ex)
                {
                    _log.Warn($"[#{Id}] CONFIG payload 오류: {ex.Message}");
                    await ReplyAckAsync(message.Seq, ErrorCodes.BadRequest, token);
                    return;
                }

                string? error = config.Validate(_options.Classes);
                if (error is null)
                {
                    _config = config;
                    _log.Info($"[#{Id}] 설정 적용: threshold={config.Threshold}, " +
                              $"classes=[{string.Join(",", config.Classes)}], fps={config.Fps}");
                }
                else
                {
                    _log.Warn($"[#{Id}] 설정 거부: {error}");
                }

                await ReplyAckAsync(message.Seq, error, token);
                break;
        }
    }

    // ───────────────────────── 주기 송신 ─────────────────────────

    private async Task StreamLoopAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var config = _config;
                await Task.Delay(TimeSpan.FromSeconds(1.0 / config.Fps), token);

                if (!_streaming)
                {
                    continue;
                }

                var payload = _generator.Next(config.Threshold, config.Classes.ToHashSet());
                await SendFrameAsync(Envelope.Create(MessageTypes.Detection, _seq.Next(), payload), token);
            }
        }
        catch (Exception ex) when (IsConnectionException(ex))
        {
            if (!token.IsCancellationRequested)
            {
                Close($"송신 오류: {ex.Message}");
            }
        }
    }

    private async Task StatusLoopAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), token);

                if (!_handshaken)
                {
                    continue;
                }

                var status = new StatusPayload(_streaming ? DeviceStates.Streaming : DeviceStates.Idle, _config.Fps);
                await SendFrameAsync(Envelope.Create(MessageTypes.Status, _seq.Next(), status), token);
            }
        }
        catch (Exception ex) when (IsConnectionException(ex))
        {
            if (!token.IsCancellationRequested)
            {
                Close($"송신 오류: {ex.Message}");
            }
        }
    }

    // ───────────────────────── 송신 ─────────────────────────

    private Task ReplyAckAsync(long refSeq, string? error, CancellationToken token) =>
        ReplyAsync(
            Envelope.Create(MessageTypes.Ack, _seq.Next(), new AckPayload(refSeq, error is null, error)),
            token);

    /// <summary>요청에 대한 응답(HELLO_ACK, ACK, PONG). 응답 지연 장애가 켜져 있으면 늦게 보낸다.</summary>
    private Task ReplyAsync(Envelope envelope, CancellationToken token)
    {
        if (!_faults.DelayResponses)
        {
            return SendFrameAsync(envelope, token);
        }

        _log.Fault($"[#{Id}] {envelope.Type} {FaultInjector.ResponseDelay.TotalSeconds}초 지연 송신");

        // 수신 루프를 막지 않도록 별도 작업으로 보낸다
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(FaultInjector.ResponseDelay, token);
                await SendFrameAsync(envelope, token);
            }
            catch (Exception ex) when (IsConnectionException(ex))
            {
                // 지연 중 연결이 끊긴 경우
            }
        }, CancellationToken.None);

        return Task.CompletedTask;
    }

    private Task SendFrameAsync(Envelope envelope, CancellationToken token, bool ignoreFreeze = false)
    {
        // 장치 멈춤: 연결은 유지한 채 아무것도 보내지 않음
        if (_faults.Freeze && !ignoreFreeze)
        {
            return Task.CompletedTask;
        }

        return SendRawAsync(FrameCodec.Encode(envelope), token);
    }

    private async Task SendRawAsync(byte[] frame, CancellationToken token)
    {
        await _sendLock.WaitAsync(token);
        try
        {
            if (_faults.Fragment && frame.Length > 4)
            {
                await SendFragmentedAsync(frame, token);
            }
            else
            {
                await _stream.WriteAsync(frame, token);
            }
        }
        finally
        {
            _sendLock.Release();
        }
    }

    /// <summary>
    /// 프레임을 3조각으로 나눠 보낸다: [헤더 앞 2바이트] [헤더 뒤 2바이트 + 본문 절반] [나머지].
    /// 조각 사이에 지연을 둬서 수신 측에서 실제로 나뉘어 도착하게 한다.
    /// </summary>
    private async Task SendFragmentedAsync(byte[] frame, CancellationToken token)
    {
        int mid = 2 + ((frame.Length - 2) / 2);
        int[] cuts = [0, 2, mid, frame.Length];

        for (int i = 0; i < cuts.Length - 1; i++)
        {
            int size = cuts[i + 1] - cuts[i];
            if (size == 0)
            {
                continue;
            }

            await _stream.WriteAsync(frame.AsMemory(cuts[i], size), token);
            await _stream.FlushAsync(token);

            if (i < cuts.Length - 2)
            {
                await Task.Delay(10, token);
            }
        }
    }

    private static bool IsConnectionException(Exception ex) =>
        ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException;
}
