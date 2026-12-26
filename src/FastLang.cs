using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Util;

namespace ProsperCraft.HandbookSpeedup;

/// <summary>
/// The game tests a name without an exact translation against every wildcard pattern of every mod, each time it is asked.
/// This gives the same answers, but skips patterns that cannot match and remembers the result.
/// </summary>
public static class FastLang
{
    private const int MaxRemembered = 200_000;
    private static readonly AccessTools.FieldRef<TranslationService, Dictionary<string, string>> Entries = AccessTools.FieldRefAccess<TranslationService, Dictionary<string, string>>("entryCache");
    private static readonly AccessTools.FieldRef<TranslationService, Dictionary<string, KeyValuePair<Regex, string>>> Patterns = AccessTools.FieldRefAccess<TranslationService, Dictionary<string, KeyValuePair<Regex, string>>>("regexCache");
    private static readonly AccessTools.FieldRef<TranslationService, Dictionary<string, string>> Prefixes = AccessTools.FieldRefAccess<TranslationService, Dictionary<string, string>>("wildcardCache");
    private static readonly AccessTools.FieldRef<TranslationService, HashSet<string>> NotFound = AccessTools.FieldRefAccess<TranslationService, HashSet<string>>("notFound");
    private static readonly AccessTools.FieldRef<TranslationService, ILogger> Log = AccessTools.FieldRefAccess<TranslationService, ILogger>("logger");
    private static readonly Action<TranslationService> EnsureLoaded = AccessTools.MethodDelegate<Action<TranslationService>>(AccessTools.Method(typeof(TranslationService), "EnsureLoaded"));
    private static readonly System.Func<TranslationService, string, object[], string> Format = AccessTools.MethodDelegate<System.Func<TranslationService, string, object[], string>>(AccessTools.Method(typeof(TranslationService), "Format"));

    private static readonly ConditionalWeakTable<TranslationService, Index> indexes = new();

    private readonly record struct Found(bool Any, string? Text);

    private sealed class Index(Dictionary<string, KeyValuePair<Regex, string>> patterns, Dictionary<string, string> prefixes)
    {
        private readonly KeyValuePair<string, string>[] prefixList = prefixes.ToArray();
        private readonly (string Start, Regex Regex, string Text)[] patternList = patterns.Select(p => (LiteralStart(p.Key), p.Value.Key, p.Value.Value)).ToArray();
        private readonly ConcurrentDictionary<string, Found> remembered = new();

        public bool Current(TranslationService lang) => Patterns(lang) == patterns && Prefixes(lang) == prefixes;

        public Found Find(string key)
        {
            if (remembered.TryGetValue(key, out Found found)) return found;
            found = Search(key);
            if (remembered.Count >= MaxRemembered) remembered.Clear();
            remembered[key] = found;
            return found;
        }

        // Same order as the game: trailing wildcards first, then patterns, first match wins.
        private Found Search(string key)
        {
            foreach (var pair in prefixList)
                if (key.StartsWithFast(pair.Key)) return new(true, pair.Value);
            foreach (var (start, regex, text) in patternList)
                if (key.StartsWith(start, StringComparison.Ordinal) && regex.IsMatch(key)) return new(true, text);
            return default;
        }
    }

    /// <summary>The plain text any match of this language key must begin with. The game does not escape keys, so stop at anything special.</summary>
    public static string LiteralStart(string key)
    {
        if (key.Contains('|')) return "";
        int end = 0;
        while (end < key.Length && (char.IsAsciiLetterOrDigit(key[end]) || key[end] is '_' or '-' or ':' or '/' or ' ' or ',')) end++;
        if (end > 0 && end < key.Length && key[end] is '?' or '+' or '{') end = Math.Max(0, end - 1);
        return key[..end];
    }

    private static Index IndexFor(TranslationService lang)
    {
        if (indexes.TryGetValue(lang, out Index? index) && index.Current(lang)) return index;
        index = new Index(Patterns(lang), Prefixes(lang));
        indexes.AddOrUpdate(lang, index);
        return index;
    }

    public static void Patch(Harmony harmony)
    {
        Type lang = typeof(TranslationService), self = typeof(FastLang);
        HarmonyMethod changed = new(self, nameof(Changed));
        foreach (string load in new[] { "Load", "PreLoad", "PreLoadModWorldConfig" })
            harmony.Patch(AccessTools.Method(lang, load), postfix: changed);
        harmony.Patch(AccessTools.Method(lang, "GetMatchingIfExists"), prefix: new(self, nameof(GetMatchingIfExists)));
        harmony.Patch(AccessTools.Method(lang, "HasTranslation", new[] { typeof(string), typeof(bool), typeof(bool) }), prefix: new(self, nameof(HasTranslation)));
    }

    private static void Changed(TranslationService __instance) => indexes.Remove(__instance);

    private static string WithDomain(string key) => key.Contains(':') ? key : "game:" + key;

    private static bool GetMatchingIfExists(TranslationService __instance, string key, object[] args, ref string? __result)
    {
        EnsureLoaded(__instance);
        key = WithDomain(key);
        if (Entries(__instance).TryGetValue(key, out string? exact)) { __result = Format(__instance, exact, args); return false; }
        Found found = IndexFor(__instance).Find(key);
        __result = found.Any ? Format(__instance, found.Text!, args) : null;
        return false;
    }

    private static bool HasTranslation(TranslationService __instance, string key, bool findWildcarded, bool logErrors, ref bool __result)
    {
        EnsureLoaded(__instance);
        key = WithDomain(key);
        __result = Entries(__instance).ContainsKey(key) || findWildcarded && IndexFor(__instance).Find(key).Any;
        if (!__result && findWildcarded && logErrors && !key.Contains("desc-") && NotFound(__instance).Add(key))
            Log(__instance).VerboseDebug("Lang key not found: " + key.Replace("{", "{{").Replace("}", "}}"));
        return false;
    }
}
