using HarmonyLib;
using Odaclick.TWD.Services.Glyphs;
using Rewired;

namespace TWDLocalCoop
{
    /// <summary>
    /// Button glyphs (keyboard vs. gamepad icons in prompts and tutorials) follow the last
    /// controller used by ANYONE, so P2 touching their gamepad switched P1's prompts to
    /// gamepad icons. Every other part of the game already uses Rewired player 0 (P1);
    /// make the glyphs follow P1 too while co-op is active.
    /// </summary>
    [HarmonyPatch(typeof(GlyphsService), "_LastActiveController", MethodType.Getter)]
    internal static class GlyphsService_FollowP1
    {
        private static bool Prefix(ref Controller __result)
        {
            if (CoopState.P2 == null || !ReInput.isReady) return true;
            var p1Controller = ReInput.players.GetPlayer(0)?.controllers.GetLastActiveController();
            if (p1Controller == null) return true;
            __result = p1Controller;
            return false;
        }
    }
}
