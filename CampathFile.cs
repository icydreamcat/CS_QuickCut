using System.Globalization;
using System.IO;
using System.Xml.Linq;

namespace CS_QuickCut;

/// <summary>
/// mirv_campath 的 XML：读写、补帧。
/// 关键帧的源数据是 tick；XML 里的 t 是 demo 时间，由 TickTime 换算。
/// </summary>
public static class CampathFile
{
    public static XDocument? TryLoad(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            return XDocument.Load(path);
        }
        catch
        {
            return null;
        }
    }

    public static List<XElement> Points(XDocument? doc)
    {
        return doc?.Root?.Element("points")?.Elements("p").ToList() ?? new List<XElement>();
    }

    public static double GetDouble(XElement element, string name, double fallback = 0)
    {
        string? raw = element.Attribute(name)?.Value;
        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            ? value
            : fallback;
    }

    public static void SetDouble(XElement element, string name, double value)
    {
        element.SetAttributeValue(name, value.ToString("0.######", CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// mirv_campath 至少要 4 个关键帧才会求值。
    /// 不足时在首尾复制补到 4 个，间隔 1 tick。
    /// </summary>
    public static bool PadToFour(XDocument doc, double rate)
    {
        var root = doc.Root;
        if (root == null) return false;

        var points = root.Element("points");
        if (points == null)
        {
            points = new XElement("points");
            root.Add(points);
        }

        var list = points.Elements("p").ToList();
        if (list.Count == 0) return false;

        double step = 1.0 / Math.Max(1, rate);
        int guard = 0;
        while (list.Count < 4 && guard++ < 8)
        {
            if (list.Count % 2 == 1)
            {
                var clone = new XElement(list[0]);
                SetDouble(clone, "t", Math.Max(0, GetDouble(clone, "t") - step));
                points.AddFirst(clone);
                list.Insert(0, clone);
            }
            else
            {
                var clone = new XElement(list[^1]);
                SetDouble(clone, "t", GetDouble(clone, "t") + step);
                points.Add(clone);
                list.Add(clone);
            }
        }

        return list.Count >= 4;
    }

    public static void Remove(XElement point)
    {
        point.Remove();
    }

    public static void Save(XDocument doc, string path)
    {
        doc.Save(path);
    }
}

