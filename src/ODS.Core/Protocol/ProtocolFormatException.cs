namespace ODS.Core.Protocol;

/// <summary>
/// 프레임 본문(JSON)이나 payload 형식이 규격과 맞지 않을 때 발생.
/// 수신 측은 해당 프레임만 폐기하고 연결은 유지한다 (README 3.5).
/// </summary>
public sealed class ProtocolFormatException : Exception
{
    public ProtocolFormatException(string message)
        : base(message)
    {
    }

    public ProtocolFormatException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
