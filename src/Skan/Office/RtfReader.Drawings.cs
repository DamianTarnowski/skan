using System.Buffers.Binary;
using System.Text;
using Skan.Mail;
using Skan.Reading;

namespace Skan.Office;

/// <summary>Pictures, shapes, objects of other programs, and equations.</summary>
internal sealed partial class RtfReader
{
    /// <summary>Takes hexadecimal digits of a picture that was asked for, or of an object.</summary>
    private void Digits(ReadOnlySpan<byte> digits)
    {
        if (_group.Drawn is not { } drawn || !Wanted(drawn)) return;
        _context.Unpacked(digits.Length / 2 + 1);
        _context.Work(digits.Length / 16);
        drawn.Data ??= new();
        foreach (var b in digits)
        {
            var digit = RtfTokens.Digit(b);
            if (digit < 0) continue;
            if (drawn.Half < 0) { drawn.Half = digit; continue; }
            drawn.Data.WriteByte((byte)(drawn.Half << 4 | digit));
            drawn.Half = -1;
        }
    }

    /// <summary>Takes bytes that stand in the file as they are, after \bin.</summary>
    private void Raw(ReadOnlySpan<byte> bytes)
    {
        if (_group.Drawn is not { } drawn || !Wanted(drawn)) return;
        _context.Unpacked(bytes.Length);
        (drawn.Data ??= new()).Write(bytes);
    }

    private bool Wanted(Drawn drawn) => _group.Then != Then.Picture ? true : _context.Options.PictureData && drawn.Type is not null;

    private void Property(Drawn drawn, string value)
    {
        switch (drawn.Name)
        {
            case "wzDescription" when value.Length > 0: drawn.Description = value; break;
            case "fHidden": drawn.Hidden = value == "1"; break;
            case "gtextUNICODE" when value.Length > 0: drawn.Letters = value; break; // WordArt
        }
    }

    private void EndPicture(Drawn drawn)
    {
        if (_group.Deleted || drawn.Hidden) return;
        var picture = new Picture { Description = drawn.Description, Role = _group.Story.Role };
        if (drawn.Data is { Length: > 0 } data)
        {
            var bytes = data.ToArray();
            var (type, width, height) = Embedded.Kind(bytes);
            picture = picture with { Data = bytes, ContentType = type ?? drawn.Type, PixelWidth = width, PixelHeight = height };
        }
        if (_group.Kind == Kind.Text) { if (_group.Look.Hidden != true) _group.Story.After.Add(picture); }
        else if (_group is { Then: Then.Property, Drawn: { } shape }) shape.Pictures.Add(picture);
    }

    /// <summary>What a shape says about itself may stand after its picture, so the picture waits for the end of the shape.</summary>
    private void EndShape(Drawn shape, RtfStory story)
    {
        if (shape.Hidden || _group.Deleted) return;
        foreach (var picture in shape.Pictures) story.After.Add(picture with { Description = picture.Description ?? shape.Description });
        if (shape.Letters is { } letters) story.After.Add(new Paragraph(letters) { Role = story.Role });
        // A drawing that gave nothing else may still say what it shows.
        else if (shape is { Pictures.Count: 0, HasText: false, Description: { } description }) story.After.Add(new Picture { Description = description, Role = story.Role });
    }

