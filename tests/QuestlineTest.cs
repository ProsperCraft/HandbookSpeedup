using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using ProsperCraft.HandbookSpeedup;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

static class QuestlineTest
{
    static int checks;
    static void Check(bool ok, string name) { checks++; if (!ok) throw new Exception(name); }

    sealed class NamedItem(string name) : Item
    {
        public static bool Fail;
        public override string GetHeldItemName(ItemStack stack) => Fail ? throw new Exception("test failure") : name;
    }

    public static void Run(string path)
    {
        Assembly questline = Assembly.LoadFrom(path);
        Type bookType = questline.GetTypes().First(t => t.Name == "GuiDialogQuestBook");
        var stacks = Enumerable.Range(0, 500).Select(i => new ItemStack(new NamedItem(i % 7 == 0 ? $"Plank  (Oak) ({i})" : $"Thing É{i}") { Code = new AssetLocation(i % 2 == 0 ? "game" : "mod", "thing-" + i % 450) }, 1)).ToArray();
        var cache = new Dictionary<string, object> { ["handbookallstacks"] = stacks };
        var tasks = new Queue<Action>(); var said = new List<string>(); var warned = new List<string>();
        var events = Stub.Make<IClientEventAPI>((m, a) => { if (m.Name == "EnqueueMainThreadTask") tasks.Enqueue((Action)a[0]!); return Stub.Default(m); });
        var log = Stub.Make<ILogger>((m, a) => { if (m.Name == "Warning") warned.Add(a[0]!.ToString()!); return Stub.Default(m); });
        var capi = Stub.Make<ICoreClientAPI>((m, a) =>
        {
            if (m.Name == "ShowChatMessage") said.Add((string)a[0]!);
            return m.Name switch { "get_ObjectCache" => cache, "get_Event" => events, "get_Logger" => log, "get_Side" => EnumAppSide.Client, _ => Stub.Default(m) };
        });

        var lang = new Vintagestory.API.Config.TranslationService("en", log);
        AccessTools.Field(lang.GetType(), "loaded").SetValue(lang, true);
        Vintagestory.API.Config.Lang.AvailableLanguages["en"] = lang;
        AccessTools.Property(typeof(Vintagestory.API.Config.Lang), "CurrentLocale").SetValue(null, "en");

        GuiDialog Book()
        {
            var book = (GuiDialog)RuntimeHelpers.GetUninitializedObject(bookType);
            AccessTools.Field(bookType, "capi").SetValue(book, capi);
            var guides = AccessTools.Field(bookType, "guides"); guides.SetValue(book, Activator.CreateInstance(guides.FieldType));
            AccessTools.Field(bookType, "search").SetValue(book, "");
            var client = AccessTools.Field(bookType, "client"); client.SetValue(book, RuntimeHelpers.GetUninitializedObject(client.FieldType));
            return book;
        }
        void Ensure(GuiDialog b) => AccessTools.Method(bookType, "EnsureIndex").Invoke(b, null);
        IDictionary ByCode(GuiDialog b) => (IDictionary)AccessTools.Field(bookType, "stackByPageCode").GetValue(b)!;
        IList Items(GuiDialog b) => (IList)AccessTools.Field(bookType, "items").GetValue(b)!;
        bool Same(GuiDialog a, GuiDialog b) => ByCode(a).Count == ByCode(b).Count && ByCode(a).Keys.Cast<string>().All(k => ReferenceEquals(ByCode(a)[k], ByCode(b)[k]))
            && Items(a).Cast<object>().SequenceEqual(Items(b).Cast<object>());

        var original = Book(); Ensure(original);
        Check(Items(original).Count == 450, "Questline's own index");

        var harmony = new Harmony("test");
        // Drawing needs a running game, so only the redraw itself is left out.
        harmony.Patch(AccessTools.Method(bookType, "Show"), prefix: new(typeof(QuestlineTest), nameof(Skip)));
        harmony.Patch(AccessTools.Method(bookType, "Compose"), prefix: new(typeof(QuestlineTest), nameof(Skip)));
        harmony.Patch(AccessTools.Method(bookType, "Remember"), prefix: new(typeof(QuestlineTest), nameof(Skip)));
        QuestlineIndex Start() { var index = new QuestlineIndex(capi, log, questline); index.Patch(harmony); return index; }
        void SetStage(QuestlineIndex index, int stage) => AccessTools.Field(typeof(QuestlineIndex), "stage").SetValue(index, stage);

        var index = Start();
        var early = Book(); Ensure(early);
        Check(Same(original, early), "Not started: Questline builds its own as before");

        index = Start(); index.Build();
        var ready = Book(); Ensure(ready);
        Check(Same(original, ready), "Ready: identical index handed over");
        Check(said.Count == 0, "No loading message when ready");
        tasks.Clear();

        // Opened on an item while still building
        index = Start(); SetStage(index, 1);
        var open = Book(); AccessTools.Field(typeof(GuiDialog), "opened").SetValue(open, true);
        var show = AccessTools.Method(bookType, "ShowReference"); var refPage = AccessTools.Field(bookType, "refPage");
        show.Invoke(open, new object[] { stacks[8] });
        Check(ByCode(open).Count == 0 && said.Count == 1 && refPage.GetValue(open) == null, "Building: opens at once without items");
        Ensure(open); Check(said.Count == 1, "Loading message shown once");
        SetStage(index, 0); index.Build(); tasks.Dequeue()();
        Check(Same(original, open), "Items delivered to the open book");
        Check((string?)refPage.GetValue(open) == "item:" + GuiHandbookItemStackPage.PageCodeForStack(stacks[8]), "Then jumps to the requested item");

        // Failure falls back to Questline's own index
        index = Start(); SetStage(index, 1);
        var failed = Book(); Ensure(failed);
        NamedItem.Fail = true; SetStage(index, 0); index.Build(); NamedItem.Fail = false; tasks.Dequeue()();
        Check(warned.Count == 1 && AccessTools.Field(bookType, "stackByPageCode").GetValue(failed) == null, "Failure removes the empty index");
        Ensure(failed); Check(Same(original, failed), "Failure: Questline builds its own");

        // The hook on the game's loader is really installed
        Check(Harmony.GetPatchInfo(AccessTools.Method(typeof(ModSystemSurvivalHandbook), "onCreatePagesAsync"))!.Prefixes.Any(), "Loader hook installed");
        Console.WriteLine($"{checks} Questline checks passed");
    }

    static bool Skip() => false;
}
