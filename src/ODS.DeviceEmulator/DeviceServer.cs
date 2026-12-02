using System.Net;
using System.Net.Sockets;

namespace ODS.DeviceEmulator;

/// <summary>
/// TCP 서버. 실제 장치처럼 클라이언트 하나만 상대한다.
/// 새 클라이언트가 접속하면 기존 세션을 끊는다 (재연결 시 이전 소켓 정리).
/// </summary>
internal sealed class DeviceServer
{
    private readonly EmulatorOptions _options;
    private readonly FaultInjector _faults;
    private readonly ConsoleLog _log;
    private DeviceSession? _current;
    private int _nextSessionId;

    public DeviceServer(EmulatorOptions options, FaultInjector faults, ConsoleLog log)
    {
        _options = options;
        _faults = faults;
        _log = log;
    }

    /// <summary>현재 연결된 세션. 없으면 null.</summary>
    public DeviceSession? CurrentSession
    {
        get
        {
            var session = Volatile.Read(ref _current);
            return session is { IsClosed: false } ? session : null;
        }
    }

    public async Task RunAsync(CancellationToken token)
    {
        var listener = new TcpListener(IPAddress.Parse(_options.Host), _options.Port);
        listener.Start();
        _log.Info($"장치 {_options.DeviceId} 대기 중: {_options.Host}:{_options.Port}");

        try
        {
            while (!token.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(token);
                var session = new DeviceSession(
                    client, Interlocked.Increment(ref _nextSessionId), _options, _faults, _log, token);

                var previous = Interlocked.Exchange(ref _current, session);
                previous?.Close("새 클라이언트 접속으로 기존 세션 종료");

                _ = session.RunAsync();
            }
        }
        catch (OperationCanceledException)
        {
            // 종료 요청
        }
        finally
        {
            listener.Stop();
            Volatile.Read(ref _current)?.Close("에뮬레이터 종료");
        }
    }
}
