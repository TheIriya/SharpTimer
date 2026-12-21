using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Extensions;
using CounterStrikeSharp.API.Modules.Utils;

namespace SharpTimer;

public partial class SharpTimer
{
    // Opt in only after clients have the layout mounted. The server cannot detect a missing client addon.
    private bool _usePanorama;
    private CCSCustomHudLayout? _panorama;
    private readonly Dictionary<int, PanoramaFrame> _lastHud = [];
    private readonly Dictionary<int, string> _watchers = [];
    private int _nextWatchUpdate;
    private int _retryPanoramaAt;

    [ConsoleCommand("sharptimer_panorama_hud", "Use the HUD Workshop addon (1) or center HTML (0).")]
    [CommandHelper(whoCanExecute: CommandUsage.SERVER_ONLY)]
    public void SharpTimerPanoramaHud(CCSPlayerController? player, CommandInfo command)
    {
        if (player != null) return;
        string value = command.ArgString.Trim();
        if (value.Length != 0)
        {
            if (value is not ("0" or "1") && !bool.TryParse(value, out _))
            {
                command.ReplyToCommand("Usage: sharptimer_panorama_hud <0|1|false|true>");
                return;
            }
            _usePanorama = value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase);
            ResetPanorama();
        }
        command.ReplyToCommand(_usePanorama
            ? "SharpTimer Panorama enabled. Clients must mount the HUD addon."
            : "SharpTimer center HTML enabled.");
    }

    private readonly struct PlayerHudSink(CCSCustomHudLayout layout, CCSPlayerController viewer) : IPanoramaSink
    {
        public void Text(string panel, string variable, string value) =>
            layout.SetDialogVariableStringForPlayer(viewer, panel, variable, value);
        public void Class(string panel, string name, bool enabled) =>
            layout.SetHasClassForPlayer(viewer, panel, name, enabled);
    }

    private void ResetPanorama()
    {
        var old = _panorama;
        _panorama = null;
        _lastHud.Clear();
        _retryPanoramaAt = 0;
        try { if (old is { IsValid: true }) old.Remove(); }
        catch (Exception ex) { Utils.LogError($"Panorama cleanup: {ex.Message}"); }
    }

    private void ResetHudWatchers()
    {
        _watchers.Clear();
        _nextWatchUpdate = 0;
    }

    private void RefreshHudWatchers(int tick)
    {
        if (tick < _nextWatchUpdate) return;
        _nextWatchUpdate = tick + 16;
        _watchers.Clear();

        foreach (var spectator in connectedPlayers.Values)
        {
            if (!spectator.IsValid || spectator.IsBot || spectator.IsHLTV ||
                (spectator.PawnIsAlive && spectator.Team != CsTeam.Spectator) ||
                spectator.Pawn?.Value is not { IsValid: true } observerPawn) continue;

            var targetIndex = observerPawn.ObserverServices?.ObserverTarget.Index;
            if (targetIndex == null || !specTargets.TryGetValue(targetIndex.Value, out var target) ||
                !target.IsValid || target.Slot == spectator.Slot || !target.PawnIsAlive ||
                target.PlayerPawn?.Value is not { IsValid: true } targetPawn ||
                targetPawn.EntityHandle.Index != targetIndex.Value) continue;

            string name = PanoramaFrame.FormatName(spectator.PlayerName);
            string previous = _watchers.GetValueOrDefault(target.Slot, "");
            if (previous.Count(c => c == '\n') < 5)
                _watchers[target.Slot] = previous.Length == 0 ? name : $"{previous}\n{name}";
        }
    }

    private void PreparePanorama(int tick)
    {
        if (!_usePanorama || tick < _retryPanoramaAt) return;
        try
        {
            if (_panorama is not { IsValid: true })
            {
                ResetPanorama();
                _panorama = Utilities.CreateEntityByName<CCSCustomHudLayout>("custom_hud_layout")
                    ?? throw new InvalidOperationException("Could not create custom_hud_layout.");
                using var kv = new CEntityKeyValues();
                kv.SetString("layout", PanoramaFrame.Layout);
                kv.SetVector("origin", 0, 0, 0);
                // SharpTimer explicitly routes the target's HUD to the spectator's slot.
                kv.SetBool("observable", false);
                _panorama.DispatchSpawn(kv);
            }
        }
        catch (Exception ex) { PanoramaFailed(ex); }
    }

    private void PanoramaFailed(Exception ex)
    {
        ResetPanorama();
        _retryPanoramaAt = Server.TickCount + 64 * 15;
        Utils.LogError($"Panorama unavailable, using center HUD for 15 seconds: {ex.Message}");
    }

    private bool SendPanorama(CCSPlayerController viewer, in PanoramaFrame frame)
    {
        try
        {
            int slot = viewer.Slot;
            if (_panorama is not { IsValid: true } layout || !viewer.IsValid || viewer.IsBot || viewer.IsHLTV ||
                slot < 0 || slot >= layout.PlayerLayoutStates.Count) return false;
            bool initialized = _lastHud.TryGetValue(slot, out var previous);
            frame.SendChanges(new PlayerHudSink(layout, viewer), initialized ? previous : null);
            _lastHud[slot] = frame;
            return true;
        }
        catch (Exception ex)
        {
            PanoramaFailed(ex);
            return false;
        }
    }

    private void HideHud(CCSPlayerController viewer)
    {
        HidePanorama(viewer);
        if (viewer.IsValid && !viewer.IsBot && !viewer.IsHLTV)
            viewer.PrintToCenterHtml(" ");
    }

    private void HidePanorama(CCSPlayerController viewer)
    {
        // A new occupant of a slot can inherit overrides from the previous player.
        if (_panorama != null && (!_lastHud.TryGetValue(viewer.Slot, out var previous) ||
            previous.ShowHud || previous.ShowKeys))
            SendPanorama(viewer, default);
    }

    private static HudKeys ReadHudKeys(PlayerButtons buttons, bool jumped)
    {
        HudKeys keys = HudKeys.None;
        if ((buttons & PlayerButtons.Forward) != 0) keys |= HudKeys.W;
        if ((buttons & PlayerButtons.Moveleft) != 0) keys |= HudKeys.A;
        if ((buttons & PlayerButtons.Back) != 0) keys |= HudKeys.S;
        if ((buttons & PlayerButtons.Moveright) != 0) keys |= HudKeys.D;
        if ((buttons & PlayerButtons.Duck) != 0) keys |= HudKeys.Duck;
        if (jumped || (buttons & PlayerButtons.Jump) != 0) keys |= HudKeys.Jump;
        return keys;
    }
}
