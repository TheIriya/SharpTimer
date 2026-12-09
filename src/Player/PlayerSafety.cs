using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Translations;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Commands;

namespace SharpTimer;

public partial class SharpTimer
{
    [ConsoleCommand("css_safe", "Toggle protection against checkpoint teleports and restarting")]
    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_ONLY)]
    public void ToggleSafeModeCommand(CCSPlayerController? player, CommandInfo command)
    {
        if (!IsEnabled || player == null || !player.IsValid || player.IsBot || player.IsHLTV ||
            !playerTimers.TryGetValue(player.Slot, out var timer))
            return;

        timer.IsSafeModeEnabled = !timer.IsSafeModeEnabled;
        Utils.PrintToChat(player, Localizer.ForPlayer(player!, timer.IsSafeModeEnabled ? "safe_mode_enabled" : "safe_mode_disabled"));
    }

    public bool IsSafeModeEnabled(CCSPlayerController? player)
    {
        return IsEnabled && player != null && player.IsValid &&
               playerTimers.TryGetValue(player.Slot, out var timer) && timer.IsSafeModeEnabled;
    }

    private bool IsCommandBlockedBySafeMode(CCSPlayerController player)
    {
        if (!IsSafeModeEnabled(player))
            return false;

        Utils.PrintToChat(player, Localizer.ForPlayer(player!, "safe_mode_blocked"));
        return true;
    }
}
