# Handbook Speedup 1.0.2

Client-side fix for the long freeze when the handbook is first opened in large modpacks. Vintage Story 1.22.7+. It works on any server. Server owners can add the same ZIP to the server to require it for every player; it does nothing on the server itself.

1. **Faster names.** For names without an exact translation, the game tests every wildcard pattern of every mod on each lookup. This mod skips patterns that cannot match and remembers results. Answers are identical.
2. **Questline.** Questline names every item in the game the first time its Reference tab (H) opens. This mod builds that same index on the game's handbook loading thread after joining. If H is pressed before it is ready, the book opens at once with guides, says items are still loading, then fills them in (or jumps to the item you asked for).
3. **Crash fix (1.0.2).** The game, and A Culinary Artillery, fill the handbook's recipe entries on a background thread, in the same unlocked cache where block meshes are stored. If both add at the same moment the cache is damaged and the game can close, for example with `InvalidCastException: Unable to cast object of type 'MeshData' to type 'Dictionary<CookingRecipeIngredient, ...>'`. This mod keeps the handbook's entries in a thread-safe store of their own.

If the installed Questline has a different layout, part 2 stays off; if preparing the index fails, Questline builds it itself as before. The client log says what is active and how long the index took.

## Build / test

`./verify.sh` with `VINTAGE_STORY`, `MODS`, `QUESTLINE` and `ACA` set (see the script). It compares every answer with the game's own on real language files, and the index with the one the real Questline DLL builds. It also reproduces the crash with the unpatched loaders, then repeats thousands of simulated logins with the fix. Drawing is not covered.

**For the Vintage Story developers** — Anego Studios and the original game authors may [reuse any of our own code in the game](UPSTREAM-PERMISSION.md), including in commercial releases.
