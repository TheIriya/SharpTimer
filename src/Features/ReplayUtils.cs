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
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using CounterStrikeSharp.API.Modules.Entities.Constants;
using CounterStrikeSharp.API.Modules.Memory;
using System.Text.Json;
using FixVectorLeak;

namespace SharpTimer
{
    public partial class SharpTimer
    {
        private void ReplayUpdate(CCSPlayerController player, int timerTicks)
        {
            try
            {
                if (!IsAllowedPlayer(player)) return;

                // Get the player's current position and rotation
                ReplayVector currentPosition =
                    ReplayVector.GetVectorish(player.Pawn.Value!.CBodyComponent?.SceneNode?.AbsOrigin ?? new(0, 0, 0));
                ReplayVector currentSpeed = ReplayVector.GetVectorish(player.PlayerPawn.Value!.AbsVelocity);
                ReplayQAngle currentRotation = ReplayQAngle.GetQAngleish(player.PlayerPawn.Value.EyeAngles);

                var buttons = player.Buttons;
                var flags = player.Pawn.Value.Flags;
                var moveType = player.Pawn.Value.MoveType;

                var ReplayFrame = new PlayerReplays.ReplayFrames
                {
                    Position = currentPosition,
                    Rotation = currentRotation,
                    Speed = currentSpeed,
                    Buttons = buttons,
                    Flags = flags,
                    MoveType = moveType
                };

                playerReplays[player.Slot].replayFrames.Add(ReplayFrame);
            }
            catch (Exception ex)
            {
                Utils.LogError($"Error in ReplayUpdate: {ex.Message}");
            }
        }

        private void ReplayPlayback(CCSPlayerController player, int plackbackTick)
        {
            try
            {
                if (!IsAllowedPlayer(player)) return;

                if (playerTimers.TryGetValue(player.Slot, out PlayerTimerInfo? value))
                {
                    var replayFrame = playerReplays[player.Slot].replayFrames[plackbackTick];
                    var replayState = playerReplays[player.Slot];
                    if (plackbackTick == 0) replayState.HudMetrics.Reset();
                    var pawn = player.PlayerPawn.Value;
                    if (pawn == null || pawn.MovementServices == null) return;

                    // Replay bots need walk movement enabled for their locomotion
                    // animation graph; recorded transforms still drive their path.
                    var replayMoveType = player.IsBot ? MoveType_t.MOVETYPE_WALK : MoveType_t.MOVETYPE_NONE;
                    if (pawn.MoveType != replayMoveType || pawn.ActualMoveType != replayMoveType)
                        SetMoveType(player, replayMoveType);
                    value.MovementService = new CCSPlayer_MovementServices(pawn.MovementServices.Handle);
                    bool ducked = ((PlayerFlags)replayFrame.Flags & PlayerFlags.FL_DUCKING) != 0;

                    bool resetCamera = playerReplays[player.Slot].CameraContinuity.Advance(pawn.Handle, plackbackTick,
                        new(replayFrame.Position!.X, replayFrame.Position.Y, replayFrame.Position.Z),
                        new(replayFrame.Speed!.X, replayFrame.Speed.Y, replayFrame.Speed.Z));

                    pawn.Teleport(ReplayVector.ToVector(replayFrame.Position!),
                        ReplayQAngle.ToQAngle(replayFrame.Rotation!), ReplayVector.ToVector(replayFrame.Speed!));
                    // Teleport and the bot's walk movement can overwrite duck view state.
                    // Reapply it after placing the pawn so its networked eye height follows the replay frame.
                    SetReplayPosture(pawn, value.MovementService, ducked);
                    if (resetCamera)
                    {
                        // Snap across map teleports and replay loops instead of moving
                        // the spectator camera through the space between both endpoints.
                        pawn.InterpolationFrame = unchecked((byte)(pawn.InterpolationFrame + 1));
                        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_ubInterpolationFrame");
                        SnapBaseAngles.Snap(pawn, new QAngle_t(replayFrame.Rotation!.Pitch,
                            replayFrame.Rotation.Yaw, replayFrame.Rotation.Roll));
                    }
                    if (pawn.CameraServices != null)
                    {
                        pawn.CameraServices.OldPlayerZ = replayFrame.Position!.Z;
                        pawn.CameraServices.OldPlayerViewOffsetZ = ducked ? 46f : 64f;
                    }

                    // Observers read the buttons from the frame actually applied to the pawn.
                    replayState.LastPlaybackButtons = replayFrame.Buttons;
                    var playbackSpeed = replayFrame.Speed!;
                    replayState.HudMetrics.RecordFrame(
                        new(playbackSpeed.X, playbackSpeed.Y, playbackSpeed.Z),
                        ((PlayerFlags)replayFrame.Flags & PlayerFlags.FL_ONGROUND) != 0);
                    // Both HUD renderers use these inputs for the player and spectators.
                }
            }
            catch (Exception ex)
            {
                Utils.LogError($"Error in ReplayPlayback: {ex.Message}");
            }
        }

