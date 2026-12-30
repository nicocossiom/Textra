using System.Globalization;

namespace Textra.Engine;

/// <summary>
/// The words the outputs of a manual (HTML help, PDF) and the editor add to its text: figure labels, the contents, search, callout
/// titles, the PDF's cover and status sheet. They follow the manual's language (manual.yml <c>language</c>), not the
/// app's: a Spanish manual is Spanish whatever the language of the person who builds it. Spanish and English; any
/// other language gets English.
/// </summary>
public sealed record ManualWords
{
    /// <summary>"es" or "en", for <c>lang</c> in HTML and Typst.</summary>
    public required string Language { get; init; }
    public required string Figure { get; init; }
    public required string Table { get; init; }
    public required string Contents { get; init; }
    public required string Search { get; init; }
    public required string NoResults { get; init; }
    public required string Previous { get; init; }
    public required string Next { get; init; }
    public required string Note { get; init; }
    public required string Tip { get; init; }
    public required string Important { get; init; }
    public required string Warning { get; init; }
    public required string Caution { get; init; }
    public required string DiagramWithErrors { get; init; }
    /// <summary>"Line {0}: ", before an error message.</summary>
    public required string LineOf { get; init; }
    public required string ImageNotAvailable { get; init; }
    public required string Page { get; init; }
    /// <summary>"of" in "Page 3 of 10".</summary>
    public required string Of { get; init; }
    public required string Code { get; init; }
    public required string Version { get; init; }
    public required string AppVersion { get; init; }
    public required string Date { get; init; }
    public required string PreparedBy { get; init; }
    public required string ApprovedBy { get; init; }
    public required string AuthorizedBy { get; init; }
    public required string StatusSheet { get; init; }
    public required string Changes { get; init; }
    /// <summary>Format of the dates the app writes into a manual (cover, history).</summary>
    public required string DateFormat { get; init; }
    /// <summary>Placeholder text of a callout the editor inserts.</summary>
    public required string CalloutText { get; init; }
    /// <summary>Placeholder text of a conditional block the editor inserts.</summary>
    public required string ConditionalText { get; init; }

    /// <summary>Title of the alphabetical index of keywords at the end of the PDF.</summary>
    public required string KeywordIndex { get; init; }

    /// <summary>Title of a folding section written without one.</summary>
    public required string Details { get; init; }

    /// <summary>Tip of the help's button that switches between light and dark.</summary>
    public required string Theme { get; init; }

    public static readonly ManualWords Spanish = new()
    {
        Language = "es", Figure = "Figura", Table = "Tabla", Contents = "Índice", Search = "Buscar", NoResults = "Sin resultados",
        Previous = "Anterior", Next = "Siguiente",
        Note = "Nota", Tip = "Consejo", Important = "Importante", Warning = "Atención", Caution = "Precaución",
        DiagramWithErrors = "Diagrama con errores", LineOf = "Línea {0}: ", ImageNotAvailable = "Imagen no disponible",
        Page = "Página", Of = "de", Code = "Código", Version = "Versión", AppVersion = "Versión de la aplicación", Date = "Fecha",
        PreparedBy = "Preparado por", ApprovedBy = "Aprobado por", AuthorizedBy = "Autorizado por",
        StatusSheet = "Hoja de estado del documento", Changes = "Cambios", DateFormat = "dd/MM/yyyy",
        CalloutText = "Texto del aviso.", ConditionalText = "Texto condicional.",
        KeywordIndex = "Índice alfabético", Details = "Más información", Theme = "Modo claro u oscuro",
    };

    public static readonly ManualWords English = new()
    {
        Language = "en", Figure = "Figure", Table = "Table", Contents = "Contents", Search = "Search", NoResults = "No results",
        Previous = "Previous", Next = "Next",
        Note = "Note", Tip = "Tip", Important = "Important", Warning = "Warning", Caution = "Caution",
        DiagramWithErrors = "Diagram with errors", LineOf = "Line {0}: ", ImageNotAvailable = "Image not available",
        Page = "Page", Of = "of", Code = "Code", Version = "Version", AppVersion = "Application version", Date = "Date",
        PreparedBy = "Prepared by", ApprovedBy = "Approved by", AuthorizedBy = "Authorized by",
        StatusSheet = "Document status sheet", Changes = "Changes", DateFormat = "yyyy-MM-dd",
        CalloutText = "Callout text.", ConditionalText = "Conditional text.",
        KeywordIndex = "Index", Details = "More information", Theme = "Light or dark mode",
    };

    /// <summary>The words for a manual language ("es", "es-ES", "en"…).</summary>
    public static ManualWords For(string? language) =>
        (language ?? "").Trim().StartsWith("es", StringComparison.OrdinalIgnoreCase) ? Spanish : English;

    /// <summary>The words in the UI language, for Markdown shown outside any manual.</summary>
    public static ManualWords Ui => For(L.Language);

    /// <summary>Title of a callout (NOTE, TIP, IMPORTANT, WARNING, CAUTION, DETAILS).</summary>
    public string Callout(string kind) => kind.ToUpperInvariant() switch
    {
        "TIP" => Tip, "IMPORTANT" => Important, "WARNING" => Warning, "CAUTION" => Caution, Engine.Callout.Details => Details, _ => Note,
    };

    /// <summary>A date written the way this language writes it in a document.</summary>
    public string FormatDate(DateTime date) => date.ToString(DateFormat, CultureInfo.InvariantCulture);
}
