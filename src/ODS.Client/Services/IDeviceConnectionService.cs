using ODS.Core.Protocol;

namespace ODS.Client.Services;

/// <summary>
/// 장치와의 연결, 명령, 수신 이벤트를 담당한다.
/// 이벤트는 백그라운드 스레드에서 발생하므로 UI에서 쓰려면 Dispatcher로 넘겨야 한다.
/// </summary>
public interface IDeviceConnectionService
{
    ConnectionState State { get; }

    /// <summary>마지막으로 받은 장치 정보. 연결 전이면 null.</summary>
    HelloAckPayload? DeviceInfo { get; }

    /// <summary>연결이 끊겼을 때 자동으로 재연결할지 여부. 언제든 바꿀 수 있다.</summary>
    bool AutoReconnect { get; set; }

    event EventHandler<ConnectionState>? StateChanged;

    event EventHandler<HelloAckPayload>? DeviceInfoReceived;

    event EventHandler<DetectionFrame>? DetectionReceived;

    event EventHandler<StatusPayload>? StatusReceived;

    event EventHandler<ErrorPayload>? DeviceErrorReceived;

    /// <summary>프레임 폐기(JSON 파싱 실패, payload 형식 오류). 인자는 누적 횟수.</summary>
    event EventHandler<int>? ParseErrorOccurred;

    /// <summary>재연결 대기 시작. 인자는 누적 재연결 횟수.</summary>
    event EventHandler<int>? ReconnectScheduled;

    event EventHandler<LogEntry>? LogEmitted;

    /// <summary>연결 시작. 이미 연결 중이면 무시. 결과는 StateChanged로 알 수 있다.</summary>
    void Connect(string host, int port);

    /// <summary>사용자 연결 해제. 자동 재연결하지 않는다.</summary>
    Task DisconnectAsync();

    Task<CommandResult> StartAsync();

    Task<CommandResult> StopAsync();

    Task<CommandResult> ConfigureAsync(ConfigPayload config);
}
