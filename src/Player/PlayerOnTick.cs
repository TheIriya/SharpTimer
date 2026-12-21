/*
Copyright (C) 2024 Dea Brcka

This program is free software: you can redistribute it and/or modify
it under the terms of the GNU General Public License as published by
the Free Software Foundation, either version 3 of the License, or
(at your option) any later version.
This program is distributed in the hope that it will be useful,
but WITHOUT ANY WARRANTY; without even the implied warranty of
MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
GNU General Public License for more details.
You should have received a copy of the GNU General Public License
along with this program.  If not, see <https://www.gnu.org/licenses/>.
*/

using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Translations;
using CounterStrikeSharp.API.Modules.Entities.Constants;
using CounterStrikeSharp.API.Modules.Utils;
using FixVectorLeak;
using System.Numerics;

namespace SharpTimer
{
    public partial class SharpTimer
    {
        public void PlayerOnTick()
        {
            try
            {
                int currentTick = Server.TickCount;

                if (!IsEnabled)
                {
                    if (hudMode != 0) HudOnlyOnTick(currentTick);
                    return;
                }

                UpdateGameRestartFlag();
                bool updateHud = currentTick % (64 / hudTickrate) == 0;
                if (updateHud && hudMode != 0)
                {
                    if (_usePanorama) PreparePanorama(currentTick);
                    RefreshHudWatchers(currentTick);
                }

                foreach (CCSPlayerController player in connectedPlayers.Values)
                {
                    if (player == null || !player.IsValid) continue;

                    if (player.IsBot)
                    {
                        if (player.Slot == replayBotSlot) ReplayBotOnTick(player);
                        continue;
                    }

                    int slot = player.Slot;
                    string playerName = player.PlayerName;
                    string steamID = player.SteamID.ToString();

                    if ((CsTeam)player.TeamNum == CsTeam.Spectator || !player.PawnIsAlive)
                    {
                        if (updateHud) SpectatorOnTick(player);
                        continue;
                    }

                    if (playerTimers.TryGetValue(slot, out PlayerTimerInfo? playerTimer))
                    {
                        if (playerTimer.IsAddingStartZone || playerTimer.IsAddingEndZone || playerTimer.IsAddingBonusStartZone || playerTimer.IsAddingBonusEndZone)
                        {
                            HidePanorama(player);
                            OnTickZoneTool(player);
                            continue;
                        }

                        if (!IsAllowedPlayer(player))
                        {
                            HidePanorama(player);
                            InvalidateTimer(player);
                            continue;
                        }

                        var playerPawn = player.PlayerPawn?.Value;
                        if (playerPawn == null)
                        {
                            HidePanorama(player);
                            continue;
                        }

                        PlayerButtons? playerButtons = player.Buttons;
                        Vector_t playerSpeed = playerPawn.AbsVelocity.ToVector_t();
                        bool isTimerBlocked = playerTimer.IsTimerBlocked;

                        /* afk */
                        if (connectedAFKPlayers.ContainsKey(player.Slot))
                        {
                            if (!playerSpeed.IsZero())
                            {
                                connectedAFKPlayers.Remove(player.Slot);
                                playerTimer.AFKWarned = false;
                                playerTimer.AFKTicks = 0;
                            }
                            else
                            {
                                HidePanorama(player);
                                continue;
                            }
                        }

                        if (playerTimer.AFKTicks >= afkSeconds*48 && !playerTimer.AFKWarned && afkWarning)
                        {
                            Utils.PrintToChat(player, $"{Localizer.ForPlayer(player!, "afk_message")}");
                            playerTimer.AFKWarned = true;
                        }
                            
                        if (playerTimer.AFKTicks >= afkSeconds*64)
                            connectedAFKPlayers[player.Slot] = connectedPlayers[player.Slot];

                        if (playerSpeed.IsZero())
                            playerTimer.AFKTicks++;
                        else
                            playerTimer.AFKTicks = 0;
                        /* afk */

                        /* timer counting */
                        bool isTimerRunning = playerTimer.IsTimerRunning;
                        bool isBonusTimerRunning = playerTimer.IsBonusTimerRunning;

                        if (isTimerRunning)
                        {
                            playerTimer.TimerTicks++;

                            if (useStageTriggers)
                                playerTimer.StageTicks++;
                        }
                        else if (isBonusTimerRunning)
                        {
                            playerTimer.BonusTimerTicks++;
                        }
                        /* timer counting */

                        // remove jumping in startzone
                        if (!startzoneJumping && playerTimer.inStartzone)
                        {
                            if ((playerButtons & PlayerButtons.Jump) != 0 || playerTimer.MovementService?.LegacyJump.OldJumpPressed == true)
                                playerPawn.AbsVelocity.Z = 0f;
                        }

                        /* single startzone jump */
                        if (startzoneSingleJumpEnabled && !playerTimer.IsTimerBlocked)
                        {
                            bool wasOnGround = playerTimer.WasOnGroundLastTick;
                            playerTimer.WasOnGroundLastTick = playerPawn.GroundEntity.IsValid;
                            
                            if ((playerTimer.inStartzone || playerTimer.CurrentZoneInfo.InBonusStartZone) && playerTimer.StartZoneJumps >= 1 &&
                                playerPawn.AbsVelocity.IsZero())
                                playerTimer.StartZoneJumps = 0;

                            if ((playerTimer.inStartzone || playerTimer.CurrentZoneInfo.InBonusStartZone) && !wasOnGround && playerPawn.GroundEntity.IsValid)
                                playerTimer.StartZoneJumps++;

                            if (playerTimer.StartZoneJumps == 1 && !wasOnGround)
                            {
                                playerPawn.AbsVelocity.X = 0;
                                playerPawn.AbsVelocity.Y = 0;
                            }
                        }
                        /* single startzone jump */

                        /* hide weapons */
                        bool hasWeapons = playerPawn.WeaponServices?.MyWeapons?.Count > 0;
                        if (playerTimer.HideWeapon)
                        {
                            if (hasWeapons)
                            {
                                player.RemoveWeapons();
                                playerTimer.GivenWeapon = false;
                            }
                        }
                        else
                        {
                            if (giveDefaultWeapons && !hasWeapons && !playerTimer.GivenWeapon)
                            {
                                if (player.TeamT())
                                {
                                    player.RemoveWeapons();
                                    player.GiveNamedItem("weapon_knife_t");
                                    player.GiveNamedItem("weapon_glock");
                                }
                                else if (player.TeamCT())
                                {
                                    player.RemoveWeapons();
                                    player.GiveNamedItem("weapon_knife");
                                    player.GiveNamedItem("weapon_usp_silencer");
                                }

                                playerTimer.GivenWeapon = true;
                            }
                        }
                        /* hide weapons */

                        /* styles */
                        if (playerTimer.currentStyle.Equals(4)) //check if 400vel
                            SetVelocity(player, playerPawn.AbsVelocity.ToVector_t(), 400);

                        if (playerTimer.currentStyle.Equals(10) && !playerPawn.GroundEntity.IsValid && currentTick % 2 != 0) //check if ff
                            IncreaseVelocity(player);

                        if (playerTimer.changedStyle)
                        {
                            _ = RunEnabled(async () => await AwaitEnabled(RankCommandHandler(player, steamID, slot, playerName, true, playerTimer.currentStyle, playerTimer.Mode)));
                            playerTimer.changedStyle = false;
                        }
                        /* styles */
                        
                        /* modes */
                        if (playerTimer.ChangedMode)
                        {
                            _ = RunEnabled(async () => await AwaitEnabled(RankCommandHandler(player, steamID, slot, playerName, true, playerTimer.currentStyle, playerTimer.Mode)));
                            playerTimer.ChangedMode = false;
                        }
                        /* modes */

                        // A zero threshold disables the bhop-block respawn and clears any pending timer.
                        if (bhopBlockTime <= 0)
                        {
                            playerTimer.IsOnBhopBlock = false;
                            playerTimer.TicksOnBhopBlock = 0;
                        }
                        else if (playerTimer.IsOnBhopBlock)
                        {
                            playerTimer.TicksOnBhopBlock++;

                            if (playerTimer.TicksOnBhopBlock > bhopBlockTime)
                                RespawnPlayer(player);
                        }

                        /* checking if player in zones */
                        if (useTriggers == false && isTimerBlocked == false)
                            CheckPlayerCoords(player, playerSpeed);

                        // idk why there is another one but replay breaks with them merged into one :D
                        if (useTriggers == true && isTimerBlocked == false && useTriggersAndFakeZones)
                            CheckPlayerCoords(player, playerSpeed);
                        /* checking if player in zones */

                        /* hud strafe sync % */
                        if (StrafeHudEnabled)
                            OnSyncTick(player, playerButtons, playerPawn.EyeAngles!);

                        // reset in startzone
                        if (StrafeHudEnabled && playerTimer.inStartzone && playerTimer.Rotation.Count > 0) 
                        { 
                            playerTimer.Sync = 100.00f;
                            playerTimer.Rotation.Clear();
                        }
                        /* hud strafe sync % */

                        if (forcePlayerSpeedEnabled)
                        {
                            string designerName = playerPawn.WeaponServices!.ActiveWeapon?.Value?.DesignerName ?? "no_knife";
                            ForcePlayerSpeed(player, designerName);
                        }

                        /* ranks */
                        if (playerTimer.IsRankPbCached == false)
                        {
                            Utils.LogDebug($"{playerName} has rank and pb null... calling handler");
                            _ = RunEnabled(async () => await AwaitEnabled(RankCommandHandler(player, steamID, slot, playerName, true, playerTimer.currentStyle, playerTimer.Mode)));

                            playerTimer.IsRankPbCached = true;
                        }

                        // attempted bugfix on rank not appearing
                        if (playerTimer.CachedMapPlacement == null && !playerTimer.IsRankPbReallyCached)
                        {
                            Utils.LogDebug($"{playerName} CachedMapPlacement is still null, calling rank handler once more");
                            playerTimer.IsRankPbReallyCached = true;
                            AddEnabledTimer(3.0f, () => { _ = RunEnabled(async () => await AwaitEnabled(RankCommandHandler(player, steamID, slot, playerName, true, playerTimer.currentStyle, playerTimer.Mode))); });
                        }
                        /* ranks */

                        if (playerTimer.IsSpecTargetCached == false || specTargets.ContainsKey(playerPawn.EntityHandle.Index) == false)
                        {
                            specTargets[playerPawn.EntityHandle.Index] = new CCSPlayerController(player.Handle);
                            playerTimer.IsSpecTargetCached = true;
                            Utils.LogDebug($"{playerName} was not in specTargets, adding...");
                        }

                        if (removeCollisionEnabled)
                        {
                            if (playerPawn.Collision.CollisionGroup != (byte)CollisionGroup.COLLISION_GROUP_DISSOLVING ||
                                playerPawn.Collision.CollisionAttribute.CollisionGroup != (byte)CollisionGroup.COLLISION_GROUP_DISSOLVING
                                )
                            {
                                Utils.LogDebug($"{playerName} has wrong collision group... RemovePlayerCollision");
                                RemovePlayerCollision(player);
                            }
                        }

                        if (removeCrouchFatigueEnabled)
                        {
                            if (playerTimer.MovementService != null && playerTimer.MovementService.DuckSpeed != 7.0f)
                                playerTimer.MovementService.DuckSpeed = 7.0f;
                        }

                        UpdateHudTakeoffSpeed(playerTimer, playerPawn.Flags, playerSpeed);

                        // replays
                        if (enableReplays)
                        {
                            int timerTicks = playerTimer.TimerTicks;
                            if (!playerTimer.IsReplaying && (timerTicks > 0 || playerTimer.BonusTimerTicks > 0) && playerTimer.IsRecordingReplay && !isTimerBlocked)
                                ReplayUpdate(player, timerTicks);

                            if (playerTimer.IsReplaying && !playerTimer.IsRecordingReplay && isTimerBlocked)
                                ReplayPlay(player);

                            else if (
                                !isTimerBlocked &&
                                (playerPawn.MoveType.HasFlag(MoveType_t.MOVETYPE_OBSERVER) || playerPawn.ActualMoveType.HasFlag(MoveType_t.MOVETYPE_OBSERVER)) &&
                                !playerPawn.MoveType.HasFlag(MoveType_t.MOVETYPE_LADDER))
                            {
                                SetMoveType(player, MoveType_t.MOVETYPE_WALK);
                            }
                        }

                        // timer hud content
                        if (!updateHud) continue;
                        RenderHud(playerTimer, player, player);
                        
                        if (playerTimer.MovementService is { } movement)
                            movement.LegacyJump.OldJumpPressed = false;
                    }
                }
            }
            catch (Exception ex)
            {
                if (ex.Message != "Invalid game event") Utils.LogError($"Error in TimerOnTick: {ex.StackTrace}");
            }
        }

