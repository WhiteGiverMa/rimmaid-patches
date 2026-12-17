using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace WhiteGiver.GravshipLandingMapSize;

public sealed class GravshipLandingMapSizeMod : Mod
{
    public static GravshipLandingMapSizeSettings? Settings { get; private set; }

    public GravshipLandingMapSizeMod(ModContentPack content) : base(content)
    {
        Settings = GetSettings<GravshipLandingMapSizeSettings>();
        GravshipLandingPatches.Apply();
    }

    public override string SettingsCategory() => "WGGravshipMapSize.SettingsCategory".Translate();

    public override void DoSettingsWindowContents(Rect inRect)
    {
        if (Settings == null)
        {
            return;
        }

        Listing_Standard listing = new Listing_Standard();
        listing.Begin(inRect);

        string currentLabel = GravshipLandingSizeLogic.FormatSettingPresetLabel(Settings.defaultLandingSize);
        if (listing.ButtonTextLabeled("WGGravshipMapSize.DefaultPresetLabel".Translate(), currentLabel))
        {
            List<FloatMenuOption> options = new List<FloatMenuOption>
            {
                new FloatMenuOption(GravshipLandingSizeLogic.FormatSettingPresetLabel(0), () => Settings.defaultLandingSize = 0)
            };

            foreach (int preset in GravshipLandingSizeLogic.GetAvailableVanillaPresets())
            {
                int captured = preset;
                options.Add(new FloatMenuOption(
                    GravshipLandingSizeLogic.FormatPresetMenuLabel(captured),
                    () => Settings.defaultLandingSize = captured));
            }

            Find.WindowStack.Add(new FloatMenu(options));
        }

        listing.Gap(8f);
        listing.CheckboxLabeled(
            "WGGravshipMapSize.ShowPreviewNoteLabel".Translate(),
            ref Settings.showMapPreviewBadge,
            "WGGravshipMapSize.ShowPreviewNoteTooltip".Translate());

        listing.Gap(12f);
        listing.Label("WGGravshipMapSize.SettingsDesc".Translate());
        listing.End();
    }
}

public sealed class GravshipLandingMapSizeSettings : ModSettings
{
    public int defaultLandingSize;
    public bool showMapPreviewBadge = true;

    public override void ExposeData()
    {
        Scribe_Values.Look(ref defaultLandingSize, "defaultLandingSize", 0);
        Scribe_Values.Look(ref showMapPreviewBadge, "showMapPreviewBadge", true);
    }
}

[StaticConstructorOnStartup]
internal static class GravshipLandingMapSizeStartup
{
    static GravshipLandingMapSizeStartup()
    {
        MapPreviewCompat.TryInstall();
    }
}
