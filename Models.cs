using System.Xml.Linq;

namespace CS_QuickCut;

public sealed class AppSettings
{
    public string PipeName { get; set; } = "hlve";
    public string OutputDir { get; set; } = "";
    public string HlaeDir { get; set; } = "";
    public string StreamPreset { get; set; } = "afxDefault";
    public double Fps { get; set; } = 60;
    public double Focus { get; set; } = 8.4;
    public double FStop { get; set; } = 2.0;
    public double Focal { get; set; } = 35;
    public double CocGain { get; set; } = 1.4;
    public double Left { get; set; } = double.NaN;
    public double Top { get; set; } = double.NaN;
    public bool Topmost { get; set; } = true;
}

public sealed class CameraKeyView
{
    public int Index { get; init; }
    public int Tick { get; init; }
    public string Time { get; init; } = "";
    public string Fov { get; init; } = "";
    public double X { get; init; }
    public double Y { get; init; }
    public double Z { get; init; }
    public double Pitch { get; init; }
    public double Yaw { get; init; }
    public double Roll { get; init; }
    public XElement? Element { get; init; }
}

public sealed class SegmentView
{
    public string Name { get; init; } = "";
    public int Start { get; init; }
    public int End { get; init; }
    public double Fps { get; set; } = 60;
    public double Rate { get; init; } = 64;

    public string StartText => Start.ToString();
    public string EndText => End.ToString();
    public string DurationText => TickTime.Format((End - Start) / Math.Max(1, Rate));
    public string FramesText => Math.Round((End - Start) / Math.Max(1, Rate) * Fps).ToString();
}

public sealed class TimelineEvent
{
    public int Tick { get; init; }
    public string Kind { get; init; } = "";
}

public sealed class DofKeyView
{
    public int Index { get; init; }
    public int Tick { get; init; }
    public string Time { get; init; } = "";
    public double Focus { get; init; }
    public double FStop { get; init; }
    public double Focal { get; init; }
    public double CocGain { get; init; }
}

public sealed class ShotDof
{
    public double Fps { get; set; } = 60;
    public double UnitsPerMeter { get; set; } = 39.37;
    public List<DofKey> Keys { get; set; } = new();
}

public sealed class DofKey
{
    public int Tick { get; set; }
    public double T { get; set; }
    public double Focus { get; set; }
    public double FStop { get; set; }
    public double Focal { get; set; }
    public double CocGain { get; set; }
}
