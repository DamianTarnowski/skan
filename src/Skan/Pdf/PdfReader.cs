using System.Text;
using Skan.Pdf.Layout;
using Skan.Reading;

namespace Skan.Pdf;

/// <summary>Reads PDF (ISO 32000).</summary>
internal static class PdfReader
{
    public static Document Read(ReadOnlyMemory<byte> data, ReadContext context)
    {
        var file = new PdfFile(data, context);
        var pages = file.Pages();
        context.Pages(pages.Count);
        if (pages.Count == 0) throw ReadStopped.Damaged("The PDF has no pages that can be read.");
        if (file.IsRepaired) context.Warn(WarningKind.Damaged, "The PDF is damaged. What could be found was read.");
        var reader = new PageReader(file, context);
        var layout = new PageLayout(context);
        var pictures = new PictureMaker(file, context);
        var catalogue = new PdfCatalogue(file, context);
        var tags = new PdfTags(file, context);
        var labels = catalogue.Labels(pages.Count);
        var parts = new List<PageParts>();
        var output = new List<DocumentPage>();
        for (var number = 1; number <= pages.Count; number++)
        {
            if (!context.Options.Wants(number)) continue;
            var drawing = reader.Read(pages[number - 1], number);
            var isRecognised = HiddenGlyphs.Mark(drawing, context);
            HiddenGlyphs.MarkCopies(drawing, context);
            var signs = DrawnSigns.Place(drawing, context);
            var frame = Frame.Of(drawing);
            var words = WordBuilder.Words(drawing, frame.Turn, (in g) => !g.IsCopy && (context.KeepHidden || g.Hidden is null));
            context.Work(words.Count);
            foreach (var word in words) Link(word, frame, drawing, context);
            Hide(drawing, number, context);
            var content = ContentOf(drawing, words, isRecognised);
            var scans = content == PageContent.Text ? ScannedParts.Find(drawing, frame, words, file, context) : [];
            output.Add(new(number)
            {
                Name = labels[number - 1], Width = drawing.Width, Height = drawing.Height, Content = content, ScannedParts = scans,
                Words = context.Options.Words ? words.ConvertAll(w => new Word(w.Text, frame.Out(w.Bounds))) : [],
            });
            if (content == PageContent.Scan) context.Warn(WarningKind.NeedsOcr, "The page is a picture without text. It has to be recognised first.", number);
            else if (content == PageContent.Drawing) context.Warn(WarningKind.NeedsOcr, "The page is drawn from shapes and has hardly a letter in it. What they say can only be seen.", number);
            else if (scans.Count > 0) context.Warn(WarningKind.NeedsOcr, "A part of the page is a picture that looks like scanned writing. What it says is missing from the text until it is recognised.", number);
            if (content == PageContent.Unreadable) context.Warn(WarningKind.UnreadableText, "The page has text, but its fonts do not say which letters they draw.", number);
            else if (drawing.Unreadable > 0) context.Warn(WarningKind.UnreadableText, "Some letters of the page could not be read, because their fonts do not say what they draw.", number);
            if (signs > 0) context.Warn(WarningKind.UnreadableText, "Some signs between the letters of the page are drawn and not written, so nobody can tell what they are without looking; U+FFFD stands in their place.", number);
            var tagged = drawing.Marks.ConvertAll(m => m.Number >= 0 ? tags.Find(pages[number - 1].Object, m.Number) : null);
            parts.Add(new(number, drawing.Width, drawing.Height, frame, layout.Read(drawing, frame, words, tags.HasTables ? tagged : null), pictures.Pictures(drawing, number, m => tagged[m]?.Alternative)) { Marks = drawing.Marks, Tags = tagged, Lines = NoteLines(drawing, frame, context) });
        }
        return new()
        {
            Format = DocumentFormat.Pdf, IsEncrypted = file.IsEncrypted, Info = catalogue.Info(), PageCount = pages.Count, Pages = output, Blocks = XfaForm.Blocks(file, context) ?? new Structure(context, catalogue.Titles(), tags.HasHeadings).Blocks(parts), Attachments = catalogue.Attachments(pages), Signatures = PdfSignatures.Read(file, pages, context), Hidden = context.Hidden, Warnings = context.Warnings,
        };
    }

    /// <summary>The level lines in the lower part of an upright page, one of which may stand over its notes.</summary>
    internal static List<Rule> NoteLines(PageDrawing page, Frame frame, ReadContext context)
    {
        context.Work(page.Rules.Count / 8);
        return frame.Turn != 0 ? [] : [.. page.Rules.Where(r => r.Y1 - r.Y0 < 1 && r.X1 - r.X0 > 30 && r.Y0 > page.Height * 0.2).OrderByDescending(r => r.Y0).Take(40)];
    }

    internal static void Link(LayoutWord word, Frame frame, PageDrawing page, ReadContext context)
    {
        if (page.Links.Count == 0) return;
        context.Work(page.Links.Count / 8);
        var place = frame.Out(word.Bounds);
        double x = (place.Left + place.Right) / 2, y = (place.Top + place.Bottom) / 2;
        foreach (var link in page.Links) if (x >= link.Bounds.Left && x <= link.Bounds.Right && y >= link.Bounds.Top && y <= link.Bounds.Bottom) word.Link = link.Address;
    }

    /// <summary>From how many shapes on a page without letters says something: a line or a frame around nothing does not, and neither does the empty grid of a form.</summary>
    private const int FewCurves = 5, FewShapes = 100;

    /// <summary>From how many a page is drawn though it has a few letters: a poster whose text was turned into outlines all but the name of its maker, and not a chart with a title.</summary>
    private const int ManyCurves = 500;

    private static PageContent ContentOf(PageDrawing page, List<LayoutWord> words, bool isRecognised)
    {
        var letters = words.Sum(w => w.Text.Length);
        var covered = page.PictureShare();
        if (page.Unreadable > 20 && page.Unreadable > letters) return PageContent.Unreadable;
        if (isRecognised && covered > 0.5) return PageContent.ScanWithText;
        if (covered > 0.6 && letters < 60) return PageContent.Scan;
        if (page.Curves >= ManyCurves && letters < 60) return PageContent.Drawing;
        if (letters > 0) return PageContent.Text;
        // A plan with a small emblem in its corner is still a plan.
        return (covered < 0.3 || page.Pictures.Count == 0) && (page.Curves >= FewCurves || page.Shapes >= FewShapes) ? PageContent.Drawing : page.Pictures.Count > 0 ? PageContent.Scan : PageContent.Empty;
    }

    private static void Hide(PageDrawing page, int number, ReadContext context)
    {
        foreach (var (reason, text) in page.Unseen) context.Hide(text.ToString(), reason, number);
        foreach (var reason in page.Glyphs.Where(g => g.Hidden is not null).Select(g => g.Hidden!.Value).Distinct().Order().ToList())
        {
            var words = WordBuilder.Words(page, 0, (in g) => g.Hidden == reason);
            foreach (var line in LineBuilder.Lines(words, context)) context.Hide(line.Text, reason, number, line.Bounds);
        }
    }
}
