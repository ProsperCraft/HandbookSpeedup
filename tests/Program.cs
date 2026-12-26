// "lang": the game's own lookup against ours on real language files (MODS = folder of mod zips).
// "questline": Questline's own index against ours, and the hand-over (QUESTLINE = questline.dll).
// "crash" / "cache": the handbook's recipe entries while another thread adds meshes, without and with our fix (ACA = ACulinaryArtillery.dll).
// Separate runs, because in the game the fix is installed before the handbook code first runs.
using System.Reflection;

string game = Environment.GetEnvironmentVariable("VINTAGE_STORY")!;
AppDomain.CurrentDomain.AssemblyResolve += (_, a) =>
{
    string file = new AssemblyName(a.Name).Name + ".dll";
    return new[] { game, Path.Combine(game, "Lib"), Path.Combine(game, "Mods") }.Select(d => Path.Combine(d, file))
        .Where(File.Exists).Select(Assembly.LoadFrom).FirstOrDefault();
};
if (args[0] == "lang") LangTest.Run(game, Environment.GetEnvironmentVariable("MODS")!);
else if (args[0] is "crash" or "cache") CacheTest.Run(Environment.GetEnvironmentVariable("ACA")!, args[0] == "crash");
else QuestlineTest.Run(Environment.GetEnvironmentVariable("QUESTLINE")!);
