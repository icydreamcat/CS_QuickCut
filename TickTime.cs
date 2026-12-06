namespace CS_QuickCut;

/// <summary>
/// tick 与 demo 时间的换算。tick 是源数据，时间只做显示/输入。
/// time = tick / rate + offset；offset 由 STATE 的 demoTime 采样校准。
/// </summary>
public sealed class TickTime
{
    private bool _initialized;
    private double _offset;

    public double Rate { get; private set; } = 64;
    public double Offset => _offset;

    /// <summary>campath 的 t 是游戏时间（curtime），不是 demo 时间。</summary>
    public double GameOffset { get; private set; }
    public double Spread { get; private set; }
    public bool Calibrated => _initialized;

    public void Update(HlveState state)
    {
        double rate = state.TickRate > 1 ? state.TickRate : Rate;
        if (rate > 1) Rate = rate;

        if (state.CurTime > 0)
            GameOffset = state.CurTime - state.Tick / Rate;

        if (state.DemoTime <= 0) return;

        double offset = state.DemoTime - state.Tick / Rate;
        if (!_initialized)
        {
            _offset = offset;
            _initialized = true;
            return;
        }

        double delta = Math.Abs(offset - _offset);
        Spread = Math.Max(delta, Spread * 0.98);

        // 慢速跟踪，避免单帧抖动把时间基准带偏
        _offset = _offset * 0.95 + offset * 0.05;
    }

    public double ToTime(int tick) => tick / Rate + _offset;

    public double ToGameTime(int tick) => tick / Rate + GameOffset;

    public int GameTimeToTick(double time) => (int)Math.Round((time - GameOffset) * Rate);

    public int ToTick(double time) => (int)Math.Round((time - _offset) * Rate);

    public static string Format(double seconds)
    {
        if (seconds < 0) seconds = 0;
        var ts = TimeSpan.FromSeconds(seconds);
        return ts.TotalHours >= 1 ? ts.ToString(@"h\:mm\:ss\.fff") : ts.ToString(@"mm\:ss\.fff");
    }
}
