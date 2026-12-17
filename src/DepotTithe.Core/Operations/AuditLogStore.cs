using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DepotTithe.Core.Operations;

public sealed class AuditLogStore
{
    private static readonly JsonSerializerOptions JsonLineOptions = new()
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
    };

    public AuditLogStore(string? logFilePath = null)
    {
        LogFilePath = string.IsNullOrWhiteSpace(logFilePath)
            ? GetDefaultAuditLogPath()
            : Path.GetFullPath(logFilePath);
    }

    public string LogFilePath { get; }

    public static string GetDefaultAuditLogPath()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "DepotTithe", "audit.jsonl");
    }

    public async Task AppendAsync(AuditLogRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);

        string? directory = Path.GetDirectoryName(LogFilePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string line = JsonSerializer.Serialize(record, JsonLineOptions) + Environment.NewLine;
        byte[] bytes = Encoding.UTF8.GetBytes(line);

        await using FileStream stream = new(
            LogFilePath,
            FileMode.Append,
            FileAccess.Write,
            FileShare.Read,
            bufferSize: 4096,
            FileOptions.Asynchronous);

        await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AuditLogRecord>> ReadRecentAsync(
        int maxCount = 50,
        uint? filterAppId = null,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(LogFilePath))
        {
            return [];
        }

        List<AuditLogRecord> records = [];
        using StreamReader reader = new(
            new FileStream(LogFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete),
            Encoding.UTF8);

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                break;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                AuditLogRecord? parsed = JsonSerializer.Deserialize<AuditLogRecord>(line, JsonLineOptions);
                if (parsed is not null && (!filterAppId.HasValue || parsed.AppId == filterAppId.Value))
                {
                    records.Add(parsed);
                }
            }
            catch (JsonException)
            {
                // Ignore corrupted/partial lines rather than failing history display.
            }
        }

        records.Reverse();
        return maxCount > 0 && records.Count > maxCount
            ? records.Take(maxCount).ToList()
            : records;
    }
}
