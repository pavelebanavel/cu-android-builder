using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using HarmonyLib;
using HarmonyLib.Public.Patching;
using Mono.Cecil;
using Mono.Cecil.Cil;
using MonoMod.Cil;

// Build-time Harmony patcher: applies a BepInEx 5 mod's patches to the port's own
// Assembly-CSharp.dll and writes the result back, so IL2CPP compiles the patched code.
//
//   modconv <in Assembly-CSharp.dll> <out.dll> <mod.dll>... [--search <dir>]...
//
// The patched methods are produced by Harmony's own HarmonyManipulator -- the exact code
// path a runtime detour uses -- but written into a Cecil method body that belongs to the
// output module, so the IL keeps referencing the game's own definitions instead of being
// copied through another module.
internal static class Program
{
    // Simple ALC that searches the given directories for dependencies.
    // Prefers assemblies already loaded in the default ALC (so shared assemblies like
    // 0Harmony, BepInEx, UnityEngine are the same instances as the converter uses).
    sealed class ModLoadContext : AssemblyLoadContext
    {
        readonly List<string> _probe;
        readonly HashSet<string> _sharedAssemblies = new(StringComparer.OrdinalIgnoreCase)
        {
            "0Harmony", "BepInEx", "Mono.Cecil", "MonoMod.Utils", "MonoMod.Backports",
            "MonoMod.Core", "MonoMod.ILHelpers", "MonoMod.RuntimeDetour",
            "UnityEngine", "UnityEngine.CoreModule", "UnityEngine.TilemapModule",
            "UnityEngine.Physics2DModule", "UnityEngine.UI", "UnityEngine.UIModule",
            "UnityEngine.InputLegacyModule", "UnityEngine.ParticleSystemModule",
            "UnityEngine.AnimationModule", "UnityEngine.IMGUIModule",
            "netstandard", "mscorlib", "System.Runtime", "System.Private.CoreLib"
        };

        public ModLoadContext(string name, IEnumerable<string> probe) : base(name, true)
        {
            _probe = probe.Where(Directory.Exists).Distinct(StringComparer.Ordinal).ToList();
        }

        protected override Assembly Load(AssemblyName name)
        {
            // First check if the assembly is already loaded in the default ALC (shared assemblies)
            if (_sharedAssemblies.Contains(name.Name))
            {
                try
                {
                    var existing = AssemblyLoadContext.Default.LoadFromAssemblyName(name);
                    if (existing != null) return existing;
                }
                catch (FileNotFoundException)
                {
                    // Not loaded in default ALC, fall through to probe directories
                }
            }

            foreach (var dir in _probe)
            {
                string path = Path.Combine(dir, name.Name + ".dll");
                if (File.Exists(path)) return LoadFromAssemblyPath(path);
            }
            return null;
        }
    }

