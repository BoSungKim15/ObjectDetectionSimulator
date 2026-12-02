using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ODS.Core.Protocol;

/// <summary>
/// 클라이언트와 에뮬레이터가 공유하는 JSON 직렬화 설정.
/// 양쪽이 같은 설정을 써야 필드 이름과 형식이 어긋나지 않는다.
/// </summary>
public static class ProtocolJson
{
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            // C# PascalCase 속성 → JSON camelCase (deviceId, trackId, refSeq ...)
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,

            // ACK.error처럼 선택 필드가 null이면 JSON에서 생략
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,

            // 필수 필드 누락이나 null이 들어오면 JsonException → 프레임 폐기 대상
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
        };

        options.Converters.Add(new UtcTimestampConverter());
        return options;
    }
}

/// <summary>
/// ts 필드 형식: UTC, ISO 8601, 밀리초 3자리, 'Z' 접미사.
/// 예) 2026-12-03T10:15:30.123Z
/// </summary>
public sealed class UtcTimestampConverter : JsonConverter<DateTimeOffset>
{
    private const string Format = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";

    public static string ToProtocolString(DateTimeOffset value) =>
        value.UtcDateTime.ToString(Format, CultureInfo.InvariantCulture);

    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String || !reader.TryGetDateTimeOffset(out var value))
        {
            throw new JsonException("ts must be an ISO 8601 string.");
        }

        return value.ToUniversalTime();
    }

    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
        writer.WriteStringValue(ToProtocolString(value));
}
