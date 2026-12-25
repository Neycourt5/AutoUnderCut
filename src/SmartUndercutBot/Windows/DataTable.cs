using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace SmartUndercutBot.Windows;

/// <param name="Width">
/// Fixed width before scaling, at least as wide as its heading. Zero takes a share of what is
/// left; a negative number is how many shares.
/// </param>
/// <param name="Number">Figures line up on the right.</param>
internal sealed record Column(string Name, float Width = 0, bool Number = false, string Help = "");

/// <param name="Sort">What the column is ordered by; the text when left out.</param>
/// <param name="Click">Turns the cell into a button.</param>
internal sealed record Cell(string Text, IComparable? Sort = null, Vector4? Color = null, string Tip = "", Action? Click = null)
{
    public static implicit operator Cell(string text) => new(text);
    public static Cell Gil(long value, string tip = "") => new(Ui.Gil(value), value, value < 0 ? Ui.Loss : null, tip);
    public static Cell Gil(ulong value, string tip = "") => new(Ui.Gil(value), value, null, tip);
    /// <summary>Not known. Sorted after everything that is.</summary>
    public static Cell Unknown(string tip = "") => new("-", null, Ui.Muted, tip);
}

/// <summary>
/// A read-only table: sorted by clicking a heading, figures on the right, whole texts on
/// hover. The rows are built once and drawn many times, and rows scrolled out of sight
/// cost nothing.
/// </summary>
internal sealed class DataTable
{
    private readonly string id;
    private readonly Column[] columns;
    private readonly int sortColumn;
    private readonly bool descending;
    private IReadOnlyList<Cell[]> rows = [];
    private Cell[][] sorted = [];
    private bool stale = true;
    private int orderBy;
    private bool downwards;
    private static double clickedAt = double.MinValue;

    /// <param name="sortColumn">The column it is ordered by until a heading is clicked.</param>
    public DataTable(string id, int sortColumn, bool descending, params Column[] columns)
    {
        (this.id, this.columns) = (id, columns);
        this.sortColumn = orderBy = sortColumn;
        this.descending = downwards = descending;
    }

    public int Count => rows.Count;

    public void Fill(IEnumerable<Cell[]> values)
    {
        rows = values.ToArray();
        stale = true;
    }

    /// <param name="height">The tallest it may be. Zero for as tall as <paramref name="mostRows"/> need.</param>
    public void Draw(string whenEmpty, int mostRows = 12, float height = 0)
    {
        if (rows.Count == 0)
        {
            Ui.Wrapped(whenEmpty, Ui.Muted);
            return;
        }
        var line = ImGui.GetTextLineHeight() + ImGui.GetStyle().CellPadding.Y * 2;
        var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.ScrollY |
                    ImGuiTableFlags.Resizable | ImGuiTableFlags.Sortable | ImGuiTableFlags.PadOuterX;
        var least = ImGui.GetStyle().ScrollbarSize;
        foreach (var column in columns)
            least += Width(column) + ImGui.GetStyle().CellPadding.X * 2;
        var inner = 0f;
        if (least > ImGui.GetContentRegionAvail().X)
        {
            // Too narrow for every column: scroll sideways instead of squeezing the last ones to nothing.
            (flags, inner) = (flags | ImGuiTableFlags.ScrollX, least);
        }
        var needed = line * ((height == 0 ? Math.Min(rows.Count, mostRows) : rows.Count) + 1) + 3 * Ui.Scale +
            (inner > 0 ? ImGui.GetStyle().ScrollbarSize : 0);
        height = height == 0 ? needed : MathF.Min(height, needed);
        if (!ImGui.BeginTable(id, columns.Length, flags, new Vector2(0, height), inner))
            return;
        for (var i = 0; i < columns.Length; i++)
        {
            var column = columns[i];
            var how = column.Width > 0 ? ImGuiTableColumnFlags.WidthFixed : ImGuiTableColumnFlags.WidthStretch;
            if (i == sortColumn)
                how |= ImGuiTableColumnFlags.DefaultSort;
            how |= descending && i == sortColumn || column.Number ? ImGuiTableColumnFlags.PreferSortDescending : ImGuiTableColumnFlags.PreferSortAscending;
            ImGui.TableSetupColumn(column.Name, how, column.Width > 0 ? Width(column) : column.Width < 0 ? -column.Width : 1f);
        }
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
        foreach (var column in columns)
        {
            ImGui.TableNextColumn();
            ImGui.TableHeader(column.Name);
            Ui.Tip(column.Help);
        }
        Sort();
        var first = (int)(ImGui.GetScrollY() / line) - 1;
        var last = first + (int)(height / line) + 3;
        for (var i = 0; i < sorted.Length; i++)
        {
            ImGui.TableNextRow(ImGuiTableRowFlags.None, line);
            if (i < first || i > last)
                continue;
            // By what the row is about, not by where it stands: a row that moves up under the
            // pointer between press and release must not take the click.
            ImGui.PushID(sorted[i][0].Text);
            for (var c = 0; c < columns.Length; c++)
            {
                ImGui.TableNextColumn();
                Draw(sorted[i][c], columns[c]);
            }
            ImGui.PopID();
        }
        ImGui.EndTable();
    }