        private static void SetReplayPosture(CCSPlayerPawn pawn, CCSPlayer_MovementServices movement, bool ducked)
        {
            movement.DuckAmount = ducked ? 1f : 0f;
            movement.Ducked = ducked;
            movement.Ducking = false;
            movement.DesiresDuck = ducked;
            movement.DuckUntilOnGround = false;
            movement.DuckRootOffset = 0f;
            movement.DuckViewOffset = 0f;
            movement.UsingGroundTopologyOffset = false;
            movement.UsingGroundTopologyOffsetTransitionSmoothing = 0f;
            uint flags = ducked ? pawn.Flags | (uint)PlayerFlags.FL_DUCKING : pawn.Flags & ~(uint)PlayerFlags.FL_DUCKING;
            if (pawn.Flags != flags)
            {
                pawn.Flags = flags;
                Utilities.SetStateChanged(pawn, "CBaseEntity", "m_fFlags");
            }
            float viewHeight = ducked ? 46f : 64f;
            // m_vecViewOffset is an embedded network object, not a network leaf.
            // Mark the changed component at its schema offset, never its parent.
            if (pawn.ViewOffset.X != 0f)
            {
                pawn.ViewOffset.X = 0f;
                MarkReplayViewComponentChanged(pawn, "m_vecX");
            }
            if (pawn.ViewOffset.Y != 0f)
            {
                pawn.ViewOffset.Y = 0f;
                MarkReplayViewComponentChanged(pawn, "m_vecY");
            }
            if (pawn.ViewOffset.Z != viewHeight)
            {
                pawn.ViewOffset.Z = viewHeight;
                MarkReplayViewComponentChanged(pawn, "m_vecZ");
            }
        }

        private static void MarkReplayViewComponentChanged(CCSPlayerPawn pawn, string component) =>
            Utilities.SetStateChanged(pawn, "CBaseModelEntity", "m_vecViewOffset",
                Schema.GetSchemaOffset("CNetworkViewOffsetVector", component));

        private void ResetReplayPosture(CCSPlayerController player)
        {
            var pawn = player.PlayerPawn.Value;
            if (pawn == null || !pawn.IsValid || pawn.MovementServices == null) return;
            SetReplayPosture(pawn, new CCSPlayer_MovementServices(pawn.MovementServices.Handle), false);
            if (pawn.CameraServices != null)
                pawn.CameraServices.OldPlayerViewOffsetZ = pawn.ViewOffset.Z;
        }

        private void ReplayPlay(CCSPlayerController player)
        {
            try
            {
                int totalFrames = playerReplays[player.Slot].replayFrames.Count;

                if (totalFrames == 0) return;

                if (playerReplays[player.Slot].CurrentPlaybackFrame < 0 ||
                    playerReplays[player.Slot].CurrentPlaybackFrame >= totalFrames)
                {
                    playerReplays[player.Slot].CurrentPlaybackFrame = 0;
                    Action<CCSPlayerController?, float, bool> adjustVelocity =
                        use2DSpeed ? AdjustPlayerVelocity2D : AdjustPlayerVelocity;
                    adjustVelocity(player, 0, false);
                }

                ReplayPlayback(player, playerReplays[player.Slot].CurrentPlaybackFrame);

                playerReplays[player.Slot].CurrentPlaybackFrame++;
            }
            catch (Exception ex)
            {
                Utils.LogError($"Error in ReplayPlay: {ex.Message}");
            }
        }

        private void OnRecordingStart(CCSPlayerController player, int bonusX = 0, int style = 0)
        {
            try
            {
                playerReplays.Remove(player.Slot);
                playerReplays[player.Slot] = new PlayerReplays
                {
                    BonusX = bonusX,
                    Style = style
                };
                playerTimers[player.Slot].IsRecordingReplay = true;
            }
            catch (Exception ex)
            {
                Utils.LogError($"Error in OnRecordingStart: {ex.Message}");
            }
        }

        private void OnRecordingStop(CCSPlayerController player)
        {
            try
            {
                playerTimers[player.Slot].IsRecordingReplay = false;
                SetMoveType(player, MoveType_t.MOVETYPE_WALK);
            }
            catch (Exception ex)
            {
                Utils.LogError($"Error in OnRecordingStop: {ex.Message}");
            }
        }

        public async Task DumpReplayToJson(string steamID, int slot, int bonusX = 0,
            int style = 0, string mode = "")
        {
            await AwaitEnabled(RunEnabled(() =>
            {
                string fileName = $"{steamID}_replay.json";
                string playerReplaysDirectory;
                playerReplaysDirectory = Path.Join(gameDir, "csgo", "cfg", "SharpTimer", "PlayerReplayData",
                    bonusX == 0 ? $"{currentMapName}" : $"{currentMapName}_bonus{bonusX}", GetNamedStyle(style), mode);
                string playerReplaysPath = Path.Join(playerReplaysDirectory, fileName);

                try
                {
                    if (!Directory.Exists(playerReplaysDirectory))
                    {
                        Directory.CreateDirectory(playerReplaysDirectory);
                    }

                    if (playerReplays[slot].replayFrames.Count >= maxReplayFrames) return;

                    var indexedReplayFrames = playerReplays[slot].replayFrames
                        .Select((frame, index) => new IndexedReplayFrames { Index = index, Frame = frame })
                        .ToList();

                    RequireEnabled();
                    using (Stream stream = new FileStream(playerReplaysPath, FileMode.Create))
                    {
                        JsonSerializer.Serialize(stream, indexedReplayFrames);
                    }
                }
                catch (Exception ex)
                {
                    Utils.LogError($"Error during serialization: {ex.Message}");
                }
            }));
        }

