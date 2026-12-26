using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;

namespace ProsperCraft.HandbookSpeedup;

public sealed class HandbookSpeedupSystem : ModSystem
{
    private const string Id = "prospercraft.handbookspeedup";
    private Harmony? harmony;

    public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Client;

    public override void StartClientSide(ICoreClientAPI api)
    {
        harmony = new Harmony(Id);
        HandbookCache.Reset();
        Try("separate handbook recipe cache", () => HandbookCache.Patch(harmony, api.ModLoader.GetMod("aculinaryartillery")?.Systems.FirstOrDefault()?.GetType().Assembly));
        Try("faster item names", () => FastLang.Patch(harmony));
        if (api.ModLoader.GetMod("questline")?.Systems.FirstOrDefault()?.GetType().Assembly is { } questline)
            Try("background index for Questline", () => new QuestlineIndex(api, Mod.Logger, questline).Patch(harmony));
    }

    private void Try(string what, Action patch)
    {
        try { patch(); Mod.Logger.Notification("Active: " + what); }
        catch (Exception e) { Mod.Logger.Warning("Not active: {0} ({1})", what, e.Message); }
    }

    public override void Dispose()
    {
        QuestlineIndex.Stop();
        harmony?.UnpatchAll(Id);
        HandbookCache.Reset();
    }
}
