using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;

namespace ODS.Core.Framing;

/// <summary>
/// 프레임 디코더. TCP는 메시지 경계가 없으므로
/// 수신한 바이트를 누적해 두었다가 완성된 프레임만 꺼낸다.
/// <list type="bullet">
/// <item>한 프레임이 여러 번에 나뉘어 도착해도 조립한다.</item>
/// <item>한 번에 여러 프레임이 도착해도 순서대로 꺼낸다.</item>
/// </list>
/// 사용법: 수신할 때마다 <see cref="Append"/> 후 <see cref="TryReadFrame"/>를 false가 나올 때까지 반복.
/// 스레드 안전하지 않으므로 연결 하나의 수신 루프에서만 사용한다.
/// </summary>
public sealed class FrameDecoder
{
    private readonly int _maxBodySize;
    private byte[] _buffer;
    private int _start;
    private int _count;

    public FrameDecoder(int maxBodySize = FrameCodec.MaxBodySize, int initialCapacity = 4096)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBodySize);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(initialCapacity);

        _maxBodySize = maxBodySize;
        _buffer = new byte[initialCapacity];
    }

    /// <summary>아직 프레임으로 꺼내지 않은 바이트 수.</summary>
    public int BufferedBytes => _count;

    /// <summary>수신한 바이트를 버퍼에 추가.</summary>
    public void Append(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return;
        }

        EnsureCapacity(data.Length);
        data.CopyTo(_buffer.AsSpan(_start + _count));
        _count += data.Length;
    }

    /// <summary>
    /// 완성된 프레임이 있으면 본문을 꺼낸다.
    /// </summary>
    /// <returns>프레임을 꺼냈으면 true, 데이터가 더 필요하면 false.</returns>
    /// <exception cref="FrameTooLargeException">
    /// Length 헤더가 최대값을 넘을 때. 이후 데이터의 경계를 신뢰할 수 없으므로 연결을 끊어야 한다.
    /// </exception>
    public bool TryReadFrame([NotNullWhen(true)] out byte[]? body)
    {
        body = null;

        if (_count < FrameCodec.HeaderSize)
        {
            return false;
        }

        uint length = BinaryPrimitives.ReadUInt32BigEndian(_buffer.AsSpan(_start, FrameCodec.HeaderSize));
        if (length > (uint)_maxBodySize)
        {
            throw new FrameTooLargeException(length, _maxBodySize);
        }

        int frameSize = FrameCodec.HeaderSize + (int)length;
        if (_count < frameSize)
        {
            return false;
        }

        body = _buffer.AsSpan(_start + FrameCodec.HeaderSize, (int)length).ToArray();
        _start += frameSize;
        _count -= frameSize;

        if (_count == 0)
        {
            _start = 0;
        }

        return true;
    }

    /// <summary>버퍼 비우기. 재연결 시 사용.</summary>
    public void Reset()
    {
        _start = 0;
        _count = 0;
    }

    private void EnsureCapacity(int additional)
    {
        int required = _count + additional;

        // 뒤쪽 공간이 충분하면 그대로 사용
        if (_start + required <= _buffer.Length)
        {
            return;
        }

        // 앞쪽에 이미 읽은 공간이 있으면 당겨서 재사용
        if (required <= _buffer.Length)
        {
            Buffer.BlockCopy(_buffer, _start, _buffer, 0, _count);
            _start = 0;
            return;
        }

        // 부족하면 확장
        int newSize = Math.Max(_buffer.Length * 2, required);
        var newBuffer = new byte[newSize];
        Buffer.BlockCopy(_buffer, _start, newBuffer, 0, _count);
        _buffer = newBuffer;
        _start = 0;
    }
}
