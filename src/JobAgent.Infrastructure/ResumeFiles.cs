using System.Net;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using JobAgent.Core;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace JobAgent.Infrastructure;

/// <summary>Reads text from the saved resume and writes the approved one as a simple one-column Word file.</summary>
public static class ResumeFiles
{
    public static string ReadText(string name, byte[] file)
    {
        string text;
        try
        {
            text = name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? ReadPdf(file) : ReadWord(file);
        }
        catch (Exception)
        {
            throw new UserInputException("The resume file could not be opened. It may be damaged or protected by a password.");
        }
        if (text.Count(char.IsLetter) < 100)
            throw new UserInputException("No text was found in the resume. If it is a scanned picture, save a Word version on the Profile page.");
        return text;
    }

    private static string ReadPdf(byte[] file)
    {
        using var pdf = PdfDocument.Open(file);
        return string.Join('\n', pdf.GetPages().Select(p => ContentOrderTextExtractor.GetText(p)));
    }

    private static string ReadWord(byte[] file)
    {
        using var doc = WordprocessingDocument.Open(new MemoryStream(file), false, new OpenSettings { MaxCharactersInPart = 20_000_000 });
        var body = doc.MainDocumentPart!.Document!.Body!;
        // Text boxes are paragraphs inside paragraphs, and Word may keep a second copy of them for old versions.
        return string.Join('\n', body.Descendants<Paragraph>()
            .Where(p => !p.Ancestors<AlternateContentFallback>().Any())
            .Select(p => string.Concat(p.Descendants().Where(e => e.Ancestors<Paragraph>().First() == p).Select(e => e switch
            {
                Text t => t.Text,
                TabChar => " ",
                Break or CarriageReturn => "\n",
                _ => "",
            }))));
    }

    public static byte[] Write(string name, string contact, ResumeDraft draft)
    {
        using var stream = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            main.AddNewPart<StyleDefinitionsPart>().Styles = new Styles(
                new DocDefaults(new RunPropertiesDefault(new RunPropertiesBaseStyle(
                    new RunFonts { Ascii = "Calibri", HighAnsi = "Calibri", ComplexScript = "Calibri" }, new FontSize { Val = "21" }))),
                Style("Title", "Title", 36, 0, 0),
                Style("Heading1", "heading 1", 25, 220, 0),
                Style("Heading2", "heading 2", 21, 120, 1));
            main.AddNewPart<NumberingDefinitionsPart>().Numbering = new Numbering(
                new AbstractNum(new Level(
                    new StartNumberingValue { Val = 1 }, new NumberingFormat { Val = NumberFormatValues.Bullet }, new LevelText { Val = "•" },
                    new PreviousParagraphProperties(new Indentation { Left = "360", Hanging = "260" })) { LevelIndex = 0 }) { AbstractNumberId = 1 },
                new NumberingInstance(new AbstractNumId { Val = 1 }) { NumberID = 1 });

            var body = new Body(Line(name, "Title"), Line(contact));
            if (draft.Summary is { Final.Length: > 0 } summary) body.Append(Line("Summary", "Heading1"), Line(summary.Final));
            if (draft.Skills.Count > 0) body.Append(Line("Skills", "Heading1"), Line(string.Join(", ", draft.Skills)));
            foreach (var section in draft.Sections)
            {
                body.Append(Line(section.Heading, "Heading1"));
                foreach (var entry in section.Entries)
                {
                    body.Append(Line(entry.Title, "Heading2"));
                    if (entry.Details.Length > 0) body.Append(Line(entry.Details));
                    foreach (var bullet in entry.Bullets.Where(b => b.Final.Length > 0)) body.Append(Line(bullet.Final, bullet: true));
                }
            }
            body.Append(new SectionProperties(
                new PageSize { Width = 11906, Height = 16838 }, // A4
                new PageMargin { Top = 1000, Bottom = 1000, Left = 1100, Right = 1100, Header = 500, Footer = 500, Gutter = 0 }));
            main.Document = new Document(body);
        }
        return stream.ToArray();
    }

    /// <summary>The same layout as the Word file, as a page that is printed to PDF.</summary>
    public static string WriteHtml(string name, string contact, ResumeDraft draft)
    {
        static string E(string text) => WebUtility.HtmlEncode(text);
        var html = new StringBuilder("<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>").Append(E(name)).Append("</title><style>")
            .Append("body{font:10.5pt/1.35 Calibri,'Segoe UI',sans-serif;margin:0;color:#000}h1{font-size:18pt;margin:0}h2{font-size:12.5pt;margin:11pt 0 2pt}h3{font-size:10.5pt;margin:6pt 0 2pt}")
            .Append("p{margin:0 0 2pt}ul{margin:0;padding-left:16pt}li{margin:0 0 2pt}h2,h3{break-after:avoid}li{break-inside:avoid}</style></head><body>")
            .Append($"<h1>{E(name)}</h1><p>{E(contact)}</p>");
        if (draft.Summary is { Final.Length: > 0 } summary) html.Append($"<h2>Summary</h2><p>{E(summary.Final)}</p>");
        if (draft.Skills.Count > 0) html.Append($"<h2>Skills</h2><p>{E(string.Join(", ", draft.Skills))}</p>");
        foreach (var section in draft.Sections)
        {
            html.Append($"<h2>{E(section.Heading)}</h2>");
            foreach (var entry in section.Entries)
            {
                html.Append($"<h3>{E(entry.Title)}</h3>");
                if (entry.Details.Length > 0) html.Append($"<p>{E(entry.Details)}</p>");
                var bullets = entry.Bullets.Where(b => b.Final.Length > 0).ToList();
                if (bullets.Count > 0) html.Append("<ul>").AppendJoin("", bullets.Select(b => $"<li>{E(b.Final)}</li>")).Append("</ul>");
            }
        }
        return html.Append("</body></html>").ToString();
    }

    private static Style Style(string id, string name, int size, int before, int outline) => new(
        new StyleName { Val = name },
        new StyleParagraphProperties(new KeepNext(), new SpacingBetweenLines { Before = before.ToString(), After = "40" }, new OutlineLevel { Val = outline }),
        new StyleRunProperties(new Bold(), new FontSize { Val = size.ToString() }))
    { Type = StyleValues.Paragraph, StyleId = id };

    private static Paragraph Line(string text, string? style = null, bool bullet = false)
    {
        var properties = new ParagraphProperties();
        if (style is not null) properties.Append(new ParagraphStyleId { Val = style });
        if (bullet) properties.Append(new NumberingProperties(new NumberingLevelReference { Val = 0 }, new NumberingId { Val = 1 }));
        if (style is null) properties.Append(new SpacingBetweenLines { After = "40" });
        // Characters that are not allowed in XML can come from a PDF.
        var clean = string.Concat(text.Where(c => !char.IsControl(c) && !char.IsSurrogate(c)));
        return new Paragraph(properties, new Run(new Text(clean) { Space = SpaceProcessingModeValues.Preserve }));
    }
}
