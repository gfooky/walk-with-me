using System.Threading;
using HarmonyLib;
using Odaclick.TWD.Services.UI;
using Odaclick.TWD.UI.HUD.Dialogue;
using Rewired;

namespace TWDLocalCoop
{
    /// <summary>Lets P2 advance dialogue lines too (the game only listens to P1).</summary>
    internal static class P2Dialogue
    {
        private const int SkipAction = 45;
        private const int InteractAction = 3; // the button the dialogue's hint shows

        // The field, not the property: the property would create the dialogue HUD.
        private static readonly AccessTools.FieldRef<UIService, HUDDialogue> Dialogue =
            AccessTools.FieldRefAccess<UIService, HUDDialogue>("_dialogue");
        private static readonly AccessTools.FieldRef<HUDDialogue, CancellationTokenSource> CurrentLine =
            AccessTools.FieldRefAccess<HUDDialogue, CancellationTokenSource>("_skipCts");

        internal static void Tick(UIService ui, Player p2)
        {
            if (ui == null || p2 == null || (!p2.GetButtonDown(SkipAction) && !p2.GetButtonDown(InteractAction))) return;
            var dialogue = Dialogue(ui);
            if (dialogue == null) return;
            var line = CurrentLine(dialogue); // null when no line can be skipped
            if (line != null && !line.IsCancellationRequested) line.Cancel();
        }
    }
}
