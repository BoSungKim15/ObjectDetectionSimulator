namespace ODS.Core.Protocol;

/// <summary>프로토콜 공통 상수.</summary>
public static class ProtocolInfo
{
    /// <summary>HELLO / HELLO_ACK의 protocol 값. 불일치 시 연결 종료.</summary>
    public const int Version = 1;

    /// <summary>에뮬레이터 기본 대기 포트.</summary>
    public const int DefaultPort = 5000;
}

/// <summary>STATUS.state 값.</summary>
public static class DeviceStates
{
    public const string Idle = "IDLE";
    public const string Streaming = "STREAMING";
}

/// <summary>ACK.error 및 ERROR.code에 쓰는 오류 코드.</summary>
public static class ErrorCodes
{
    public const string InvalidFps = "INVALID_FPS";
    public const string InvalidThreshold = "INVALID_THRESHOLD";
    public const string UnknownClass = "UNKNOWN_CLASS";
    public const string InvalidState = "INVALID_STATE";
    public const string ProtocolMismatch = "PROTOCOL_MISMATCH";
    public const string BadRequest = "BAD_REQUEST";
    public const string SensorFault = "SENSOR_FAULT";
}
