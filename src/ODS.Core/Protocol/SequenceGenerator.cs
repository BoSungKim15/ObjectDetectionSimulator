namespace ODS.Core.Protocol;

/// <summary>
/// 송신 측 seq 생성기. 1부터 1씩 증가하며 스레드 안전하다.
/// </summary>
public sealed class SequenceGenerator
{
    private long _current;

    public long Next() => Interlocked.Increment(ref _current);

    public void Reset() => Interlocked.Exchange(ref _current, 0);
}
