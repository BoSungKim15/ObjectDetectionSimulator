using ODS.Core.Protocol;

namespace ODS.DeviceEmulator;

/// <summary>
/// 랜덤 모드 감지 결과 생성기.
/// 객체 N개가 프레임마다 조금씩 움직이고 가장자리에서 튕긴다.
/// 일정 시간이 지나면 사라지고 새 trackId로 다시 나타난다 (추적 ID 변화 재현).
/// 스레드 안전하지 않으므로 한 세션의 스트리밍 루프에서만 사용한다.
/// </summary>
internal sealed class DetectionGenerator
{
    // 라이브 뷰가 16:9이므로 정규화 좌표에서 정사각형으로 보이려면 h = w * 16 / 9
    private const double AspectCorrection = 16.0 / 9.0;

    private readonly Random _random;
    private readonly IReadOnlyList<string> _classes;
    private readonly List<TrackedObject> _objects = [];
    private int _nextTrackId = 1;
    private long _frameId;

    public DetectionGenerator(IReadOnlyList<string> classes, int objectCount, int? seed)
    {
        _classes = classes;
        _random = seed is null ? new Random() : new Random(seed.Value);

        for (int i = 0; i < objectCount; i++)
        {
            _objects.Add(Spawn());
        }
    }

    /// <summary>다음 프레임의 감지 결과.</summary>
    /// <param name="threshold">이 값보다 신뢰도가 낮은 객체는 제외.</param>
    /// <param name="enabledClasses">포함할 클래스. 비어 있으면 전체.</param>
    public DetectionPayload Next(double threshold, IReadOnlyCollection<string> enabledClasses)
    {
        _frameId++;
        var results = new List<DetectedObject>();

        for (int i = 0; i < _objects.Count; i++)
        {
            var obj = _objects[i];
            obj.Step();

            if (obj.RemainingFrames <= 0)
            {
                _objects[i] = Spawn();
                continue;
            }

            if (enabledClasses.Count > 0 && !enabledClasses.Contains(obj.ClassName))
            {
                continue;
            }

            double confidence = obj.SampleConfidence(_random);
            if (confidence < threshold)
            {
                continue;
            }

            results.Add(new DetectedObject(obj.TrackId, obj.ClassName, confidence, obj.ToBoundingBox()));
        }

        return new DetectionPayload(_frameId, results);
    }

    private TrackedObject Spawn()
    {
        string className = _classes[_random.Next(_classes.Count)];
        bool isBall = className == "ball";

        // 크기는 생성 시 소수 4자리로 고정 (좌표 반올림 때 x + w > 1 이 되지 않도록)
        double w = Math.Round(isBall ? Range(0.03, 0.05) : Range(0.06, 0.12), 4);
        double h = Math.Round(isBall ? w * AspectCorrection : Range(0.30, 0.50), 4);
        double speed = isBall ? Range(0.008, 0.015) : Range(0.002, 0.005);
        double angle = Range(0, Math.PI * 2);

        return new TrackedObject
        {
            TrackId = _nextTrackId++,
            ClassName = className,
            W = w,
            H = h,
            X = Range(0, 1 - w),
            Y = Range(0, 1 - h),
            Vx = Math.Cos(angle) * speed,
            Vy = Math.Sin(angle) * speed * AspectCorrection,
            BaseConfidence = Range(0.45, 0.95),
            RemainingFrames = _random.Next(150, 400),
        };
    }

    private double Range(double min, double max) => min + (_random.NextDouble() * (max - min));

    private sealed class TrackedObject
    {
        public required int TrackId { get; init; }

        public required string ClassName { get; init; }

        public required double W { get; init; }

        public required double H { get; init; }

        public double X { get; set; }

        public double Y { get; set; }

        public double Vx { get; set; }

        public double Vy { get; set; }

        public double BaseConfidence { get; init; }

        public int RemainingFrames { get; set; }

        public void Step()
        {
            X += Vx;
            Y += Vy;

            if (X < 0) { X = 0; Vx = -Vx; }
            if (X > 1 - W) { X = 1 - W; Vx = -Vx; }
            if (Y < 0) { Y = 0; Vy = -Vy; }
            if (Y > 1 - H) { Y = 1 - H; Vy = -Vy; }

            RemainingFrames--;
        }

        /// <summary>기준 신뢰도 ±0.05 흔들림.</summary>
        public double SampleConfidence(Random random)
        {
            double value = BaseConfidence + ((random.NextDouble() - 0.5) * 0.1);
            return Math.Round(Math.Clamp(value, 0.01, 0.99), 3);
        }

        /// <summary>위치는 내림 처리해 x + w ≤ 1을 보장한다.</summary>
        public BoundingBox ToBoundingBox() =>
            new(Floor4(X), Floor4(Y), W, H);

        private static double Floor4(double value) => Math.Floor(value * 10000) / 10000;
    }
}
