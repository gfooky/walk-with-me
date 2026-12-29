using System.Collections.Generic;
using System.Linq;
using Rewired;

namespace WalkWithMe
{
    /// <summary>Hands one Rewired controller over to Player 2.</summary>
    internal static class CoopInput
    {
        private const int GameplayCategory = 0; // the game calls Helpers.Input.SetUniqueMap(0) during gameplay

        internal static Player P1 => ReInput.players.GetPlayer(0);

        internal static Joystick P2Joystick { get; private set; }

        internal static void LogDiagnostics()
        {
            if (!ReInput.isReady) { Plugin.Log.LogWarning("Rewired is not ready yet."); return; }
            Plugin.Log.LogInfo($"[Rewired] players: {ReInput.players.playerCount} (+ System)");
            foreach (var p in ReInput.players.AllPlayers)
                Plugin.Log.LogInfo($"[Rewired]   id={p.id} name='{p.name}' joysticks={p.controllers.joystickCount} keyboard={p.controllers.hasKeyboard} joystickMaps={CountMaps(p.controllers.maps.GetAllMaps(ControllerType.Joystick))}");
            foreach (var j in ReInput.controllers.Joysticks)
                Plugin.Log.LogInfo($"[Rewired] joystick id={j.id} '{j.name}'");
        }

        /// <summary>
        /// Picks the Rewired player for P2: Rewired player 1 if the game defines one,
        /// otherwise the System player (with the gameplay maps copied over).
        /// </summary>
        internal static Player GetP2Player()
        {
            if (ReInput.players.playerCount >= 2) return ReInput.players.GetPlayer(1);
            return ReInput.players.GetSystemPlayer();
        }

        /// <summary>
        /// Gives P2 a controller. With 2+ controllers, P2 takes the last one connected;
        /// with a single controller, P2 takes it and P1 plays on keyboard/mouse.
        /// </summary>
        /// <summary>Controller chosen when adding Player 2; used by the next AssignJoystick.</summary>
        internal static Joystick PreferredJoystick;

        internal static bool AssignJoystick(Player p2)
        {
            var joysticks = ReInput.controllers.Joysticks;
            if (joysticks.Count == 0)
            {
                Plugin.Log.LogWarning("No controller connected for P2.");
                return false;
            }

            ReInput.configuration.autoAssignJoysticks = false;

            var joy = PreferredJoystick != null && joysticks.Contains(PreferredJoystick)
                ? PreferredJoystick
                : joysticks[joysticks.Count - 1];
            PreferredJoystick = null;
            P2Joystick = joy;

            // Joystick map categories/layouts used by P1, to replicate on P2.
            var p1Maps = P1.controllers.maps.GetAllMaps(ControllerType.Joystick)
                .Select(m => (m.categoryId, m.layoutId)).Distinct().ToList();

            p2.controllers.AddController(joy, true); // removes it from the other players
            p2.controllers.hasKeyboard = false;
            p2.controllers.hasMouse = false;

            if (p2.controllers.maps.GetMaps(ControllerType.Joystick, joy.id)?.Any() != true)
            {
                if (p1Maps.Count == 0) p1Maps.Add((GameplayCategory, 0));
                foreach (var (cat, layout) in p1Maps)
                    p2.controllers.maps.LoadMap(ControllerType.Joystick, joy.id, cat, layout);
            }

            p2.controllers.maps.SetAllMapsEnabled(false);
            p2.controllers.maps.SetMapsEnabled(true, GameplayCategory);
            p2.isPlaying = true;

            Plugin.Log.LogInfo($"P2 is using controller '{joy.name}' (id {joy.id}) on Rewired player '{p2.name}' ({CountMaps(p2.controllers.maps.GetAllMaps(ControllerType.Joystick))} maps).");
            return true;
        }

        /// <summary>P2 is the AI: its Rewired player listens to nothing, and P1 keeps every controller.</summary>
        internal static void UseNoController(Player p2)
        {
            P2Joystick = null;
            if (p2 == null || p2 == P1) return;
            p2.controllers.hasKeyboard = false;
            p2.controllers.hasMouse = false;
            p2.controllers.ClearControllersOfType(ControllerType.Joystick);
            Plugin.Log.LogInfo("P2 is played by the AI.");
        }

        internal static void ReleaseJoystick(Player p2)
        {
            if (P2Joystick == null) return;
            if (p2 != null && p2 != P1) p2.controllers.RemoveController(P2Joystick);
            P1.controllers.AddController(P2Joystick, true);
            ReInput.configuration.autoAssignJoysticks = true;
            P2Joystick = null;
        }

        private static int CountMaps(IEnumerable<ControllerMap> maps) => maps?.Count() ?? 0;
    }
}