    /// <summary>An object of another program ([MS-OLEDS] 2.2.4 and 2.2.5): a header, three names and the bytes. Files of Office and PDF become attachments; of the others only the picture stays.</summary>
    private void EndObject(Drawn drawn)
    {
        if (drawn.Data is not { Length: > 12 } data || _group.Deleted) return;
        var d = (ReadOnlySpan<byte>)data.GetBuffer().AsSpan(0, (int)data.Length);
        if (BinaryPrimitives.ReadUInt32LittleEndian(d[4..]) != 2) return; // a link to a file elsewhere
        var at = 8L;
        var name = "";
        for (var i = 0; i < 3 && at + 4 <= d.Length; i++)
        {
            var length = BinaryPrimitives.ReadUInt32LittleEndian(d[(int)at..]);
            if (i == 0 && length is > 1 and < 100 && at + 4 + length <= d.Length) name = Encoding.ASCII.GetString(d.Slice((int)at + 4, (int)length - 1));
            at += 4 + length;
        }
        if (at + 4 > d.Length) return;
        var size = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(d[(int)at..]), d.Length - at - 4);
        var native = d.Slice((int)at + 4, size).ToArray();
        var extension = name switch
        {
            _ when name.StartsWith("Word.", StringComparison.Ordinal) => ".doc",
            _ when name.StartsWith("Excel.", StringComparison.Ordinal) => ".xls",
            _ when name.StartsWith("PowerPoint.", StringComparison.Ordinal) => ".ppt",
            _ when name.StartsWith("AcroExch.", StringComparison.Ordinal) => ".pdf",
            _ => null,
        };
        if (extension is not null && native.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xD0, 0xCF, 0x11, 0xE0]))
            try
            {
                // Newer programs put their file into the container of the old ones.
                var file = new CompoundFile(native, _context);
                if (file.Children(file.Root).Find(static e => e.IsStream && e.Name is "Package" or "CONTENTS") is { } inner)
                    (native, extension) = (file.Read(inner), extension == ".pdf" ? extension : extension + "x");
                else if (extension == ".pdf") extension = null;
            }
            catch (ReadStopped stop) when (stop.Reason == ReadRejection.Damaged)
            {
                _context.Warn(WarningKind.Damaged, "An object of another program inside the document is damaged.");
                return;
            }
        else extension = null;
        if (extension is null) _context.Warn(WarningKind.LeftOut, "An object of another program was left out; the picture in its place stays.");
        else if (native.Length > 0) _attachments.Add(new("object-" + ListNumbers.Plain(_attachments.Count + 1) + extension, native));
    }

    /// <summary>
    /// Equations are kept as in Word, element by element (\mf for m:f), and written in one line as people type them: a/b, x^2, √(a+b). False for a word that has nothing to do with them.
    /// </summary>
    private bool Equation(ReadOnlySpan<char> name)
    {
        if (_group.Kind is not (Kind.Text or Kind.Value or Kind.Silent)) return false;
        switch (name)
        {
            case "mf" or "msSup" or "msSub" or "msSubSup" or "msPre" or "mfunc" or "mfName" or "mbar" or "mbox" or "mborderBox" or "macc" or "mgroupChr" or "mlimLow" or "mlimUpp" or "mphant" or "meqArr" or "mm": return true;
            case "mnum": Value(Then.Part); return true;
            case "mden": Value(Then.Under); return true;
            case "msup": Value(Then.Raised); return true;
            case "msub" or "mlim": Value(Then.Lowered); return true;
            case "mrad": _group.Rooted = true; return true;
            case "mdeg": Value(Then.Degree); return true;
            case "md": (_group.Brackets, _group.Then) = (new(), Then.Bracketed); return true;
            case "me":
                if (_group.Brackets is { } around) Put(around.Parts++ == 0 ? around.Open : around.Between);
                if (_group.Rooted) Value(Then.Part);
                (_group.Brackets, _group.Rooted) = (null, false);
                return true;
            case "mmr": Put(" "); return true;
            case "mdPr": _group.Kind = Kind.Silent; return true;
            case "mbegChr": Value(Then.Open); return true;
            case "mendChr": Value(Then.Shut); return true;
            case "msepChr": Value(Then.Between); return true;
            case "mnaryPr":
                (_group.Kind, _group.Then) = (Kind.Silent, Then.Sum);
                _sum = "∫";
                return true;
            case "mchr": if (_group.Kind == Kind.Silent) Value(Then.Sign); else _tokens.Skip(); return true;
        }
        if (!name.EndsWith("Pr")) return false;
        _tokens.Skip();
        return true;
    }

    private string _sum = "∫";

    private void EndEquation(in Group closed, string text)
    {
        switch (closed.Then)
        {
            case Then.Part: Put(Whole(text)); break;
            case Then.Under: Put("/" + Whole(text)); break;
            case Then.Raised: if (text.Length > 0) Put("^" + Whole(text)); break;
            case Then.Lowered: if (text.Length > 0) Put("_" + Whole(text)); break;
            case Then.Degree: Put(text is "" or "2" ? "√" : "√[" + text + "]"); break;
            case Then.Sign: _sum = text; break;
            case Then.Sum: Put(_sum); break;
            case Then.Bracketed: Put(closed.Brackets is not { } b ? ")" : b.Parts == 0 ? b.Open + b.Close : b.Close); break;
            case Then.Open when closed.Brackets is { } signs: signs.Open = text; break;
            case Then.Shut when closed.Brackets is { } signs: signs.Close = text; break;
            case Then.Between when closed.Brackets is { } signs: signs.Between = text; break;
        }

        // Brackets around anything that is more than one word.
        static string Whole(string text) => text.All(static c => char.IsLetterOrDigit(c) || c is '.' or ',' or '\'' or '∞') ? text : "(" + text + ")";
    }
}
