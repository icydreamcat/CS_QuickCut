using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Text;

namespace CS_QuickCut;

public readonly record struct HlveState(int Tick, double DemoTime, double TickRate, uint Status, double CurTime)
{
    public bool Paused => (Status & 2) != 0;
    public bool DemoLoaded => (Status & 4) != 0;
}

/// <summary>
/// 最小 HLVE 管道客户端：EXEC 写、STATE 读、LOG 读。
/// 协议见 docs/02-控制协议.md 与 docs/04-轻量悬浮窗方案.md §5.4。
/// </summary>
public sealed class HlvePipe : IAsyncDisposable
{
    private const uint Magic = 0x484C5645;
    private const ushort Version = 1;
    private const ushort MsgExec = 0x06;
    private const ushort MsgState = 0x81;
    private const ushort MsgLog = 0x83;

    private readonly string _pipeName;
    private NamedPipeClientStream? _pipe;
    private CancellationTokenSource? _cts;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private uint _seq;

    public event Action<HlveState>? StateReceived;
    public event Action<string>? LogReceived;
    public event Action<bool>? ConnectionChanged;

    public bool Connected { get; private set; }

    public string PipeName => _pipeName;

    public HlvePipe(string pipeName = "hlve")
    {
        _pipeName = pipeName;
    }

    public Task RunAsync(CancellationToken ct) => Task.Run(() => RunLoop(ct), ct);

    private void RunLoop(CancellationToken ct)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        while (!_cts.IsCancellationRequested)
        {
            NamedPipeClientStream? pipe = null;
            try
            {
                pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut);
                pipe.Connect(1000);
                _pipe = pipe;
                Connected = true;
                ConnectionChanged?.Invoke(true);

                ReadLoop(pipe, _cts.Token);

                Connected = false;
                ConnectionChanged?.Invoke(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception)
            {
                Connected = false;
                ConnectionChanged?.Invoke(false);
                try { _cts.Token.WaitHandle.WaitOne(1500); }
                catch (ObjectDisposedException) { break; }
            }
            finally
            {
                pipe?.Dispose();
                _pipe = null;
            }
        }
    }

    private void ReadLoop(NamedPipeClientStream pipe, CancellationToken ct)
    {
        var buf = new byte[8192];
        var acc = new List<byte>(16 * 1024);

        while (!ct.IsCancellationRequested)
        {
            int n;
            try { n = pipe.Read(buf, 0, buf.Length); }
            catch (IOException) { break; }
            catch (ObjectDisposedException) { break; }

            if (n <= 0) break;
            acc.AddRange(new ReadOnlySpan<byte>(buf, 0, n).ToArray());
            Parse(acc);
        }
    }

    private void Parse(List<byte> acc)
    {
        int off = 0;
        while (off + 16 <= acc.Count)
        {
            var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(acc);
            uint magic = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(off, 4));
            ushort version = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(off + 4, 2));
            ushort type = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(off + 6, 2));
            ushort size = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(off + 8, 2));

            if (magic != Magic || version != Version || size < 16)
            {
                off += 1; // 失步，逐字节找回
                continue;
            }
            if (off + size > acc.Count) break; // 半包，等下次

            var payload = span.Slice(off + 16, size - 16);
            Dispatch(type, payload);
            off += size;
        }
        if (off > 0) acc.RemoveRange(0, off);
    }

    private void Dispatch(ushort type, ReadOnlySpan<byte> p)
    {
        if (type == MsgState)
        {
            if (p.Length >= 24) // v2: tick, demoTime(double), tickrate, status, curtime
            {
                int tick = BinaryPrimitives.ReadInt32LittleEndian(p);
                double demoTime = BinaryPrimitives.ReadDoubleLittleEndian(p.Slice(4));
                float tickRate = BinaryPrimitives.ReadSingleLittleEndian(p.Slice(12));
                uint status = BinaryPrimitives.ReadUInt32LittleEndian(p.Slice(16));
                float curTime = BinaryPrimitives.ReadSingleLittleEndian(p.Slice(20));
                if (tickRate <= 0) tickRate = 64f;
                StateReceived?.Invoke(new HlveState(tick, demoTime, tickRate, status, curTime));
            }
            else if (p.Length >= 12) // v1: tick, curtime, status
            {
                int tick = BinaryPrimitives.ReadInt32LittleEndian(p);
                float curTime = BinaryPrimitives.ReadSingleLittleEndian(p.Slice(4));
                uint status = BinaryPrimitives.ReadUInt32LittleEndian(p.Slice(8));
                StateReceived?.Invoke(new HlveState(tick, tick / 64.0, 64, status, curTime));
            }
        }
        else if (type == MsgLog && p.Length >= 4)
        {
            ushort len = BinaryPrimitives.ReadUInt16LittleEndian(p);
            ushort kind = BinaryPrimitives.ReadUInt16LittleEndian(p.Slice(2));
            int take = Math.Min(len, p.Length - 4);
            string text = Encoding.UTF8.GetString(p.Slice(4, take)).TrimEnd('\0', '\r', '\n');
            LogReceived?.Invoke((kind != 0 ? "[warn] " : "") + text);
        }
    }

    public async Task SendExecAsync(string command, CancellationToken ct = default)
    {
        if (_pipe is null || !Connected) return;
        var bytes = new byte[272];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, Magic);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), Version);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(6), MsgExec);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(8), 272);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), ++_seq);

        var text = Encoding.UTF8.GetBytes(command);
        Array.Copy(text, 0, bytes, 16, Math.Min(text.Length, 255));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(2000);
        await _writeLock.WaitAsync(timeout.Token).ConfigureAwait(false);
        try
        {
            await _pipe.WriteAsync(bytes, timeout.Token).ConfigureAwait(false);
            await _pipe.FlushAsync(timeout.Token).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public ValueTask DisposeAsync()
    {
        _cts?.Cancel();
        _pipe?.Dispose();
        _cts?.Dispose();
        _writeLock.Dispose();
        return ValueTask.CompletedTask;
    }
}


