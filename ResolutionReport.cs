using System.Drawing;
using System.Text.RegularExpressions;

internal sealed partial class Mapper
{
    // 安卓分辨率检测工具复制的是带有字段标签的多行报告。
    static bool TryReadResolutionReport(string text, out Size screen, out Size capture, out int externalCount)
    {
        screen = capture = Size.Empty;
        externalCount = 0;
        const string dimensions = @"(\d{1,5})[ \t]*×[ \t]*(\d{1,5})";
        screen = ParsePixelSize(Regex.Match(text, @"(?m)^设备分辨率（像素）[ \t]+" + dimensions + @"[ \t]*\r?$"), Size.Empty);
        if (screen.IsEmpty) return false;

        Match section = Regex.Match(text,
            @"(?ms)^采集卡分辨率（Android 外接显示模式）[ \t]+(.*?)\r?\n系统最大窗口（像素）");
        if (!section.Success) return true;
        foreach (Match row in Regex.Matches(section.Groups[1].Value,
            @"(?m)^[^\r\n]+?[ \t]+·[ \t]+" + dimensions + @"[ \t]+·[ \t]+[^\r\n]+\r?$"))
        {
            capture = ParsePixelSize(row, Size.Empty);
            externalCount++;
        }
        if (externalCount != 1) capture = Size.Empty;
        return true;
    }
}
