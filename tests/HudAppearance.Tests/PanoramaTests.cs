using System.Text.RegularExpressions;
using System.Xml.Linq;
using SharpTimer;

internal static class PanoramaTests
{
    // A duplicate write in one update is also a failure.
    private sealed class Capture : IPanoramaSink
    {
        public readonly Dictionary<(string Panel, string Variable), string> Texts = [];
        public readonly Dictionary<(string Panel, string Name), bool> Classes = [];
        public void Text(string panel, string variable, string value) => Texts.Add((panel, variable), value);
        public void Class(string panel, string name, bool enabled) => Classes.Add((panel, name), enabled);
    }

    private static Capture Send(PanoramaFrame current, PanoramaFrame? previous = null)
    {
        var sink = new Capture();
        current.SendChanges(sink, previous);
        return sink;
    }

    public static void Run(Action<bool, string> check)
    {
        var frame = new PanoramaFrame(true, true, true, true, false, PanoramaFrame.Heading("Standard"), "2:21.000", "3:31.000",
            "44/728", "728", "287", "88.8%", "0:47.250", "小明\nAlex", HudKeys.W | HudKeys.Jump, 211 * 64, 141 * 64);
        var first = Send(frame);
        CheckLayout(first, check);
        check(first.Texts[("STMode", "mode")] == "BZ Timer" && PanoramaFrame.Heading("标准") == "BZ Timer" &&
            PanoramaFrame.Heading("Practice") == "Practice", "Only the standard heading changes to BZ Timer");
        check(first.Texts[("STBest", "pb")] == "3:31.000" && first.Texts[("STBestGap", "pbgap")] == "[+1:10.000]",
            "The PB and its positive gap are distinct labels");
        foreach (var (pb, sr) in new[] { (0, 64), (64, 0), (64, 64), (63, 64), (0, 0) })
        {
            var cleared = Send(frame with { BestTicks = pb, RecordTicks = sr }, frame);
            check(cleared.Texts[("STBestGap", "pbgap")] == "" && !cleared.Classes[("STBestGap", "STOn")],
                $"Clear the previous gap for PB {pb} and SR {sr}");
        }
        var oneTick = Send(frame with { RecordTicks = frame.BestTicks - 1 }, frame);
        check(oneTick.Texts[("STBestGap", "pbgap")] == "[+0:00.016]" && oneTick.Texts.Count == 1,
            "An SR change updates a one-tick gap without rewriting the PB");
        var hour = Send(frame with { BestTicks = frame.RecordTicks + 3601 * 64 }, frame);
        check(hour.Texts[("STBestGap", "pbgap")] == "[+1:00:01.000]", "Hour gaps retain the hour component");

        var keys = new Dictionary<string, HudKeys>
        {
            ["STKeyW"] = HudKeys.W, ["STKeyA"] = HudKeys.A, ["STKeyS"] = HudKeys.S,
            ["STKeyD"] = HudKeys.D, ["STKeyJ"] = HudKeys.Jump, ["STKeyC"] = HudKeys.Duck
        };
        check(keys.All(k => first.Classes[(k.Key, "STDown")] == frame.Keys.HasFlag(k.Value)),
            "A new viewer receives all six pressed and released states");
        check(first.Classes.Where(c => c.Key.Name == "STOn").All(c => c.Value),
            "All requested panels are visible on the first update");
        var same = Send(frame, frame);
        check(same.Texts.Count == 0 && same.Classes.Count == 0, "Identical frames generate no updates");
        foreach (var (id, key) in keys)
        {
            var delta = Send(frame with { Keys = frame.Keys ^ key }, frame);
            check(delta.Texts.Count == 0 && delta.Classes.Count == 1 &&
                delta.Classes[(id, "STDown")] == !frame.Keys.HasFlag(key), $"Only {id} changes when toggled");
        }

        var off = Send(default, frame);
        check(off.Texts.Count == 0 && off.Classes.Count == 8 &&
            off.Classes.All(c => c.Key.Name == "STOn" && !c.Value), "Hiding clears all visible groups");
        var hidden = frame with { ShowHud = false, ShowKeys = false };
        var changed = hidden with { Speed = "101", Keys = HudKeys.Duck, Viewers = "甲" };
        var quiet = Send(changed, hidden);
        check(quiet.Texts.Count == 0 && quiet.Classes.Count == 0, "Hidden input and text changes are silent");
        var restored = Send(changed with { ShowHud = true, ShowKeys = true }, changed);
        check(restored.Texts.Count == first.Texts.Count && restored.Texts[("STSpeed", "speed")] == "101" &&
            restored.Texts[("STViewers", "viewers")] == "甲" &&
            keys.All(k => restored.Classes[(k.Key, "STDown")] == (k.Value == HudKeys.Duck)),
            "Showing the HUD again resends current values and resets stale key highlights");
        var keysOnly = Send(frame with { ShowHud = false });
        check(keysOnly.Texts.Count == 0 && keysOnly.Classes[("STKeys", "STOn")] &&
            !keysOnly.Classes[("STBoard", "STOn")] && keysOnly.Classes[("STKeyW", "STDown")],
            "The key display works independently of the timer HUD");
        var speedOff = Send(frame with { ShowSpeed = false }, frame);
        check(speedOff.Classes.Count == 2 && !speedOff.Classes[("STSpeed", "STOn")] &&
            !speedOff.Classes[("STPre", "STOn")], "The speed switch controls speed and takeoff speed together");

        var noBoard = frame with { HideBoard = true };
        var noBoardFirst = Send(noBoard);
        var readoutPanels = new HashSet<string> { "STSpeed", "STPre", "STSync", "STClock", "STViewers" };
        check(noBoardFirst.Texts.Count == readoutPanels.Count &&
            noBoardFirst.Texts.All(entry => readoutPanels.Contains(entry.Key.Panel) && entry.Value == first.Texts[entry.Key]) &&
            noBoardFirst.Classes.Count == first.Classes.Count - 1 &&
            first.Classes.Where(entry => entry.Key.Name != "STReplay").All(entry =>
                noBoardFirst.Classes[entry.Key] == (entry.Key.Panel is "STBoard" or "STBestGap" ? false : entry.Value)),
            "HUD mode 2 collapses the record board and retains the clock, movement metrics, keys and viewers");
        var hideBoard = Send(noBoard, frame);
        check(hideBoard.Classes.Count == 2 && hideBoard.Texts.Count == 0 &&
            !hideBoard.Classes[("STBoard", "STOn")] && !hideBoard.Classes[("STBestGap", "STOn")],
            "Switching to HUD mode 2 collapses the board and its PB gap");
        var newBoard = noBoard with { Mode = "Practice", ServerRecord = "2:03.000", Best = "2:31.000", Rank = "1/728",
            BestTicks = 151 * 64, RecordTicks = 123 * 64 };
        var quietBoard = Send(newBoard, noBoard);
        check(quietBoard.Texts.Count == 0 && quietBoard.Classes.Count == 0, "Hidden board values do not generate updates");
        var restoredBoard = Send(newBoard with { HideBoard = false }, newBoard);
        check(restoredBoard.Classes[("STBoard", "STOn")] && !restoredBoard.Classes[("STBoard", "STReplay")] &&
            restoredBoard.Classes[("STBestGap", "STOn")] && restoredBoard.Texts.Count == first.Texts.Count - readoutPanels.Count &&
            restoredBoard.Texts[("STMode", "mode")] == newBoard.Mode &&
            restoredBoard.Texts[("STRecord", "sr")] == newBoard.ServerRecord &&
            restoredBoard.Texts[("STBest", "pb")] == newBoard.Best &&
            restoredBoard.Texts[("STBestGap", "pbgap")] == "[+0:28.000]" &&
            restoredBoard.Texts[("STRank", "rank")] == newBoard.Rank,
            "Returning to normal mode redraws the current record board");

        var progress = HudAppearance.FormatReplayProgress(50, 100);
        var replay = frame with { IsReplay = true, Best = "Alex", Rank = progress.Frames, ReplayPercent = progress.Percent };
        var enter = Send(replay, frame);
        var hiddenReplay = replay with { HideBoard = true, Time = "0:12.000", Viewers = "Sam" };
        var enterHiddenReplay = Send(hiddenReplay, noBoard);
        check(enterHiddenReplay.Texts.Count == 2 && enterHiddenReplay.Texts[("STClock", "time")] == hiddenReplay.Time &&
            enterHiddenReplay.Texts[("STViewers", "viewers")] == hiddenReplay.Viewers &&
            enterHiddenReplay.Classes.Count == 1 && !enterHiddenReplay.Classes[("STSync", "STOn")],
            "Entering replay in HUD mode 2 updates the clock and viewers while the board stays collapsed");
        var restoredReplay = Send(hiddenReplay with { HideBoard = false }, hiddenReplay);
        check(restoredReplay.Classes[("STBoard", "STOn")] && restoredReplay.Classes[("STBoard", "STReplay")] &&
            restoredReplay.Texts[("STRankLabel", "ranklabel")] == "进度" &&
            restoredReplay.Texts[("STRank", "rank")] == progress.Frames &&
            restoredReplay.Texts[("STPercent", "percent")] == progress.Percent,
            "Showing the board during playback restores the current replay progress");
        check(enter.Texts[("STBestLabel", "bestlabel")] == "回放" && enter.Texts[("STRankLabel", "ranklabel")] == "进度" &&
            enter.Texts[("STBest", "pb")] == replay.Best && enter.Classes[("STBoard", "STReplay")] &&
            enter.Texts[("STPercent", "percent")] == "50.0%" && enter.Texts[("STRank", "rank")] == "[50/100]" &&
            !enter.Classes[("STSync", "STOn")], "Replay replaces PB and rank with playback information and hides sync");
        check(HudAppearance.FormatReplayProgress(0, 0) == ("0.0%", "[0/0]"), "An empty replay has zero progress");
        check(HudAppearance.FormatReplayProgress(1455, 4813) == ("30.2%", "[1455/4813]"), "Show tenths before bracketed frames");
        check(HudAppearance.FormatReplayProgress(9999, 10000) == ("99.9%", "[9999/10000]"), "Playback never shows 100% early");
        check(HudAppearance.FormatReplayProgress(100, 100) == ("100.0%", "[100/100]"), "Completion shows 100.0%");
        var start = HudAppearance.FormatReplayProgress(0, 100);
        var restart = Send(replay with { Rank = start.Frames, ReplayPercent = start.Percent }, replay);
        check(restart.Texts.Count == 2 && restart.Texts[("STPercent", "percent")] == "0.0%" &&
            restart.Texts[("STRank", "rank")] == "[0/100]", "Looping back resets both progress labels");
        var next = Send(replay with { Rank = "[5001/10000]" }, replay with { Rank = "[5000/10000]" });
        check(next.Texts.Count == 1 && next.Texts[("STRank", "rank")] == "[5001/10000]",
            "Unchanged percentage does not require a second update");
        var leave = Send(frame, replay);
        check(!leave.Classes[("STBoard", "STReplay")] && leave.Texts[("STPercent", "percent")] == "" &&
            leave.Texts[("STRank", "rank")] == frame.Rank, "Leaving replay restores the normal rank and colors");
        check(enter.Texts[("STBestGap", "pbgap")] == "" && !enter.Classes[("STBestGap", "STOn")] &&
            leave.Texts[("STBestGap", "pbgap")] == "[+1:10.000]" && leave.Classes[("STBestGap", "STOn")],
            "Replay hides the gap and leaving replay restores it");
        check(leave.Texts[("STBestLabel", "bestlabel")] == "PB" && leave.Texts[("STRankLabel", "ranklabel")] == "排名" &&
            leave.Classes[("STSync", "STOn")], "Leaving replay restores labels and sync");

        var empty = frame with { Viewers = "", Time = "" };
        var clear = Send(empty, frame);
        check(!clear.Classes[("STWatch", "STOn")] && !clear.Classes[("STClock", "STOn")] &&
            clear.Texts[("STViewers", "viewers")] == "" && clear.Texts[("STClock", "time")] == "",
            "No viewers or running timer leaves neither a visible box nor stale text");
        var populated = Send(frame, empty);
        check(populated.Classes[("STWatch", "STOn")] && populated.Classes[("STClock", "STOn")] &&
            populated.Texts[("STViewers", "viewers")] == frame.Viewers, "The watcher list preserves separate lines");
        var swap = Send(frame with { Viewers = "Alex" }, frame);
        check(swap.Classes.Count == 0 && swap.Texts.Count == 1 && swap.Texts[("STViewers", "viewers")] == "Alex",
            "Changes to a populated list only update its text");
        check(PanoramaFrame.FormatName(null) == "—" && PanoramaFrame.FormatName(" \n\u202e\u2069 ") == "—",
            "Blank names and names composed of formatting controls use a placeholder");
        check(PanoramaFrame.FormatName(" 甲\r\n乙\t\u202e丙\u2066丁 ") == "甲乙丙丁",
            "Player names cannot create extra viewer rows or override direction");
        string limit = new('a', 18);
        check(PanoramaFrame.FormatName(limit) == limit && PanoramaFrame.FormatName(limit + "b") == limit + "…",
            "Truncation adds an ellipsis only beyond the name limit");
        check(PanoramaFrame.FormatName(limit[..17] + "🙂") == limit[..17] + "…" &&
            PanoramaFrame.FormatName(limit[..16] + "🙂x") == limit[..16] + "🙂…", "Truncation never splits a surrogate pair");
    }