        public async Task DumpReplayToBinary(string steamID, int playerSlot, int bonusX = 0,
            int style = 0, string mode = "")
        {
            await AwaitEnabled(RunEnabled(() =>
            {
                string fileName = $"{steamID}_replay.dat";
                string playerReplaysDirectory;
                playerReplaysDirectory = Path.Join(gameDir, "csgo", "cfg", "SharpTimer", "PlayerReplayData",
                    bonusX == 0 ? $"{currentMapName}" : $"{currentMapName}_bonus{bonusX}", GetNamedStyle(style), mode);
                string playerReplaysPath = Path.Join(playerReplaysDirectory, fileName);

                try
                {
                    if (!Directory.Exists(playerReplaysDirectory))
                    {
                        Directory.CreateDirectory(playerReplaysDirectory);
                    }

                    if (playerReplays[playerSlot].replayFrames.Count >= maxReplayFrames) return;

                    var indexedReplayFrames = playerReplays[playerSlot].replayFrames
                        .Select((frame, index) => new IndexedReplayFrames { Index = index, Frame = frame })
                        .ToList();

                    RequireEnabled();
                    using Stream stream = new FileStream(playerReplaysPath, FileMode.Create);
                    BinaryWriter writer = new BinaryWriter(stream);

                    writer.Write(REPLAY_VERSION);

                    foreach (var frame in indexedReplayFrames)
                    {
                        writer.Write(frame.Frame!.Position!.X);
                        writer.Write(frame.Frame.Position!.Y);
                        writer.Write(frame.Frame.Position!.Z);
                        writer.Write(frame.Frame.Rotation!.Pitch);
                        writer.Write(frame.Frame.Rotation!.Yaw);
                        writer.Write(frame.Frame.Rotation!.Roll);
                        writer.Write(frame.Frame.Speed!.X);
                        writer.Write(frame.Frame.Speed!.Y);
                        writer.Write(frame.Frame.Speed!.Z);
                        writer.Write((int)frame.Frame!.Buttons!);
                        writer.Write((int)frame.Frame.Flags);
                        writer.Write((int)frame.Frame.MoveType);
                    }
                }
                catch (Exception ex)
                {
                    Utils.LogError($"Error during serialization: {ex.Message}");
                }
            }));
        }

        public string SerializeFrameToBinaryString(List<IndexedReplayFrames> frames)
        {
            using Stream stream = new MemoryStream();
            BinaryWriter writer = new BinaryWriter(stream);

            writer.Write(REPLAY_VERSION);

            foreach (var frame in frames)
            {
                writer.Write(frame.Frame!.Position!.X);
                writer.Write(frame.Frame.Position!.Y);
                writer.Write(frame.Frame.Position!.Z);
                writer.Write(frame.Frame.Rotation!.Pitch);
                writer.Write(frame.Frame.Rotation!.Yaw);
                writer.Write(frame.Frame.Rotation!.Roll);
                writer.Write(frame.Frame.Speed!.X);
                writer.Write(frame.Frame.Speed!.Y);
                writer.Write(frame.Frame.Speed!.Z);
                writer.Write((int)frame.Frame!.Buttons!);
                writer.Write((int)frame.Frame.Flags);
                writer.Write((int)frame.Frame.MoveType);
            }

            var memoryStream = (MemoryStream)stream;
            return Convert.ToBase64String(memoryStream.ToArray());
        }

        public string GetReplayBinary(CCSPlayerController player, int slot)
        {
            if (!IsAllowedPlayer(player))
            {
                Utils.LogError($"Error in GetReplayJson: Player not allowed or not on server anymore");
                return "";
            }

            try
            {
                if (playerReplays[slot].replayFrames.Count >= maxReplayFrames) return "";

                var indexedReplayFrames = playerReplays[slot].replayFrames
                    .Select((frame, index) => new IndexedReplayFrames { Index = index, Frame = frame })
                    .ToList();

                return SerializeFrameToBinaryString(indexedReplayFrames);
            }
            catch (Exception ex)
            {
                Utils.LogError($"Error during serialization: {ex.Message}");
                return "";
            }
        }

        private async Task ReadReplayFromJson(CCSPlayerController player, string steamId, int slot, int bonusX = 0,
            int style = 0, string mode = "", int? replayBotGeneration = null)
        {
            string fileName = $"{steamId}_replay.json";
            string playerReplaysPath;
            playerReplaysPath = Path.Join(gameDir, "csgo", "cfg", "SharpTimer", "PlayerReplayData",
                bonusX == 0 ? currentMapName : $"{currentMapName}_bonus{bonusX}", GetNamedStyle(style), mode, fileName);
            try
            {
                if (File.Exists(playerReplaysPath))
                {
                    var jsonString = await AwaitEnabled(File.ReadAllTextAsync(playerReplaysPath));
                    if (!IsReplayTargetCurrent(player, slot, replayBotGeneration)) return;
                    if (!jsonString.Contains("PositionString"))
                    {
                        var indexedReplayFrames = JsonSerializer.Deserialize<List<IndexedReplayFrames>>(jsonString);

                        if (indexedReplayFrames != null)
                        {
                            var replayFrames = indexedReplayFrames
                                .OrderBy(frame => frame.Index)
                                .Select(frame => frame.Frame)
                                .ToList();

                            if (!playerReplays.TryGetValue(slot, out PlayerReplays? value))
                            {
                                value = new PlayerReplays();
                                playerReplays[slot] = value;
                            }

                            value.replayFrames = replayFrames!;
                        }
                    }
                    else
                    {
                        NextFrameEnabled(() =>
                        {
                            if (IsReplayTargetCurrent(player, slot, replayBotGeneration))
                                Utils.PrintToChat(player, "Unsupported replay format");
                        });
                    }
                }
                else
                {
                    Utils.LogError($"File does not exist: {playerReplaysPath}");
                    NextFrameEnabled(() =>
                    {
                        if (IsReplayTargetCurrent(player, slot, replayBotGeneration))
                            Utils.PrintToChat(player, Localizer.ForPlayer(player!, "replay_dont_exist"));
                    });
                }
            }
            catch (Exception ex)
            {
                Utils.LogError($"Error during deserialization: {ex.Message}");
            }
        }

