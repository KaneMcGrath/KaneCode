using System.IO;
using System.Text;
using System.Text.Json;

namespace KaneCode.Services.Ai;

/// <summary>
/// Parses tool argument payloads and normalizes known malformed formats.
/// </summary>
internal static class AgentToolArgumentsParser
{
    private const string ReadFileToolName = "read";

    // llama-server parses historical arguments again before generating the next turn.
    // Keep the call ID and its result paired without replaying invalid JSON.
    public static string GetHistoryArguments(AiToolCallRequest call)
    {
        if (string.IsNullOrWhiteSpace(call.ArgumentsJson))
        {
            return "{}";
        }

        try
        {
            using JsonDocument arguments = Parse(call.FunctionName, call.ArgumentsJson);
            return arguments.RootElement.GetRawText();
        }
        catch (JsonException)
        {
            return "{}";
        }
    }

    public static JsonDocument Parse(string toolName, string argumentsJson)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toolName);
        ArgumentException.ThrowIfNullOrWhiteSpace(argumentsJson);

        string trimmedArguments = argumentsJson.Trim();

        try
        {
            return JsonDocument.Parse(trimmedArguments);
        }
        catch (JsonException) when ((toolName == ReadFileToolName || toolName == "edit") &&
                                    TryNormalizeMemberArguments(trimmedArguments, out JsonDocument? memberDocument))
        {
            return memberDocument;
        }
        catch (JsonException) when (string.Equals(toolName, ReadFileToolName, StringComparison.Ordinal) &&
                                    TryNormalizeConsecutiveReadFileArguments(trimmedArguments, out JsonDocument? normalizedDocument))
        {
            return normalizedDocument;
        }
    }

    private static bool TryNormalizeMemberArguments(string argumentsJson, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out JsonDocument? document)
    {
        document = null;
        const string malformedSeparator = " string=\"false\">";
        StringBuilder normalized = new();
        bool changed = false;
        for (int index = 0; index < argumentsJson.Length; index++)
        {
            if (argumentsJson[index] != '"')
            {
                normalized.Append(argumentsJson[index]);
                continue;
            }

            // Consume entire JSON strings so text inside argument values is never repaired.
            int start = index++;
            while (index < argumentsJson.Length && argumentsJson[index] != '"')
            {
                if (argumentsJson[index] == '\\') index++;
                index++;
            }
            if (index >= argumentsJson.Length) return false;
            string token = argumentsJson.Substring(start, index - start + 1);
            normalized.Append(token);
            int previous = start - 1;
            while (previous >= 0 && char.IsWhiteSpace(argumentsJson[previous])) previous--;
            if ((token == "\"memberName\"" || token == "\"memberNames\"") &&
                previous >= 0 && (argumentsJson[previous] == '{' || argumentsJson[previous] == ',') &&
                argumentsJson.AsSpan(index + 1).StartsWith(malformedSeparator, StringComparison.Ordinal))
            {
                normalized.Append(':');
                index += malformedSeparator.Length;
                changed = true;
            }
        }

        if (!changed) return false;
        try
        {
            document = JsonDocument.Parse(normalized.ToString());
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static bool TryParse(string toolName, string? argumentsJson, out JsonDocument? document)
    {
        document = null;

        if (string.IsNullOrWhiteSpace(argumentsJson))
        {
            return false;
        }

        try
        {
            document = Parse(toolName, argumentsJson);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryNormalizeConsecutiveReadFileArguments(string argumentsJson, out JsonDocument? document)
    {
        document = null;

        if (!TryExtractReadFilePaths(argumentsJson, out List<string> filePaths) || filePaths.Count <= 1)
        {
            return false;
        }

        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            writer.WriteStartObject();
            writer.WriteStartArray("filePaths");

            foreach (string filePath in filePaths)
            {
                writer.WriteStringValue(filePath);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        document = JsonDocument.Parse(stream.ToArray());
        return true;
    }

    private static bool TryExtractReadFilePaths(string argumentsJson, out List<string> filePaths)
    {
        filePaths = [];

        try
        {
            byte[] jsonBytes = Encoding.UTF8.GetBytes(argumentsJson);
            Utf8JsonReader reader = new(jsonBytes, new JsonReaderOptions
            {
                AllowMultipleValues = true
            });

            while (reader.Read())
            {
                using JsonDocument valueDocument = JsonDocument.ParseValue(ref reader);
                JsonElement root = valueDocument.RootElement;

                if (root.ValueKind != JsonValueKind.Object ||
                    !root.TryGetProperty("filePath", out JsonElement filePathElement) ||
                    filePathElement.ValueKind != JsonValueKind.String)
                {
                    filePaths.Clear();
                    return false;
                }

                string? filePath = filePathElement.GetString();
                if (string.IsNullOrWhiteSpace(filePath))
                {
                    filePaths.Clear();
                    return false;
                }

                filePaths.Add(filePath.Trim());
            }

            return filePaths.Count > 0;
        }
        catch (JsonException)
        {
            filePaths.Clear();
            return false;
        }
    }
}
