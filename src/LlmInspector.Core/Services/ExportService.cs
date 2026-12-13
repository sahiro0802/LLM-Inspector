using System.Globalization;
using System.Text;
using System.Text.Json;
using LlmInspector.Core.Models;

namespace LlmInspector.Core.Services;

public static class ExportService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static string ExportHistoryToCsv(IEnumerable<InferenceHistoryEntry> entries, bool sanitize = true)
    {
        var sb = new StringBuilder();
        sb.AppendLine("RequestId,ModelName,EndpointPath,FinalState,StartedAtUtc,CompletedAtUtc,InputTokens,InputTokensReliability,OutputTokens,OutputTokensReliability,AverageTokPerSec,MaxTokPerSec,PromptEvalTokPerSec,TtftMs,TimeToFirstVisibleAnswerMs,ModelLoadDurationMs,TotalDurationMs,ErrorMessage");

        foreach (InferenceHistoryEntry entry in entries)
        {
            string err = sanitize ? PrivacySanitizer.Sanitize(entry.ErrorMessage) : (entry.ErrorMessage ?? string.Empty);
            sb.AppendLine(string.Join(",",
                CsvEscape(entry.RequestId),
                CsvEscape(entry.ModelName),
                CsvEscape(entry.EndpointPath),
                CsvEscape(entry.FinalState.ToString()),
                CsvEscape(entry.StartedAtUtc.ToString("O")),
                CsvEscape(entry.CompletedAtUtc.ToString("O")),
                entry.InputTokens.IsAvailable ? entry.InputTokens.Value.ToString(CultureInfo.InvariantCulture) : "",
                CsvEscape(entry.InputTokens.Reliability.ToString()),
                entry.OutputTokens.IsAvailable ? entry.OutputTokens.Value.ToString(CultureInfo.InvariantCulture) : "",
                CsvEscape(entry.OutputTokens.Reliability.ToString()),
                entry.AverageTokensPerSec.IsAvailable ? entry.AverageTokensPerSec.Value.ToString("F2", CultureInfo.InvariantCulture) : "",
                entry.MaxTokensPerSec.IsAvailable ? entry.MaxTokensPerSec.Value.ToString("F2", CultureInfo.InvariantCulture) : "",
                entry.PromptEvalTokensPerSec.IsAvailable ? entry.PromptEvalTokensPerSec.Value.ToString("F2", CultureInfo.InvariantCulture) : "",
                entry.TtftMs.IsAvailable ? entry.TtftMs.Value.ToString("F1", CultureInfo.InvariantCulture) : "",
                entry.TimeToFirstVisibleAnswerMs.IsAvailable ? entry.TimeToFirstVisibleAnswerMs.Value.ToString("F1", CultureInfo.InvariantCulture) : "",
                entry.ModelLoadDurationMs.IsAvailable ? entry.ModelLoadDurationMs.Value.ToString("F1", CultureInfo.InvariantCulture) : "",
                entry.TotalDurationMs.IsAvailable ? entry.TotalDurationMs.Value.ToString("F1", CultureInfo.InvariantCulture) : "",
                CsvEscape(err)));
        }

        return sb.ToString();
    }

    public static string ExportHistoryToJson(IEnumerable<InferenceHistoryEntry> entries, bool sanitize = true)
    {
        var list = entries.Select(e => sanitize
            ? e with { ErrorMessage = string.IsNullOrEmpty(e.ErrorMessage) ? null : PrivacySanitizer.Sanitize(e.ErrorMessage) }
            : e).ToList();

        return JsonSerializer.Serialize(list, JsonOptions);
    }

    public static string ExportDiagnosticsToJson(
        HardwareSnapshot? hardware,
        OllamaSnapshot? ollama,
        IEnumerable<InferenceHistoryEntry> history,
        bool sanitize = true)
    {
        var payload = new
        {
            exportedAtUtc = DateTimeOffset.UtcNow,
            hardware,
            ollama = ollama is null ? null : (sanitize
                ? ollama with
                {
                    EndpointUrl = ollama.EndpointUrl is null ? null : PrivacySanitizer.Sanitize(ollama.EndpointUrl),
                    LastError = ollama.LastError is null ? null : PrivacySanitizer.Sanitize(ollama.LastError)
                }
                : ollama),
            history = history.Select(e => sanitize
                ? e with { ErrorMessage = string.IsNullOrEmpty(e.ErrorMessage) ? null : PrivacySanitizer.Sanitize(e.ErrorMessage) }
                : e).ToList()
        };

        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    private static string CsvEscape(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "";
        }

        if (value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
        {
            return $"\"{value.Replace("\"", "\"\"")}\"";
        }

        return value;
    }
}
