using System.Buffers.Binary;
using ODS.Core.Protocol;

namespace ODS.Core.Framing;

/// <summary>
/// 프레임 인코더.
/// <code>
/// +----------------------+---------------------------+
/// | Length (4 bytes)     | Body (UTF-8 JSON)         |
/// | uint32, big-endian   | Length 바이트             |
/// +----------------------+---------------------------+
/// </code>
/// </summary>
public static class FrameCodec
{
    public const int HeaderSize = 4;

    /// <summary>최대 Body 크기 1 MB.</summary>
    public const int MaxBodySize = 1024 * 1024;

    /// <summary>본문 앞에 길이 헤더를 붙여 프레임을 만든다.</summary>
    /// <exception cref="FrameTooLargeException">본문이 최대 크기를 넘을 때.</exception>
    public static byte[] Encode(ReadOnlySpan<byte> body)
    {
        if (body.Length > MaxBodySize)
        {
            throw new FrameTooLargeException(body.Length, MaxBodySize);
        }

        var frame = new byte[HeaderSize + body.Length];
        BinaryPrimitives.WriteUInt32BigEndian(frame, (uint)body.Length);
        body.CopyTo(frame.AsSpan(HeaderSize));
        return frame;
    }

    /// <summary>봉투를 JSON으로 직렬화해 프레임을 만든다.</summary>
    public static byte[] Encode(Envelope envelope) => Encode(envelope.ToJsonBytes());
}
