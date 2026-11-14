using Serilog.Core;
using Serilog.Events;

namespace Planner.WebApi.Logging;

/// <summary>
/// Replaces the value of any log property whose name looks sensitive (password, token, secret, authorization,
/// refreshToken, apiToken, ...) with a mask - at the top level and inside destructured objects, dictionaries and sequences.
/// </summary>
public sealed class SensitiveDataMaskingEnricher : ILogEventEnricher
{
    public const string Mask = "***";

    private static readonly string[] SensitiveNameParts = ["password", "token", "secret", "authorization"];

    private static readonly ScalarValue MaskedValue = new(Mask);

    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        foreach (var property in logEvent.Properties.ToArray())
        {
            var masked = MaskProperty(property.Key, property.Value);
            if (!ReferenceEquals(masked, property.Value))
            {
                logEvent.AddOrUpdateProperty(new LogEventProperty(property.Key, masked));
            }
        }
    }

    public static bool IsSensitive(string name)
        => SensitiveNameParts.Any(part => name.Contains(part, StringComparison.OrdinalIgnoreCase));

    private static LogEventPropertyValue MaskProperty(string name, LogEventPropertyValue value)
        => IsSensitive(name) ? MaskedValue : MaskValue(value);

    // Returns the same instance when nothing inside had to be masked.
    private static LogEventPropertyValue MaskValue(LogEventPropertyValue value)
    {
        switch (value)
        {
            case StructureValue structure:
                {
                    var changed = false;
                    var properties = new List<LogEventProperty>(structure.Properties.Count);
                    foreach (var property in structure.Properties)
                    {
                        var masked = MaskProperty(property.Name, property.Value);
                        changed |= !ReferenceEquals(masked, property.Value);
                        properties.Add(ReferenceEquals(masked, property.Value) ? property : new LogEventProperty(property.Name, masked));
                    }

                    return changed ? new StructureValue(properties, structure.TypeTag) : structure;
                }

            case DictionaryValue dictionary:
                {
                    var changed = false;
                    var elements = new List<KeyValuePair<ScalarValue, LogEventPropertyValue>>(dictionary.Elements.Count);
                    foreach (var (key, element) in dictionary.Elements)
                    {
                        var masked = key.Value is string name && IsSensitive(name) ? MaskedValue : MaskValue(element);
                        changed |= !ReferenceEquals(masked, element);
                        elements.Add(new(key, masked));
                    }

                    return changed ? new DictionaryValue(elements) : dictionary;
                }

            case SequenceValue sequence:
                {
                    var changed = false;
                    var elements = new List<LogEventPropertyValue>(sequence.Elements.Count);
                    foreach (var element in sequence.Elements)
                    {
                        var masked = MaskValue(element);
                        changed |= !ReferenceEquals(masked, element);
                        elements.Add(masked);
                    }

                    return changed ? new SequenceValue(elements) : sequence;
                }

            default:
                return value;
        }
    }
}
