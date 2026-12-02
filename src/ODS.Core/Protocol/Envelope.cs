using System.Buffers;
using System.Text.Json;

namespace ODS.Core.Protocol;

/// <summary>
/// 모든 메시지의 공통 봉투. { "type", "seq", "ts", "payload" }
/// payload는 type에 따라 구조가 달라서 JsonElement로 보관하고,
/// 필요할 때 <see cref="GetPayload{T}"/>로 꺼낸다.
/// </summary>
public sealed class Envelope
{
    private static readonly JsonElement EmptyPayload = CreateEmptyObject();

    public Envelope(string type, long seq, DateTimeOffset ts, JsonElement? payload = null)
    {
        if (string.IsNullOrWhiteSpace(type))
        {
            throw new ArgumentException("type is required.", nameof(type));
        }

        Type = type;
        Seq = seq;
        Ts = ts.ToUniversalTime();
        Payload = payload is { ValueKind: JsonValueKind.Object } p ? p : EmptyPayload;
    }

    public string Type { get; }

    public long Seq { get; }

    public DateTimeOffset Ts { get; }

    public JsonElement Payload { get; }

    /// <summary>payload가 있는 메시지 생성.</summary>
    /// <remarks>
    /// class 제약: Create(type, seq, ts) 호출이 이 오버로드로 잘못 연결되어
    /// DateTimeOffset이 payload로 들어가는 것을 막는다.
    /// </remarks>
    public static Envelope Create<TPayload>(string type, long seq, TPayload payload, DateTimeOffset? ts = null)
        where TPayload : class
    {
        var element = JsonSerializer.SerializeToElement(payload, ProtocolJson.Options);
        return new Envelope(type, seq, ts ?? DateTimeOffset.UtcNow, element);
    }

    /// <summary>payload가 빈 객체({})인 메시지 생성. START, STOP, PING 등.</summary>
    public static Envelope Create(string type, long seq, DateTimeOffset? ts = null) =>
        new(type, seq, ts ?? DateTimeOffset.UtcNow, EmptyPayload);

    /// <summary>payload를 지정한 타입으로 역직렬화.</summary>
    /// <exception cref="ProtocolFormatException">필수 필드 누락, 타입 불일치 등.</exception>
    public T GetPayload<T>()
    {
        try
        {
            return Payload.Deserialize<T>(ProtocolJson.Options)
                ?? throw new ProtocolFormatException($"{Type} payload is null.");
        }
        catch (JsonException ex)
        {
            throw new ProtocolFormatException($"Invalid {Type} payload: {ex.Message}", ex);
        }
    }

    /// <summary>UTF-8 JSON 바이트로 변환. 프레임 본문으로 사용.</summary>
    public byte[] ToJsonBytes()
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("type", Type);
            writer.WriteNumber("seq", Seq);
            writer.WriteString("ts", UtcTimestampConverter.ToProtocolString(Ts));
            writer.WritePropertyName("payload");
            Payload.WriteTo(writer);
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>프레임 본문(UTF-8 JSON)을 봉투로 해석.</summary>
    /// <exception cref="ProtocolFormatException">JSON 파싱 실패나 봉투 필드 누락.</exception>
    public static Envelope Parse(ReadOnlyMemory<byte> utf8Json)
    {
        try
        {
            using var document = JsonDocument.Parse(utf8Json);
            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new ProtocolFormatException("Envelope must be a JSON object.");
            }

            if (!root.TryGetProperty("type", out var typeElement)
                || typeElement.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(typeElement.GetString()))
            {
                throw new ProtocolFormatException("Envelope 'type' is missing or invalid.");
            }

            if (!root.TryGetProperty("seq", out var seqElement)
                || seqElement.ValueKind != JsonValueKind.Number
                || !seqElement.TryGetInt64(out var seq))
            {
                throw new ProtocolFormatException("Envelope 'seq' is missing or invalid.");
            }

            if (!root.TryGetProperty("ts", out var tsElement)
                || tsElement.ValueKind != JsonValueKind.String
                || !tsElement.TryGetDateTimeOffset(out var ts))
            {
                throw new ProtocolFormatException("Envelope 'ts' is missing or invalid.");
            }

            // payload는 없거나 null이면 빈 객체로 취급. 객체가 아니면 오류.
            JsonElement? payload = null;
            if (root.TryGetProperty("payload", out var payloadElement)
                && payloadElement.ValueKind != JsonValueKind.Null)
            {
                if (payloadElement.ValueKind != JsonValueKind.Object)
                {
                    throw new ProtocolFormatException("Envelope 'payload' must be a JSON object.");
                }

                // document가 Dispose된 뒤에도 쓸 수 있도록 복제
                payload = payloadElement.Clone();
            }

            return new Envelope(typeElement.GetString()!, seq, ts, payload);
        }
        catch (JsonException ex)
        {
            throw new ProtocolFormatException($"Invalid JSON: {ex.Message}", ex);
        }
    }

    public override string ToString() => $"{Type}#{Seq}";

    private static JsonElement CreateEmptyObject()
    {
        using var document = JsonDocument.Parse("{}");
        return document.RootElement.Clone();
    }
}
