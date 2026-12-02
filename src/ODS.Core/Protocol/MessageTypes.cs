namespace ODS.Core.Protocol;

/// <summary>
/// 봉투(envelope)의 type 값. README 3.2 메시지 종류 참고.
/// C = Client(데스크톱), D = Device(엣지 장치).
/// </summary>
public static class MessageTypes
{
    /// <summary>C → D. 연결 직후 핸드셰이크.</summary>
    public const string Hello = "HELLO";

    /// <summary>D → C. 장치 정보 응답.</summary>
    public const string HelloAck = "HELLO_ACK";

    /// <summary>C → D. 감지 결과 스트리밍 시작.</summary>
    public const string Start = "START";

    /// <summary>C → D. 감지 결과 스트리밍 중지.</summary>
    public const string Stop = "STOP";

    /// <summary>C → D. 감지 설정 변경.</summary>
    public const string Config = "CONFIG";

    /// <summary>D → C. 명령 처리 결과.</summary>
    public const string Ack = "ACK";

    /// <summary>D → C. 프레임 단위 감지 결과.</summary>
    public const string Detection = "DETECTION";

    /// <summary>D → C. 주기적 장치 상태.</summary>
    public const string Status = "STATUS";

    /// <summary>C → D. Heartbeat 요청.</summary>
    public const string Ping = "PING";

    /// <summary>D → C. Heartbeat 응답.</summary>
    public const string Pong = "PONG";

    /// <summary>D → C. 장치 측 오류 통보.</summary>
    public const string Error = "ERROR";
}
