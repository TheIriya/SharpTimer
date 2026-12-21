namespace SharpTimer;

// Keep the XML contract and delta calculation independent of the game for testing.
internal interface IPanoramaSink
{
    void Text(string panel, string variable, string value);
    void Class(string panel, string name, bool enabled);
}

[Flags]
internal enum HudKeys { None = 0, W = 1, A = 2, S = 4, D = 8, Jump = 16, Duck = 32 }

internal readonly record struct PanoramaFrame(
    bool ShowHud, bool ShowKeys, bool ShowSpeed, bool ShowSync, bool IsReplay,
    string Mode, string ServerRecord, string Best, string Rank, string Speed,
    string PreSpeed, string Sync, string Time, string Viewers, HudKeys Keys,
    int BestTicks, int RecordTicks, string ReplayPercent = "", bool HideBoard = false)
{
    // Dynamically spawned layouts need the compiled name. VMAP resolves .vxml at build time.
    public const string Layout = "panorama/layout/custom_game/sharptimer_hud.vxml_c";

    public static string Heading(string mode) => mode is "Standard" or "标准" ? "BZ Timer" : mode;

    private int GapTicks => !IsReplay && RecordTicks > 0 && BestTicks > RecordTicks ? BestTicks - RecordTicks : 0;

    private static string FormatGap(int ticks)
    {
        if (ticks == 0) return "";
        // Round once after subtracting at 64 ticks per second.
        long ms = (ticks * 1000L + 32) / 64;
        long minutes = ms / 60000;
        return minutes < 60
            ? FormattableString.Invariant($"[+{minutes}:{ms / 1000 % 60:00}.{ms % 1000:000}]")
            : FormattableString.Invariant($"[+{minutes / 60}:{minutes % 60:00}:{ms / 1000 % 60:00}.{ms % 1000:000}]");
    }

    public static string FormatName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "—";
        // Names may contain newlines, bidi overrides or other control characters.
        var clean = new string(name.Where(c => !char.IsControl(c) &&
            c is not (>= '\u202a' and <= '\u202e') and not (>= '\u2066' and <= '\u2069')).ToArray()).Trim();
        if (clean.Length == 0) return "—";
        if (clean.Length <= 18) return clean;
        int end = char.IsHighSurrogate(clean[17]) ? 17 : 18;
        return clean[..end] + "…";
    }

    public void SendChanges<T>(T sink, PanoramaFrame? previous) where T : IPanoramaSink
    {
        bool first = !previous.HasValue;
        var old = previous.GetValueOrDefault();
        if (BoardVisible)
        {
            bool draw = first || !old.BoardVisible;
            if (draw || Mode != old.Mode) sink.Text("STMode", "mode", Mode);
            if (draw || ServerRecord != old.ServerRecord) sink.Text("STRecord", "sr", ServerRecord);
            if (draw || IsReplay != old.IsReplay)
            {
                sink.Class("STBoard", "STReplay", IsReplay);
                sink.Text("STBestLabel", "bestlabel", IsReplay ? "回放" : "PB");
                sink.Text("STRankLabel", "ranklabel", IsReplay ? "进度" : "排名");
            }
            if (draw || Rank != old.Rank) sink.Text("STRank", "rank", Rank);
            if (draw || Best != old.Best) sink.Text("STBest", "pb", Best);
            if (draw || GapTicks != old.GapTicks) sink.Text("STBestGap", "pbgap", FormatGap(GapTicks));
            if (draw || ReplayPercent != old.ReplayPercent) sink.Text("STPercent", "percent", ReplayPercent);
        }
        if (ShowHud)
        {
            bool draw = first || !old.ShowHud;
            if (draw || Speed != old.Speed) sink.Text("STSpeed", "speed", Speed);
            if (draw || PreSpeed != old.PreSpeed) sink.Text("STPre", "pre", PreSpeed);
            if (draw || Sync != old.Sync) sink.Text("STSync", "sync", Sync);
            if (draw || Time != old.Time) sink.Text("STClock", "time", Time);
            if (draw || Viewers != old.Viewers) sink.Text("STViewers", "viewers", Viewers);
        }

        if (first || BoardVisible != old.BoardVisible) sink.Class("STBoard", "STOn", BoardVisible);
        if (first || GapVisible != old.GapVisible) sink.Class("STBestGap", "STOn", GapVisible);
        if (first || ShowKeys != old.ShowKeys) sink.Class("STKeys", "STOn", ShowKeys);
        if (first || SpeedVisible != old.SpeedVisible)
        {
            sink.Class("STSpeed", "STOn", SpeedVisible);
            sink.Class("STPre", "STOn", SpeedVisible);
        }
        if (first || SyncVisible != old.SyncVisible) sink.Class("STSync", "STOn", SyncVisible);
        if (first || ClockVisible != old.ClockVisible) sink.Class("STClock", "STOn", ClockVisible);
        if (first || WatchVisible != old.WatchVisible) sink.Class("STWatch", "STOn", WatchVisible);

        if (!ShowKeys) return;
        var changed = first || !old.ShowKeys ? ~HudKeys.None : Keys ^ old.Keys;
        if ((changed & HudKeys.W) != 0) sink.Class("STKeyW", "STDown", (Keys & HudKeys.W) != 0);
        if ((changed & HudKeys.A) != 0) sink.Class("STKeyA", "STDown", (Keys & HudKeys.A) != 0);
        if ((changed & HudKeys.S) != 0) sink.Class("STKeyS", "STDown", (Keys & HudKeys.S) != 0);
        if ((changed & HudKeys.D) != 0) sink.Class("STKeyD", "STDown", (Keys & HudKeys.D) != 0);
        if ((changed & HudKeys.Jump) != 0) sink.Class("STKeyJ", "STDown", (Keys & HudKeys.Jump) != 0);
        if ((changed & HudKeys.Duck) != 0) sink.Class("STKeyC", "STDown", (Keys & HudKeys.Duck) != 0);
    }

    private bool BoardVisible => ShowHud && !HideBoard;
    private bool GapVisible => BoardVisible && GapTicks > 0;
    private bool SpeedVisible => ShowHud && ShowSpeed;
    private bool SyncVisible => ShowHud && ShowSync && !IsReplay;
    private bool ClockVisible => ShowHud && !string.IsNullOrEmpty(Time);
    private bool WatchVisible => ShowHud && !string.IsNullOrEmpty(Viewers);
}
