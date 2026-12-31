using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Skan.Values;

/// <summary>Makes records of the rows of a table.</summary>
internal static class TableRecords
{
    private const int LongestName = 100, FreeCopies = 1_000_000;

    private sealed record Column(string Name, IReadOnlyList<string> Header);

    public static List<TableRecord> Of(Table table, DecimalMark otherwise)
    {
        var cells = table.Cells;
        var values = TableNumbers.Of(table, otherwise);
        var headers = Math.Min(table.HeaderRows, table.RowCount);
        // A cell that covers a million rows is given in each of them, but a table full of such cells must not become as many fields as it has room.
        long copies = (long)FreeCopies + cells.Count;
        var columns = Columns(table, headers, ref copies);
        var records = new List<TableRecord>();
        var open = new List<int>(); // cells of rows above that reach further down
        for (var i = 0; i < cells.Count;)
        {
            var row = cells[i].Row;
            var from = i;
            while (i < cells.Count && cells[i].Row == row) i++;
            if (row < headers) continue;
            open.RemoveAll(c => cells[c].Row + cells[c].RowSpan <= row);
            if (copies < open.Count) open.Clear();
            copies -= open.Count;
            var fields = new List<TableField>(i - from + open.Count);
            for (var k = from; k < i; k++) Add(k);
            foreach (var k in open) Add(k);
            if (open.Count > 0) fields.Sort((a, b) => a.Column != b.Column ? a.Column.CompareTo(b.Column) : a.Cell.CompareTo(b.Cell));
            for (var k = from; k < i; k++) if (cells[k].RowSpan > 1) open.Add(k);
            if (fields.Count == 0) continue;
            var label = fields[0] is { Value: null } first && first.Text.AsSpan().ContainsAnyExcept("0123456789.,- ") ? first.Text : null;
            records.Add(new(row, label, fields));

            void Add(int k)
            {
                if (string.IsNullOrWhiteSpace(cells[k].Text)) return;
                var column = columns.TryGetValue(cells[k].Column, out var known) ? known : columns[cells[k].Column] = new(Number(cells[k].Column), []);
                fields.Add(new(k, cells[k].Column, column.Name, cells[k].Text) { Header = column.Header, Value = values[k] });
            }
        }
        return records;
    }

    private static string Number(int column) => (column + 1).ToString(CultureInfo.InvariantCulture);

    /// <summary>The names of the columns that have any. Only columns in which a cell begins count, since a sheet may have sixteen thousand with nothing in them.</summary>
    private static Dictionary<int, Column> Columns(Table table, int headers, ref long copies)
    {
        var used = new SortedSet<int>();
        foreach (var cell in table.Cells) used.Add(cell.Column);
        int[] places = [.. used];
        var paths = new List<string>?[places.Length];
        foreach (var cell in table.Cells)
        {
            if (cell.Row >= headers) break;
            var text = OneLine(cell.Text);
            if (text.Length == 0) continue;
            var at = Array.BinarySearch(places, cell.Column);
            for (; at < places.Length && places[at] < cell.Column + (long)cell.ColumnSpan && copies-- > 0; at++)
            {
                // A title over all columns and a header repeated in each cell of a merged one say the same twice.
                var path = paths[at] ??= [];
                if (path.Count == 0 || path[^1] != text) path.Add(text);
            }
        }
        var names = new Dictionary<int, Column>(places.Length);
        var taken = new HashSet<string>(StringComparer.Ordinal);
        var again = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < places.Length; i++)
        {
            var name = paths[i] is { } path ? Joined(path) : Number(places[i]);
            if (!taken.Add(name))
            {
                var count = again.GetValueOrDefault(name, 1);
                string other;
                do other = $"{name} ({(++count).ToString(CultureInfo.InvariantCulture)})"; while (!taken.Add(other));
                again[name] = count;
                name = other;
            }
            names[places[i]] = new(name, paths[i] ?? []);
        }
        return names;
    }

    private static string Joined(List<string> path)
    {
        var name = new StringBuilder();
        foreach (var part in path)
        {
            if (name.Length > 0) name.Append(" / ");
            name.Append(part.AsSpan(0, Math.Min(part.Length, LongestName + 1)));
            if (name.Length > LongestName) break;
        }
        if (name.Length <= LongestName) return name.ToString();
        name.Length = char.IsHighSurrogate(name[LongestName - 2]) ? LongestName - 2 : LongestName - 1;
        return name.Append('…').ToString();
    }

    private static string OneLine(string text)
    {
        if (!text.AsSpan().ContainsAny('\n', '\r', '\t')) return text.Trim();
        return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>One object for each row, each in a line of its own.</summary>
    public static string Json(Table table, DecimalMark otherwise)
    {
        var to = new ArrayBufferWriter<byte>(1024);
        using var json = new Utf8JsonWriter(to, new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        to.Write("["u8);
        var isFirst = true;
        foreach (var record in Of(table, otherwise))
        {
            to.Write(isFirst ? "\n"u8 : ",\n"u8);
            isFirst = false;
            json.WriteStartObject();
            var column = -1;
            foreach (var field in record.Fields)
            {
                if (field.Column == column) continue; // two cells in one place are only in a table made by hand
                column = field.Column;
                // 5,2% and 12 zł say more than 0.052 and 12 do, so they stay as they are printed.
                if (field.Value is { } value && IsBare(field.Text)) json.WriteNumber(field.Name, value); else json.WriteString(field.Name, field.Text);
            }
            json.WriteEndObject();
            json.Flush();
            json.Reset();
        }
        to.Write(isFirst ? "]"u8 : "\n]"u8);
        return Encoding.UTF8.GetString(to.WrittenSpan);
    }

    private static bool IsBare(string text)
    {
        foreach (var c in text) if (char.IsLetter(c) || c is '%' or '‰' or '*' or '†' or '‡' || char.GetUnicodeCategory(c) == UnicodeCategory.CurrencySymbol) return false;
        return true;
    }
}
