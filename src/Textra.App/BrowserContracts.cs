using System.Text.Json.Serialization;

namespace Textra.App;

internal sealed record HelpPage(string B, string? Nav, string Main, string Title, string? Root, bool Top, bool Dark);


[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(PreviewFocus), "previewFocus")]
[JsonDerivedType(typeof(PdfState), "pdfState")]
[JsonDerivedType(typeof(HelpReady), "ready")]
[JsonDerivedType(typeof(HelpLink), "open")]
[JsonDerivedType(typeof(HelpLine), "line")]
[JsonDerivedType(typeof(HelpScroll), "scroll")]
internal abstract record PreviewMessage;
internal sealed record PreviewFocus(bool Escape) : PreviewMessage;
internal sealed record PdfState(int Page, int Total, int Percent) : PreviewMessage;
internal sealed record HelpReady : PreviewMessage;
internal sealed record HelpLink(string Target) : PreviewMessage;
internal sealed record HelpLine(int Line) : PreviewMessage;
internal sealed record HelpScroll(double Line, bool Top, bool Bottom) : PreviewMessage;
