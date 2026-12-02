using ODS.Core.Protocol;

namespace ODS.Client.Services;

/// <summary>클라이언트 연결 상태 (README 4장).</summary>
public enum ConnectionState
{
    Disconnected,
    Connecting,
    Handshaking,
    Idle,
    Streaming,
    Reconnecting,
}

public enum LogLevel
{
    Debug,
    Info,
    Warning,
    Error,
}

public sealed record LogEntry(DateTime Time, LogLevel Level, string Message);

/// <summary>명령(START/STOP/CONFIG) 실행 결과.</summary>
public sealed record CommandResult(bool Ok, string? Error = null, bool TimedOut = false)
{
    public static CommandResult Success { get; } = new(true);

    public static CommandResult Timeout { get; } = new(false, "ACK_TIMEOUT", TimedOut: true);

    public static CommandResult Fail(string error) => new(false, error);
}

/// <summary>
/// 수신한 감지 결과 한 프레임. 값 범위 오류 객체는 이미 제외되어 있다.
/// </summary>
/// <param name="DeviceTimestamp">장치가 보낸 시각 (봉투 ts).</param>
/// <param name="ReceivedAt">클라이언트가 받은 시각.</param>
/// <param name="DroppedCount">값 범위 오류로 폐기한 객체 수.</param>
public sealed record DetectionFrame(
    long FrameId,
    DateTimeOffset DeviceTimestamp,
    DateTimeOffset ReceivedAt,
    IReadOnlyList<DetectedObject> Objects,
    int DroppedCount)
{
    /// <summary>장치 송신부터 수신까지 걸린 시간 (같은 PC면 네트워크 지연, 다른 PC면 시계 차이 포함).</summary>
    public TimeSpan Latency => ReceivedAt - DeviceTimestamp;
}
