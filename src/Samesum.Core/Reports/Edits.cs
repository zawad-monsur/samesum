using Majorsilence.Crystal.Model;
using Majorsilence.Crystal.Model.Fields;
using Majorsilence.Crystal.Model.Objects;

namespace Samesum.Core.Reports;

/// <summary>One change made in the builder. Only what is set is changed. Positions are in twips.</summary>
public sealed record ObjectEdit(string Id)
{
    /// <summary>The design this edit is for, or null for both. Places differ between the two, so a move belongs to one.</summary>
    public Style? Only { get; init; }
    public string? Text { get; init; }
    public bool? Hidden { get; init; }
    public int? Left { get; init; }
    public int? Top { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public double? FontSize { get; init; }
    public bool? Bold { get; init; }
    public bool? Italic { get; init; }
    public string? Color { get; init; }
    public string? Align { get; init; }
}

public sealed record NewText(string SectionId, string Text, int Left, int Top, int Width, int Height, double FontSize, bool Bold);

public sealed record ReportEdits
{
    public List<ObjectEdit> Objects { get; init; } = [];
    public List<NewText> Added { get; init; } = [];
    /// <summary>New formula text by formula name.</summary>
    public Dictionary<string, string> Formulas { get; init; } = [];

    public bool IsEmpty => Objects.Count == 0 && Added.Count == 0 && Formulas.Count == 0;
}

public static class ReportEditor
{
    /// <summary>Ids name an object by its place in the file, which is the same each time it is parsed.</summary>
    public static IEnumerable<(string Id, Section Section, ReportObject Object)> Objects(ReportDefinition report) =>
        report.Sections.SelectMany((s, i) => s.Objects.Select((o, j) => ($"s{i}o{j}", s, o)));

    /// <summary>
    /// The edits that decide what prints, applied before Beautify; the ones about looks and places
    /// are applied after it by the returned action, so that a person's choice wins over the theme's.
    /// </summary>
    public static Action<ReportDefinition> Apply(ReportDefinition report, ReportEdits edits, Style style)
    {
        foreach (var (name, text) in edits.Formulas)
        {
            var formula = report.Fields.OfType<FormulaField>().FirstOrDefault(f => ReportModel.Same(f.Name, name))
                ?? throw new ReportException($"The report has no formula named “{name}”.");
            formula.FormulaText = text;
        }

        var byId = Objects(report).ToDictionary(o => o.Id);
        var looks = new List<Action<ReportDefinition>>();
        foreach (var edit in edits.Objects.Where(e => e.Only is null || e.Only == style))
        {
            if (!byId.TryGetValue(edit.Id, out var hit)) throw new ReportException($"The report has no object “{edit.Id}”.");
            var o = hit.Object;
            int at = report.Sections.IndexOf(hit.Section);

            if (edit.Hidden is { } hidden) o.SuppressOverride = hidden;
            if (edit.Text is { } text)
            {
                if (o is not TextObject t) throw new ReportException($"“{o.Name}” shows a field, so its text cannot be typed over.");
                t.Text = text;
                t.Runs = [];
            }
            if (edit.Color is { } color && !Theme.IsColor(color)) throw new ReportException($"“{color}” is not a colour like #1F5F5B.");
            HorizontalAlignment? align = edit.Align is null ? null
                : Enum.TryParse<HorizontalAlignment>(edit.Align, ignoreCase: true, out var a) ? a : throw new ReportException($"“{edit.Align}” is not a way to align text.");

            looks.Add(final =>
            {
                var b = o.Bounds;
                o.Bounds = new ObjectBounds(edit.Left ?? b.Left, edit.Top ?? b.Top, edit.Width ?? b.Width, edit.Height ?? b.Height);
                final.Sections[at].HeightTwips = Math.Max(final.Sections[at].HeightTwips, o.Bounds.Top + o.Bounds.Height);
                TextRun Restyled(TextRun r) => r with { FontSize = edit.FontSize ?? r.FontSize, Bold = edit.Bold ?? r.Bold, Italic = edit.Italic ?? r.Italic };
                if (o is TextObject t) t.Runs = t.Runs.Select(Restyled).ToList();
                o.Format = o.Format with
                {
                    FontSize = edit.FontSize ?? o.Format.FontSize,
                    Bold = edit.Bold ?? o.Format.Bold,
                    Italic = edit.Italic ?? o.Format.Italic,
                    ForeColor = edit.Color ?? o.Format.ForeColor,
                    HAlign = align ?? o.Format.HAlign,
                    MainRun = o.Format.MainRun is { } run ? Restyled(run) : null,
                };
            });
        }

        foreach (var add in edits.Added)
        {
            int at = Enumerable.Range(0, report.Sections.Count).FirstOrDefault(i => $"s{i}" == add.SectionId, -1);
            if (at < 0) throw new ReportException($"The report has no section “{add.SectionId}”.");
            // Added last: Beautify would take a text over the columns for one of their headings.
            looks.Add(final =>
            {
                var section = final.Sections[at];
                section.Objects.Add(new TextObject
                {
                    Name = $"Added{section.Objects.Count}",
                    Text = add.Text,
                    Bounds = new ObjectBounds(add.Left, add.Top, add.Width, add.Height),
                    Format = new ObjectFormat
                    {
                        FontName = section.Objects.OfType<TextObject>().FirstOrDefault()?.Format.FontName ?? "Arial",
                        FontSize = add.FontSize, Bold = add.Bold, IsTextObject = true,
                    },
                });
                section.HeightTwips = Math.Max(section.HeightTwips, add.Top + add.Height);
            });
        }
        return final => looks.ForEach(l => l(final));
    }
}
