using System.Text;

namespace Budgeting.Api.FileImport;

/// <summary>
/// One CSV line split into cells, with its 1-based line number in the file. <see cref="Spilled"/>: the line had more cells than
/// the columns, and the rest went into the last cell (<see cref="CsvLines.Fit"/>).
/// </summary>
internal sealed record CsvLine(int Number, IReadOnlyList<string> Cells, bool Spilled = false);

/// <summary>
/// Splitting CSV lines into cells (docs/SPEC.md 4.31 "Reading a file"): RFC 4180 with commas, one record per line, a quoted
/// field may hold commas and a doubled quote is a quote.
/// </summary>
internal static class CsvLines
{
    /// <summary>The cells of one line as they are in the file, and where each starts in the line.</summary>
    public static (List<string> Cells, List<int> Starts) Split(string line)
    {
        var cells = new List<string>();
        var starts = new List<int>();
        var cell = new StringBuilder();
        var i = 0;
        while (true)
        {
            starts.Add(i);
            cell.Clear();
            if (i < line.Length && line[i] == '"')
            {
                i++;
                while (i < line.Length)
                {
                    if (line[i] == '"')
                    {
                        if (i + 1 < line.Length && line[i + 1] == '"') { cell.Append('"'); i += 2; continue; }
                        i++;
                        break;
                    }
                    cell.Append(line[i++]);
                }
                // Anything between the closing quote and the next comma is kept: a file is read, never judged on it.
                while (i < line.Length && line[i] != ',') cell.Append(line[i++]);
            }
            else
            {
                while (i < line.Length && line[i] != ',') cell.Append(line[i++]);
            }
            cells.Add(cell.ToString());
            if (i >= line.Length) break;
            i++; // the comma
        }
        return (cells, starts);
    }

    /// <summary>The fewest cells any of the lines has: the file's columns, since an unquoted last column with commas only
    /// adds cells.</summary>
    public static int Width(IEnumerable<(int Number, string Text)> lines)
    {
        var width = int.MaxValue;
        foreach (var (_, text) in lines) width = Math.Min(width, Split(text).Cells.Count);
        return width == int.MaxValue ? 0 : width;
    }

    /// <summary>
    /// The lines split into cells. With <paramref name="restIntoLast"/>, a line with more than <paramref name="width"/> cells
    /// whose cell at <c>width - 1</c> is not quoted keeps the rest of the line, as written, in that cell, so an unquoted last
    /// column (the description, docs/SPEC.md 4.31) may hold commas; a quoted one is its quoted field. A line with fewer keeps
    /// the cells it has.
    /// </summary>
    public static List<CsvLine> Fit(IEnumerable<(int Number, string Text)> lines, int width, bool restIntoLast)
    {
        var fitted = new List<CsvLine>();
        foreach (var (number, text) in lines)
        {
            var (cells, starts) = Split(text);
            var spilled = false;
            if (restIntoLast && width >= 1 && cells.Count > width && text[starts[width - 1]] != '"')
            {
                var columns = width;
                var kept = cells.GetRange(0, columns - 1);
                kept.Add(text[starts[columns - 1]..]);
                cells = kept;
                spilled = true;
            }
            fitted.Add(new CsvLine(number, cells, spilled));
        }
        return fitted;
    }
}