    // Always room for the heading and the arrow that shows the order. "Grade 4 Gemdraught of"
    // alone takes 130, and only what follows it tells one potion from another.
    private static float Width(Column column) => column.Width > 0
        ? MathF.Max(column.Width * Ui.Scale, ImGui.CalcTextSize(column.Name).X + ImGui.GetFontSize() * 0.65f + ImGui.GetStyle().FramePadding.X)
        : (column.Width == 0 ? 215 : 130) * Ui.Scale;

    private static void Draw(Cell cell, Column column)
    {
        if (cell.Click is { } click)
        {
            // The second half of a double click would land on whatever row took this one's place.
            if (ImGui.SmallButton(cell.Text) && ImGui.GetTime() - clickedAt > 0.6)
            {
                clickedAt = ImGui.GetTime();
                click();
            }
            Ui.Tip(cell.Tip);
            return;
        }
        var room = ImGui.GetContentRegionAvail().X;
        var width = ImGui.CalcTextSize(cell.Text).X;
        if (column.Number && width < room)
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + room - width);
        ImGui.TextColored(cell.Color ?? Ui.Text, cell.Text);
        // A cell too narrow for its text shows all of it on hover.
        Ui.Tip(cell.Tip.Length > 0 ? cell.Tip : width > room ? cell.Text : string.Empty);
    }

    private unsafe void Sort()
    {
        var wanted = ImGui.TableGetSortSpecs();
        if (!wanted.IsNull && wanted.SpecsDirty)
        {
            if (wanted.SpecsCount > 0)
                (orderBy, downwards) = (wanted.Specs.Handle->ColumnIndex, wanted.Specs.Handle->SortDirection == ImGuiSortDirection.Descending);
            wanted.SpecsDirty = false;
            stale = true;
        }
        if (!stale)
            return;
        stale = false;
        IComparable? Key(Cell[] cells) => cells[orderBy].Sort ?? (cells[orderBy].Text == "-" ? null : cells[orderBy].Text);
        // What is unknown goes last whichever way the column is sorted.
        var known = rows.Where(x => Key(x) is not null);
        sorted = (downwards ? known.OrderByDescending(Key, Mixed) : known.OrderBy(Key, Mixed))
            .Concat(rows.Where(x => Key(x) is null)).ToArray();
    }

    private static readonly Comparer<IComparable?> Mixed = Comparer<IComparable?>.Create((a, b) =>
        a is string x && b is string y ? string.Compare(x, y, StringComparison.CurrentCultureIgnoreCase)
        : a is not null && b is not null && a.GetType() == b.GetType() ? a.CompareTo(b)
        : string.Compare(a?.ToString(), b?.ToString(), StringComparison.Ordinal));
}