        private async Task ReadReplayFromBinary(CCSPlayerController player, string steamId, int playerSlot,
            int bonusX = 0, int style = 0, string mode = "", int? replayBotGeneration = null)
        {
            string fileName = $"{steamId}_replay.dat";
            string playerReplaysPath;
            playerReplaysPath = Path.Join(gameDir, "csgo", "cfg", "SharpTimer", "PlayerReplayData",
                bonusX == 0 ? currentMapName : $"{currentMapName}_bonus{bonusX}", GetNamedStyle(style), mode, fileName);

            try
            {
                if (!File.Exists(playerReplaysPath))
                {
                    Utils.LogError($"File does not exist: {playerReplaysPath}");
                    NextFrameEnabled(() =>
                    {
                        if (IsReplayTargetCurrent(player, playerSlot, replayBotGeneration))
                            Utils.PrintToChat(player, Localizer.ForPlayer(player!, "replay_dont_exist"));
                    });
                    return;
                }

                using Stream stream = new FileStream(playerReplaysPath, FileMode.Open);
                BinaryReader reader = new BinaryReader(stream);

                var version = reader.ReadInt32();
                if (version != REPLAY_VERSION)
                {
                    Utils.LogError($"Unsupported replay version: {version}");
                    NextFrameEnabled(() =>
                    {
                        if (IsReplayTargetCurrent(player, playerSlot, replayBotGeneration))
                            Utils.PrintToChat(player, $"Unsupported replay version: {version}");
                    });
                    return;
                }

                var replayFrames = new List<PlayerReplays.ReplayFrames>();
                await AwaitEnabled(NextFrameEnabledAsync(() =>
                {
                    if (!IsReplayTargetCurrent(player, playerSlot, replayBotGeneration)) return;
                    while (reader.BaseStream.Position != reader.BaseStream.Length)
                    {
                        var position = new Vector(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                        var rotation = new QAngle(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                        var speed = new Vector(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                        var buttons = (PlayerButtons)reader.ReadInt32();
                        var flags = (uint)reader.ReadInt32();
                        var moveType = (MoveType_t)reader.ReadInt32();

                        replayFrames.Add(new PlayerReplays.ReplayFrames
                        {
                            Position = ReplayVector.GetVectorish(position),
                            Rotation = ReplayQAngle.GetQAngleish(rotation),
                            Speed = ReplayVector.GetVectorish(speed),
                            Buttons = buttons,
                            Flags = flags,
                            MoveType = moveType
                        });
                    }
                }));
                if (!IsReplayTargetCurrent(player, playerSlot, replayBotGeneration)) return;

                if (!playerReplays.TryGetValue(playerSlot, out PlayerReplays? value))
                {
                    value = new PlayerReplays();
                    playerReplays[playerSlot] = value;
                }

                value.replayFrames = replayFrames;
            }
            catch (Exception ex)
            {
                Utils.LogError($"Error during deserialization: {ex.Message}");
            }
        }

        private async Task ReadReplayFromGlobal(CCSPlayerController player, int recordId, string mode, int bonusX = 0,
            int? replayBotGeneration = null)
        {
            var payload = new
            {
                record_id = recordId,
                map_id = mapCache.MapID,
                mode,
                bonus = bonusX
            };

            try
            {
                byte[] replayData = Convert.FromBase64String(await AwaitEnabled(GetReplayFromGlobal(payload)));
                if (!IsReplayTargetCurrent(player, player.Slot, replayBotGeneration)) return;
                using Stream stream = new MemoryStream(replayData);
                using BinaryReader reader = new BinaryReader(stream);

                var version = reader.ReadInt32();
                if (version != REPLAY_VERSION)
                {
                    Utils.LogError($"Unsupported replay version: {version}");
                    NextFrameEnabled(() =>
                    {
                        if (IsReplayTargetCurrent(player, player.Slot, replayBotGeneration))
                            Utils.PrintToChat(player, $"Unsupported replay version: {version}");
                    });
                    return;
                }

                var replayFrames = new List<PlayerReplays.ReplayFrames>();
                await AwaitEnabled(NextFrameEnabledAsync(() =>
                {
                    if (!IsReplayTargetCurrent(player, player.Slot, replayBotGeneration)) return;
                    while (reader.BaseStream.Position != reader.BaseStream.Length)
                    {
                        var position = new Vector(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                        var rotation = new QAngle(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                        var speed = new Vector(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                        var buttons = (PlayerButtons)reader.ReadInt32();
                        var flags = (uint)reader.ReadInt32();
                        var moveType = (MoveType_t)reader.ReadInt32();

                        replayFrames.Add(new PlayerReplays.ReplayFrames
                        {
                            Position = ReplayVector.GetVectorish(position),
                            Rotation = ReplayQAngle.GetQAngleish(rotation),
                            Speed = ReplayVector.GetVectorish(speed),
                            Buttons = buttons,
                            Flags = flags,
                            MoveType = moveType
                        });
                    }
                }));
                if (!IsReplayTargetCurrent(player, player.Slot, replayBotGeneration)) return;

                if (!playerReplays.TryGetValue(player.Slot, out PlayerReplays? value))
                {
                    value = new PlayerReplays();
                    playerReplays[player.Slot] = value;
                }

                value.replayFrames = replayFrames!;
            }
            catch (Exception ex)
            {
                Utils.LogError($"Error during deserialization: {ex.Message}");
            }
        }

        private readonly ReplayBotStartup _replayBotStartup = new();
        private int _replayBotAutoRetryCount;
        private int _replayBotGeneration;
        private readonly HashSet<int> _replayBotPendingUserIds = [];
        private bool _replayBotAddPending;
        private nint _replayBotPawnHandle;
        private bool _replayBotStartPositionApplied;

        private string GetReplayBotDisplayName() =>
            string.IsNullOrWhiteSpace(replayBotName) ? "SERVER RECORD REPLAY" : replayBotName.Trim();

        private static void SetReplayBotDisplayName(CCSPlayerController bot, string name)
        {
            if (!bot.IsValid || string.IsNullOrWhiteSpace(name) ||
                string.Equals(bot.PlayerName, name, StringComparison.Ordinal))
                return;

            bot.PlayerName = name;
            Utilities.SetStateChanged(bot, "CBasePlayerController", "m_iszPlayerName");
        }

        private void TrackReplayBot(CCSPlayerController bot)
        {
            replayBotSlot = bot.Slot;
            replayBotUserId = bot.UserId ?? -1;
        }

        private int AdvanceReplayBotGeneration() => Interlocked.Increment(ref _replayBotGeneration);

        private bool IsReplayBotGenerationActive(int generation) =>
            IsEnabled && _mapRuntimeStarted && enableReplays && enableSRreplayBot &&
            Volatile.Read(ref _replayBotGeneration) == generation;

        private bool IsReplayTargetCurrent(CCSPlayerController player, int slot, int? replayBotGeneration)
        {
            if (!player.IsValid || player.Slot != slot ||
                !connectedPlayers.TryGetValue(slot, out var connectedPlayer) || !connectedPlayer.IsValid ||
                connectedPlayer.UserId != player.UserId)
                return false;

            return replayBotGeneration == null || IsReplayBotGenerationActive(replayBotGeneration.Value);
        }

        private CCSPlayerController? FindTrackedReplayBot()
        {
            if (replayBotSlot < 0) return null;

            return Utilities.GetPlayers().FirstOrDefault(player =>
                player.IsValid && player.IsBot && !player.IsHLTV && player.Slot == replayBotSlot &&
                (replayBotUserId < 0 || player.UserId == replayBotUserId));
        }

        private CCSPlayerController? FindPendingReplayBot()
        {
            if (!_replayBotAddPending) return null;

            return Utilities.GetPlayers().FirstOrDefault(player =>
                player.IsValid && player.IsBot && !player.IsHLTV &&
                !_replayBotPendingUserIds.Contains(player.UserId ?? -1));
        }

        private void KickReplayBot(CCSPlayerController bot)
        {
            if (!bot.IsValid || !bot.IsBot || bot.IsHLTV) return;

            int slot = bot.Slot;
            if (playerTimers.TryGetValue(slot, out var timer))
            {
                timer.IsReplaying = false;
                timer.IsRecordingReplay = false;
                timer.IsTimerRunning = false;
                timer.IsBonusTimerRunning = false;
                timer.IsTimerBlocked = false;
                timer.ReplayHUDString = null;
            }
            playerReplays.Remove(slot);

            if (bot.UserId is int userId)
                Server.ExecuteCommand($"kickid {userId}");
        }

        private void DisableReplayBotAndKick()
        {
            var bot = FindTrackedReplayBot() ?? FindPendingReplayBot() ?? FindReplayBot();
            if (bot != null)
            {
                TrackReplayBot(bot);
                _replayBotAddPending = false;
                _replayBotPendingUserIds.Clear();
                KickReplayBot(bot);
                return;
            }

            // Keep an outstanding bot_add request identifiable so a bot that joins late
            // can be removed by EventPlayerConnectFull after the setting is turned off.
            if (!_replayBotAddPending)
                _replayBotPendingUserIds.Clear();
        }

        private CCSPlayerController? FindReplayBot()
        {
            var trackedBot = FindTrackedReplayBot();
            if (trackedBot != null) return trackedBot;

            string botName = GetReplayBotDisplayName();
            return Utilities.GetPlayers().FirstOrDefault(player =>
                player.IsValid && player.IsBot && !player.IsHLTV &&
                string.Equals(player.PlayerName, botName, StringComparison.Ordinal));
        }

        private void PrepareReplayBot(CCSPlayerController bot, string botMode)
        {
            TrackReplayBot(bot);

            if (!connectedPlayers.TryGetValue(bot.Slot, out var connectedBot) ||
                !connectedBot.IsValid || connectedBot.UserId != bot.UserId ||
                !playerTimers.ContainsKey(bot.Slot))
            {
                OnPlayerConnect(bot, true);
            }

            string botName = GetReplayBotDisplayName();
            SetReplayBotDisplayName(bot, botName);
            if (!playerTimers.TryGetValue(bot.Slot, out var timer)) return;

            timer.IsTimerBlocked = true;
            timer.IsRecordingReplay = false;
            timer.Mode = botMode;
            timer.changedStyle = false;
            _replayBotPendingUserIds.Clear();
            _replayBotAddPending = false;
        }

        private static void PrepareReplayBotWeapons(CCSPlayerController bot)
        {
            var pawn = bot.PlayerPawn();
            if (pawn == null || !pawn.IsValid || pawn.WeaponServices == null)
                return;

            bot.RemoveWeapons();
            bot.GiveNamedItem("weapon_knife");
            bot.GiveNamedItem("weapon_usp_silencer");
            bot.ExecuteClientCommandFromServer("slot2");
        }

        private async Task SpawnReplayBot(bool retryPendingAdd = false)
        {
            int generation = Volatile.Read(ref _replayBotGeneration);
            CCSPlayerController? replayBot = null;
            HashSet<int> existingBotUserIds = [];
            bool botRequested = false;
            bool triedTTeam = false;
            int readinessAttempts = 0;
            string botMode = "";
            string? originalBotJoinAfterPlayer = null;
            bool botJoinAfterPlayerChanged = false;
            bool botReady = false;
            CancellationToken startupToken = RuntimeToken;

            void AllowBotToJoinEmptyServer()
            {
                var convar = ConVar.Find("bot_join_after_player");
                if (convar == null)
                {
                    Utils.LogDebug("Replay bot: bot_join_after_player was not found.");
                    return;
                }

                string currentValue = convar.StringValue;
                if (currentValue == "0" || currentValue.Equals("false", StringComparison.OrdinalIgnoreCase))
                    return;

                CaptureServerSetting("bot_join_after_player");
                originalBotJoinAfterPlayer = currentValue;
                botJoinAfterPlayerChanged = true;
                convar.StringValue = "0";
            }

            void RestoreBotJoinAfterPlayer()
            {
                if (!botJoinAfterPlayerChanged || originalBotJoinAfterPlayer == null) return;

                var convar = ConVar.Find("bot_join_after_player");
                if (convar != null) convar.StringValue = originalBotJoinAfterPlayer;
                botJoinAfterPlayerChanged = false;
            }

            try
            {
                bool started = await _replayBotStartup.Run(async () =>
                {
                    if (!IsReplayBotGenerationActive(generation)) return false;
                    await AwaitEnabled(NextFrameEnabledAsync(() => botMode = GetModeName(defaultMode)));
                    if (!IsReplayBotGenerationActive(generation)) return false;

                    await AwaitEnabled(NextFrameEnabledAsync(() =>
                    {
                        if (!IsReplayBotGenerationActive(generation)) return;
                        replayBot = FindReplayBot();
                        if (replayBot == null && _replayBotAddPending)
                        {
                            replayBot = Utilities.GetPlayers().FirstOrDefault(player =>
                                player.IsValid && player.IsBot && !player.IsHLTV &&
                                !_replayBotPendingUserIds.Contains(player.UserId ?? -1));
                            if (replayBot != null)
                            {
                                TrackReplayBot(replayBot);
                                string botName = GetReplayBotDisplayName();
                                SetReplayBotDisplayName(replayBot, botName);
                            }
                        }

                        if (replayBot != null)
                        {
                            TrackReplayBot(replayBot);
                            PrepareReplayBot(replayBot, botMode);
                            return;
                        }

                        if (_replayBotAddPending && !retryPendingAdd)
                        {
                            botRequested = true;
                            return;
                        }

                        if (retryPendingAdd)
                        {
                            _replayBotPendingUserIds.Clear();
                            _replayBotAddPending = false;
                        }

                        existingBotUserIds = Utilities.GetPlayers()
                            .Where(player => player.IsValid && player.IsBot && !player.IsHLTV)
                            .Select(player => player.UserId ?? -1)
                            .ToHashSet();
                        _replayBotPendingUserIds.Clear();
                        _replayBotPendingUserIds.UnionWith(existingBotUserIds);
                        _replayBotAddPending = true;
                        AllowBotToJoinEmptyServer();
                        ExecuteEnabledCommand("bot_add_ct");
                        botRequested = true;
                    }));
                    if (!IsReplayBotGenerationActive(generation)) return false;
                    return true;
                }, async () =>
                {
                    bool ready = false;
                    int botSlot = -1;
                    PlayerTimerInfo? botTimer = null;
                    readinessAttempts++;
                    await AwaitEnabled(NextFrameEnabledAsync(() =>
                    {
                        if (!IsReplayBotGenerationActive(generation))
                            throw new OperationCanceledException("Replay bot startup was superseded.");

                        if (replayBot == null || !replayBot.IsValid || !replayBot.IsBot)
                            replayBot = FindReplayBot();
                        if (replayBot == null && _replayBotAddPending)
                        {
                            replayBot = Utilities.GetPlayers().FirstOrDefault(player =>
                                player.IsValid && player.IsBot && !player.IsHLTV &&
                                !_replayBotPendingUserIds.Contains(player.UserId ?? -1));
                            if (replayBot != null)
                            {
                                TrackReplayBot(replayBot);
                                string botName = GetReplayBotDisplayName();
                                SetReplayBotDisplayName(replayBot, botName);
                            }
                        }

                        if (replayBot == null && botRequested && !triedTTeam && readinessAttempts >= 30)
                        {
                            triedTTeam = true;
                            existingBotUserIds = Utilities.GetPlayers()
                                .Where(player => player.IsValid && player.IsBot && !player.IsHLTV)
                                .Select(player => player.UserId ?? -1)
                                .ToHashSet();
                            _replayBotPendingUserIds.Clear();
                            _replayBotPendingUserIds.UnionWith(existingBotUserIds);
                            _replayBotAddPending = true;
                            Utils.LogDebug("Replay bot: CT team is full or unavailable; trying bot_add_t without removing any bot.");
                            ExecuteEnabledCommand("bot_add_t");
                            return;
                        }

                        if (replayBot == null) return;
                        PrepareReplayBot(replayBot, botMode);
                        var pawn = replayBot.PlayerPawn();
                        if (pawn == null || !pawn.IsValid || !replayBot.PawnIsAlive ||
                            pawn.MovementServices == null || (!replayBot.TeamT() && !replayBot.TeamCT())) return;

                        botSlot = replayBot.Slot;
                        if (!playerTimers.TryGetValue(botSlot, out botTimer) || botTimer.MovementService == null) return;
                        ready = true;
                        botReady = true;
                        RestoreBotJoinAfterPlayer();
                    }));
                    if (!IsReplayBotGenerationActive(generation))
                        throw new OperationCanceledException("Replay bot startup was superseded.");
                    if (!ready) return false;

                    string replayFailure = "";
                    bool hasReplay = await AwaitEnabled(CheckSRReplay("x", 0, 0, botMode, reason => replayFailure = reason));
                    if (!IsReplayBotGenerationActive(generation))
                        throw new OperationCanceledException("Replay bot startup was superseded.");
                    if (!hasReplay)
                    {
                        if (replayFailure.StartsWith("No first-place record", StringComparison.Ordinal))
                        {
                            Utils.LogDebug($"Replay bot is waiting at the map start. No first-place replay exists for {currentMapName} yet.");
                            return true;
                        }

                        if (replayFailure.StartsWith("Replay file missing or unsupported", StringComparison.Ordinal))
                        {
                            Utils.LogError($"Replay bot is waiting for a supported replay file on {currentMapName}. {replayFailure}");
                            return true;
                        }

                        if (replayFailure.Length > 0)
                        {
                            Utils.LogError($"Replay bot: could not load Normal/{botMode} on {currentMapName}. {replayFailure}");
                            return true;
                        }

                    }

                    await AwaitEnabled(ReplayHandler(replayBot!, botSlot, "1", "69", "unknown", 0, 0, false,
                        botMode, generation));
                    if (!IsReplayBotGenerationActive(generation))
                        throw new OperationCanceledException("Replay bot startup was superseded.");
                    await AwaitEnabled(NextFrameEnabledAsync(() =>
                    {
                        if (!IsReplayBotGenerationActive(generation))
                            throw new OperationCanceledException("Replay bot startup was superseded.");
                        if (!replayBot!.IsValid || !playerTimers.TryGetValue(botSlot, out var timer) ||
                            !ReferenceEquals(timer, botTimer) || !timer.IsReplaying ||
                            !playerReplays.TryGetValue(botSlot, out var replay) || replay.replayFrames.Count == 0)
                            throw new InvalidOperationException("The first-place replay did not load for the bot.");
                        Utils.LogDebug($"Replay bot started: {replayBot.PlayerName}, {replay.replayFrames.Count} frames, Normal/{botMode}.");
                    }));
                    return true;
                }, () => AwaitEnabled(Task.Delay(100, RuntimeToken)), RuntimeToken, waitIfBusy: true);

                if (!started && !botReady && IsReplayBotGenerationActive(generation))
                {
                    Utils.LogError("Replay bot: timed out after 12 seconds waiting for its controller or pawn. The bot was left in place.");
                    ScheduleReplayBotAutoRetry(generation);
                }
            }
            catch (OperationCanceledException) when (!IsReplayBotGenerationActive(generation)) { }
            catch (Exception ex)
            {
                Utils.LogError($"Replay bot startup failed: {ex.Message}");
                if (!botReady && IsReplayBotGenerationActive(generation))
                    ScheduleReplayBotAutoRetry(generation);
            }
            finally
            {
                if (botJoinAfterPlayerChanged && IsEnabled && !startupToken.IsCancellationRequested)
                {
                    try
                    {
                        await NextFrameEnabledAsync(() =>
                        {
                            if (!startupToken.IsCancellationRequested)
                                RestoreBotJoinAfterPlayer();
                        });
                    }
                    catch (OperationCanceledException) { }
                }
            }
        }

        private void ScheduleReplayBotAutoRetry(int? expectedGeneration = null)
        {
            int generation = expectedGeneration ?? Volatile.Read(ref _replayBotGeneration);
            if (!IsReplayBotGenerationActive(generation)) return;

            LogReplayBotServerState("retry scheduled");
            int retryNumber = ++_replayBotAutoRetryCount;
            float retryDelay = Math.Min(retryNumber * 15.0f, 60.0f);
            Utils.LogDebug($"Replay bot: scheduling automatic retry {retryNumber} in {retryDelay:0} seconds.");
            AddEnabledTimer(retryDelay, () =>
            {
                if (IsReplayBotGenerationActive(generation))
                    _ = RunEnabled(() => SpawnReplayBot(retryPendingAdd: true));
            }, TimerFlags.STOP_ON_MAPCHANGE);
        }

        private void LogReplayBotServerState(string context)
        {
            string botQuota = ConVar.Find("bot_quota")?.StringValue ?? "<missing>";
            string botQuotaMode = ConVar.Find("bot_quota_mode")?.StringValue ?? "<missing>";
            string botJoinAfterPlayer = ConVar.Find("bot_join_after_player")?.StringValue ?? "<missing>";
            string botAutoVacate = ConVar.Find("bot_auto_vacate")?.StringValue ?? "<missing>";
            string teamLimit = ConVar.Find("mp_limitteams")?.StringValue ?? "<missing>";
            Utils.LogError($"Replay bot {context}. Server settings: bot_quota={botQuota}, bot_quota_mode={botQuotaMode}, bot_join_after_player={botJoinAfterPlayer}, bot_auto_vacate={botAutoVacate}, mp_limitteams={teamLimit}.");
        }

        private void ReplayBotOnTick(CCSPlayerController bot)
        {
            if (!IsAllowedPlayer(bot)) return;
            var pawn = bot.PlayerPawn();
            if (pawn == null || !pawn.IsValid || pawn.MovementServices == null ||
                !playerTimers.TryGetValue(bot.Slot, out var timer)) return;

            if (!enableReplays || !enableSRreplayBot)
                timer.IsReplaying = false;

            bool hasReplay = timer.IsReplaying &&
                playerReplays.TryGetValue(bot.Slot, out var replay) && replay.replayFrames.Count > 0;

            // A new pawn after a round transition needs fresh movement services.
            // The dedicated bot also stays parked here when the map has no record.
            if (_replayBotPawnHandle != pawn.Handle)
            {
                timer.MovementService = new CCSPlayer_MovementServices(pawn.MovementServices.Handle);
                foreach (var key in specTargets.Where(pair => pair.Value.Slot == bot.Slot).Select(pair => pair.Key).ToArray())
                    specTargets.Remove(key);
                specTargets[pawn.EntityHandle.Index] = bot;
                bot.RemoveWeapons();
                PrepareReplayBotWeapons(bot);
                if (pawn.Bot != null)
                {
                    pawn.Bot.IsStopping = true;
                    pawn.Bot.IsSleeping = true;
                    pawn.Bot.AllowActive = true;
                }
                _replayBotStartPositionApplied = false;
                _replayBotPawnHandle = pawn.Handle;
            }

            if (!hasReplay && currentRespawnPos != null && !_replayBotStartPositionApplied)
            {
                TeleportPlayerWithViewAngles(bot, currentRespawnPos,
                    currentRespawnAng ?? pawn.EyeAngles.ToQAngle_t(), new Vector_t(0, 0, 0));
                _replayBotStartPositionApplied = true;
            }

            // Replay movement is driven by recorded teleports, so the bot needs no
            // solid collision or damage interaction with map entities.
            if (pawn.Collision.SolidType != SolidType_t.SOLID_NONE)
            {
                pawn.Collision.SolidType = SolidType_t.SOLID_NONE;
                Utilities.SetStateChanged(pawn, "CCollisionProperty", "m_nSolidType");
            }
            pawn.TakesDamage = false;

            timer.IsTimerBlocked = true;
            timer.IsRecordingReplay = false;
            if (!hasReplay)
            {
                timer.IsReplaying = false;
                timer.ReplayHUDString = null;
                foreach (var key in specTargets.Where(pair => pair.Value.Slot == bot.Slot).Select(pair => pair.Key).ToArray())
                    specTargets.Remove(key);
                return;
            }

            foreach (var key in specTargets.Where(pair => pair.Value.Slot == bot.Slot).Select(pair => pair.Key).ToArray())
                specTargets.Remove(key);
            specTargets[pawn.EntityHandle.Index] = bot;
            ReplayPlay(bot);
        }

        public async Task<bool> CheckSRReplay(string topSteamID = "x", int bonusX = 0, int style = 0, string mode = "",
            Action<string>? reportFailure = null)
        {
            var (srSteamID, srPlayerName, srTime) = ("null", "null", 0);

            if (topSteamID == "x")
            {
                if (enableDb)
                    (srSteamID, srPlayerName, srTime) = await AwaitEnabled(GetMapRecordSteamIDFromDatabase(bonusX, 1, style, mode));
                else
                    (srSteamID, srPlayerName, srTime) = await AwaitEnabled(GetMapRecordSteamID(bonusX, 1));
                if (srSteamID == "null" || srTime <= 0)
                {
                    reportFailure?.Invoke("No first-place record exists for this map/style/mode.");
                    return false;
                }
            }
            
            string ext = useBinaryReplays ? "dat" : "json";
            string fileName = $"{(topSteamID == "x" ? $"{srSteamID}" : $"{topSteamID}")}_replay.{ext}";
            string playerReplaysPath;
            playerReplaysPath = Path.Join(gameDir, "csgo", "cfg", "SharpTimer", "PlayerReplayData",
                (bonusX == 0 ? currentMapName : $"{currentMapName}_bonus{bonusX}"), GetNamedStyle(style), mode,
                fileName);
            try
            {
                if (File.Exists(playerReplaysPath))
                {
                    if (useBinaryReplays)
                    {
                        using var reader = new BinaryReader(File.Open(playerReplaysPath, FileMode.Open));
                        var version = reader.ReadInt32();
                        if (version != REPLAY_VERSION)
                            reportFailure?.Invoke($"Unsupported replay version {version} at {playerReplaysPath}.");
                        return version == REPLAY_VERSION;
                    }

                    var jsonString = await AwaitEnabled(File.ReadAllTextAsync(playerReplaysPath));
                    if (!jsonString.Contains("PositionString"))
                    {
                        var indexedReplayFrames = JsonSerializer.Deserialize<List<IndexedReplayFrames>>(jsonString);

                        if (indexedReplayFrames != null)
                        {
                            return true;
                        }
                    }
                }
                reportFailure?.Invoke($"Replay file missing or unsupported: {playerReplaysPath}");
                return false;
            }
            catch (Exception ex)
            {
                reportFailure?.Invoke($"Cannot read {playerReplaysPath}: {ex.Message}");
                Console.WriteLine($"Error during deserialization: {ex.Message}");
                return false;
            }
        }
    }
}
