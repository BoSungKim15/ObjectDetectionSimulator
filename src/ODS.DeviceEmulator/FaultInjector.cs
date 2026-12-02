namespace ODS.DeviceEmulator;

/// <summary>
/// 켜고 끄는 방식의 장애 상태. 키 입력 스레드에서 바꾸고 세션 스레드에서 읽는다.
/// 한 번만 실행하는 장애(잘못된 JSON 전송 등)는 <see cref="DeviceSession"/>의 메서드로 실행한다.
/// </summary>
internal sealed class FaultInjector
{
    /// <summary>응답 지연 시간. 클라이언트의 명령 ACK 타임아웃(2초)보다 길게 잡는다.</summary>
    public static readonly TimeSpan ResponseDelay = TimeSpan.FromSeconds(3);

    private volatile bool _delayResponses;
    private volatile bool _freeze;
    private volatile bool _fragment;

    /// <summary>HELLO_ACK, ACK, PONG을 <see cref="ResponseDelay"/>만큼 늦게 보낸다.</summary>
    public bool DelayResponses => _delayResponses;

    /// <summary>
    /// 장치 멈춤: TCP 연결은 유지하지만 아무 메시지도 보내지 않는다.
    /// DETECTION과 STATUS도 멈추므로 클라이언트의 Heartbeat 타임아웃(3초)을 확인할 수 있다.
    /// </summary>
    public bool Freeze => _freeze;

    /// <summary>모든 프레임을 3조각으로 나눠 시간차를 두고 보낸다. 첫 조각은 헤더 중간에서 끊는다.</summary>
    public bool Fragment => _fragment;

    public bool ToggleDelayResponses() => _delayResponses = !_delayResponses;

    public bool ToggleFreeze() => _freeze = !_freeze;

    public bool ToggleFragment() => _fragment = !_fragment;

    public void ClearAll()
    {
        _delayResponses = false;
        _freeze = false;
        _fragment = false;
    }

    public override string ToString() =>
        $"응답 지연={OnOff(DelayResponses)}, 장치 멈춤={OnOff(Freeze)}, 조각 전송={OnOff(Fragment)}";

    public static string OnOff(bool value) => value ? "ON" : "OFF";
}
