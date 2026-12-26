using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Text.RegularExpressions;
using HarmonyLib;
using Newtonsoft.Json;
using ProsperCraft.HandbookSpeedup;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

static class LangTest
{
    public static void Run(string game, string mods)
    {
        var log = Stub.Make<ILogger>((m, _) => Stub.Default(m));
        TranslationService Load()
        {
            var lang = new TranslationService("en", log);
            object[] caches = new[] { "entryCache", "regexCache", "wildcardCache" }.Select(f => AccessTools.Field(typeof(TranslationService), f).GetValue(lang)!).ToArray();
            void Add(string json, string domain)
            {
                try { AccessTools.Method(typeof(TranslationService), "LoadEntries").Invoke(lang, caches.Concat(new object[] { JsonConvert.DeserializeObject<Dictionary<string, string>>(json)!, domain }).ToArray()); }
                catch (JsonException) { }
            }
            foreach (string f in Directory.GetFiles(Path.Combine(game, "assets"), "en.json", SearchOption.AllDirectories)) Add(File.ReadAllText(f), "game");
            // Newest file of each mod, as the names carry versions.
            foreach (string zip in Directory.GetFiles(mods, "*.zip").GroupBy(z => Regex.Replace(Path.GetFileName(z).ToLowerInvariant(), @"[\W_]*v?[._]?\d.*$", "")).Select(g => g.MaxBy(File.GetLastWriteTimeUtc)!).Order())
                using (var archive = ZipFile.OpenRead(zip))
                    foreach (var entry in archive.Entries)
                        if (Regex.Match(entry.FullName, @"^assets/([^/]+)/lang/en\.json$") is { Success: true } m)
                            Add(new StreamReader(entry.Open()).ReadToEnd(), m.Groups[1].Value);
            AccessTools.Field(typeof(TranslationService), "loaded").SetValue(lang, true);
            return lang;
        }

        TranslationService lang = Load();
        var patterns = (Dictionary<string, KeyValuePair<Regex, string>>)AccessTools.Field(typeof(TranslationService), "regexCache").GetValue(lang)!;
        var prefixes = (Dictionary<string, string>)AccessTools.Field(typeof(TranslationService), "wildcardCache").GetValue(lang)!;
        var random = new Random(1);
        var exact = ((Dictionary<string, string>)AccessTools.Field(typeof(TranslationService), "entryCache").GetValue(lang)!).Keys.ToArray();
        string Fill(string k) => Regex.Replace(k, @"\*", _ => new[] { "", "oak", "x-y", "copper", "1" }[random.Next(5)]);
        var keys = patterns.Keys.Select(Fill).Concat(prefixes.Keys.Select(p => p + "oak"))
            .Concat(exact.Where(_ => random.Next(40) == 0)).Concat(exact.Where(_ => random.Next(40) == 0).Select(k => k + "-zz"))
            .Concat(new[] { "", ":", "nothing", "game:", "block-nope-*", "item\nx" }).Distinct().OrderBy(_ => random.Next()).Take(6000).ToArray();
        Console.WriteLine($"{exact.Length} exact, {patterns.Count} patterns, {prefixes.Count} trailing wildcards; {keys.Length} keys");

        (string?, bool, bool)[] Ask(out double seconds)
        {
            var clock = Stopwatch.StartNew();
            var answers = keys.Select(k => ((string?)lang.GetMatchingIfExists(k, "A", "B", "C", "D"), lang.HasTranslation(k), lang.HasTranslation(k, false))).ToArray();
            seconds = clock.Elapsed.TotalSeconds;
            return answers;
        }
        lang.InitialiseSearch();
        var before = Ask(out double slow);
        var notFound = (HashSet<string>)AccessTools.Field(typeof(TranslationService), "notFound").GetValue(lang)!;
        var missing = notFound.ToHashSet(); notFound.Clear();
        FastLang.Patch(new Harmony("test"));
        var after = Ask(out double first);
        Ask(out double again);
        for (int i = 0; i < keys.Length; i++)
            if (before[i] != after[i]) throw new Exception($"{keys[i]}: game {before[i]}, ours {after[i]}");
        if (!missing.SetEquals(notFound)) throw new Exception("Missing-key logging differs");
        Console.WriteLine($"All {keys.Length} answers identical ({before.Count(b => b.Item2)} found, {missing.Count} missing keys logged the same). Game {slow:0.00} s, ours {first:0.00} s, repeated {again:0.000} s");

        // Reloaded languages must not keep old answers.
        string unknown = keys.Where((k, n) => before[n].Item1 == null && k.Contains(':')).First();
        prefixes[unknown] = "now something";
        AccessTools.Method(typeof(FastLang), "Changed").Invoke(null, new object[] { lang });
        if (lang.GetMatchingIfExists(unknown) != "now something") throw new Exception("Stale answer after reload");
        foreach (string load in new[] { "Load", "PreLoad", "PreLoadModWorldConfig" })
            if (Harmony.GetPatchInfo(AccessTools.Method(typeof(TranslationService), load))?.Postfixes.Count != 1) throw new Exception(load + " not hooked");
        Console.WriteLine("Reload clears remembered answers");
    }
}

public class Stub : DispatchProxy
{
    System.Func<MethodInfo, object?[], object?> handler = null!;
    public static T Make<T>(System.Func<MethodInfo, object?[], object?> handler) where T : class
    {
        T made = Create<T, Stub>(); ((Stub)(object)made).handler = handler; return made;
    }
    public static object? Default(MethodInfo m) => m.ReturnType.IsValueType && m.ReturnType != typeof(void) ? Activator.CreateInstance(m.ReturnType) : null;
    protected override object? Invoke(MethodInfo? m, object?[]? a) => handler(m!, a ?? Array.Empty<object?>());
}
