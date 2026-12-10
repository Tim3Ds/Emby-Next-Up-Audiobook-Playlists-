using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

// Reflection-only smoke check of the built plugin assembly against
// the Emby 4.10 reference assemblies. Does NOT execute plugin code
// and does NOT prove runtime behaviour inside a live Emby server.
// Usage: SmokeCheck <plugin.dll> <dir with Emby reference DLLs>
//
// Since v0.1.1 the plugin is ONE self-contained assembly: the rules
// engine is compiled in, because Emby loads plugins-folder DLLs in
// isolation and a separate EmbyNextUpPlugin.Core.dll reference does
// not resolve at runtime (the v0.1.0 FileNotFoundException). The
// checks below pin that shape so it cannot regress silently.
internal static class Program
{
    private static int _failures;

    private static void Check(string name, bool cond)
    {
        Console.WriteLine((cond ? "PASS  " : "FAIL  ") + name);
        if (!cond) _failures++;
    }

    private static int Main(string[] args)
    {
        var pluginPath = args[0];
        var refDir = args[1];

        var paths = new List<string> { pluginPath };
        paths.AddRange(Directory.GetFiles(refDir, "*.dll"));
        var runtimeDir = Directory.GetDirectories(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "tools/dotnet/shared/Microsoft.NETCore.App")).OrderBy(x => x).Last();
        paths.AddRange(Directory.GetFiles(runtimeDir, "*.dll"));
        var seen = new HashSet<string>();
        paths = paths.Where(p => seen.Add(Path.GetFileName(p))).ToList();

        var ctx = new MetadataLoadContext(new PathAssemblyResolver(paths));
        var pluginAsm = ctx.LoadFromAssemblyPath(pluginPath);

        // Every reference of the plugin assembly must resolve.
        foreach (var refName in pluginAsm.GetReferencedAssemblies())
        {
            Assembly resolved = null;
            try { resolved = ctx.LoadFromAssemblyName(refName); } catch { }
            Check("reference resolves: " + refName.Name, resolved != null);
        }

        var plugin = pluginAsm.GetType("EmbyNextUpPlugin.Plugin");
        Check("Plugin type exists", plugin != null);
        var chain = new List<string>();
        for (var t = plugin; t != null; t = t.BaseType) chain.Add(t.FullName);
        Check("Plugin derives from BasePlugin<PluginConfiguration>",
            chain.Any(c => c != null && c.StartsWith("MediaBrowser.Common.Plugins.BasePlugin`1")));
        Check("Plugin is public, non-abstract", plugin.IsPublic && !plugin.IsAbstract);
        var ctorParams = plugin.GetConstructors().SelectMany(c => c.GetParameters()).Select(p => p.ParameterType.Name).ToList();
        Check("Plugin ctor takes (IApplicationPaths, IXmlSerializer, ...)",
            ctorParams.Contains("IApplicationPaths") && ctorParams.Contains("IXmlSerializer"));

        var config = pluginAsm.GetType("EmbyNextUpPlugin.PluginConfiguration");
        Check("PluginConfiguration derives from BasePluginConfiguration",
            config != null && config.BaseType != null && config.BaseType.FullName == "MediaBrowser.Model.Plugins.BasePluginConfiguration");

        var task = pluginAsm.GetType("EmbyNextUpPlugin.RefreshNextUpTask");
        Check("RefreshNextUpTask exists", task != null);
        Check("RefreshNextUpTask implements IScheduledTask",
            task.GetInterfaces().Any(i => i.FullName == "MediaBrowser.Model.Tasks.IScheduledTask"));

        // Single-assembly shape (the v0.1.1 fix): no reference to a
        // separate Core assembly, and the engine types live inside
        // the plugin assembly itself.
        Check("Plugin has NO reference to EmbyNextUpPlugin.Core",
            pluginAsm.GetReferencedAssemblies().All(r => r.Name != "EmbyNextUpPlugin.Core"));
        var engine = pluginAsm.GetType("EmbyNextUpPlugin.Core.NextUpEngine");
        Check("NextUpEngine exists inside the plugin assembly", engine != null);
        var dto = pluginAsm.GetType("EmbyNextUpPlugin.Core.AudioItemDto");
        Check("AudioItemDto exists inside the plugin assembly", dto != null);

        Console.WriteLine();
        Console.WriteLine(_failures == 0 ? "SMOKE CHECK PASSED" : _failures + " SMOKE CHECK(S) FAILED");
        return _failures == 0 ? 0 : 1;
    }
}
