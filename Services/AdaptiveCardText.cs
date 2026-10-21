using System.Text;
using System.Text.Json;
using A2A;

namespace CopilotStudioA2A.Services;

internal static class AdaptiveCardText
{
    public const string ContentType = "application/vnd.microsoft.card.adaptive";

    public static string Render(object? content, int maximumCharacters)
    {
        var card = JsonSerializer.SerializeToElement(content);
        EnsurePresentationOnly(card);
        if (card.ValueKind != JsonValueKind.Object || !card.TryGetProperty("type", out var type) ||
            type.ValueKind != JsonValueKind.String || type.GetString() != "AdaptiveCard" || !card.TryGetProperty("version", out var version) ||
            version.ValueKind != JsonValueKind.String || !Version.TryParse(version.GetString(), out var parsed) || parsed.Major != 1)
            throw Unsupported();
        var text = new StringBuilder();
        ReadChildren(card, "body", text, maximumCharacters);
        if (text.Length == 0) throw Unsupported();
        return text.ToString();
    }

    private static void EnsurePresentationOnly(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray()) EnsurePresentationOnly(item);
        }
        else if (value.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw Unsupported();
                if (property.Name is "fallback" or "requires") throw Unsupported();
                if (property.Name is "selectAction" or "inlineAction" or "refresh" or "authentication" &&
                    property.Value.ValueKind != JsonValueKind.Null)
                    throw Interactive();
                if (property.Name == "actions" && property.Value.ValueKind != JsonValueKind.Null &&
                    !(property.Value.ValueKind == JsonValueKind.Array && property.Value.GetArrayLength() == 0))
                    throw Interactive();
                if (property.Name == "type" && property.Value.ValueKind == JsonValueKind.String &&
                    property.Value.GetString() is { } type &&
                    (type.StartsWith("Action", StringComparison.Ordinal) || type.StartsWith("Input.", StringComparison.Ordinal)))
                    throw Interactive();
                EnsurePresentationOnly(property.Value);
            }
        }
    }

    private static void ReadChildren(JsonElement parent, string property, StringBuilder text, int maximum)
    {
        if (!parent.TryGetProperty(property, out var children) || children.ValueKind != JsonValueKind.Array)
            throw Unsupported();
        foreach (var child in children.EnumerateArray())
        {
            if (child.ValueKind != JsonValueKind.Object || !child.TryGetProperty("type", out var type) ||
                type.ValueKind != JsonValueKind.String)
                throw Unsupported();
            if (child.TryGetProperty("isVisible", out var visible))
            {
                if (visible.ValueKind == JsonValueKind.False) continue;
                if (visible.ValueKind != JsonValueKind.True) throw Unsupported();
            }
            switch (type.GetString())
            {
                case "TextBlock":
                    if (!child.TryGetProperty("text", out var value) || value.ValueKind != JsonValueKind.String)
                        throw Unsupported();
                    var block = value.GetString()!;
                    if (string.IsNullOrWhiteSpace(block)) break;
                    if ((long)text.Length + block.Length + (text.Length > 0 ? 1 : 0) > maximum)
                        throw new A2AException("Copilot Studio response exceeds the output limit.", A2AErrorCode.InvalidAgentResponse);
                    if (text.Length > 0) text.Append('\n');
                    text.Append(block);
                    break;
                case "Container":
                case "Column":
                    ReadChildren(child, "items", text, maximum);
                    break;
                case "ColumnSet":
                    ReadChildren(child, "columns", text, maximum);
                    break;
                default:
                    throw Unsupported();
            }
        }
    }

    private static A2AException Interactive() => new(
        "The agent requires an interactive card response, such as connection consent, sign-in or form input. " +
        "Complete the required action in a supported interactive client as the same user before starting a new A2A request. " +
        "No card action was submitted automatically.", A2AErrorCode.InvalidAgentResponse);

    private static A2AException Unsupported() => new(
        "The agent returned an unsupported or empty Adaptive Card. Only visible TextBlock content in presentation-only " +
        "Container, ColumnSet and Column elements can be rendered as text.", A2AErrorCode.InvalidAgentResponse);
}
