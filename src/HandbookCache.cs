using System.Collections.Concurrent;
using System.Reflection;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Util;
using Vintagestory.GameContent;
using Vintagestory.API.Client;

namespace ProsperCraft.HandbookSpeedup;

/// <summary>
/// The game (and A Culinary Artillery) fills the handbook's recipe entries on a background thread, in the same unlocked
/// dictionary where other threads store block meshes. When two threads add at the same moment an entry can end up holding
/// the other one's value, or a lookup can miss an entry that is there, and the game closes. This keeps the handbook's
/// entries in a thread-safe store of their own; everything else still goes to the game's cache.
/// </summary>
public static class HandbookCache
{
    private const string Meals = "valstacksbying-", Pies = "handbookpierecipes", Stacks = "handbookallstacks";

    private static readonly MethodInfo gameTryGet = AccessTools.Method(typeof(ObjectCacheUtil), "TryGet");
    private static readonly MethodInfo gameGetOrCreate = AccessTools.Method(typeof(ObjectCacheUtil), "GetOrCreate");
    private static readonly MethodInfo ourTryGet = AccessTools.Method(typeof(HandbookCache), nameof(TryGet));
    private static readonly MethodInfo ourGetOrCreate = AccessTools.Method(typeof(HandbookCache), nameof(GetOrCreate));

    private static ConcurrentDictionary<string, object> store = new();

    /// <summary>Entries belong to one session: items and recipes differ between servers.</summary>
    public static void Reset() => store = new();

    /// <summary>Readers go first, so a later failure cannot leave entries where nothing looks for them.</summary>
    public static int Patch(Harmony harmony, Assembly? culinaryArtillery)
    {
        int count = Redirect(harmony, typeof(MealstackTextComponent), 2)
            + Redirect(harmony, typeof(GuiHandbookMealRecipePage), 1)
            + Redirect(harmony, typeof(CollectibleBehaviorHandbookTextAndExtraInfo), 2);
        if (culinaryArtillery != null)
            foreach (string name in new[] { "ACulinaryArtillery.Util.HandbookInfoExtensions", "ACulinaryArtillery.HandbookCreatePagesPatch" })
                count += Redirect(harmony, culinaryArtillery.GetType(name) ?? throw new MissingMemberException(name + " was not found"), 1);
        return count + Redirect(harmony, typeof(ModSystemSurvivalHandbook), 3);
    }

    private static int Redirect(Harmony harmony, Type type, int expected)
    {
        // Nested types hold the code of lambdas.
        var found = type.GetNestedTypes(BindingFlags.NonPublic).Append(type)
            .SelectMany(t => AccessTools.GetDeclaredMethods(t).Cast<MethodBase>().Concat(AccessTools.GetDeclaredConstructors(t)))
            .Where(m => !m.IsAbstract && !m.ContainsGenericParameters && UsesEntries(m)).ToList();
        if (found.Count < expected) throw new MissingMemberException($"{type.Name} has a different layout");
        foreach (MethodBase method in found) harmony.Patch(method, transpiler: new(typeof(HandbookCache), nameof(Transpile)));
        return found.Count;
    }

    private static bool UsesEntries(MethodBase method)
    {
        if (method.GetMethodBody() == null) return false;
        var code = PatchProcessor.GetOriginalInstructions(method);
        return code.Any(c => c.operand is Meals or Pies or Stacks) && code.Any(c => Replacement(c) != null);
    }

    private static MethodInfo? Replacement(CodeInstruction code)
    {
        if (code.operand is not MethodInfo { IsGenericMethod: true } call) return null;
        MethodInfo open = call.GetGenericMethodDefinition();
        MethodInfo? ours = open == gameTryGet ? ourTryGet : open == gameGetOrCreate ? ourGetOrCreate : null;
        return ours?.MakeGenericMethod(call.GetGenericArguments());
    }

    private static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> code)
    {
        foreach (CodeInstruction instruction in code)
        {
            if (Replacement(instruction) is { } ours) instruction.operand = ours;
            yield return instruction;
        }
    }

    private static bool IsOurs(string key) => key is Pies or Stacks || key.StartsWith(Meals, StringComparison.Ordinal);

    public static T? TryGet<T>(ICoreAPI api, string key) =>
        IsOurs(key) && store.TryGetValue(key, out object? value) ? (T)value : ObjectCacheUtil.TryGet<T>(api, key);

    public static T GetOrCreate<T>(ICoreAPI api, string key, CreateCachableObjectDelegate<T> create)
    {
        if (!IsOurs(key)) return ObjectCacheUtil.GetOrCreate(api, key, create);
        var entries = store;
        if (entries.TryGetValue(key, out object? value)) return (T)value;
        // Other mods look the item list up in the game's cache, so it is kept there too.
        T made = key == Stacks ? ObjectCacheUtil.GetOrCreate(api, key, create) : create();
        return made is null ? made : (T)entries.GetOrAdd(key, made);
    }
}