    static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "rewrite")
            return RunRewrite(args.Skip(1).ToArray());

        if (args.Length < 3)
        {
            Console.Error.WriteLine("usage: modconv <in Assembly-CSharp.dll> <out.dll> <mod.dll>... [--search <dir>]... [--accessors <file>]");
            Console.Error.WriteLine("       modconv rewrite <mod.dll> <out.dll> [--search <dir>]... [--accessors-out <file>]");
            return 2;
        }

        string inPath = Path.GetFullPath(args[0]);
        string outPath = Path.GetFullPath(args[1]);
        var mods = new List<string>();
        var search = new List<string>();
        string accessorManifest = null;

        for (int i = 2; i < args.Length; i++)
        {
            if (args[i] == "--search")
            {
                if (i + 1 >= args.Length) { Console.Error.WriteLine("--search needs a directory"); return 2; }
                search.Add(Path.GetFullPath(args[++i]));
            }
            else if (args[i] == "--accessors")
            {
                if (i + 1 >= args.Length) { Console.Error.WriteLine("--accessors needs a file"); return 2; }
                accessorManifest = Path.GetFullPath(args[++i]);
            }
            else if (args[i].EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                mods.Add(Path.GetFullPath(args[i]));
            else
                search.Add(Path.GetFullPath(args[i]));
        }

        if (mods.Count == 0) { Console.Error.WriteLine("no mod assemblies given"); return 2; }

        // Directories the game assembly and the mods may pull references from.
        var probe = new List<string> { Path.GetDirectoryName(inPath) };
        probe.AddRange(search);
        probe.AddRange(mods.Select(Path.GetDirectoryName));
        // Converter's lib directory (0Harmony, MonoMod, etc.) must be in the probe for the ALC.
        probe.Add(Path.GetDirectoryName(typeof(Harmony).Assembly.Location) ?? ".");

        // Apply accessors to the game assembly BEFORE loading mods, so mod static
        // constructors (which construct FieldRef delegates via the accessor methods)
        // can find them.
        var resolver = new DefaultAssemblyResolver();
        foreach (var dir in probe.Where(Directory.Exists).Distinct(StringComparer.Ordinal))
            resolver.AddSearchDirectory(dir);

        var cecilPre = AssemblyDefinition.ReadAssembly(inPath, new ReaderParameters
        {
            AssemblyResolver = resolver,
            InMemory = true,
            ReadSymbols = false,
        });

        int preAccessors = 0;
        if (!string.IsNullOrEmpty(accessorManifest))
            preAccessors = AccessorSupport.Apply(cecilPre.MainModule, accessorManifest);
        if (preAccessors > 0) Console.WriteLine($"  pre-emitted {preAccessors} field accessors for mod loading");

        // Write the accessor-augmented game assembly to a temp file for the ALC to load.
        string tempGamePath = Path.Combine(Path.GetTempPath(), "modconv-game-" + Guid.NewGuid().ToString("N") + ".dll");
        cecilPre.Write(tempGamePath);

        try
        {
            var alc = new ModLoadContext("modconv", probe);
            var game = alc.LoadFromAssemblyPath(tempGamePath);
            Console.WriteLine($"game: {game.GetName().Name} {game.GetName().Version} ({game.GetTypes().Length} types)");

            // Harmony and MonoMod must stay the converter's own copies: the mods' [HarmonyPatch]
            // attributes have to be the same types we call PatchAll with.
            Harmony.DEBUG = true;
            HarmonyLib.Tools.Logger.ChannelFilter = HarmonyLib.Tools.Logger.LogChannel.All;
            HarmonyLib.Tools.Logger.MessageReceived += (_, e) =>
            {
                if (e.LogChannel is HarmonyLib.Tools.Logger.LogChannel.Error or HarmonyLib.Tools.Logger.LogChannel.Warn)
                    Console.WriteLine($"  [{e.LogChannel}] {e.Message}");
            };
            var patched = new List<MethodBase>();
            var loadedMods = new List<(string Path, Assembly Assembly)>();
            var failed = new List<string>();
            var plugins = new List<Type>();

            foreach (var modPath in mods)
            {
                string name = Path.GetFileNameWithoutExtension(modPath);
                Console.WriteLine($"\n=== {name}");
                Assembly mod;
                try { mod = alc.LoadFromAssemblyPath(modPath); }
                catch (Exception e) { Console.WriteLine($"  load failed: {e.GetType().Name}: {e.Message}"); failed.Add(name); continue; }
                loadedMods.Add((modPath, mod));

                foreach (var type in AllTypes(mod))
                {
                    if (!IsPlugin(type)) continue;
                    plugins.Add(type);
                    Console.WriteLine($"  plugin: {type.FullName}");
                }

                var harmony = new Harmony("modconv." + name);
                int classes = 0;
                foreach (var type in AllTypes(mod))
                {
                    if (!IsPatchClass(type)) continue;
                    classes++;
                    try
                    {
                        harmony.PatchAll(type);
                    }
                    catch (Exception e)
                    {
                        Console.WriteLine($"  ! {type.FullName}: {e.GetType().Name}: {e.Message}");
                    }
                }
                Console.WriteLine($"  patch classes: {classes}");

                var mine = harmony.GetPatchedMethods().ToList();
                Console.WriteLine($"  patched methods: {mine.Count}");
                foreach (var m in mine)
                {
                    var info = m.GetPatchInfo();
                    Console.WriteLine($"     {m.DeclaringType?.FullName}.{m.Name}  pre={info?.prefixes.Length ?? 0} post={info?.postfixes.Length ?? 0} trans={info?.transpilers.Length ?? 0} fin={info?.finalizers.Length ?? 0}");
                }
                patched.AddRange(mine);
            }

            if (patched.Count == 0)
            {
                Console.WriteLine("\nnothing was patched");
                return 1;
            }

            var cecil = AssemblyDefinition.ReadAssembly(inPath, new ReaderParameters
            {
                AssemblyResolver = resolver,
                InMemory = true,
                ReadSymbols = false,
            });

            int rewritten = 0;
            var proxies = new Dictionary<string, MethodDefinition>();
            foreach (var original in patched.Distinct())
            {
                MethodDefinition def;
                try { def = Find(cecil.MainModule, original); }
                catch (Exception e)
                {
                    Console.WriteLine($"  ! cannot map {original.DeclaringType?.FullName}.{original.Name}: {e.Message}");
                    continue;
                }
                if (def == null && EngineProxySupport.IsEngineMethod(original) && original is MethodInfo engineMethod)
                {
                    def = EngineProxySupport.Emit(cecil.MainModule, engineMethod, out var signature);
                    if (def != null)
                    {
                        proxies[signature] = def;
                        Console.WriteLine($"  proxy for {original.DeclaringType?.FullName}.{original.Name}");
                    }
                }
                if (def == null)
                {
                    Console.WriteLine($"  ! no Cecil definition for {original.DeclaringType?.FullName}.{original.Name}");
                    continue;
                }

                try
                {
                    using (var il = new ILContext(def))
                        HarmonyManipulator.Manipulate(original, il);
                    if (!RepairBranches(def.Body, out string problem))
                    {
                        Console.WriteLine($"  ! invalid IL after patching {def.FullName}: {problem}");
                        failed.Add(def.FullName);
                        continue;
                    }
                    rewritten++;
                }
                catch (Exception e)
                {
                    Console.WriteLine($"  ! patch emit failed for {def.FullName}: {e.GetType().Name}: {e.Message}");
                    failed.Add(def.FullName);
                }
            }

            int remapped = RehomeCoreTypes(cecil.MainModule);
            if (remapped > 0) Console.WriteLine($"  rehomed {remapped} core type references to {CoreTarget(cecil.MainModule)?.Name}");

            int redirected = EngineProxySupport.Redirect(cecil.MainModule, proxies);
            if (redirected > 0) Console.WriteLine($"  redirected {redirected} engine call site(s) to {EngineProxySupport.TypeName}");

            // Needs the PortEngine proxies emitted above.
            if (RaycastPointerSupport.Apply(cecil.MainModule) > 0)
                Console.WriteLine("  UI raycasts follow the pad cursor");

            int accessors = AccessorSupport.Apply(cecil.MainModule, accessorManifest);
            if (accessors > 0) Console.WriteLine($"  emitted {accessors} field accessors");

            // The transpilers have now run once (HarmonyManipulator invokes them lazily, inside
            // the rewrite loop above). Any static array a mod grew while they ran has
            // to be allocated at that size in the player, since the growth code is baked away.
            var staticState = new List<StaticStateSupport.Bake>();
            foreach (var (path, assembly) in loadedMods)
            {
                try
                {
                    var modModule = ModuleDefinition.ReadModule(path, new ReaderParameters
                    {
                        AssemblyResolver = resolver,
                        InMemory = true,
                        ReadSymbols = false,
                    });
                    staticState.AddRange(StaticStateSupport.Collect(modModule, assembly));
                }
                catch (Exception e)
                {
                    Console.WriteLine($"  ! static state scan failed for {Path.GetFileName(path)}: {e.GetType().Name}: {e.Message}");
                }
            }

            int bootstrapped = BootstrapSupport.Emit(cecil.MainModule, plugins, staticState);
            if (bootstrapped > 0) Console.WriteLine($"  bootstrap starts {bootstrapped} plugin(s)");

            // Patched IL was compiled against the original Assembly-CSharp, so Cecil created
            // references from the module to itself; reflection imports also leave scope
            // objects that never get a metadata token (written as resolution scope 0, which
            // metadata defines as "this module"). Both make IL2CPP fail with
            // "Unresolved type reference ... with scope Assembly-CSharp.dll".
            SelfReferenceSupport.Collapse(cecil.MainModule);

            // The converter's own Harmony is newer than the shim shipped in the player;
            // one version per name keeps the linker from carrying both.
            foreach (var reference in cecil.MainModule.AssemblyReferences)
            {
                if (reference.Name == "0Harmony") reference.Version = new Version(2, 7, 0, 0);
                else if (reference.Name == "BepInEx") reference.Version = new Version(5, 4, 21, 0);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(outPath));
            cecil.Write(outPath);

            // Cecil writes resolution scope 0 for a type reference whose scope object never
            // got a metadata token, and metadata defines scope 0 as "this module". Reading
            // the file back turns those into ordinary module-scoped references, which the
            // same pass can re-point at the assembly that really defines the type.
            using (var round = AssemblyDefinition.ReadAssembly(outPath, new ReaderParameters
            {
                AssemblyResolver = resolver,
                InMemory = true,
                ReadSymbols = false,
            }))
            {
                int again = SelfReferenceSupport.Collapse(round.MainModule);
                if (again > 0) round.Write(outPath);
            }
            Console.WriteLine($"\nrewrote {rewritten}/{patched.Distinct().Count()} methods -> {outPath}");

            // Read the file back: a stray runtime-core reference or a type reference scoped
            // to the module itself only shows up when Unity's build checks the player
            // assembly, minutes later.
            using (var check = ModuleDefinition.ReadModule(outPath))
            {
                var stray = check.AssemblyReferences
                    .Where(r => RuntimeCoreAssemblies.Contains(r.Name, StringComparer.OrdinalIgnoreCase))
                    .Where(r => r.Name != CoreTarget(check)?.Name)
                    .Select(r => r.Name)
                    .ToList();
                if (stray.Count > 0)
                {
                    Console.WriteLine("output still references runtime assemblies: " + string.Join(", ", stray));
                    return 1;
                }

                var selfScoped = check.GetTypeReferences()
                    .Where(t => t.Scope == check)
                    .Select(t => t.FullName)
                    .ToList();
                if (selfScoped.Count > 0)
                {
                    Console.WriteLine("output still scopes type references to itself: " + string.Join(", ", selfScoped.Take(10)));
                    return 1;
                }
            }

            if (failed.Count > 0)
            {
                Console.WriteLine($"failures ({failed.Count}):");
                foreach (var f in failed.Take(20)) Console.WriteLine("  " + f);
                return 1;
            }
            return 0;
        }
        finally
        {
            // Clean up temp game assembly
            try { if (File.Exists(tempGamePath)) File.Delete(tempGamePath); } catch { }
        }
    }

    static IEnumerable<Type> AllTypes(Assembly assembly) => assembly.GetTypes();

    // MonoMod's FixShortLongOps shrinks branches back to their short forms using the offsets
    // from before it shrank anything, so a branch can end up 128 bytes away in a 1-byte
    // operand: Cecil writes a truncated target, and IL2CPP's CFG builder dies on it
    // ("NullReferenceException in ConnectBlock", "Stack empty"). Widening every branch in a
    // patched method costs a few bytes of IL and is always in range.
    static readonly Dictionary<Mono.Cecil.Cil.Code, OpCode> LongBranchForms = new()
    {
        [Mono.Cecil.Cil.Code.Br_S] = OpCodes.Br,
        [Mono.Cecil.Cil.Code.Brfalse_S] = OpCodes.Brfalse,
        [Mono.Cecil.Cil.Code.Brtrue_S] = OpCodes.Brtrue,
        [Mono.Cecil.Cil.Code.Beq_S] = OpCodes.Beq,
        [Mono.Cecil.Cil.Code.Bge_S] = OpCodes.Bge,
        [Mono.Cecil.Cil.Code.Bgt_S] = OpCodes.Bgt,
        [Mono.Cecil.Cil.Code.Ble_S] = OpCodes.Ble,
        [Mono.Cecil.Cil.Code.Blt_S] = OpCodes.Blt,
        [Mono.Cecil.Cil.Code.Bne_Un_S] = OpCodes.Bne_Un,
        [Mono.Cecil.Cil.Code.Bge_Un_S] = OpCodes.Bge_Un,
        [Mono.Cecil.Cil.Code.Bgt_Un_S] = OpCodes.Bgt_Un,
        [Mono.Cecil.Cil.Code.Ble_Un_S] = OpCodes.Ble_Un,
        [Mono.Cecil.Cil.Code.Blt_Un_S] = OpCodes.Blt_Un,
        [Mono.Cecil.Cil.Code.Leave_S] = OpCodes.Leave,
    };

    static bool RepairBranches(Mono.Cecil.Cil.MethodBody body, out string problem)
    {
        problem = null;
        foreach (var instruction in body.Instructions)
        {
            if (LongBranchForms.TryGetValue(instruction.OpCode.Code, out var wide))
                instruction.OpCode = wide;

            if (instruction.OpCode.FlowControl != FlowControl.Branch &&
                instruction.OpCode.FlowControl != FlowControl.Cond_Branch)
                continue;

            if (instruction.Operand == null)
            {
                problem = $"{instruction.OpCode.Name} at IL_{instruction.Offset:x4} has no target";
                return false;
            }
            if (instruction.Operand is Instruction[] targets && targets.Any(t => t == null))
            {
                problem = $"{instruction.OpCode.Name} at IL_{instruction.Offset:x4} has a null case target";
                return false;
            }
        }
        return true;
    }


    static bool IsPlugin(Type type)
    {
        try
        {
            for (var current = type; current != null; current = current.BaseType)
                if (current.FullName == "BepInEx.BaseUnityPlugin") return true;
        }
        catch
        {
            // A base type could not be loaded; it is not one of ours then.
        }
        return false;
    }

    static bool IsPatchClass(Type type)
    {
        // Check class-level HarmonyPatch attribute
        var attrs = type.GetCustomAttributes(true);
        foreach (var a in attrs)
        {
            if (a.GetType().Name == "HarmonyPatch") return true;
        }
        // Check method-level HarmonyPatch attributes (QoL uses this pattern)
        try
        {
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                var methodAttrs = method.GetCustomAttributes(true);
                foreach (var a in methodAttrs)
                {
                    if (a.GetType().Name == "HarmonyPatch") return true;
                }
            }
        }
        catch { }
        return false;
    }

    static MethodDefinition Find(ModuleDefinition module, MethodBase method)
    {
        var type = FindType(module, method.DeclaringType);
        if (type == null) return null;
        return type.Methods.FirstOrDefault(m =>
            m.Name == method.Name &&
            m.Parameters.Count == method.GetParameters().Length &&
            m.Parameters.Zip(method.GetParameters(), (p, r) => p.ParameterType.FullName == SignatureName(r.ParameterType)).All(x => x));
    }

    static TypeDefinition FindType(ModuleDefinition module, Type declaring)
    {
        if (declaring == null) return null;

        // Reflection writes nested types as Outer+Inner, Cecil as Outer/Inner.
        string name = declaring.FullName.Replace('+', '/');
        var type = module.GetType(name);
        if (type != null) return type;

        // Compiler-generated iterators are renumbered by decompilation
        // (<WorldPlaceEntities>d__200 here, d__197 in the port), but the owner name is
        // stable, and there is one state machine per iterator method.
        int slash = name.LastIndexOf('/');
        string nested = slash >= 0 ? name.Substring(slash + 1) : name;
        int marker = nested.IndexOf(">d__", StringComparison.Ordinal);
        if (marker < 0 || slash < 0) return null;
        string owner = nested.Substring(0, marker + 1);
        var outer = module.GetType(name.Substring(0, slash));
        return outer?.NestedTypes.FirstOrDefault(t => t.Name.StartsWith(owner + "d__", StringComparison.Ordinal));
    }

    // Reflection and Cecil spell the same type differently: reflection qualifies generic
    // arguments with their assembly and uses '+' for nesting, Cecil uses angle brackets and
    // '/'. Comparing the raw FullName made every method with a generic or nested parameter
    // (Talker.Talk(List<string>, ...), PlayerCamera.SetTimeScale(SpeedType, ...)) look absent.
    static string SignatureName(Type type)
    {
        if (type.IsByRef) return SignatureName(type.GetElementType()) + "&";
        if (type.IsArray)
        {
            string element = SignatureName(type.GetElementType());
            return element + "[" + new string(',', type.GetArrayRank() - 1) + "]";
        }
        if (type.IsGenericType)
        {
            var definition = type.GetGenericTypeDefinition();
            var arguments = type.GetGenericArguments();
            string name = (definition.FullName ?? definition.Name).Replace('+', '/');
            int tick = name.IndexOf('`');
            if (tick >= 0) name = name.Substring(0, tick);
            return name + "`" + arguments.Length + "<" +
                   string.Join(",", arguments.Select(SignatureName)) + ">";
        }
        if (type.IsGenericParameter) return type.Name;
        return (type.FullName ?? type.Name).Replace('+', '/');
    }

    static readonly string[] RuntimeCoreAssemblies =
    {
        "System.Private.CoreLib", "System.Runtime", "System.Runtime.Extensions", "System.Core",
        "System.Collections", "System.Collections.Concurrent", "System.Threading",
        "System.Threading.Tasks", "System.Linq", "System.Memory", "System.Buffers",
    };

    static AssemblyNameReference CoreTarget(ModuleDefinition module) =>
        module.AssemblyReferences.FirstOrDefault(r => r.Name == "netstandard")
        ?? module.AssemblyReferences.FirstOrDefault(r => r.Name == "mscorlib")
        ?? module.AssemblyReferences.FirstOrDefault(r => r.Name == "System.Runtime");

    static int RehomeCoreTypes(ModuleDefinition module)
    {
        var target = CoreTarget(module);
        if (target == null) return 0;

        int remapped = 0;
        foreach (var type in module.GetTypeReferences())
        {
            if (type.Scope is not AssemblyNameReference scope) continue;
            if (!RuntimeCoreAssemblies.Contains(scope.Name, StringComparer.OrdinalIgnoreCase)) continue;
            if (scope.Name == target.Name) continue;
            type.Scope = target;
            remapped++;
        }

        // A reference can be added without a surviving type reference (Harmony imports a
        // helper into a branch a transpiler later drops). Those still fail Unity's check.
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var type in module.GetTypeReferences())
        {
            var scope = type.Scope;
            while (scope is TypeReference parent) scope = parent.Scope;
            if (scope is AssemblyNameReference an) used.Add(an.Name);
        }
        foreach (var moduleRef in module.ModuleReferences) used.Add(moduleRef.Name);

        foreach (var reference in module.AssemblyReferences.ToList())
        {
            if (used.Contains(reference.Name)) continue;
            if (!RuntimeCoreAssemblies.Contains(reference.Name, StringComparer.OrdinalIgnoreCase)) continue;
            module.AssemblyReferences.Remove(reference);
            Console.WriteLine($"  dropped unused assembly reference {reference.Name}");
        }

        return remapped;
    }

    static int RunRewrite(string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("usage: modconv rewrite <mod.dll> <out.dll> [--search <dir>]... [--accessors-out <file>]");
            return 2;
        }

        string inPath = Path.GetFullPath(args[0]);
        string outPath = Path.GetFullPath(args[1]);
        var search = new List<string> { Path.GetDirectoryName(inPath), Path.GetDirectoryName(outPath) };
        string manifestOut = null;

        for (int i = 2; i < args.Length; i++)
        {
            if (args[i] == "--search" && i + 1 < args.Length) search.Add(Path.GetFullPath(args[++i]));
            else if (args[i] == "--accessors-out" && i + 1 < args.Length) manifestOut = Path.GetFullPath(args[++i]);
            else search.Add(Path.GetFullPath(args[i]));
        }

        var manifest = new List<string>();
        int sites;
        try
        {
            sites = AccessorSupport.RewriteMod(inPath, outPath, search, manifest);
        }
        catch (Exception e)
        {
            Console.WriteLine($"{Path.GetFileName(inPath)}: rewrite failed: {e}");
            return 1;
        }

        if (manifestOut != null && manifest.Count > 0)
        {
            var lines = new SortedSet<string>(StringComparer.Ordinal);
            if (File.Exists(manifestOut))
                foreach (var line in File.ReadAllLines(manifestOut))
                    if (line.Length > 0) lines.Add(line);
            foreach (var line in manifest) lines.Add(line);
            Directory.CreateDirectory(Path.GetDirectoryName(manifestOut));
            File.WriteAllLines(manifestOut, lines);
        }

        Console.WriteLine($"{Path.GetFileName(inPath)}: rewrote {sites} FieldRefAccess site(s), {manifest.Count} accessor(s) -> {Path.GetFileName(outPath)}");
        return 0;
    }
}