        private void RenderHud(PlayerTimerInfo playerTimer, CCSPlayerController player, CCSPlayerController viewer)
        {
            if (hudMode == 0)
            {
                return;
            }

            bool showBoard = hudMode == 1;
            var appearance = playerTimer.IsReplaying ? _replayHud : _timerHud;
            PlayerReplays? replay = null;
            if (playerTimer.IsReplaying && !playerReplays.TryGetValue(player.Slot, out replay))
            {
                HidePanorama(viewer);
                return;
            }
            var playerButtons = replay == null ? player.Buttons : replay.LastPlaybackButtons.GetValueOrDefault();
            // The player's own update clears OldJumpPressed before some viewers are processed.
            if (replay == null && playerTimer.MovementService?.LegacyJump.OldJumpPressed == true)
                playerTimer.LastHudJumpTick = Server.TickCount;
            bool jumpPressed = replay == null && playerTimer.LastHudJumpTick == Server.TickCount;
            ReplayHudMetrics? replayHudMetrics = replay?.HudMetrics;
            Vector_t playerSpeed = player.PlayerPawn!.Value!.AbsVelocity.ToVector_t();
            var preferences = playerTimers[viewer.Slot];
            bool keyEnabled = keysOverlayEnabled && !preferences.HideKeys;
            bool hudEnabled = hudOverlayEnabled && !preferences.HideTimerHud;
            string watchers = _watchers.GetValueOrDefault(player.Slot, "");
            Vector3 velocity = new(playerSpeed.X, playerSpeed.Y, playerSpeed.Z);
            if (playerTimer.IsReplaying && replayHudMetrics?.LastSpeed is { } recordedSpeed)
                velocity = recordedSpeed;
            string formattedPlayerVel = HudSpeedMetrics.Format(HudSpeedMetrics.Measure(velocity, use2DSpeed));
            double preSpeed = replay != null
                ? replay.HudMetrics.TakeoffSpeed ?? 0
                : Utils.ParseVector_t(playerTimer.PreSpeed ?? "0 0 0").Length2D();
            string formattedPlayerPre = HudSpeedMetrics.Format(preSpeed);
            string time = playerTimer.IsBonusTimerRunning
                ? Utils.FormatTime(playerTimer.BonusTimerTicks)
                : replay != null
                    ? Utils.FormatTime(replay.CurrentPlaybackFrame)
                    : Utils.FormatTime(playerTimer.TimerTicks);
            int serverRecordBonus = replay?.BonusX ?? (playerTimer.IsBonusTimerRunning
                ? playerTimer.BonusStage
                : playerTimer.CurrentZoneInfo.InBonusStartZone ? playerTimer.CurrentZoneInfo.CurrentBonusNumber : 0);
            int recordStyle = replay?.Style ?? playerTimer.currentStyle;
            var serverRecordData = showBoard
                ? GetHudServerRecord(serverRecordBonus, recordStyle, playerTimer.Mode)
                : (Holder: "", Time: "", TotalPlayers: 0, Ticks: 0);
            var progress = showBoard && replay != null
                ? HudAppearance.FormatReplayProgress(replay.CurrentPlaybackFrame, replay.replayFrames.Count)
                : (Percent: "", Frames: "");
            if (_usePanorama && _panorama != null)
            {
                playerTimer.CachedBonusInfo.TryGetValue(serverRecordBonus, out var bonusRecord);
                int bestTicks = serverRecordBonus == 0 ? playerTimer.CachedPBTicks : bonusRecord?.PbTicks ?? 0;
                string? best = serverRecordBonus == 0 ? playerTimer.CachedPB?.Trim()
                    : bonusRecord is { PbTicks: > 0 } ? Utils.FormatTime(bonusRecord.PbTicks) : null;
                string? rank = serverRecordBonus == 0 ? playerTimer.CachedMapPlacement : bonusRecord?.Placement;
                string heading = PanoramaFrame.Heading(playerTimer.Mode);
                if (enableStyles && recordStyle != 0) heading += "  ·  " + GetNamedStyle(recordStyle);
                if (serverRecordBonus > 0) heading += $"  ·  Bonus {serverRecordBonus}";
                if (replay != null) heading += "  ·  回放";
                bool running = playerTimer.IsTimerRunning || playerTimer.IsBonusTimerRunning || replay != null;
                var frame = new PanoramaFrame(hudEnabled, keyEnabled, VelocityHudEnabled, StrafeHudEnabled,
                    replay != null, heading, serverRecordData.Time.Length == 0 ? "—" : serverRecordData.Time,
                    replay != null ? playerTimer.ReplayHUDString ?? "—" : string.IsNullOrEmpty(best) ? "—" : best,
                    replay != null ? progress.Frames : string.IsNullOrWhiteSpace(best) ? $"—/{serverRecordData.TotalPlayers}" : rank ?? "—",
                    formattedPlayerVel, formattedPlayerPre, FormattableString.Invariant($"{playerTimer.Sync:F1}%"),
                    running ? time : "", watchers, ReadHudKeys(playerButtons, jumpPressed),
                    bestTicks, serverRecordData.Ticks, progress.Percent, HideBoard: !showBoard);
                if (SendPanorama(viewer, frame)) return;
            }

            string mapInfo = GetMapDataLine();
            string serverRecord = serverRecordData.Holder.Length > 0
                ? $"{serverRecordData.Holder} | {serverRecordData.Time}"
                : "";
            string serverRecordTime = serverRecordData.Time;
            string info = "";
            if (showBoard)
            {
                info = playerTimer.IsReplaying
                    ? playerTimer.ReplayHUDString ?? ""
                    : serverRecordBonus != 0
                        ? playerTimer.CachedBonusInfo.TryGetValue(serverRecordBonus, out var bonusInfo)
                            ? Utils.FormatTime(bonusInfo.PbTicks)
                            : $"[{appearance.NoRecord(serverRecordData.TotalPlayers)}]"
                        : playerTimer.CachedPB ?? "";
            }
            bool hasPersonalBest = !playerTimer.IsReplaying && (serverRecordBonus != 0
                    ? playerTimer.CachedBonusInfo.TryGetValue(serverRecordBonus, out var currentBonusPb) && currentBonusPb.PbTicks > 0
                    : !string.IsNullOrWhiteSpace(playerTimer.CachedPB));
            string mode = showBoard && !playerTimer.IsReplaying ? playerTimer.Mode : "";
            string currentStyle = showBoard && !playerTimer.IsReplaying && enableStyles && playerTimer.currentStyle != 0
                ? GetNamedStyle(playerTimer.currentStyle)
                : "";
            string recordPlacement = showBoard && !playerTimer.IsReplaying ? playerTimer.CachedMapPlacement ?? "" : "";
            if (string.Equals(recordPlacement, UnrankedTitle, StringComparison.OrdinalIgnoreCase) ||
                recordPlacement.Contains("Unranked", StringComparison.OrdinalIgnoreCase))
                recordPlacement = appearance.NoRecord(serverRecordData.TotalPlayers);
            string bonus = playerTimer.CurrentZoneInfo.InBonusStartZone
                ? playerTimer.CurrentZoneInfo.CurrentBonusNumber.ToString()
                : playerTimer.IsBonusTimerRunning ? playerTimer.BonusStage.ToString() : "";
            string stage = playerTimer.CurrentMapStage != 0 && useStageTriggers
                ? $"{playerTimer.CurrentMapStage}/{stageTriggerCount}"
                : "";
            string placement = showBoard && playerTimer.IsTimerRunning ? GetPlayerPlacement(player) : "";
            var values = new Dictionary<string, string>
            {
                ["time"] = time,
                ["speed"] = formattedPlayerVel,
                ["preSpeed"] = formattedPlayerPre,
                ["sync"] = playerTimer.Sync.ToString("F2"),
                ["placement"] = placement,
                ["recordPlacement"] = recordPlacement,
                ["stage"] = stage,
                ["info"] = info,
                ["mapInfo"] = mapInfo,
                ["mode"] = mode,
                ["style"] = currentStyle,
                ["bonus"] = bonus,
                ["serverRecord"] = serverRecord,
                ["serverRecordTime"] = serverRecordTime,
                ["progress"] = showBoard && replay != null ? $"{progress.Percent} {progress.Frames}" : "",
                ["left"] = (playerButtons & PlayerButtons.Moveleft) != 0 ? appearance.Texts.Left : appearance.Texts.EmptyKey,
                ["forward"] = (playerButtons & PlayerButtons.Forward) != 0 ? appearance.Texts.Forward : appearance.Texts.EmptyKey,
                ["right"] = (playerButtons & PlayerButtons.Moveright) != 0 ? appearance.Texts.Right : appearance.Texts.EmptyKey,
                ["back"] = (playerButtons & PlayerButtons.Back) != 0 ? appearance.Texts.Back : appearance.Texts.EmptyKey,
                ["jump"] = (playerButtons & PlayerButtons.Jump) != 0 || jumpPressed ? appearance.Texts.Jump : appearance.Texts.EmptyKey,
                ["duck"] = (playerButtons & PlayerButtons.Duck) != 0 ? appearance.Texts.Duck : appearance.Texts.EmptyKey
            };
            string formattedInfo = info.Length > 0 ? appearance.Text("info", values) : "";
            formattedInfo = HudAppearance.FormatRecordSeparator(
                formattedInfo,
                serverRecordTime.Length > 0 && hasPersonalBest,
                appearance.Colors.RecordSeparator);

            var elements = new Dictionary<string, string>
            {
                ["replay"] = hudEnabled && playerTimer.IsReplaying
                    ? appearance.StyledText("replay", appearance.Text("replay", values), "replay", "replay", appearance.FontClasses.Replay)
                    : "",
                ["timer"] = hudEnabled && (playerTimer.IsTimerRunning || playerTimer.IsBonusTimerRunning)
                    ? appearance.StyledText("timer", appearance.Text(playerTimer.IsBonusTimerRunning ? "bonusTimer" : "timer", values), "timer", "timer", appearance.FontClasses.Value)
                    : "",
                ["speed"] = hudEnabled && VelocityHudEnabled
                    ? appearance.StyledText("speed", appearance.Text("speed", values), "speed", "speed", playerTimer.IsReplaying ? appearance.FontClasses.ReplayValue : appearance.FontClasses.Value)
                    : "",
                ["preSpeed"] = hudEnabled && VelocityHudEnabled
                    ? appearance.StyledText("preSpeed", appearance.Text("preSpeed", values), "preSpeed", "preSpeed", appearance.FontClasses.Info)
                    : "",
                ["sync"] = hudEnabled && StrafeHudEnabled && !playerTimer.IsReplaying
                    ? appearance.StyledText("sync", appearance.Text("sync", values), "sync", "sync", appearance.FontClasses.Sync)
                    : "",
                ["placement"] = hudEnabled && placement.Length > 0
                    ? appearance.StyledText("placement", appearance.Text("placement", values), "placement", "placement", appearance.FontClasses.Info)
                    : "",
                ["recordPlacement"] = hudEnabled && recordPlacement.Length > 0
                    ? appearance.StyledText("recordPlacement", appearance.Text("recordPlacement", values), "recordPlacement", "recordPlacement", appearance.FontClasses.Info)
                    : "",
                ["stage"] = hudEnabled && stage.Length > 0
                    ? appearance.StyledText("stage", appearance.Text("stage", values), "stage", "stage", appearance.FontClasses.Info)
                    : "",
                ["info"] = hudEnabled && info.Length > 0
                    ? appearance.StyledText("info", formattedInfo, "info", "info", appearance.FontClasses.Info)
                    : "",
                ["mapInfo"] = hudEnabled && mapInfo.Length > 0
                    ? appearance.StyledText("mapInfo", appearance.Text("mapInfo", values), "mapInfo", "mapInfo", appearance.FontClasses.Info)
                    : "",
                ["mode"] = hudEnabled && mode.Length > 0
                    ? appearance.StyledText("mode", appearance.Text("mode", values), "mode", "mode", appearance.FontClasses.Info)
                    : "",
                ["style"] = hudEnabled && currentStyle.Length > 0
                    ? appearance.StyledText("style", appearance.Text("style", values), "style", "style", appearance.FontClasses.Info)
                    : "",
                ["bonus"] = hudEnabled && showBoard && bonus.Length > 0
                    ? appearance.StyledText("bonus", appearance.Text("bonus", values), "bonus", "bonus", appearance.FontClasses.Info)
                    : "",
                ["serverRecord"] = hudEnabled && serverRecord.Length > 0
                    ? appearance.StyledText("serverRecord", appearance.Text("serverRecord", values), "serverRecord", "serverRecord", appearance.FontClasses.Info)
                    : "",
                ["serverRecordTime"] = hudEnabled && serverRecordTime.Length > 0
                    ? appearance.StyledText("serverRecordTime", appearance.Text("serverRecordTime", values), "serverRecordTime", "serverRecordTime", appearance.FontClasses.Info)
                    : "",
                ["keys"] = keyEnabled
                    ? appearance.StyledText("keys", appearance.Text("keys", values), "keys", "Keys", appearance.FontClasses.Keys)
                    : "",
                ["progress"] = hudEnabled && showBoard && replay != null
                    ? appearance.StyledText("progress", appearance.Text("progress", values).Replace(
                        progress.Percent, $"<font color='#99ebb0'>{progress.Percent}</font>", StringComparison.Ordinal),
                        "progress", "progress", appearance.FontClasses.Info)
                    : "",
                ["viewers"] = hudEnabled && watchers.Length > 0
                    ? appearance.StyledText("viewers", HudAppearance.FormatWatchers(watchers,
                        viewer.GetLanguage().TwoLetterISOLanguageName == "zh" ? "观战列表" : "Spectators"),
                        "info", "Info", appearance.FontClasses.Info)
                    : ""
            };

            string content = appearance.Render(elements, includeMovementReadouts: !showBoard);
            viewer.PrintToCenterHtml(string.IsNullOrEmpty(content) ? " " : content);
        }

