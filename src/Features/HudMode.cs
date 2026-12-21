using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Entities.Constants;
using CounterStrikeSharp.API.Modules.Utils;
using FixVectorLeak;

namespace SharpTimer;

public partial class SharpTimer
{
    private void SetHudMode(int mode)
    {
        hudMode = mode;
        if (mode != 0) return;
        ResetHudWatchers();
        ClearHudForAllPlayers();
    }

    private void ClearHudForAllPlayers()
    {
        foreach (var player in Utilities.GetPlayers())
            if (player.IsValid && !player.IsBot && !player.IsHLTV) HideHud(player);
    }

    private void InitializeHudOnlyPlayer(CCSPlayerController player)
    {
        if (!player.IsValid || player.IsBot || player.IsHLTV) return;
        int slot = player.Slot;
        if (connectedPlayers.TryGetValue(slot, out var previous) && previous.IsValid &&
            previous.Handle == player.Handle && playerTimers.ContainsKey(slot)) return;

        RemovePlayerState(slot);
        connectedPlayers[slot] = new CCSPlayerController(player.Handle);
        playerTimers[slot] = new PlayerTimerInfo { Mode = GetModeName(defaultMode), TicksInAir = 0 };
    }

    private void HudOnlyOnTick(int currentTick)
    {
        currentMapName = Server.MapName;
        bool updateHud = currentTick % (64 / hudTickrate) == 0;
        var players = Utilities.GetPlayers();
        foreach (var player in players)
        {
            if (!player.IsValid || player.IsBot || player.IsHLTV) continue;
            InitializeHudOnlyPlayer(player);
            if (player.PawnIsAlive && player.PlayerPawn?.Value is { IsValid: true } pawn)
                specTargets[pawn.EntityHandle.Index] = player;
        }

        if (updateHud)
        {
            RefreshHudWatchers(currentTick);
            if (_usePanorama) PreparePanorama(currentTick);
        }
        foreach (var player in players)
        {
            if (!player.IsValid || player.IsBot || player.IsHLTV ||
                !playerTimers.TryGetValue(player.Slot, out var timer)) continue;

            if (updateHud && hudMode == 1) RefreshHudOnlyRecords(player, timer);
            if (!player.PawnIsAlive || (CsTeam)player.TeamNum == CsTeam.Spectator)
            {
                if (updateHud) SpectatorOnTick(player);
                continue;
            }

            if (player.PlayerPawn?.Value is not { IsValid: true } pawn)
            {
                if (updateHud) HideHud(player);
                continue;
            }
            timer.MovementService = pawn.MovementServices?.As<CCSPlayer_MovementServices>();
            if (StrafeHudEnabled) OnSyncTick(player, player.Buttons, pawn.EyeAngles);
            UpdateHudTakeoffSpeed(timer, pawn.Flags, pawn.AbsVelocity.ToVector_t());
            if (!updateHud) continue;
            RenderHud(timer, player, player);
            if (timer.MovementService is { } movement) movement.LegacyJump.OldJumpPressed = false;
        }
    }
    private static void UpdateHudTakeoffSpeed(PlayerTimerInfo timer, uint flags, Vector_t velocity)
    {
        bool onGround = ((PlayerFlags)flags & PlayerFlags.FL_ONGROUND) != 0;
        timer.TicksInAir = onGround ? 0 : timer.TicksInAir.GetValueOrDefault() + 1;
        if (timer.TicksInAir == 1)
            timer.PreSpeed = FormattableString.Invariant($"{velocity.X} {velocity.Y} {velocity.Z}");
    }
}
