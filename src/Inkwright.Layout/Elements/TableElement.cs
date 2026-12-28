namespace Inkwright.Layout.Elements;

/// <summary>
/// A grid of cells with optional header rows. When a table spills onto another page the header rows
/// are drawn again at the top, which is the behaviour that makes a long table readable and the one
/// thing a plain column of rows cannot do. A row stays whole as long as a page can hold it; a taller
/// one is divided, and each cell carries on under the repeated header.
/// </summary>
public sealed class TableElement : LayoutElement
{
    private readonly List<ColumnWidth> _columns = [];
    private readonly List<TableRow> _headerRows = [];
    private readonly List<TableRow> _bodyRows = [];
    private int _index;

    // Set while the row at _index is divided between pages: the cells that have shown everything.
    private bool[]? _finished;

    /// <summary>The line width drawn between cells; zero for no grid.</summary>
    public double GridLineWidth { get; set; }

    /// <summary>The colour of the grid lines.</summary>
    public PdfColor GridColor { get; set; } = PdfColor.Gray(0.75f);

    /// <summary>The inset applied inside every cell.</summary>
    public Insets CellPadding { get; set; } = Insets.All(4);

    /// <inheritdoc />
    public override IReadOnlyList<LayoutElement> Children =>
        [.. _headerRows.Concat(_bodyRows).SelectMany(row => row.Cells)];

    /// <inheritdoc />
    public override bool HasMoreContent => _index < _bodyRows.Count;

    /// <summary>Declares a column.</summary>
    /// <param name="width">How wide the column should be.</param>
    public void AddColumn(ColumnWidth width) => _columns.Add(width);

    /// <summary>Adds a row that repeats at the top of every page the table covers.</summary>
    public TableRow AddHeaderRow()
    {
        var row = new TableRow();
        _headerRows.Add(row);
        return row;
    }

    /// <summary>Adds a body row.</summary>
    public TableRow AddRow()
    {
        var row = new TableRow();
        _bodyRows.Add(row);
        return row;
    }

    /// <inheritdoc />
    public override void Reset()
    {
        _index = 0;
        _finished = null;
        base.Reset();
    }

    /// <inheritdoc />
    public override SpacePlan Measure(LayoutSize available, LayoutContext context)
    {
        if (_columns.Count == 0 || (_index >= _bodyRows.Count && _headerRows.Count == 0))
            return SpacePlan.Empty();

        double[] widths = Distribute(available.Width);
        double used = 0;

        ResetHeaders();

        foreach (TableRow header in _headerRows)
        {
            RowPlan plan = MeasureRow(header, null, widths, available.Height - used, context);
            if (!plan.Ends)
                return SpacePlan.Wrap("the table header does not fit");

            used += plan.Height;
        }

        double headers = used;
        bool started = context.Pages.ContentStartedOnPage;
        bool divided = false;
        int next = _index;

        while (next < _bodyRows.Count && !divided)
        {
            // Rows above this one are content too, as far as a page break in a cell is concerned.
            context.Pages.ContentStartedOnPage = started || next > _index;
            RowPlan plan = PlanRow(
                _bodyRows[next], next == _index ? _finished : null, widths, available.Height - used, headers, context);

            if (!plan.Fits)
                break;

            used += plan.Height;
            divided = !plan.Ends;
            next++;
        }

        context.Pages.ContentStartedOnPage = started;

        if (next == _index && _index < _bodyRows.Count)
            return SpacePlan.Wrap($"no table row fits in {available.Height:0.##} pt");

        return next >= _bodyRows.Count && !divided
            ? SpacePlan.Full(available.Width, used)
            : SpacePlan.Partial(available.Width, used);
    }

