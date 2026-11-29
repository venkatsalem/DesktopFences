using System.Text.Json.Serialization;

namespace DesktopFences.Models;

/// <summary>
/// A single shortcut item inside a fence.
/// </summary>
public sealed class ShortcutItem
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("target")]
    public string Target { get; set; } = string.Empty;

    /// <summary>
    /// "file", "folder", or "url"
    /// </summary>
    [JsonPropertyName("type")]
    public string Type { get; set; } = "file";

    /// <summary>Optional custom 0-based grid column within the fence.</summary>
    [JsonPropertyName("col")]
    public int? Col { get; set; }

    /// <summary>Optional custom 0-based grid row within the fence.</summary>
    [JsonPropertyName("row")]
    public int? Row { get; set; }

    // Runtime-only (not serialized)
    [JsonIgnore]
    public IntPtr CachedIcon { get; set; }
}

/// <summary>
/// A fence region on the desktop.
/// </summary>
public sealed class FenceData
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    [JsonPropertyName("title")]
    public string Title { get; set; } = "New Fence";

    [JsonPropertyName("x")]
    public int X { get; set; }

    [JsonPropertyName("y")]
    public int Y { get; set; }

    [JsonPropertyName("width")]
    public int Width { get; set; } = 380;

    [JsonPropertyName("height")]
    public int Height { get; set; } = 340;

    [JsonPropertyName("collapsed")]
    public bool Collapsed { get; set; }

    [JsonPropertyName("shortcuts")]
    public List<ShortcutItem> Shortcuts { get; set; } = [];

    [JsonPropertyName("noteText")]
    public string? NoteText { get; set; }

    // Runtime-only
    [JsonIgnore]
    public int ExpandedHeight { get; set; } = 340;

    [JsonIgnore]
    public const int TitleBarHeight = 32;

    [JsonIgnore]
    public const int CollapsedHeight = TitleBarHeight + 4;

    [JsonIgnore]
    public const int IconSize = 48;

    [JsonIgnore]
    public const int IconPadding = 14;

    [JsonIgnore]
    public const int IconCellWidth = IconSize + IconPadding * 2;

    [JsonIgnore]
    public const int IconCellHeight = IconSize + IconPadding * 2 + 16; // extra height for 2-line text

    /// <summary>Gets the actual display height considering collapsed state.</summary>
    [JsonIgnore]
    public int DisplayHeight => Collapsed ? CollapsedHeight : Height;

    public int GetGridColumns() =>
        Math.Max(1, (Width - IconPadding * 2) / IconCellWidth);

    public int GetMaxVisibleRow() =>
        Math.Max(0, (DisplayHeight - (TitleBarHeight + 4) - IconCellHeight) / IconCellHeight);

    /// <summary>
    /// Resolves (Col, Row) for every shortcut in this fence without collisions.
    /// Explicit coordinates are preserved first; unassigned shortcuts fill free grid slots.
    /// </summary>
    public (int col, int row)[] ResolveShortcutCells()
    {
        int cols = GetGridColumns();
        var result = new (int col, int row)[Shortcuts.Count];
        var occupied = new HashSet<(int col, int row)>();
        var unassigned = new List<int>();

        for (int i = 0; i < Shortcuts.Count; i++)
        {
            var sc = Shortcuts[i];
            if (sc.Col is int c && sc.Row is int r && c >= 0 && r >= 0 && occupied.Add((c, r)))
            {
                result[i] = (c, r);
            }
            else
            {
                unassigned.Add(i);
            }
        }

        int scanCol = 0;
        int scanRow = 0;
        foreach (int idx in unassigned)
        {
            while (occupied.Contains((scanCol, scanRow)))
            {
                scanCol++;
                if (scanCol >= cols)
                {
                    scanCol = 0;
                    scanRow++;
                }
            }
            occupied.Add((scanCol, scanRow));
            result[idx] = (scanCol, scanRow);
        }

        return result;
    }

    /// <summary>Persists resolved (Col, Row) values onto every shortcut in this fence.</summary>
    public void MaterializeGridCells()
    {
        var cells = ResolveShortcutCells();
        for (int i = 0; i < Shortcuts.Count; i++)
        {
            Shortcuts[i].Col = cells[i].col;
            Shortcuts[i].Row = cells[i].row;
        }
    }

    public (int col, int row) FindFirstFreeCell()
    {
        int cols = GetGridColumns();
        var cells = ResolveShortcutCells();
        var occupied = new HashSet<(int col, int row)>(cells);
        int col = 0, row = 0;
        while (occupied.Contains((col, row)))
        {
            col++;
            if (col >= cols)
            {
                col = 0;
                row++;
            }
        }
        return (col, row);
    }

    public (int col, int row) GetGridCellAtPoint(int mx, int my)
    {
        int cols = GetGridColumns();
        int contentLeft = X + IconPadding;
        int contentTop = Y + TitleBarHeight + 4;
        int rawCol = (mx - contentLeft) / IconCellWidth;
        if (mx < contentLeft) rawCol = 0;
        int rawRow = (my - contentTop) / IconCellHeight;
        if (my < contentTop) rawRow = 0;
        return (Math.Clamp(rawCol, 0, cols - 1), Math.Clamp(rawRow, 0, GetMaxVisibleRow()));
    }

    /// <summary>Moves or swaps a shortcut onto (targetCol, targetRow) within this fence.</summary>
    public bool MoveShortcutToCell(int sourceIndex, int targetCol, int targetRow)
    {
        if (sourceIndex < 0 || sourceIndex >= Shortcuts.Count) return false;
        MaterializeGridCells();
        var src = Shortcuts[sourceIndex];
        if (src.Col == targetCol && src.Row == targetRow) return false;

        int occupantIdx = -1;
        for (int i = 0; i < Shortcuts.Count; i++)
        {
            if (i != sourceIndex && Shortcuts[i].Col == targetCol && Shortcuts[i].Row == targetRow)
            {
                occupantIdx = i;
                break;
            }
        }

        if (occupantIdx >= 0)
        {
            var occupant = Shortcuts[occupantIdx];
            occupant.Col = src.Col;
            occupant.Row = src.Row;
        }

        src.Col = targetCol;
        src.Row = targetRow;
        return true;
    }

    /// <summary>Packs all shortcuts cleanly in sequential grid order, optionally sorted A-Z.</summary>
    public void PackGrid(bool sortByName)
    {
        if (sortByName && Shortcuts.Count > 1)
        {
            Shortcuts.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        }

        int cols = GetGridColumns();
        for (int i = 0; i < Shortcuts.Count; i++)
        {
            Shortcuts[i].Col = i % cols;
            Shortcuts[i].Row = i / cols;
        }
    }
}

internal readonly record struct ShortcutDragPreview(
    FenceData SourceFence,
    int SourceIndex,
    int MouseX,
    int MouseY,
    FenceData? TargetFence,
    int TargetCol,
    int TargetRow);

/// <summary>
/// Root config persisted to JSON.
/// </summary>
public sealed class AppConfig
{
    [JsonPropertyName("fences")]
    public List<FenceData> Fences { get; set; } = [];

    [JsonPropertyName("editMode")]
    public bool EditMode { get; set; } = true;

    [JsonPropertyName("startWithWindows")]
    public bool StartWithWindows { get; set; }
}

// Source generator for AOT-compatible JSON serialization
[JsonSerializable(typeof(AppConfig))]
[JsonSerializable(typeof(FenceData))]
[JsonSerializable(typeof(ShortcutItem))]
[JsonSerializable(typeof(List<FenceData>))]
[JsonSerializable(typeof(List<ShortcutItem>))]
[JsonSourceGenerationOptions(
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
internal partial class AppJsonContext : JsonSerializerContext;
