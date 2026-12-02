using System.Text;
using ODS.Core.Framing;
using Xunit;

namespace ODS.Core.Tests;

public class FrameCodecTests
{
    [Fact]
    public void Encode_WritesBigEndianLengthHeader()
    {
        var frame = FrameCodec.Encode("abc"u8);

        Assert.Equal(new byte[] { 0, 0, 0, 3, (byte)'a', (byte)'b', (byte)'c' }, frame);
    }

    [Fact]
    public void Encode_BodyOverMax_Throws()
    {
        var body = new byte[FrameCodec.MaxBodySize + 1];

        Assert.Throws<FrameTooLargeException>(() => FrameCodec.Encode(body));
    }

    [Fact]
    public void Decode_SingleFrame_ReturnsBody()
    {
        var decoder = new FrameDecoder();
        decoder.Append(FrameCodec.Encode("{\"a\":1}"u8));

        Assert.True(decoder.TryReadFrame(out var body));
        Assert.Equal("{\"a\":1}", Encoding.UTF8.GetString(body));
        Assert.False(decoder.TryReadFrame(out _));
        Assert.Equal(0, decoder.BufferedBytes);
    }

    [Fact]
    public void Decode_EmptyBody_ReturnsEmptyArray()
    {
        var decoder = new FrameDecoder();
        decoder.Append(FrameCodec.Encode(ReadOnlySpan<byte>.Empty));

        Assert.True(decoder.TryReadFrame(out var body));
        Assert.Empty(body);
    }

    [Fact]
    public void Decode_FrameSplitIntoSingleBytes_AssemblesAfterLastByte()
    {
        var frame = FrameCodec.Encode("hello"u8);
        var decoder = new FrameDecoder();

        for (int i = 0; i < frame.Length - 1; i++)
        {
            decoder.Append(frame.AsSpan(i, 1));
            Assert.False(decoder.TryReadFrame(out _));
        }

        decoder.Append(frame.AsSpan(frame.Length - 1, 1));

        Assert.True(decoder.TryReadFrame(out var body));
        Assert.Equal("hello", Encoding.UTF8.GetString(body));
    }

    [Fact]
    public void Decode_HeaderSplit_AssemblesCorrectly()
    {
        var frame = FrameCodec.Encode("split-header"u8);
        var decoder = new FrameDecoder();

        decoder.Append(frame.AsSpan(0, 2));
        Assert.False(decoder.TryReadFrame(out _));

        decoder.Append(frame.AsSpan(2));
        Assert.True(decoder.TryReadFrame(out var body));
        Assert.Equal("split-header", Encoding.UTF8.GetString(body));
    }

    [Fact]
    public void Decode_MultipleFramesInOneChunk_ReturnsInOrder()
    {
        var chunk = FrameCodec.Encode("first"u8)
            .Concat(FrameCodec.Encode("second"u8))
            .Concat(FrameCodec.Encode("third"u8))
            .ToArray();
        var decoder = new FrameDecoder();
        decoder.Append(chunk);

        var bodies = new List<string>();
        while (decoder.TryReadFrame(out var body))
        {
            bodies.Add(Encoding.UTF8.GetString(body));
        }

        Assert.Equal(new[] { "first", "second", "third" }, bodies);
        Assert.Equal(0, decoder.BufferedBytes);
    }

    [Fact]
    public void Decode_FrameFollowedByPartialFrame_KeepsRemainder()
    {
        var first = FrameCodec.Encode("one"u8);
        var second = FrameCodec.Encode("two"u8);
        var decoder = new FrameDecoder();

        // 첫 프레임 전체 + 두 번째 프레임 앞부분
        decoder.Append(first.Concat(second.Take(5)).ToArray());

        Assert.True(decoder.TryReadFrame(out var body1));
        Assert.Equal("one", Encoding.UTF8.GetString(body1));
        Assert.False(decoder.TryReadFrame(out _));
        Assert.Equal(5, decoder.BufferedBytes);

        // 두 번째 프레임 나머지
        decoder.Append(second.AsSpan(5));

        Assert.True(decoder.TryReadFrame(out var body2));
        Assert.Equal("two", Encoding.UTF8.GetString(body2));
    }

    [Fact]
    public void Decode_LengthOverMax_ThrowsFrameTooLarge()
    {
        var decoder = new FrameDecoder(maxBodySize: 1024);

        // Length = 2048, 본문 없이 헤더만 보내도 바로 검출되어야 함
        decoder.Append(new byte[] { 0x00, 0x00, 0x08, 0x00 });

        var ex = Assert.Throws<FrameTooLargeException>(() => decoder.TryReadFrame(out _));
        Assert.Equal(2048, ex.Length);
    }

    [Fact]
    public void Decode_LengthHeaderWithHighBit_ThrowsFrameTooLarge()
    {
        // 0xFFFFFFFF: int로 읽으면 음수가 되는 값도 안전하게 거부해야 함
        var decoder = new FrameDecoder();
        decoder.Append(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF });

        Assert.Throws<FrameTooLargeException>(() => decoder.TryReadFrame(out _));
    }

    [Fact]
    public void Decode_BodyLargerThanInitialCapacity_GrowsBuffer()
    {
        var payload = new byte[100_000];
        Random.Shared.NextBytes(payload);
        var frame = FrameCodec.Encode(payload);

        var decoder = new FrameDecoder(initialCapacity: 16);

        // 1000바이트씩 나눠서 수신
        for (int offset = 0; offset < frame.Length; offset += 1000)
        {
            int size = Math.Min(1000, frame.Length - offset);
            decoder.Append(frame.AsSpan(offset, size));
        }

        Assert.True(decoder.TryReadFrame(out var body));
        Assert.Equal(payload, body);
    }

    [Fact]
    public void Decode_ManySmallFramesOverTime_ReusesBuffer()
    {
        // 버퍼 앞쪽 재사용(compaction) 경로 확인
        var decoder = new FrameDecoder(initialCapacity: 32);

        for (int i = 0; i < 1000; i++)
        {
            var text = $"msg-{i}";
            var frame = FrameCodec.Encode(Encoding.UTF8.GetBytes(text));

            decoder.Append(frame.AsSpan(0, 3));
            decoder.Append(frame.AsSpan(3));

            Assert.True(decoder.TryReadFrame(out var body));
            Assert.Equal(text, Encoding.UTF8.GetString(body));
        }

        Assert.Equal(0, decoder.BufferedBytes);
    }

    [Fact]
    public void Reset_ClearsBufferedBytes()
    {
        var decoder = new FrameDecoder();
        decoder.Append(new byte[] { 0, 0, 0, 10, 1, 2 });

        decoder.Reset();

        Assert.Equal(0, decoder.BufferedBytes);
        Assert.False(decoder.TryReadFrame(out _));
    }
}
