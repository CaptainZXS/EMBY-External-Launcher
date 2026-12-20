namespace EmbyLauncher.App.ViewModels;

/// <summary>
/// Pure layout calculation for the Library artwork grid. Tile dimensions are
/// derived from the actual scroll viewport and the 1..10 density setting, so
/// the grid fills the available width without horizontal scrolling and always
/// preserves the 16:9 artwork ratio.
/// </summary>
public readonly record struct LibraryLayoutMetrics(
    double TileWidth,
    double TileHeight,
    int Columns,
    int VisibleRows,
    double Density)
{
    public const double TileGapX = 16;
    public const double TileGapY = 18;
    public const double CaptionHeight = 45;
    public const double MinimumTileWidth = 144;
    public const double DefaultViewportWidth = 1600;
    public const double DefaultViewportHeight = 760;

    public static LibraryLayoutMetrics Calculate(double viewportWidth, double viewportHeight, double density)
    {
        if (!double.IsFinite(density)) density = 6;
        density = Math.Clamp(density, 1, 10);

        var width = double.IsFinite(viewportWidth) && viewportWidth > 0
            ? viewportWidth
            : DefaultViewportWidth;
        var height = double.IsFinite(viewportHeight) && viewportHeight > 0
            ? viewportHeight
            : DefaultViewportHeight;

        // At maximum density, keep shrinking until tiles reach MinimumTileWidth.
        // Wider windows therefore gain more columns at the same slider value.
        var maxColumns = Math.Max(1,
            (int)Math.Floor((width + TileGapX) / (MinimumTileWidth + TileGapX)));
        var targetColumns = 1 + (density - 1) * (maxColumns - 1) / 9.0;
        var columns = Math.Clamp(
            (int)Math.Round(targetColumns, MidpointRounding.AwayFromZero), 1, maxColumns);

        // Every item carries a trailing horizontal gap inside the WrapPanel;
        // columns * (tileWidth + gapX) must not exceed the viewport width.
        var tileWidth = Math.Floor(Math.Max(1, (width - columns * TileGapX) / columns) * 100) / 100;
        var tileHeight = tileWidth * 9.0 / 16.0;
        var rowHeight = tileHeight + CaptionHeight + TileGapY;
        var visibleRows = Math.Max(1, (int)Math.Floor((height + TileGapY) / rowHeight));

        return new LibraryLayoutMetrics(tileWidth, tileHeight, columns, visibleRows, density);
    }
}
