using System.IO;
using System.Text.Json;

namespace DevMemoir.App.Data;

internal static class ContentExporter
{
    public static string Export(IReadOnlyList<CaptureRow> selected, string parent,
        string? projectName = null, string? contentTitle = null, bool includeAppName = false)
    {
        if (selected.Count == 0) throw new InvalidOperationException("No captures selected.");
        Directory.CreateDirectory(parent);
        var target = Path.Combine(parent, "DevMemoir-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6]);
        var temporary = target + ".part";
        Directory.CreateDirectory(Path.Combine(temporary, "images"));
        try
        {
            var entries = new List<object>();
            foreach (var (row, index) in selected.Select((row, index) => (row, index)))
            {
                if (row.PayloadPath is null || !File.Exists(row.PayloadPath)) continue;
                var name = $"{index + 1:000}.png";
                File.Copy(row.PayloadPath, Path.Combine(temporary, "images", name));
                var entry = new Dictionary<string, object?>
                {
                    ["order"] = index + 1,
                    ["file"] = "images/" + name,
                    ["payloadKey"] = Path.GetFileNameWithoutExtension(row.PayloadPath),
                    ["id"] = row.Id,
                    ["capturedAt"] = row.CapturedAt,
                    ["trigger"] = row.Trigger,
                    ["caption"] = row.Caption,
                    ["sessionId"] = row.SessionId
                };
                if (includeAppName) entry["appName"] = row.AppName;
                entries.Add(entry);
            }
            if (entries.Count == 0) throw new InvalidOperationException("No original images are available.");
            var manifest = JsonSerializer.Serialize(new { format = "devmemoir-v2",
                exportedAt = DateTimeOffset.UtcNow, projectName, contentTitle, items = entries },
                new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
            using (var file = new FileStream(Path.Combine(temporary, "manifest.json"), FileMode.CreateNew))
            using (var writer = new StreamWriter(file))
            {
                writer.Write(manifest);
                writer.Flush();
                file.Flush(true);
            }
            Directory.Move(temporary, target);
            return target;
        }
        catch
        {
            if (Directory.Exists(temporary)) Directory.Delete(temporary, recursive: true);
            throw;
        }
    }
}
