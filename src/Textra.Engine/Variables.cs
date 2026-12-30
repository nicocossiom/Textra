using System.Globalization;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.Serialization;

namespace Textra.Engine;

/// <summary>What a variable holds, so each manual gets the right control and its value is checked.</summary>
public enum VariableType
{
    Text,
    Choice,
    Number,
    Version,
    Date,
}

/// <summary>
/// A variable the project declares in project.yml: its type, the values it may take (a choice) and the value the
/// manuals have unless they set their own. Written either as a plain value (<c>version: "2.1"</c>, a text) or as a map:
/// <code>
/// platform:
///   type: choice
///   options: [pda, web]
///   default: web
///   description: Where the application runs
/// </code>
/// </summary>
public sealed class VariableDefinition : IYamlConvertible
{
    public VariableType Type { get; set; } = VariableType.Text;
    public List<string> Options { get; set; } = [];
    public string Default { get; set; } = "";
    public string Description { get; set; } = "";

    public static string TypeName(VariableType t) => t.ToString().ToLowerInvariant();

    public static VariableType ParseType(string s) =>
        Enum.TryParse<VariableType>(s, ignoreCase: true, out var t) ? t : VariableType.Text;

    /// <summary>Whether it is written as a plain value.</summary>
    private bool Plain => Type == VariableType.Text && Options.Count == 0 && Description.Length == 0;

    void IYamlConvertible.Read(IParser parser, Type expectedType, ObjectDeserializer nested)
    {
        if (parser.TryConsume<Scalar>(out var scalar))
        {
            Default = scalar.Value;
            return;
        }
        var map = (Dictionary<string, object?>?)nested(typeof(Dictionary<string, object?>)) ?? [];
        string Get(string key) => map.TryGetValue(key, out var v) ? v?.ToString() ?? "" : "";
        Type = ParseType(Get("type"));
        Default = Get("default");
        Description = Get("description");
        if (map.TryGetValue("options", out var o) && o is IEnumerable<object?> list)
            Options = list.Select(x => x?.ToString() ?? "").Where(x => x.Length > 0).ToList();
    }

    void IYamlConvertible.Write(IEmitter emitter, ObjectSerializer nested)
    {
        if (Plain)
        {
            nested(Default);
            return;
        }
        var map = new Dictionary<string, object> { ["type"] = TypeName(Type) };
        if (Options.Count > 0)
            map["options"] = Options;
        if (Default.Length > 0)
            map["default"] = Default;
        if (Description.Length > 0)
            map["description"] = Description;
        nested(map);
    }

    private static readonly Regex VersionPattern = new(@"^\d+(\.\d+){0,3}$", RegexOptions.Compiled);

    /// <summary>The key of the message that says why a value does not suit the variable, or null if it does.</summary>
    public string? Check(string value)
    {
        if (value.Length == 0)
            return null;
        return Type switch
        {
            VariableType.Choice when Options.Count > 0
                && !Options.Contains(value, StringComparer.OrdinalIgnoreCase) => "Variable_NotAnOption",
            VariableType.Number when !double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _)
                && !double.TryParse(value, NumberStyles.Float, CultureInfo.GetCultureInfo("es"), out _) =>
                "Variable_NotANumber",
            VariableType.Version when !VersionPattern.IsMatch(value) => "Variable_NotAVersion",
            VariableType.Date when !DateTime.TryParse(value, CultureInfo.GetCultureInfo("es"), DateTimeStyles.None, out _)
                && !DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out _) =>
                "Variable_NotADate",
            _ => null,
        };
    }
}