    /// <inheritdoc />
    public override void Draw(LayoutSize available, LayoutContext context)
    {
        if (_columns.Count == 0)
            return;

        double[] widths = Distribute(available.Width);
        double y = 0;

        // Header cells were drawn on the previous page and hold their own progress; rewind them so
        // the repeat at the top of this page comes out whole.
        ResetHeaders();

        using IDisposable tableTag = context.GroupOrNothing("Table");

        foreach (TableRow header in _headerRows)
        {
            RowPlan plan = MeasureRow(header, null, widths, available.Height - y, context);
            if (!plan.Ends)
                return;

            DrawRow(header, null, widths, y, plan.Height, context, "TH");
            y += plan.Height;
        }

        double headers = y;
        bool first = true;

        while (_index < _bodyRows.Count)
        {
            TableRow row = _bodyRows[_index];
            double room = available.Height - y;

            // Measure has approved the first row, in part if not whole, so there is nothing left to
            // decide about it: refusing it here would stop the layout for good.
            RowPlan plan = first
                ? MeasureRow(row, _finished, widths, room, context)
                : PlanRow(row, _finished, widths, room, headers, context);

            if (!plan.Fits)
                break;

            DrawRow(row, _finished, widths, y, plan.Height, context, "TD");
            context.Pages.ContentStartedOnPage = true;
            y += plan.Height;
            first = false;

            if (!plan.Ends && KeepOpen(row, widths.Length, room))
                break;

            _finished = null;
            _index++;
        }
    }

    /// <summary>
    /// Decides what a row does with the room left on the page. One that a fresh page can hold is
    /// kept whole and moves there; one that no page can hold has to be divided anyway, so it starts
    /// where it stands.
    /// </summary>
    private RowPlan PlanRow(
        TableRow row, bool[]? finished, double[] widths, double room, double headers, LayoutContext context)
    {
        RowPlan plan = MeasureRow(row, finished, widths, room, context);
        PageContext pages = context.Pages;

        if (!plan.Fits || plan.Ends || finished is not null || !pages.ContentStartedOnPage)
            return plan;

        pages.ContentStartedOnPage = false;
        bool fitsOnAPage = MeasureRow(row, null, widths, pages.ContentHeight - headers, context).Ends;
        pages.ContentStartedOnPage = true;

        return fitsOnAPage ? RowPlan.None : plan;
    }

    /// <summary>
    /// Notes which cells of a divided row have shown everything, so that they stay empty in the
    /// parts that follow, and reports whether any cell is left to continue.
    /// </summary>
    private bool KeepOpen(TableRow row, int columns, double room)
    {
        bool[] finished = _finished ?? new bool[row.Cells.Count];
        bool open = false;

        for (int i = 0, column = 0; i < row.Cells.Count && column < columns; column += row.Spans[i], i++)
        {
            finished[i] |= !row.Cells[i].HasMoreContent || row.Cells[i].CutsAtOwnHeight(room - CellPadding.Vertical);
            open |= !finished[i];
        }

        _finished = finished;
        return open;
    }

    private void ResetHeaders()
    {
        foreach (TableRow header in _headerRows)
        {
            foreach (Container cell in header.Cells)
                cell.Reset();
        }
    }

    private RowPlan MeasureRow(
        TableRow row, bool[]? finished, double[] widths, double availableHeight, LayoutContext context)
    {
        if (availableHeight <= 0)
            return RowPlan.None;

        // The least height belongs to the row as a whole, and the part before this one has met it.
        double height = finished is null ? row.MinHeight : 0;
        double room = Math.Max(0, availableHeight - CellPadding.Vertical);
        bool ends = true;

        for (int i = 0, column = 0; i < row.Cells.Count && column < widths.Length; column += row.Spans[i], i++)
        {
            if (finished is not null && finished[i])
                continue;

            double width = SpanWidth(widths, column, row.Spans[i]) - CellPadding.Horizontal;
            SpacePlan plan = row.Cells[i].Measure(new LayoutSize(Math.Max(0, width), room), context);

            if (plan.Kind == SpacePlanKind.Wrap)
                return RowPlan.None;

            height = Math.Max(height, plan.Height + CellPadding.Vertical);
            ends &= plan.Kind != SpacePlanKind.Partial || row.Cells[i].CutsAtOwnHeight(room);
        }

        return height > availableHeight + 0.01 ? RowPlan.None : new RowPlan(height, ends);
    }

