using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using MiliraTheOneEntwinedWithYou;
using MiliraTheOneEntwinedWithYou.GameComponents;
using RimWorld;
using UnityEngine;
using Verse;

namespace WhiteGiver.MTOEWYStasisStorage;

internal static class MTOEWYSettingsPatches
{
    private const string RecoveryHelpKey = "MTOEWY_Settings_RecoveryHelp";
    private const string RecoveryConfirmKey = "MTOEWY_RecoveryConfirm";
    private const string RecoveryFailedKey = "MTOEWY_RecoveryFailed";

    internal static IEnumerable<CodeInstruction> DoSettingsWindowContentsTranspiler(
        IEnumerable<CodeInstruction> instructions)
    {
        var code = new List<CodeInstruction>(instructions);
        int helpIndex = FindUnique(code, RecoveryHelpKey);
        int confirmationIndex = FindUnique(code, RecoveryConfirmKey);

        // Stock: width = Min(200, (rowWidth - 12) / 2), with one 12px gap.
        // Three buttons need two gaps, so only this exact arithmetic sequence is changed.
        int gapIndex = FindUnique(code, index => index + 3 < helpIndex
            && IsFloat(code[index], 12f) && code[index + 1].opcode == OpCodes.Sub
            && IsFloat(code[index + 2], 2f) && code[index + 3].opcode == OpCodes.Div);
        code[gapIndex].operand = 24f;
        code[gapIndex + 2].operand = 3f;

        // Release IL leaves the recovery Rect on the evaluation stack for TooltipHandler.
        // Duplicate it for our draw call, preserving the original stack and all later layout.
        int recoveryRectConstructor = helpIndex - 1;
        if (recoveryRectConstructor < 0 || code[recoveryRectConstructor].opcode != OpCodes.Newobj
            || code[recoveryRectConstructor].operand is not ConstructorInfo constructor
            || constructor.DeclaringType != typeof(Rect))
        {
            throw new InvalidOperationException("MTOEWY recovery button Rect construction was not found.");
        }

        // Keep the original confirmation everywhere except the new living-stasis path.
        MethodInfo confirmation = AccessTools.Method(typeof(MTOEWYSettingsPatches), nameof(RecoveryConfirmationKey))
            ?? throw new MissingMethodException(nameof(MTOEWYSettingsPatches), nameof(RecoveryConfirmationKey));
        code[confirmationIndex].opcode = OpCodes.Call;
        code[confirmationIndex].operand = confirmation;

        MethodInfo draw = AccessTools.Method(typeof(MTOEWYSettingsPatches), nameof(DrawStoreButton))
            ?? throw new MissingMethodException(nameof(MTOEWYSettingsPatches), nameof(DrawStoreButton));
        code.Insert(recoveryRectConstructor + 1, new CodeInstruction(OpCodes.Dup));
        code.Insert(recoveryRectConstructor + 2, new CodeInstruction(OpCodes.Call, draw));
        return code;
    }

    internal static MethodBase RecoveryFailureCallbackMethod()
    {
        Type callbacks = typeof(MTOEWYMod).GetNestedType("<>c", BindingFlags.NonPublic)
            ?? throw new MissingMemberException(typeof(MTOEWYMod).FullName, "<>c");
        return callbacks.GetMethod("<DoSettingsWindowContents>b__14_0", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingMethodException(callbacks.FullName, "<DoSettingsWindowContents>b__14_0");
    }

    internal static IEnumerable<CodeInstruction> RecoveryFailureCallbackTranspiler(
        IEnumerable<CodeInstruction> instructions)
    {
        var code = new List<CodeInstruction>(instructions);
        int failureIndex = FindUnique(code, RecoveryFailedKey);
        code[failureIndex].opcode = OpCodes.Call;
        code[failureIndex].operand = AccessTools.Method(typeof(MTOEWYSettingsPatches),
            nameof(RecoveryFailureMessageKey));
        return code;
    }

    internal static string RecoveryConfirmationKey()
    {
        GameComponent_IdealTracker? tracker = Current.Game?.GetComponent<GameComponent_IdealTracker>();
        return MTOEWYStasisStorageMod.Storage.HasStoredLivingCurrent(tracker, IdealStasisContainer.Current)
            ? IdealStasisStorageService.TranslationPrefix + "RecoveryConfirmStasis"
            : RecoveryConfirmKey;
    }

    internal static string RecoveryFailureMessageKey()
    {
        return MTOEWYStasisStorageMod.Storage.ConsumeRecoveryFailureReasonKey();
    }

    private static void DrawStoreButton(Rect recoveryButtonRect)
    {
        var rect = new Rect(recoveryButtonRect.xMax + 12f, recoveryButtonRect.y,
            recoveryButtonRect.width, recoveryButtonRect.height);
        GameComponent_IdealTracker? tracker = Current.Game?.GetComponent<GameComponent_IdealTracker>();
        IIdealStasisContainer? stasis = IdealStasisContainer.Current;
        bool enabled = MTOEWYStasisStorageMod.Storage.CanStore(tracker, stasis, out string reasonKey);
        string tooltip = (IdealStasisStorageService.TranslationPrefix + "StoreHelp").Translate();
        if (!enabled)
        {
            tooltip = reasonKey.Translate() + "\n\n" + tooltip;
        }

        TooltipHandler.TipRegion(rect, tooltip);
        if (!Widgets.ButtonText(rect, (IdealStasisStorageService.TranslationPrefix + "StoreButton").Translate(),
                active: enabled))
        {
            return;
        }

        Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(
            (IdealStasisStorageService.TranslationPrefix + "StoreConfirm").Translate(), () =>
            {
                GameComponent_IdealTracker? currentTracker = Current.Game?.GetComponent<GameComponent_IdealTracker>();
                IIdealStasisContainer? currentStasis = IdealStasisContainer.Current;
                bool stored = MTOEWYStasisStorageMod.Storage.TryStore(currentTracker, currentStasis, out string resultKey);
                Messages.Message(resultKey.Translate(), stored
                    ? MessageTypeDefOf.PositiveEvent
                    : MessageTypeDefOf.RejectInput, false);
            }));
    }

    private static int FindUnique(IReadOnlyList<CodeInstruction> code, string value)
    {
        return FindUnique(code, index => code[index].opcode == OpCodes.Ldstr
            && Equals(code[index].operand, value));
    }

    private static int FindUnique(IReadOnlyList<CodeInstruction> code, Func<int, bool> predicate)
    {
        int found = -1;
        for (int index = 0; index < code.Count; index++)
        {
            if (!predicate(index))
            {
                continue;
            }
            if (found >= 0)
            {
                throw new InvalidOperationException("MTOEWY settings patch anchor is not unique.");
            }
            found = index;
        }
        return found >= 0
            ? found
            : throw new InvalidOperationException("MTOEWY settings patch anchor is missing.");
    }

    private static bool IsFloat(CodeInstruction instruction, float value)
    {
        return instruction.opcode == OpCodes.Ldc_R4 && instruction.operand is float operand
            && operand.Equals(value);
    }
}
