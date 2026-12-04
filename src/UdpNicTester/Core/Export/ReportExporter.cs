using System.Globalization;
using System.Text;
using System.Text.Json;

namespace UdpNicTester.Core.Export;

/// <summary>沿用既有“复制报告”文本格式，并新增 CSV / JSON 导出（不改动原格式）。</summary>
public sealed record ReportData(
    string MachineName,
    DateTimeOffset Time,
    string? Send,
    string? Receive);

public static class ReportExporter
{
    public static string ToText(ReportData data)
    {
        var sb = new StringBuilder();
        sb.Append("电脑: ").Append(data.MachineName).AppendLine();
        sb.Append("时间: ").Append(data.Time.ToString("yyyy-MM-dd HH:mm:ss")).AppendLine();
        sb.AppendLine("--- 发送 ---");
        sb.AppendLine(data.Send ?? "还没有开始过发送或接收。");
        sb.AppendLine("--- 接收 ---");
        sb.AppendLine(data.Receive ?? "还没有开始过发送或接收。");
        return sb.ToString();
    }

    public static string ToJson(ReportData data) => JsonSerializer.Serialize(data, new JsonSerializerOptions
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    });

    public static string ToCsv(ReportData data)
    {
        var sb = new StringBuilder();
        sb.AppendLine("section,key,value");
        AppendRow(sb, "meta", "machine", data.MachineName);
        AppendRow(sb, "meta", "time", data.Time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
        foreach (var (section, text) in new[] { ("send", data.Send), ("receive", data.Receive) })
        {
            if (string.IsNullOrEmpty(text)) continue;
            foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.Trim().Split(':', 2);
                AppendRow(sb, section, parts.Length == 2 ? parts[0].Trim() : "info",
                    parts.Length == 2 ? parts[1].Trim() : line.Trim());
            }
        }
        return sb.ToString();
    }

    private static void AppendRow(StringBuilder sb, string section, string key, string value)
    {
        static string Escape(string s) => s.Contains(',') || s.Contains('"') || s.Contains('\n')
            ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        sb.Append(Escape(section)).Append(',').Append(Escape(key)).Append(',').Append(Escape(value)).AppendLine();
    }
}