    private void DrawRow(
        TableRow row, bool[]? finished, double[] widths, double top, double height, LayoutContext context, string cellTag)
    {
        LayoutCanvas? canvas = context.Canvas;
        bool started = context.Pages.ContentStartedOnPage;
        using IDisposable rowTag = context.GroupOrNothing("TR");

        if (canvas is not null && row.Background is { } background)
            canvas.FillRectangle(0, top, widths.Sum(), height, background);

        double x = 0;
        for (int i = 0, column = 0; i < row.Cells.Count && column < widths.Length; column += row.Spans[i], i++)
        {
            double width = SpanWidth(widths, column, row.Spans[i]);
            var size = new LayoutSize(
                Math.Max(0, width - CellPadding.Horizontal),
                Math.Max(0, height - CellPadding.Vertical));

            // A finished cell still gets its box and its place in the structure tree, or the rest of
            // the row would slide into the wrong columns.
            using IDisposable cell = context.GroupOrNothing(cellTag);
            bool draws = finished is null || !finished[i];

            if (canvas is not null)
            {
                if (draws)
                {
                    canvas.Save().Translate(x + CellPadding.Left, top + CellPadding.Top);
                    row.Cells[i].Draw(size, context);
                    canvas.Restore();
                }

                if (GridLineWidth > 0)
                    canvas.StrokeRectangle(x, top, width, height, GridLineWidth, GridColor);
            }
            else if (draws)
            {
                row.Cells[i].Draw(size, context);
            }

            // Cells stand side by side, so what one of them drew is not above the next.
            context.Pages.ContentStartedOnPage = started;
            x += width;
        }
    }

    private static double SpanWidth(double[] widths, int column, int span)
    {
        double total = 0;
        for (int i = column; i < column + span && i < widths.Length; i++)
            total += widths[i];

        return total;
    }

    private double[] Distribute(double totalWidth)
    {
        double[] widths = new double[_columns.Count];
        double fixedTotal = 0;
        double shares = 0;

        foreach (ColumnWidth column in _columns)
        {
            if (column.IsRelative)
                shares += column.Relative;
            else
                fixedTotal += column.Constant;
        }

        double free = Math.Max(0, totalWidth - fixedTotal);

        for (int i = 0; i < _columns.Count; i++)
        {
            widths[i] = _columns[i].IsRelative && shares > 0
                ? free * _columns[i].Relative / shares
                : _columns[i].Constant;
        }

        return widths;
    }

    /// <summary>What a row does with the room it is offered.</summary>
    /// <param name="Height">The height it takes, negative when it does not fit at all.</param>
    /// <param name="Ends">Whether the row is over there, rather than continued on the next page.</param>
    private readonly record struct RowPlan(double Height, bool Ends)
    {
        internal static RowPlan None => new(-1, false);

        internal bool Fits => Height >= 0;
    }
}

/// <summary>One row of a table.</summary>
public sealed class TableRow
{
    private readonly List<Container> _cells = [];
    private readonly List<int> _spans = [];

    /// <summary>The cells, left to right.</summary>
    public IReadOnlyList<Container> Cells => _cells;

    /// <summary>How many columns each cell covers.</summary>
    public IReadOnlyList<int> Spans => _spans;

    /// <summary>The colour painted behind the whole row, if any.</summary>
    public PdfColor? Background { get; set; }

    /// <summary>The least height the row may take, in points.</summary>
    public double MinHeight { get; set; }

    /// <summary>Appends a cell. One that starts past the last column of the table is left out.</summary>
    /// <param name="columnSpan">How many columns the cell covers.</param>
    public Container AddCell(int columnSpan = 1)
    {
        var cell = new Container();
        _cells.Add(cell);
        _spans.Add(Math.Max(1, columnSpan));
        return cell;
    }
}
