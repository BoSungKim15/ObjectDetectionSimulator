using System.Net.Sockets;
using System.Text;
using ODS.DeviceEmulator;

// 가짜 엣지 장치 (README 6장).
// TCP 서버로 대기하다가 클라이언트가 접속하면 프로토콜에 따라 응답하고,
// 숫자 키로 장애를 주입해 클라이언트의 오류 처리를 확인한다.

Console.OutputEncoding = Encoding.UTF8;

EmulatorOptions options;
try
{
    options = EmulatorOptions.Parse(args);
}
catch (ArgumentException ex)
{
    Console.Error.WriteLine(ex.Message);
    Console.Error.WriteLine(EmulatorOptions.Usage);
    return 1;
}

var log = new ConsoleLog();
var faults = new FaultInjector();
var server = new DeviceServer(options, faults, log);

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

var serverTask = server.RunAsync(cts.Token);
PrintHelp();

if (Console.IsInputRedirected)
{
    // 키 입력을 받을 수 없는 환경: 서버만 실행
    log.Warn("입력이 리디렉션되어 장애 주입 키를 사용할 수 없습니다.");
}
else
{
    while (!cts.IsCancellationRequested && !serverTask.IsCompleted)
    {
        if (!Console.KeyAvailable)
        {
            await Task.Delay(50);
            continue;
        }

        var key = Console.ReadKey(intercept: true);
        await HandleKeyAsync(char.ToLowerInvariant(key.KeyChar));
    }
}

cts.Cancel();

try
{
    await serverTask;
}
catch (SocketException ex)
{
    log.Error($"서버를 시작할 수 없습니다 ({options.Host}:{options.Port}): {ex.Message}");
    return 1;
}

log.Info("에뮬레이터 종료");
return 0;

async Task HandleKeyAsync(char key)
{
    switch (key)
    {
        case '1':
            log.Fault($"응답 지연 (HELLO_ACK/ACK/PONG {FaultInjector.ResponseDelay.TotalSeconds}초): " +
                      FaultInjector.OnOff(faults.ToggleDelayResponses()));
            break;

        case '2':
            log.Fault("장치 멈춤 (연결 유지, 모든 송신 중단): " + FaultInjector.OnOff(faults.ToggleFreeze()));
            break;

        case '3':
            log.Fault("조각 전송 (프레임을 3조각으로 분할): " + FaultInjector.OnOff(faults.ToggleFragment()));
            break;

        case '4':
            await RunOnSessionAsync("잘못된 JSON 전송", s => s.SendMalformedJsonAsync());
            break;

        case '5':
            await RunOnSessionAsync("값 범위 오류 객체가 섞인 DETECTION 전송", s => s.SendOutOfRangeDetectionAsync());
            break;

        case '6':
            await RunOnSessionAsync("알 수 없는 type 전송", s => s.SendUnknownTypeAsync());
            break;

        case '7':
            await RunOnSessionAsync("ERROR(SENSOR_FAULT) 전송", s => s.SendErrorAsync());
            break;

        case '8':
            await RunOnSessionAsync("비정상 Length(0xFFFFFFFF) 전송", s => s.SendInvalidLengthAsync());
            break;

        case '9':
            await RunOnSessionAsync("연결 강제 종료", s =>
            {
                s.Close("장애 주입: 연결 강제 종료", abort: true);
                return Task.CompletedTask;
            });
            break;

        case '0':
            faults.ClearAll();
            log.Fault("모든 장애 해제: " + faults);
            break;

        case 's':
            log.Plain(server.CurrentSession?.Describe() ?? "연결된 클라이언트 없음");
            log.Plain("장애 상태: " + faults);
            break;

        case 'h':
            PrintHelp();
            break;

        case 'q':
            cts.Cancel();
            break;
    }
}

async Task RunOnSessionAsync(string name, Func<DeviceSession, Task> action)
{
    var session = server.CurrentSession;
    if (session is null)
    {
        log.Warn($"{name}: 연결된 클라이언트가 없습니다.");
        return;
    }

    log.Fault($"[#{session.Id}] {name}");
    try
    {
        await action(session);
    }
    catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
    {
        log.Warn($"{name} 실패: {ex.Message}");
    }
}

void PrintHelp()
{
    log.Plain(
        """

        ┌──────────────── ODS Device Emulator ────────────────┐
         [켜기/끄기]
          1  응답 지연      HELLO_ACK/ACK/PONG을 3초 늦게 응답
          2  장치 멈춤      연결은 유지, 모든 송신 중단
          3  조각 전송      프레임을 3조각으로 나눠 전송
         [1회 실행]
          4  잘못된 JSON    5  값 범위 오류 객체
          6  알 수 없는 type 7  ERROR 메시지
          8  비정상 Length  9  연결 강제 종료(RST)
         [기타]
          0  장애 모두 해제  s  상태 보기
          h  도움말          q  종료
        └─────────────────────────────────────────────────────┘
        """);
}
