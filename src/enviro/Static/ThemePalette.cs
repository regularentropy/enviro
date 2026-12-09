using enviro.Models;
using enviro.Services;

namespace enviro.Static;

internal static class ThemePalette
{
    private static readonly Palette Light = new()
    {
        GridBackground = SystemColors.Window,
        CellText = SystemColors.WindowText,
        GridLines = SystemColors.Control,
        HeaderBackground = SystemColors.Control,
        HeaderText = SystemColors.ControlText,
        SystemHeaders = true,
        Artwork = Color.Black,
        SystemLinkColours = true,
        LinkText = SystemColors.HotTrack,
        LinkActive = Color.Red,
        LinkVisited = Color.Purple,
        SelectionText = Color.Black,
        MutedText = SystemColors.GrayText,
        InfoBackground = SystemColors.Info,
        Unchanged = new(SystemColors.Window, Color.FromArgb(214, 214, 214)),
        Added = new(Color.LightGreen, Color.FromArgb(112, 199, 112)),
        Modified = new(Color.LightYellow, Color.FromArgb(229, 214, 128)),
        Deleted = new(Color.LightCoral, Color.FromArgb(222, 133, 133)),
        Corrupted = new(Color.Red, Color.FromArgb(230, 96, 96)),
        Drifted = new(Color.FromArgb(255, 226, 173), Color.FromArgb(242, 196, 120)),
        SegmentExists = Color.ForestGreen,
        SegmentMissing = Color.Firebrick,
        SegmentNotPath = SystemColors.GrayText,
        FileStatusNew = Color.LightGreen,
        FileStatusOverwrites = Color.LightYellow,
        FileStatusDefault = SystemColors.Window,
    };

    // Dark tints are designed for contrast, not derived by inverting the light ones: every row
    // background is dark enough for the light text the dark mode gives a standard control, and
    // every selection keeps a distinguishable, slightly lighter shade of its state colour.
    private static readonly Palette Dark = new()
    {
        GridBackground = Color.FromArgb(32, 32, 32),
        CellText = Color.FromArgb(235, 235, 235),
        GridLines = Color.FromArgb(64, 64, 64),
        HeaderBackground = Color.FromArgb(45, 45, 48),
        HeaderText = Color.FromArgb(235, 235, 235),
        SystemHeaders = false,
        Artwork = Color.FromArgb(235, 235, 235),
        SystemLinkColours = false,
        LinkText = Color.White,
        LinkActive = Color.FromArgb(140, 200, 255),
        LinkVisited = Color.FromArgb(200, 200, 200),
        SelectionText = Color.White,
        MutedText = Color.FromArgb(160, 160, 160),
        InfoBackground = Color.FromArgb(58, 52, 24),
        Unchanged = new(Color.FromArgb(32, 32, 32), Color.FromArgb(60, 60, 64)),
        Added = new(Color.FromArgb(30, 58, 36), Color.FromArgb(46, 86, 54)),
        Modified = new(Color.FromArgb(58, 52, 24), Color.FromArgb(88, 79, 36)),
        Deleted = new(Color.FromArgb(68, 34, 34), Color.FromArgb(100, 50, 50)),
        Corrupted = new(Color.FromArgb(90, 26, 26), Color.FromArgb(128, 38, 38)),
        Drifted = new(Color.FromArgb(66, 44, 20), Color.FromArgb(96, 64, 28)),
        SegmentExists = Color.FromArgb(126, 217, 140),
        SegmentMissing = Color.FromArgb(255, 128, 128),
        SegmentNotPath = Color.FromArgb(160, 160, 160),
        FileStatusNew = Color.FromArgb(30, 58, 36),
        FileStatusOverwrites = Color.FromArgb(58, 52, 24),
        FileStatusDefault = Color.FromArgb(32, 32, 32),
    };

    private static readonly Lazy<Palette> ActiveCache = new(() =>
    {
#pragma warning disable WFO5001 // The colour-mode API is still experimental.
        return Application.IsDarkModeEnabled ? Dark : Light;
#pragma warning restore WFO5001
    });

    private static Palette Active => ActiveCache.Value;

    public static Color GridBackground => Active.GridBackground;

    public static Color CellText => Active.CellText;

    public static Color GridLines => Active.GridLines;

    public static Color HeaderBackground => Active.HeaderBackground;

    public static Color HeaderText => Active.HeaderText;

    public static bool SystemHeaders => Active.SystemHeaders;

    public static Color Artwork => Active.Artwork;

    public static bool SystemLinkColours => Active.SystemLinkColours;

    public static Color LinkText => Active.LinkText;

    public static Color LinkActive => Active.LinkActive;

    public static Color LinkVisited => Active.LinkVisited;

    public static Color SelectionText => Active.SelectionText;

    public static Color MutedText => Active.MutedText;

    public static Color ErrorText => Active.SegmentMissing;

    public static Color InfoBackground => Active.InfoBackground;

    public static RowColors Row(EnvironmentalVariableState state, bool isCorrupted, bool isDrifted)
    {
        if (isCorrupted)
            return Active.Corrupted;

        if (isDrifted)
            return Active.Drifted;

        return state switch
        {
            EnvironmentalVariableState.Added => Active.Added,
            EnvironmentalVariableState.Modified => Active.Modified,
            EnvironmentalVariableState.Deleted => Active.Deleted,
            _ => Active.Unchanged,
        };
    }

    public static Color SegmentText(PathSegmentState verdict) => verdict switch
    {
        PathSegmentState.Exists => Active.SegmentExists,
        PathSegmentState.Missing => Active.SegmentMissing,
        _ => Active.SegmentNotPath,
    };

    public static Color FileStatusBackground(VariableFileEntryStatus? status) => status switch
    {
        VariableFileEntryStatus.New => Active.FileStatusNew,
        VariableFileEntryStatus.Overwrites => Active.FileStatusOverwrites,
        _ => Active.FileStatusDefault,
    };

    public readonly record struct RowColors(Color Background, Color SelectionBackground);

    private sealed class Palette
    {
        public required Color GridBackground { get; init; }
        public required Color CellText { get; init; }
        public required Color GridLines { get; init; }
        public required Color HeaderBackground { get; init; }
        public required Color HeaderText { get; init; }
        public required bool SystemHeaders { get; init; }
        public required Color Artwork { get; init; }
        public required bool SystemLinkColours { get; init; }
        public required Color LinkText { get; init; }
        public required Color LinkActive { get; init; }
        public required Color LinkVisited { get; init; }
        public required Color SelectionText { get; init; }
        public required Color MutedText { get; init; }
        public required Color InfoBackground { get; init; }
        public required RowColors Unchanged { get; init; }
        public required RowColors Added { get; init; }
        public required RowColors Modified { get; init; }
        public required RowColors Deleted { get; init; }
        public required RowColors Corrupted { get; init; }
        public required RowColors Drifted { get; init; }
        public required Color SegmentExists { get; init; }
        public required Color SegmentMissing { get; init; }
        public required Color SegmentNotPath { get; init; }
        public required Color FileStatusNew { get; init; }
        public required Color FileStatusOverwrites { get; init; }
        public required Color FileStatusDefault { get; init; }
    }
}
