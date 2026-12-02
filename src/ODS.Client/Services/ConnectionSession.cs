using System.IO;
using System.Net.Sockets;
using ODS.Core.Framing;
using ODS.Core.Protocol;

namespace ODS.Client.Services;

/// <summary>
/// TCP 연결 하나. 재연결할 때마다 새로 만든다.
/// 송신 직렬화, 수신 프레임 조립, 마지막 수신 시각(Heartbeat 판단용)을 관리한다.
/// </summary>
internal sealed class ConnectionSession : IDisposable
{
    private readonly TcpClient _client;
    private readonly NetworkStream _stream;
    private readonly CancellationTokenSource _cts;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly TaskCompletionSource<string> _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _lastReceivedTicks;

    public ConnectionSession(TcpClient client, CancellationToken parentToken)
    {
        _client = client;
        _stream = client.GetStream();
        _cts = CancellationTokenSource.CreateLinkedTokenSource(parentToken);
        MarkReceived();
    }

    /// <summary>세션이 닫히면 완료되며, 결과는 종료 사유.</summary>
    public Task<string> Closed => _closed.Task;

    public CancellationToken Token => _cts.Token;

    /// <summary>마지막으로 데이터를 받은 뒤 지난 시간.</summary>
    public TimeSpan SinceLastReceived =>
        TimeSpan.FromMilliseconds(Environment.TickCount64 - Interlocked.Read(ref _lastReceivedTicks));

    public async Task SendAsync(Envelope envelope)
    {
        var frame = FrameCodec.Encode(envelope);

        await _sendLock.WaitAsync(_cts.Token);
        try
        {
            await _stream.WriteAsync(frame, _cts.Token);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    /// <summary>
    /// 연결이 끊길 때까지 수신한다. 완성된 프레임마다 <paramref name="onFrame"/>을 호출한다.
    /// 예외를 밖으로 던지지 않고 <see cref="Close"/>로 정리한다.
    /// </summary>
    public async Task ReceiveLoopAsync(Action<byte[]> onFrame)
    {
        var buffer = new byte[16 * 1024];
        var decoder = new FrameDecoder();

        try
        {
            while (true)
            {
                int read = await _stream.ReadAsync(buffer, _cts.Token);
                if (read == 0)
                {
                    Close("장치가 연결을 종료함");
                    return;
                }

                // 조각 하나라도 받으면 살아 있는 것으로 본다
                MarkReceived();
                decoder.Append(buffer.AsSpan(0, read));

                while (decoder.TryReadFrame(out var body))
                {
                    onFrame(body);
                }
            }
        }
        catch (FrameTooLargeException ex)
        {
            // 이후 바이트의 프레임 경계를 신뢰할 수 없으므로 연결을 끊는다 (README 3.5)
            Close($"프레임 길이 초과 ({ex.Length} bytes)");
        }
        catch (Exception ex) when (IsConnectionException(ex))
        {
            Close(_cts.IsCancellationRequested ? "연결 종료" : $"수신 오류: {ex.Message}");
        }
    }

    /// <summary>세션 종료. 여러 번 호출해도 첫 사유만 남는다.</summary>
    public void Close(string reason)
    {
        if (!_closed.TrySetResult(reason))
        {
            return;
        }

        _cts.Cancel();
        try
        {
            _client.Close();
        }
        catch (Exception ex) when (IsConnectionException(ex))
        {
            // 이미 닫힌 소켓
        }
    }

    /// <summary>수신 루프와 Heartbeat 루프가 끝난 뒤 호출한다.</summary>
    public void Dispose()
    {
        Close("세션 해제");
        _cts.Dispose();
    }

    internal static bool IsConnectionException(Exception ex) =>
        ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException;

    private void MarkReceived() => Interlocked.Exchange(ref _lastReceivedTicks, Environment.TickCount64);
}