    private static void CheckLayout(Capture first, Action<bool, string> check)
    {
        string xmlPath = Path.ChangeExtension(PanoramaFrame.Layout, ".xml");
        var xml = XDocument.Load(Path.Combine(AppContext.BaseDirectory, xmlPath));
        var canvas = xml.Root!.Element("Panel")!;
        check(PanoramaFrame.Layout == "panorama/layout/custom_game/sharptimer_hud.vxml_c",
            "The dynamic HUD entity uses the compiled layout path in the Workshop VPK");
        check(canvas.DescendantsAndSelf().All(element => (string?)element.Attribute("hittest") == "false" &&
            element.Attributes().All(a => a.Name.LocalName is "id" or "class" or "hittest" ||
                (element.Name == "Label" && a.Name == "text"))),
            "The overlay does not consume player input");
        var panels = canvas.Descendants().Where(e => e.Attribute("id") != null).ToDictionary(e => (string)e.Attribute("id")!);
        var bindings = canvas.Descendants("Label").Where(e => ((string?)e.Attribute("text"))?.StartsWith("{s:") == true)
            .Select(e => (e.Attribute("id")!.Value, e.Attribute("text")!.Value)).ToHashSet();
        check(bindings.Count == 13 && bindings.SetEquals(first.Texts.Keys.Select(k => (k.Panel, "{s:" + k.Variable + "}"))),
            "Every dialog variable has exactly one matching client label and server write");
        check(!xml.Descendants().Attributes().Any(a => Regex.IsMatch(a.Value,
            @"(?i)checkpoint|teleport|存点|传送|检查点|(?:^|\b|ST)(?:CP|TP)\b")), "No CP or TP counters appear in the HUD");

        const string prefix = "file://{resources}/";
        string include = (string)xml.Descendants("include").Single().Attribute("src")!;
        check(include.StartsWith(prefix, StringComparison.Ordinal), "The stylesheet uses the Panorama resource path");
        string css = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "panorama", include[prefix.Length..]));
        check(panels["STPercent"].ElementsAfterSelf().First() == panels["STRank"] &&
            Regex.IsMatch(css, @"\.STRow \.STPercent\s*\{[^}]*visibility:\s*collapse[^}]*color:\s*#99ebb0") &&
            Regex.IsMatch(css, @"\.STBoard\.STReplay \.STPercent\s*\{[^}]*visibility:\s*visible") &&
            Regex.IsMatch(css, @"\.STBoard\.STReplay \.STRankValue\s*\{[^}]*color:\s*#ff6969"),
            "Replay shows a green percentage before red frames without changing normal ranks");
        check(panels["STBest"].ElementsAfterSelf().First() == panels["STBestGap"] &&
            Regex.IsMatch(css, @"\.STBestGap\s*\{[^}]*color:\s*#ff6969"), "The red gap immediately follows PB");
        check(Regex.IsMatch(css, @"\.STClock\s*\{[^}]*margin-top:\s*66\.6%") &&
            Regex.IsMatch(css, @"\.STReadout\s*\{[^}]*margin-top:\s*55%"), "Clock and speed stay above the center menu");
        check(Regex.IsMatch(css, @"\.STKeys\s*\{[^}]*horizontal-align:\s*center;[^}]*vertical-align:\s*bottom;[^}]*margin-bottom:\s*8\.4%") &&
            Regex.IsMatch(css, @"\.STKey\s*\{[^}]*height:\s*26px;[^}]*margin:\s*2px 3px;") &&
            panels["STKeys"].Elements("Panel").Count() == 2, "Compact key rows sit above the team emblem");
        check(Regex.IsMatch(css, @"\.STOptional\s*\{[^}]*visibility:\s*collapse") &&
            Regex.IsMatch(css, @"\.STOptional\.STOn\s*\{[^}]*visibility:\s*visible") &&
            Regex.IsMatch(css, @"\.STKey\.STDown\s*\{[^}]*background-color:"), "Visibility and key highlights have CSS rules");
        foreach (var (name, baseClass, count) in new[] { ("STOn", "STOptional", 8), ("STDown", "STKey", 6) })
        {
            var targets = panels.Where(p => ((string?)p.Value.Attribute("class"))?.Split(' ').Contains(baseClass) == true)
                .Select(p => p.Key).ToHashSet();
            check(targets.Count == count && targets.SetEquals(first.Classes.Keys.Where(k => k.Name == name).Select(k => k.Panel)),
                $"All {baseClass} panels receive the matching {name} state");
        }
    }
}