        private string GetMapDataLine()
        {
            string mapInfo = "";
    
            if (MapTierHudEnabled && currentMapTier != null)
                mapInfo += $"Tier: {currentMapTier}";
    
            if (MapTypeHudEnabled && currentMapType != null)
                mapInfo += (string.IsNullOrEmpty(mapInfo) ? "" : " | ") + currentMapType;
    
            if (MapNameHudEnabled && currentMapType == null && currentMapTier == null)
                mapInfo += (string.IsNullOrEmpty(mapInfo) ? "" : " | ") + currentMapName;
    
            return mapInfo;
        }

        public void SpectatorOnTick(CCSPlayerController player)
        {
            if (hudMode == 0) return;
            try
            {
                var index = player.Pawn?.Value?.ObserverServices?.ObserverTarget.Index;
                if (index == null || !playerTimers.ContainsKey(player.Slot) ||
                    !specTargets.TryGetValue(index.Value, out var target) || !target.IsValid ||
                    !playerTimers.TryGetValue(target.Slot, out var playerTimer) ||
                    !target.PawnIsAlive || (IsEnabled && !IsAllowedPlayer(target)) ||
                    target.PlayerPawn?.Value is not { IsValid: true })
                {
                    HideHud(player);
                    return;
                }
                RenderHud(playerTimer, target, player);
            }
            catch (Exception ex)
            {
                HidePanorama(player);
                if (ex.Message != "Invalid game event") Utils.LogError($"Error in SpectatorOnTick: {ex.Message}");
            }
        }
    }
}
