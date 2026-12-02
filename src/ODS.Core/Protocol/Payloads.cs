using System.Text.Json.Serialization;

namespace ODS.Core.Protocol;

// README 3.2의 payload 정의.
// 생성자 매개변수 중 기본값이 없는 것은 필수 필드다 (ProtocolJson 설정).

/// <summary>HELLO (C → D)</summary>
public sealed record HelloPayload(string Client, int Protocol);

/// <summary>HELLO_ACK (D → C)</summary>
public sealed record HelloAckPayload(
    string DeviceId,
    string Model,
    string Fw,
    int Protocol,
    IReadOnlyList<string> Classes);

/// <summary>CONFIG (C → D)</summary>
public sealed record ConfigPayload(double Threshold, IReadOnlyList<string> Classes, int Fps)
{
    public const int MinFps = 1;
    public const int MaxFps = 30;

    /// <summary>
    /// 설정값 검증. 문제가 없으면 null, 있으면 <see cref="ErrorCodes"/>의 코드를 반환.
    /// </summary>
    /// <param name="supportedClasses">장치가 지원하는 클래스. null이면 클래스 검사를 생략.</param>
    public string? Validate(IEnumerable<string>? supportedClasses = null)
    {
        if (Fps is < MinFps or > MaxFps)
        {
            return ErrorCodes.InvalidFps;
        }

        if (double.IsNaN(Threshold) || Threshold is < 0 or > 1)
        {
            return ErrorCodes.InvalidThreshold;
        }

        if (supportedClasses is not null)
        {
            var supported = supportedClasses.ToHashSet(StringComparer.Ordinal);
            if (Classes.Any(c => !supported.Contains(c)))
            {
                return ErrorCodes.UnknownClass;
            }
        }

        return null;
    }
}

/// <summary>ACK (D → C). 실패 시 Error에 오류 코드.</summary>
public sealed record AckPayload(long RefSeq, bool Ok, string? Error = null);

/// <summary>STATUS (D → C)</summary>
public sealed record StatusPayload(string State, double Fps);

/// <summary>PONG (D → C)</summary>
public sealed record PongPayload(long RefSeq);

/// <summary>ERROR (D → C)</summary>
public sealed record ErrorPayload(string Code, string Message);

/// <summary>DETECTION (D → C). 한 프레임의 감지 결과.</summary>
public sealed record DetectionPayload(long FrameId, IReadOnlyList<DetectedObject> Objects);

/// <summary>감지된 객체 하나. 좌표는 0~1 정규화.</summary>
public sealed record DetectedObject(
    int TrackId,
    [property: JsonPropertyName("class")] string ClassName,
    double Confidence,
    BoundingBox Bbox)
{
    /// <summary>값 범위 검사. 실패한 객체만 폐기한다 (README 3.5).</summary>
    public bool IsValid() =>
        !string.IsNullOrWhiteSpace(ClassName)
        && Confidence is >= 0 and <= 1
        && Bbox is not null
        && Bbox.IsValid();
}

/// <summary>bbox. 좌상단(X, Y)과 너비·높이(W, H), 모두 0~1.</summary>
public sealed record BoundingBox(double X, double Y, double W, double H)
{
    // 부동소수 오차 허용치 (예: 0.7 + 0.3 = 1.0000000000000002)
    private const double Tolerance = 1e-6;

    public bool IsValid() =>
        X is >= 0 and <= 1
        && Y is >= 0 and <= 1
        && W is > 0 and <= 1
        && H is > 0 and <= 1
        && X + W <= 1 + Tolerance
        && Y + H <= 1 + Tolerance;
}
