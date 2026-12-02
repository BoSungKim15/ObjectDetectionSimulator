using System.Globalization;
using System.Net;
using ODS.Core.Protocol;

namespace ODS.DeviceEmulator;

/// <summary>명령줄 옵션과 장치 고정 정보.</summary>
internal sealed record EmulatorOptions
{
    public string Host { get; init; } = "127.0.0.1";

    public int Port { get; init; } = ProtocolInfo.DefaultPort;

    /// <summary>동시에 화면에 있는 가상 객체 수.</summary>
    public int ObjectCount { get; init; } = 4;

    /// <summary>난수 시드. 지정하면 같은 움직임을 재현할 수 있다.</summary>
    public int? Seed { get; init; }

    public string DeviceId { get; init; } = "EDGE-01";

    public string Model { get; init; } = "SIM-CAM";

    public string Firmware { get; init; } = "1.0.0";

    public IReadOnlyList<string> Classes { get; init; } = ["person", "ball"];

    public static EmulatorOptions Parse(string[] args)
    {
        var options = new EmulatorOptions();

        for (int i = 0; i < args.Length; i++)
        {
            string name = args[i];
            string Value() => i + 1 < args.Length
                ? args[++i]
                : throw new ArgumentException($"{name} 옵션에 값이 없습니다.");

            options = name switch
            {
                "--host" => options with { Host = ParseHost(Value()) },
                "--port" => options with { Port = ParseInt(name, Value(), 1, 65535) },
                "--objects" => options with { ObjectCount = ParseInt(name, Value(), 1, 20) },
                "--seed" => options with { Seed = ParseInt(name, Value(), int.MinValue, int.MaxValue) },
                "--device-id" => options with { DeviceId = Value() },
                _ => throw new ArgumentException($"알 수 없는 옵션: {name}"),
            };
        }

        return options;
    }

    public static string Usage =>
        """
        사용법: ODS.DeviceEmulator [옵션]
          --host <ip>         대기 주소 (기본 127.0.0.1, 외부 접속 허용은 0.0.0.0)
          --port <n>          대기 포트 (기본 5000)
          --objects <n>       가상 객체 수 1~20 (기본 4)
          --seed <n>          난수 시드 (움직임 재현용)
          --device-id <id>    장치 ID (기본 EDGE-01)
        """;

    private static string ParseHost(string value) =>
        IPAddress.TryParse(value, out _) ? value : throw new ArgumentException($"잘못된 IP 주소: {value}");

    private static int ParseInt(string name, string value, int min, int max)
    {
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int result)
            || result < min || result > max)
        {
            throw new ArgumentException($"{name} 값이 올바르지 않습니다: {value}");
        }

        return result;
    }
}
