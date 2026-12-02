using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ODS.Client.Services;
using ODS.Core.Protocol;

namespace ODS.Client.ViewModels;

/// <summary>
/// 메인 화면 ViewModel. WPF 타입에 의존하지 않는다.
/// 서비스 이벤트는 백그라운드 스레드에서 오므로 생성 시 받은 UI SynchronizationContext로 넘겨서 처리한다.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private const int MaxLogEntries = 2000;

    private readonly IDeviceConnectionService _service;
    private readonly SynchronizationContext _ui;
    private readonly Timer _rateTimer;
    private readonly List<LogEntry> _allLogs = [];
    private readonly Dictionary<string, HashSet<int>> _tracksByClass = new(StringComparer.Ordinal);

    // 1초 단위 수신 FPS·지연 계산용 (UI 스레드에서만 접근)
    private int _framesInWindow;
    private double _latencySumMs;
    private long _latencySamples;

    // ───────────────────────── 연결 ─────────────────────────

    [ObservableProperty]
    private string _host = "127.0.0.1";

    [ObservableProperty]
    private int _port = ProtocolInfo.DefaultPort;

    [ObservableProperty]
    private bool _autoReconnect = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDisconnected), nameof(IsConnected), nameof(StateText))]
    [NotifyCanExecuteChangedFor(
        nameof(ConnectCommand),
        nameof(DisconnectCommand),
        nameof(StartCommand),
        nameof(StopCommand),
        nameof(ApplyConfigCommand))]
    private ConnectionState _state = ConnectionState.Disconnected;

    // ───────────────────────── 장치 정보 ─────────────────────────

    [ObservableProperty]
    private string _deviceId = "-";

    [ObservableProperty]
    private string _model = "-";

    [ObservableProperty]
    private string _firmware = "-";

    [ObservableProperty]
    private string _supportedClasses = "-";

    [ObservableProperty]
    private string _deviceStatus = "-";

    [ObservableProperty]
    private string? _lastDeviceError;

    // ───────────────────────── 제어 ─────────────────────────

    [ObservableProperty]
    private double _threshold = 0.5;

    [ObservableProperty]
    private int _fps = 10;

    // ───────────────────────── 감지 / 통계 ─────────────────────────

    [ObservableProperty]
    private long _lastFrameId;

    [ObservableProperty]
    private long _totalFrames;

    [ObservableProperty]
    private double _receivedFps;

    [ObservableProperty]
    private double _lastLatencyMs;

    [ObservableProperty]
    private double _averageLatencyMs;

    [ObservableProperty]
    private int _parseErrorCount;

    [ObservableProperty]
    private int _droppedObjectCount;

    [ObservableProperty]
    private int _reconnectCount;

    // ───────────────────────── 로그 ─────────────────────────

    [ObservableProperty]
    private LogLevel _minimumLogLevel = LogLevel.Info;

    public MainViewModel(IDeviceConnectionService service, SynchronizationContext uiContext)
    {
        _service = service;
        _ui = uiContext;

        _service.AutoReconnect = AutoReconnect;
        _service.StateChanged += OnStateChanged;
        _service.DeviceInfoReceived += OnDeviceInfoReceived;
        _service.DetectionReceived += OnDetectionReceived;
        _service.StatusReceived += OnStatusReceived;
        _service.DeviceErrorReceived += OnDeviceErrorReceived;
        _service.ParseErrorOccurred += OnParseErrorOccurred;
        _service.ReconnectScheduled += OnReconnectScheduled;
        _service.LogEmitted += OnLogEmitted;

        _rateTimer = new Timer(_ => Post(UpdateRates), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    public bool IsDisconnected => State == ConnectionState.Disconnected;

    public bool IsConnected => State is ConnectionState.Idle or ConnectionState.Streaming;

    public string StateText => State switch
    {
        ConnectionState.Disconnected => "연결 안 됨",
        ConnectionState.Connecting => "연결 중",
        ConnectionState.Handshaking => "핸드셰이크 중",
        ConnectionState.Idle => "대기 (Idle)",
        ConnectionState.Streaming => "스트리밍",
        ConnectionState.Reconnecting => "재연결 대기",
        _ => State.ToString(),
    };

    public ObservableCollection<ClassFilterItem> ClassFilters { get; } = [];

    /// <summary>최신 프레임의 감지 객체. 감지 목록과 라이브 뷰가 함께 쓴다.</summary>
    public ObservableCollection<DetectedObject> CurrentObjects { get; } = [];

    public ObservableCollection<ClassCountItem> ClassCounts { get; } = [];

    /// <summary>화면에 표시 중인 로그 (레벨 필터 적용).</summary>
    public ObservableCollection<LogEntry> Logs { get; } = [];

    public IReadOnlyList<LogLevel> LogLevels { get; } = Enum.GetValues<LogLevel>();

    // ───────────────────────── 명령 ─────────────────────────

    [RelayCommand(CanExecute = nameof(CanConnect))]
    private void Connect()
    {
        string host = Host.Trim();
        if (host.Length == 0)
        {
            AddLocalLog(LogLevel.Warning, "IP를 입력하세요.");
            return;
        }

        if (Port is < 1 or > 65535)
        {
            AddLocalLog(LogLevel.Warning, "포트는 1~65535 범위여야 합니다.");
            return;
        }

        LastDeviceError = null;
        _service.Connect(host, Port);
    }

    private bool CanConnect() => State == ConnectionState.Disconnected;

    [RelayCommand(CanExecute = nameof(CanDisconnect))]
    private Task DisconnectAsync() => _service.DisconnectAsync();

    private bool CanDisconnect() => State != ConnectionState.Disconnected;

    [RelayCommand(CanExecute = nameof(CanStart))]
    private Task StartAsync() => _service.StartAsync();

    private bool CanStart() => State == ConnectionState.Idle;

    [RelayCommand(CanExecute = nameof(CanStop))]
    private Task StopAsync() => _service.StopAsync();

    private bool CanStop() => State == ConnectionState.Streaming;

    [RelayCommand(CanExecute = nameof(CanApplyConfig))]
    private async Task ApplyConfigAsync()
    {
        var classes = ClassFilters.Where(c => c.IsEnabled).Select(c => c.Name).ToList();
        if (classes.Count == 0)
        {
            AddLocalLog(LogLevel.Warning, "클래스를 하나 이상 선택하세요.");
            return;
        }

        var config = new ConfigPayload(Math.Round(Threshold, 2), classes, Fps);
        if (config.Validate() is { } error)
        {
            AddLocalLog(LogLevel.Warning, $"설정값 오류: {error}");
            return;
        }

        await _service.ConfigureAsync(config);
    }

    private bool CanApplyConfig() => IsConnected;

    [RelayCommand]
    private void ClearLogs()
    {
        _allLogs.Clear();
        Logs.Clear();
    }

    [RelayCommand]
    private void ResetStatistics()
    {
        TotalFrames = 0;
        ReceivedFps = 0;
        LastLatencyMs = 0;
        AverageLatencyMs = 0;
        DroppedObjectCount = 0;
        _framesInWindow = 0;
        _latencySumMs = 0;
        _latencySamples = 0;

        // 파싱 오류·재연결 횟수는 서비스 누적값이라 화면 표시만 초기화
        ParseErrorCount = 0;
        ReconnectCount = 0;

        _tracksByClass.Clear();
        foreach (var item in ClassCounts)
        {
            item.Count = 0;
        }
    }

    partial void OnAutoReconnectChanged(bool value) => _service.AutoReconnect = value;

    partial void OnMinimumLogLevelChanged(LogLevel value)
    {
        Logs.Clear();
        foreach (var entry in _allLogs.Where(e => e.Level >= value))
        {
            Logs.Add(entry);
        }
    }

    // ───────────────────────── 서비스 이벤트 (백그라운드 → UI) ─────────────────────────

    private void OnStateChanged(object? sender, ConnectionState e) => Post(() =>
    {
        // 이벤트 인자 대신 현재 값을 읽는다: 이벤트 도착 순서가 바뀌어도 최종 상태는 맞게 된다
        State = _service.State;

        if (State != ConnectionState.Streaming)
        {
            CurrentObjects.Clear();
        }

        if (State == ConnectionState.Disconnected)
        {
            DeviceStatus = "-";
        }
    });

    private void OnDeviceInfoReceived(object? sender, HelloAckPayload info) => Post(() =>
    {
        DeviceId = info.DeviceId;
        Model = info.Model;
        Firmware = info.Fw;
        SupportedClasses = string.Join(", ", info.Classes);

        // 재연결 시 사용자가 고른 필터 상태 유지
        var previous = ClassFilters.ToDictionary(c => c.Name, c => c.IsEnabled);
        ClassFilters.Clear();
        foreach (string name in info.Classes)
        {
            ClassFilters.Add(new ClassFilterItem(name, previous.GetValueOrDefault(name, true)));
            GetOrAddClassCount(name);
        }
    });

    private void OnDetectionReceived(object? sender, DetectionFrame frame) => Post(() =>
    {
        CurrentObjects.Clear();
        foreach (var obj in frame.Objects)
        {
            CurrentObjects.Add(obj);

            if (!_tracksByClass.TryGetValue(obj.ClassName, out var tracks))
            {
                tracks = [];
                _tracksByClass[obj.ClassName] = tracks;
            }

            if (tracks.Add(obj.TrackId))
            {
                GetOrAddClassCount(obj.ClassName).Count = tracks.Count;
            }
        }

        LastFrameId = frame.FrameId;
        TotalFrames++;
        _framesInWindow++;
        DroppedObjectCount += frame.DroppedCount;

        double latency = frame.Latency.TotalMilliseconds;
        LastLatencyMs = latency;
        _latencySumMs += latency;
        _latencySamples++;
        AverageLatencyMs = _latencySumMs / _latencySamples;
    });

    private void OnStatusReceived(object? sender, StatusPayload status) =>
        Post(() => DeviceStatus = $"{status.State} ({status.Fps:0.#} fps)");

    private void OnDeviceErrorReceived(object? sender, ErrorPayload error) =>
        Post(() => LastDeviceError = $"{DateTime.Now:HH:mm:ss} {error.Code}: {error.Message}");

    private void OnParseErrorOccurred(object? sender, int count) => Post(() => ParseErrorCount = count);

    private void OnReconnectScheduled(object? sender, int count) => Post(() => ReconnectCount = count);

    private void OnLogEmitted(object? sender, LogEntry entry) => Post(() => AddLog(entry));

    // ───────────────────────── 내부 ─────────────────────────

    private void UpdateRates()
    {
        ReceivedFps = _framesInWindow;
        _framesInWindow = 0;
    }

    private ClassCountItem GetOrAddClassCount(string name)
    {
        var item = ClassCounts.FirstOrDefault(c => c.Name == name);
        if (item is null)
        {
            item = new ClassCountItem(name);
            ClassCounts.Add(item);
        }

        return item;
    }

    private void AddLocalLog(LogLevel level, string message) =>
        AddLog(new LogEntry(DateTime.Now, level, message));

    private void AddLog(LogEntry entry)
    {
        _allLogs.Add(entry);
        if (entry.Level >= MinimumLogLevel)
        {
            Logs.Add(entry);
        }

        // 오래된 로그 정리 (메모리 상한)
        while (_allLogs.Count > MaxLogEntries)
        {
            var removed = _allLogs[0];
            _allLogs.RemoveAt(0);
            if (Logs.Count > 0 && ReferenceEquals(Logs[0], removed))
            {
                Logs.RemoveAt(0);
            }
        }
    }

    private void Post(Action action) => _ui.Post(_ => action(), null);

    public void Dispose()
    {
        _rateTimer.Dispose();

        _service.StateChanged -= OnStateChanged;
        _service.DeviceInfoReceived -= OnDeviceInfoReceived;
        _service.DetectionReceived -= OnDetectionReceived;
        _service.StatusReceived -= OnStatusReceived;
        _service.DeviceErrorReceived -= OnDeviceErrorReceived;
        _service.ParseErrorOccurred -= OnParseErrorOccurred;
        _service.ReconnectScheduled -= OnReconnectScheduled;
        _service.LogEmitted -= OnLogEmitted;

        // 앱 종료 중이므로 완료를 기다리지 않는다 (소켓은 프로세스 종료 시 정리됨)
        _ = _service.DisconnectAsync();
    }
}
