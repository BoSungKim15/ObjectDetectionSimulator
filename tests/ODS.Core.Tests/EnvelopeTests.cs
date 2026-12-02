using System.Text;
using System.Text.Json;
using ODS.Core.Framing;
using ODS.Core.Protocol;
using Xunit;

namespace ODS.Core.Tests;

public class EnvelopeTests
{
    private static readonly DateTimeOffset SampleTs = new(2026, 12, 3, 10, 15, 30, 123, TimeSpan.Zero);

    private static Envelope Parse(string json) => Envelope.Parse(Encoding.UTF8.GetBytes(json));

    [Fact]
    public void Detection_RoundTrip_PreservesAllFields()
    {
        var payload = new DetectionPayload(3051,
        [
            new DetectedObject(7, "person", 0.93, new BoundingBox(0.12, 0.20, 0.18, 0.55)),
            new DetectedObject(9, "ball", 0.71, new BoundingBox(0.61, 0.72, 0.05, 0.05)),
        ]);
        var original = Envelope.Create(MessageTypes.Detection, 1024, payload, SampleTs);

        var parsed = Envelope.Parse(original.ToJsonBytes());
        var result = parsed.GetPayload<DetectionPayload>();

        Assert.Equal(MessageTypes.Detection, parsed.Type);
        Assert.Equal(1024, parsed.Seq);
        Assert.Equal(SampleTs, parsed.Ts);
        Assert.Equal(3051, result.FrameId);
        Assert.Equal(2, result.Objects.Count);
        Assert.Equal(payload.Objects[0], result.Objects[0]);
        Assert.Equal(payload.Objects[1], result.Objects[1]);
    }

    [Fact]
    public void ToJsonBytes_UsesProtocolFieldNames()
    {
        var payload = new DetectionPayload(1,
        [
            new DetectedObject(7, "person", 0.9, new BoundingBox(0.1, 0.1, 0.2, 0.2)),
        ]);
        var json = Encoding.UTF8.GetString(
            Envelope.Create(MessageTypes.Detection, 1, payload, SampleTs).ToJsonBytes());

        Assert.Contains("\"type\":\"DETECTION\"", json);
        Assert.Contains("\"ts\":\"2026-12-03T10:15:30.123Z\"", json);
        Assert.Contains("\"frameId\":1", json);
        Assert.Contains("\"trackId\":7", json);
        Assert.Contains("\"class\":\"person\"", json);
        Assert.Contains("\"bbox\":{", json);
    }

    [Fact]
    public void Parse_ReadmeSample_Succeeds()
    {
        const string json = """
            {
              "type": "DETECTION", "seq": 1024, "ts": "2026-12-03T10:15:30.123Z",
              "payload": {
                "frameId": 3051,
                "objects": [
                  { "trackId": 7, "class": "person", "confidence": 0.93, "bbox": { "x": 0.12, "y": 0.20, "w": 0.18, "h": 0.55 } },
                  { "trackId": 9, "class": "ball",   "confidence": 0.71, "bbox": { "x": 0.61, "y": 0.72, "w": 0.05, "h": 0.05 } }
                ]
              }
            }
            """;

        var envelope = Parse(json);
        var detection = envelope.GetPayload<DetectionPayload>();

        Assert.Equal(SampleTs, envelope.Ts);
        Assert.Equal("person", detection.Objects[0].ClassName);
        Assert.Equal(0.05, detection.Objects[1].Bbox.W);
    }

    [Fact]
    public void Create_WithoutPayload_WritesEmptyObject()
    {
        var json = Encoding.UTF8.GetString(Envelope.Create(MessageTypes.Ping, 5, SampleTs).ToJsonBytes());

        Assert.Contains("\"payload\":{}", json);
    }

    [Fact]
    public void Ack_WithoutError_OmitsErrorField()
    {
        var json = Encoding.UTF8.GetString(
            Envelope.Create(MessageTypes.Ack, 2, new AckPayload(7, true), SampleTs).ToJsonBytes());

        Assert.Contains("\"refSeq\":7", json);
        Assert.DoesNotContain("error", json);
    }

