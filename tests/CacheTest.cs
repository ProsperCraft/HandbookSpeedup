using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using ProsperCraft.HandbookSpeedup;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Util;
using Vintagestory.GameContent;

/// <summary>Runs the real loaders of the game and A Culinary Artillery while another thread adds meshes to the shared cache.</summary>
static class CacheTest
{
    const int Recipes = 1500;
    static int checks;
    static void Check(bool ok, string name) { checks++; if (!ok) throw new Exception(name); }

    // The error from the crash report: a mesh where the handbook's recipe entry should be.
    static int meshInstead;
    static void Note(Exception e) { if (e is InvalidCastException && e.Message.Contains("MeshData' to type 'System.Collections.Generic.Dictionary")) meshInstead++; }

    static ICoreClientAPI Api(Dictionary<string, object> cache)
    {
        cache["handbookallstacks"] = new[] { new ItemStack(new Item { Code = new AssetLocation("game", "thing") }, 1) };
        return Stub.Make<ICoreClientAPI>((m, a) => m.Name switch { "get_ObjectCache" => cache, "get_Side" => EnumAppSide.Client, _ => Stub.Default(m) });
    }

    public static void Run(string aca, bool original)
    {
        var game = AccessTools.Method(typeof(ModSystemSurvivalHandbook), "CreateCachedMealRecipeStacks");
        Type extensions = Assembly.LoadFrom(aca).GetType("ACulinaryArtillery.Util.HandbookInfoExtensions")!;
        var artillery = AccessTools.Method(extensions, "CreateCachedMealRecipeStacks");
        var recipes = Enumerable.Range(0, Recipes).Select(i => new CookingRecipe { Code = "meal" + i, Ingredients = Array.Empty<CookingRecipeIngredient>() }).ToArray();

        // One session: both loaders on one thread, meshes on this one. Returns the number of damaged or failed entries.
        (int Failed, int InShared) Session(bool patched)
        {
            var cache = new Dictionary<string, object>();
            var capi = Api(cache);
            if (patched) HandbookCache.GetOrCreate(capi, "handbookallstacks", () => Array.Empty<ItemStack>()); // as the game does on joining
            var handbook = (ModSystemSurvivalHandbook)RuntimeHelpers.GetUninitializedObject(typeof(ModSystemSurvivalHandbook));
            AccessTools.Field(typeof(ModSystemSurvivalHandbook), "capi").SetValue(handbook, capi);
            var vanilla = game.CreateDelegate<Action<CookingRecipe>>(handbook);
            int failed = 0; bool done = false;
            using var start = new Barrier(2);
            var loader = new Thread(() =>
            {
                start.SignalAndWait();
                foreach (var r in recipes) try { vanilla(r); } catch (Exception e) { failed++; Note(e); }
                foreach (var r in recipes) try { if (artillery.Invoke(null, new object[] { capi, r }) == null) failed++; } catch (Exception e) { failed++; Note(e.InnerException ?? e); }
                Volatile.Write(ref done, true);
            });
            loader.Start(); start.SignalAndWait();
            for (int i = 0; i < 40_000 && !Volatile.Read(ref done); i++)
                try { cache["mesh" + i] = new MeshData(false); } catch { failed++; }
            loader.Join();
            return (failed, cache.Count(e => e.Key?.StartsWith("valstacksbying-") == true));
        }

        var clock = System.Diagnostics.Stopwatch.StartNew();
        if (original)
        {
            int before = 0, sessions = 0;
            while (meshInstead == 0 && clock.Elapsed.TotalSeconds < 20) { before += Session(false).Failed; sessions++; }
            Console.WriteLine($"Unpatched: {before} failures after {sessions} simulated logins, {meshInstead} of them the reported crash");
            Check(meshInstead > 0, "The reported crash should be reproducible");
            if (Environment.GetEnvironmentVariable("SAMEPROCESS") == null) return;
        }

        var harmony = new Harmony("cachetest");
        int patched = HandbookCache.Patch(harmony, extensions.Assembly);
        Check(patched >= 11, "All readers and writers redirected: " + patched);
        foreach (string name in new[] { "Event_LevelFinalize", "onCreatePagesAsync", "CreateCachedMealRecipeStacks" })
            Check(Harmony.GetPatchInfo(AccessTools.Method(typeof(ModSystemSurvivalHandbook), name))?.Transpilers.Count == 1, name + " redirected");
        Console.WriteLine($"{patched} methods redirected");
        int rounds = 4000, after = 0;
        clock.Restart();
        int ran = 0;
        for (; ran < rounds && clock.Elapsed.TotalSeconds < 25; ran++)
        {
            HandbookCache.Reset();
            var (failed, inShared) = Session(true);
            after += failed;
            Check(inShared == 0, $"Nothing written to the shared cache by the handbook (round {ran}: {inShared})");
        }
        Console.WriteLine($"Patched: {after} failures after {ran} simulated logins");
        Check(after == 0, "No damaged entries");

        var joined = new Dictionary<string, object>(); var joinedApi = Api(joined);
        HandbookCache.Reset();
        var list = HandbookCache.GetOrCreate(joinedApi, "handbookallstacks", () => Array.Empty<ItemStack>());
        Check(ReferenceEquals(list, joined["handbookallstacks"]) && list.Length == 1, "Item list stays in the game's cache for other mods");
        joined.Clear();
        Check(ReferenceEquals(list, HandbookCache.TryGet<ItemStack[]>(joinedApi, "handbookallstacks")), "Item list read from our store");

        // Other keys keep using the game's cache; an entry only found there is still read.
        var plain = new Dictionary<string, object>(); var api = Api(plain);
        HandbookCache.Reset();
        Check(HandbookCache.GetOrCreate(api, "other", () => "x") == "x" && (string)plain["other"] == "x", "Other keys unchanged");
        plain["valstacksbying-old"] = "y";
        Check(HandbookCache.TryGet<string>(api, "valstacksbying-old") == "y", "Falls back to the game's cache");
        string first = HandbookCache.GetOrCreate(api, "valstacksbying-a", () => "1");
        Check(ReferenceEquals(first, HandbookCache.GetOrCreate(api, "valstacksbying-a", () => "2")) && HandbookCache.TryGet<string>(api, "valstacksbying-a") == "1", "Created once, then shared");
        HandbookCache.Reset();
        Check(HandbookCache.TryGet<string>(api, "valstacksbying-a") == null, "Cleared between sessions");
        harmony.UnpatchAll("cachetest");
        Console.WriteLine($"{checks} cache checks passed");
    }
}
