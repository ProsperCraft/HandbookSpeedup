using System.Collections;
using System.Diagnostics;
using System.Reflection;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Util;
using Vintagestory.GameContent;

namespace ProsperCraft.HandbookSpeedup;

/// <summary>
/// Questline names every item in the game the first time its Reference tab opens, freezing the game until done.
/// This builds the same index on the game's own handbook loading thread after joining and hands it over when ready.
/// If anything goes wrong, Questline builds it itself as before.
/// </summary>
public sealed class QuestlineIndex
{
    private enum Stage { NotStarted, Building, Ready, Failed }

    private static QuestlineIndex? active;

    private readonly ICoreClientAPI capi;
    private readonly ILogger log;
    private readonly FieldInfo stacksField, itemsField, searchField;
    private readonly ConstructorInfo newItem;
    private readonly System.Func<string, string> searchKey, baseName;
    private readonly MethodInfo showReference, resultRows;
    private readonly PropertyInfo onReferenceTab, results;
    private readonly FieldInfo refPage;
    private readonly MethodInfo ensureIndex;

    private volatile int stage;
    private Dictionary<string, ItemStack>? stacks;
    private IList? items;
    // Main thread only: the open book that was given an empty index, and the item it was asked for.
    private GuiDialog? waiting;
    private ItemStack? wanted;
    private string? wantedSearch;

    public QuestlineIndex(ICoreClientAPI capi, ILogger log, Assembly questline)
    {
        this.capi = capi;
        this.log = log;
        Type book = Need(questline.GetTypes().FirstOrDefault(t => t.Name == "GuiDialogQuestBook"), "book");
        Type text = Need(questline.GetTypes().FirstOrDefault(t => t.Name == "QuestText"), "text");
        Type item = Need(book.GetNestedType("RefItem", BindingFlags.NonPublic), "RefItem");
        stacksField = Need(AccessTools.Field(book, "stackByPageCode"), "stackByPageCode");
        itemsField = Need(AccessTools.Field(book, "items"), "items");
        searchField = Need(AccessTools.Field(book, "search"), "search");
        refPage = Need(AccessTools.Field(book, "refPage"), "refPage");
        if (stacksField.FieldType != typeof(Dictionary<string, ItemStack>) || itemsField.FieldType != typeof(List<>).MakeGenericType(item))
            throw new MissingMemberException("Questline's index has a different layout");
        newItem = Need(item.GetConstructor(new[] { typeof(ItemStack), typeof(string), typeof(string), typeof(string), typeof(string), typeof(string) }), "RefItem constructor");
        if (!newItem.GetParameters().Select(p => p.Name).SequenceEqual(new[] { "Stack", "PageCode", "Name", "Key", "FamilyKey", "Domain" }))
            throw new MissingMemberException("Questline's index items have a different layout");
        searchKey = Need(AccessTools.Method(book, "SearchKey"), "SearchKey").CreateDelegate<System.Func<string, string>>();
        baseName = Need(AccessTools.Method(text, "BaseName"), "BaseName").CreateDelegate<System.Func<string, string>>();
        ensureIndex = Need(AccessTools.Method(book, "EnsureIndex"), "EnsureIndex");
        showReference = Need(AccessTools.Method(book, "ShowReference"), "ShowReference");
        resultRows = Need(AccessTools.Method(book, "ResultRows"), "ResultRows");
        onReferenceTab = Need(AccessTools.Property(book, "OnReferenceTab"), "OnReferenceTab");
        results = Need(AccessTools.Property(book, "Results"), "Results");
    }

    private static T Need<T>(T? member, string name) where T : class => member ?? throw new MissingMemberException("Questline member not found: " + name);

    public void Patch(Harmony harmony)
    {
        Type self = typeof(QuestlineIndex);
        var loader = Need(AccessTools.Method(typeof(ModSystemSurvivalHandbook), "onCreatePagesAsync"), "handbook loader");
        harmony.Patch(ensureIndex, prefix: new(self, nameof(BeforeEnsureIndex)));
        harmony.Patch(showReference, prefix: new(self, nameof(BeforeShowReference)), postfix: new(self, nameof(AfterShowReference)));
        harmony.Patch(loader, prefix: new(self, nameof(BeforeLoadPages)));
        active = this;
    }

