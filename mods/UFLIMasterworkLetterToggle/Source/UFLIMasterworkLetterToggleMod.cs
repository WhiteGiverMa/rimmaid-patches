using RimWorld;
using UnityEngine;
using Verse;

namespace WhiteGiver.UFLI.MasterworkLetterToggle;

public sealed class UFLIMasterworkLetterToggleMod : Mod
{
    public static MasterworkLetterToggleSettings? Settings { get; internal set; }

    public UFLIMasterworkLetterToggleMod(ModContentPack content) : base(content)
    {
        Settings = GetSettings<MasterworkLetterToggleSettings>();
        MasterworkLetterToggle.Apply();
    }

    public override string SettingsCategory() => "UFLIMasterworkLetterToggle.SettingsCategory".Translate();

    public override void DoSettingsWindowContents(Rect inRect)
    {
        if (Settings == null) return;

        Listing_Standard listing = new Listing_Standard();
        listing.Begin(inRect);
        listing.CheckboxLabeled(
            "UFLIMasterworkLetterToggle.Label".Translate(),
            ref Settings.showMasterworkLetters,
            "UFLIMasterworkLetterToggle.Tooltip".Translate());
        listing.Gap(12f);
        listing.Label("UFLIMasterworkLetterToggle.SettingsDescription".Translate());
        listing.End();
    }
}

public sealed class MasterworkLetterToggleSettings : ModSettings
{
    /// <summary>
    /// False (the default) silences the blue Masterwork/Legendary letters produced by UFLI's
    /// holographic printer. True restores vanilla behaviour. Never touches quality or authorship.
    /// </summary>
    public bool showMasterworkLetters;

    public override void ExposeData()
    {
        Scribe_Values.Look(ref showMasterworkLetters, "showMasterworkLetters", false);
    }
}
