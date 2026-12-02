namespace ODS.Core.Framing;

/// <summary>
/// Length 헤더가 최대 Body 크기를 넘을 때 발생.
/// 이후 바이트의 프레임 경계를 신뢰할 수 없으므로 연결을 끊어야 한다 (README 3.5).
/// </summary>
public sealed class FrameTooLargeException : Exception
{
    public FrameTooLargeException(long length, int maxBodySize)
        : base($"Frame body length {length} exceeds the maximum of {maxBodySize} bytes.")
    {
        Length = length;
        MaxBodySize = maxBodySize;
    }

    public long Length { get; }

    public int MaxBodySize { get; }
}