    public static void Stop() => active = null;

    // Runs on the game's handbook loading thread, which goes on to name the same items for the normal handbook.
    private static void BeforeLoadPages() => active?.Build();

    public void Build()
    {
        if (Interlocked.CompareExchange(ref stage, (int)Stage.Building, (int)Stage.NotStarted) != (int)Stage.NotStarted) return;
        try
        {
            var all = ObjectCacheUtil.TryGet<ItemStack[]>(capi, "handbookallstacks");
            if (all == null) { stage = (int)Stage.NotStarted; return; }
            var clock = Stopwatch.StartNew();
            var byCode = new Dictionary<string, ItemStack>();
            var list = (IList)Activator.CreateInstance(itemsField.FieldType)!;
            foreach (ItemStack stack in all)
            {
                if (capi.IsShuttingDown) return;
                string code = GuiHandbookItemStackPage.PageCodeForStack(stack);
                if (!byCode.TryAdd(code, stack)) continue;
                string name = stack.GetName();
                list.Add(newItem.Invoke(new object[] { stack, code, name, searchKey(name), searchKey(baseName(name)), stack.Collectible.Code.Domain }));
            }
            stacks = byCode;
            items = list;
            stage = (int)Stage.Ready;
            log.Notification("Handbook index of {0} items ready after {1:0.0} s in the background.", list.Count, clock.Elapsed.TotalSeconds);
        }
        catch (Exception e)
        {
            stage = (int)Stage.Failed;
            log.Warning("Could not prepare the handbook in the background; it will load on first open instead.");
            log.Error(e);
        }
        capi.Event.EnqueueMainThreadTask(Deliver, "handbookspeedup-ready");
    }

    private static void BeforeEnsureIndex(GuiDialog __instance) => active?.Prepare(__instance);

    private void Prepare(GuiDialog book)
    {
        if (stacksField.GetValue(book) != null) return;
        if (stage == (int)Stage.Ready) Fill(book, stacks!, items!);
        else if (stage == (int)Stage.Building)
        {
            // Open at once with guides only; items follow in Deliver.
            Fill(book, new Dictionary<string, ItemStack>(), (IList)Activator.CreateInstance(itemsField.FieldType)!);
            waiting = book;
            capi.ShowChatMessage("Handbook items are still loading and will appear shortly.");
        }
    }

    private void Fill(GuiDialog book, Dictionary<string, ItemStack>? byCode, IList? list)
    {
        stacksField.SetValue(book, byCode);
        itemsField.SetValue(book, list);
    }

    private static void BeforeShowReference(GuiDialog __instance, ItemStack stack)
    {
        if (active is not { } self) return;
        self.Prepare(__instance);
        self.wanted = self.waiting == __instance ? stack : null;
    }

    private static void AfterShowReference(GuiDialog __instance)
    {
        if (active is { wanted: not null } self) self.wantedSearch = self.searchField.GetValue(__instance) as string;
    }

    private void Deliver()
    {
        if (active != this || waiting is not { } book) return;
        waiting = null;
        ItemStack? stack = wanted;
        wanted = null;
        // After a failure the empty index is taken away again, so Questline builds its own on the next use.
        bool ready = stage == (int)Stage.Ready;
        Fill(book, ready ? stacks : null, ready ? items : null);
        if (!ready || !book.IsOpened() || !(bool)onReferenceTab.GetValue(book)!) return;
        if (stack != null && refPage.GetValue(book) == null && (searchField.GetValue(book) as string) == wantedSearch)
        {
            searchField.SetValue(book, "");
            showReference.Invoke(book, new object[] { stack });
            return;
        }
        object? shown = results.GetValue(book);
        if (shown != null) AccessTools.Method(shown.GetType(), "SetRows").Invoke(shown, new[] { resultRows.Invoke(book, null), refPage.GetValue(book) });
    }
}
