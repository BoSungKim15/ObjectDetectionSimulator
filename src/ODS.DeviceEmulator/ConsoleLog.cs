namespace ODS.DeviceEmulator;

/// <summary>여러 스레드에서 호출해도 줄이 섞이지 않는 콘솔 로그.</summary>
internal sealed class ConsoleLog
{
    private readonly object _lock = new();

    public void Info(string message) => Write("INFO ", message, ConsoleColor.Gray);

    public void Warn(string message) => Write("WARN ", message, ConsoleColor.Yellow);

    public void Error(string message) => Write("ERROR", message, ConsoleColor.Red);

    /// <summary>장애 주입 관련 로그.</summary>
    public void Fault(string message) => Write("FAULT", message, ConsoleColor.Magenta);

    public void Plain(string message)
    {
        lock (_lock)
        {
            Console.WriteLine(message);
        }
    }

    private void Write(string level, string message, ConsoleColor color)
    {
        lock (_lock)
        {
            Console.ForegroundColor = color;
            Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} [{level}] {message}");
            Console.ResetColor();
        }
    }
}