    [Fact]
    public void Ack_WithError_RoundTrips()
    {
        var original = Envelope.Create(MessageTypes.Ack, 2, new AckPayload(7, false, ErrorCodes.InvalidFps));

        var ack = Envelope.Parse(original.ToJsonBytes()).GetPayload<AckPayload>();

        Assert.False(ack.Ok);
        Assert.Equal(ErrorCodes.InvalidFps, ack.Error);
    }

    [Fact]
    public void Parse_UnknownType_IsAccepted()
    {
        // 알 수 없는 type은 파싱 단계에서 거부하지 않는다 (상위에서 경고 후 무시)
        var envelope = Parse("""{ "type": "FUTURE_TYPE", "seq": 1, "ts": "2026-12-03T10:15:30.123Z", "payload": { "x": 1 } }""");

        Assert.Equal("FUTURE_TYPE", envelope.Type);
    }

    [Fact]
    public void Parse_MissingPayload_TreatedAsEmptyObject()
    {
        var envelope = Parse("""{ "type": "PING", "seq": 1, "ts": "2026-12-03T10:15:30.123Z" }""");

        Assert.Equal(JsonValueKind.Object, envelope.Payload.ValueKind);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{ \"type\": \"PING\", ")]
    [InlineData("[1, 2, 3]")]
    [InlineData("""{ "seq": 1, "ts": "2026-12-03T10:15:30.123Z", "payload": {} }""")]
    [InlineData("""{ "type": "", "seq": 1, "ts": "2026-12-03T10:15:30.123Z", "payload": {} }""")]
    [InlineData("""{ "type": "PING", "seq": "abc", "ts": "2026-12-03T10:15:30.123Z", "payload": {} }""")]
    [InlineData("""{ "type": "PING", "seq": 1, "ts": "yesterday", "payload": {} }""")]
    [InlineData("""{ "type": "PING", "seq": 1, "ts": "2026-12-03T10:15:30.123Z", "payload": [] }""")]
    public void Parse_InvalidEnvelope_ThrowsProtocolFormatException(string json)
    {
        Assert.Throws<ProtocolFormatException>(() => Parse(json));
    }

    [Fact]
    public void GetPayload_MissingRequiredField_ThrowsProtocolFormatException()
    {
        // HELLO_ACK에 deviceId가 빠짐
        var envelope = Parse("""
            { "type": "HELLO_ACK", "seq": 1, "ts": "2026-12-03T10:15:30.123Z",
              "payload": { "model": "SIM-CAM", "fw": "1.0.0", "protocol": 1, "classes": ["person"] } }
            """);

        Assert.Throws<ProtocolFormatException>(() => envelope.GetPayload<HelloAckPayload>());
    }

    [Fact]
    public void GetPayload_WrongValueType_ThrowsProtocolFormatException()
    {
        var envelope = Parse("""
            { "type": "PONG", "seq": 1, "ts": "2026-12-03T10:15:30.123Z", "payload": { "refSeq": "abc" } }
            """);

        Assert.Throws<ProtocolFormatException>(() => envelope.GetPayload<PongPayload>());
    }

    [Fact]
    public void FrameCodec_EncodeEnvelope_DecodesBackToSameEnvelope()
    {
        var original = Envelope.Create(MessageTypes.Hello, 1,
            new HelloPayload("ODS.Client", ProtocolInfo.Version), SampleTs);

        var decoder = new FrameDecoder();
        decoder.Append(FrameCodec.Encode(original));

        Assert.True(decoder.TryReadFrame(out var body));
        var hello = Envelope.Parse(body).GetPayload<HelloPayload>();

        Assert.Equal("ODS.Client", hello.Client);
        Assert.Equal(ProtocolInfo.Version, hello.Protocol);
    }
}
