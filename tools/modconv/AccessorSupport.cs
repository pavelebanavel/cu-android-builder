using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

// AccessTools.FieldRefAccess is the one Harmony helper that cannot be emulated by
// reflection at runtime: it hands back a `ref` into the object, and a delegate that
// returns a managed reference can only be built from real IL.
//
// So the field accessors are emitted into the game assembly (where the private field is
// visible) and the mod's call sites are rewritten to bind those accessors directly:
//
//   ldstr "field"; call FieldRefAccess<T,F>(string)
//     -> ldnull; ldftn T::__port_ref_field; newobj FieldRef<T,F>::.ctor(object, IntPtr)
//
// The two halves run in different processes (mods are rewritten before the Unity build,
// accessors are emitted into Assembly-CSharp during it), so they meet through a manifest
// of <declaring type, field, parameter type> lines.
internal static class AccessorSupport
{
    public const string ManifestName = "portmods.accessors";
    public const string Prefix = "__port_ref_";

    // ---- emitting accessors into the game assembly -------------------------------

    public static int Apply(ModuleDefinition module, string manifestPath)
    {
        if (string.IsNullOrEmpty(manifestPath) || !File.Exists(manifestPath))
        {
            Console.WriteLine("  no accessor manifest, FieldRefAccess sites will throw at runtime");
            return 0;
        }

        int added = 0;
        foreach (var line in File.ReadAllLines(manifestPath))
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var parts = line.Split('\t');
            try
            {
                if (parts[0] == "I" && parts.Length >= 4)
                {
                    if (EmitAccessor(module, parts[1], parts[2], parts[3], false)) added++;
                }
                else if (parts[0] == "S" && parts.Length >= 3)
                {
                    if (EmitAccessor(module, parts[1], parts[2], null, true)) added++;
                }
            }
            catch (Exception e)
            {
                Console.WriteLine($"  ! accessor {line}: {e.GetType().Name}: {e.Message}");
            }
        }
        return added;
    }

    static bool EmitAccessor(ModuleDefinition module, string declaringTypeName, string fieldName, string parameterTypeName, bool isStatic)
    {
        var declaring = module.GetType(declaringTypeName);
        if (declaring == null)
        {
            Console.WriteLine($"  ! accessor: no type {declaringTypeName} in the game assembly");
            return false;
        }

        var field = declaring.Fields.FirstOrDefault(f => f.Name == fieldName);
        if (field == null)
        {
            Console.WriteLine($"  ! accessor: no field {declaringTypeName}.{fieldName}");
            return false;
        }

        string name = Prefix + fieldName;
        if (declaring.Methods.Any(m => m.Name == name)) return false;

        var accessor = new MethodDefinition(name,
            MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
            new ByReferenceType(field.FieldType));

        var il = accessor.Body.GetILProcessor();
        if (isStatic)
        {
            il.Emit(OpCodes.Ldsflda, field);
        }
        else
        {
            var parameter = ResolveType(module, parameterTypeName);
            if (parameter == null)
            {
                Console.WriteLine($"  ! accessor: no type {parameterTypeName} for {declaringTypeName}.{fieldName}");
                return false;
            }
            if (parameter.IsValueType)
            {
                Console.WriteLine($"  ! accessor: {declaringTypeName}.{fieldName} takes a struct instance, unsupported");
                return false;
            }
            accessor.Parameters.Add(new ParameterDefinition(parameter));
            il.Emit(OpCodes.Ldarg_0);
            if (parameter.FullName != declaring.FullName)
                il.Emit(OpCodes.Castclass, declaring);
            il.Emit(OpCodes.Ldflda, field);
        }
        il.Emit(OpCodes.Ret);
        accessor.Body.InitLocals = false;
        accessor.Body.MaxStackSize = 2;
        declaring.Methods.Add(accessor);
        return true;
    }

    static TypeReference ResolveType(ModuleDefinition module, string fullName)
    {
        var defined = module.GetType(fullName);
        if (defined != null) return defined;

        var referenced = module.GetTypeReferences().FirstOrDefault(t => t.FullName == fullName);
        if (referenced != null) return referenced;

        // Core types the module has not touched yet: scope them to netstandard like
        // everything else in a Unity assembly.
        var core = module.AssemblyReferences.FirstOrDefault(r => r.Name == "netstandard")
                   ?? module.AssemblyReferences.FirstOrDefault(r => r.Name == "mscorlib");
        if (core == null) return null;

        int slash = fullName.LastIndexOf('/');
        if (slash > 0)
            return new TypeReference(fullName.Substring(0, slash), fullName.Substring(slash + 1), module, core);

        int dot = fullName.LastIndexOf('.');
        if (dot <= 0) return null;
        return new TypeReference(fullName.Substring(0, dot), fullName.Substring(dot + 1), module, core);
    }

    // ---- rewriting a mod assembly -------------------------------------------------

    public static int RewriteMod(string modPath, string outPath, IEnumerable<string> searchDirs, List<string> manifest)
    {
        var resolver = new DefaultAssemblyResolver();
        foreach (var dir in searchDirs.Where(Directory.Exists).Distinct(StringComparer.Ordinal))
            resolver.AddSearchDirectory(dir);

        var module = ModuleDefinition.ReadModule(modPath, new ReaderParameters
        {
            AssemblyResolver = resolver,
            InMemory = true,
            ReadSymbols = false,
        });

        NormalizeReferences(module);

        // IL2CPP's managed linker finds a referenced assembly as <assembly name>.dll. QoL's
        // assembly is called "QoL Unknown" while the file is QoL.Unknown.dll, so the linker
        // fails with "Failed to resolve assembly: 'QoL Unknown'". Name it after the file.
        string fileStem = Path.GetFileNameWithoutExtension(outPath);
        if (!string.Equals(module.Assembly.Name.Name, fileStem, StringComparison.Ordinal) &&
            module.Assembly.Name.Name.IndexOfAny(new[] { ' ', '/', '\\', ':', '*', '?', '"', '<', '>', '|' }) >= 0)
        {
            Console.WriteLine($"  renaming assembly '{module.Assembly.Name.Name}' -> '{fileStem}' to match its file");
            module.Assembly.Name.Name = fileStem;
        }

        // Mods often wrap FieldRefAccess in their own generic helper (GamepadSupport's
        // Reflect.Field<T,F>(string)). The name is only a literal at the call site, so the
        // call sites are what get rewritten, not the helper's body.
        var factories = FindRefFactories(module);

        int rewritten = 0;
        foreach (var type in module.GetTypes())
            foreach (var method in type.Methods)
            {
                if (!method.HasBody) continue;
                rewritten += RewriteBody(module, method.Body, manifest, factories);
            }

        // GamepadSupport's SDL backend: replace the desktop P/Invokes with calls into the
        // port's Android bridge. Harmless for the other mods (no such type).
        SdlPadSupport.Apply(module);

        // The mod's rumble reads XInput.Slot directly, which stays -1 on the SDL/Android
        // path; point it at PadInput.Slot so the requests reach the bridge.
        RumbleSlotSupport.Apply(module);

        // GamepadSupport's PadBaseInput has to report a mouse, or StandaloneInputModule
        // skips every pointer event on a phone. Harmless for the other mods.
        int mouse = PadBaseInputSupport.Apply(module);
        if (mouse > 0)
            System.Console.WriteLine("  PadBaseInput: mousePresent -> true");

        if (QoLEmptySlotSupport.Apply(module) > 0)
            System.Console.WriteLine("  QoL container transfer: empty slot guard");

        // QoL's own controller stack cannot work on Android and fights GamepadSupport for
        // the pointer. Harmless for the other mods (no such type).
        if (QoLControllerSupport.Apply(module) > 0)
            System.Console.WriteLine("  QoL controller input disabled (GamepadSupport owns the pad)");

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath)));
        MergeAssemblyReferences(module);
        module.Write(outPath);
        return rewritten;
    }

    // Importing a delegate definition from the resolved 0Harmony adds a second reference
    // to the same assembly with the on-disk version. Keep one reference per name and point
    // everything at it, so the player sees a single 0Harmony.
    static void MergeAssemblyReferences(ModuleDefinition module)
    {
        var keep = new Dictionary<string, AssemblyNameReference>(StringComparer.OrdinalIgnoreCase);
        foreach (var reference in module.AssemblyReferences)
            keep.TryAdd(reference.Name, reference);

        foreach (var type in module.GetTypeReferences())
        {
            var scope = type.Scope;
            while (scope is TypeReference parent) scope = parent.Scope;
            if (scope is not AssemblyNameReference top) continue;
            if (keep.TryGetValue(top.Name, out var canonical) && !ReferenceEquals(canonical, top))
                type.Scope = canonical;
        }

        for (int i = module.AssemblyReferences.Count - 1; i >= 0; i--)
        {
            var reference = module.AssemblyReferences[i];
            if (keep[reference.Name] != reference) module.AssemblyReferences.RemoveAt(i);
        }
    }

    // The three mods were built against three different BepInEx/0Harmony builds. IL2CPP
    // resolves by name, but Unity's own checks and the shim expect the versions we ship.
    static void NormalizeReferences(ModuleDefinition module)
    {
        var wanted = new Dictionary<string, Version>(StringComparer.OrdinalIgnoreCase)
        {
            ["0Harmony"] = new Version(2, 7, 0, 0),
            ["BepInEx"] = new Version(5, 4, 21, 0),
            ["netstandard"] = new Version(2, 1, 0, 0),
        };

        foreach (var reference in module.AssemblyReferences)
            if (wanted.TryGetValue(reference.Name, out var version))
                reference.Version = version;
    }

    static HashSet<string> FindRefFactories(ModuleDefinition module)
    {
        var factories = new HashSet<string>(StringComparer.Ordinal);
        foreach (var type in module.GetTypes())
            foreach (var method in type.Methods)
            {
                if (!method.HasBody || method.ReturnType == null) continue;
                if (method.ReturnType is not GenericInstanceType shape) continue;
                if (shape.ElementType.FullName != "HarmonyLib.AccessTools/FieldRef`2") continue;
                bool callsFieldRefAccess = method.Body.Instructions.Any(i =>
                    i.Operand is MethodReference mr &&
                    mr.DeclaringType?.FullName == "HarmonyLib.AccessTools" &&
                    mr.Name is "FieldRefAccess" or "StaticFieldRefAccess");
                if (callsFieldRefAccess) factories.Add(method.FullName);
            }
        return factories;
    }

    static int RewriteBody(ModuleDefinition module, MethodBody body, List<string> manifest, HashSet<string> factories)
    {
        int count = 0;
        var il = body.GetILProcessor();
        var instructions = body.Instructions;

        for (int i = 0; i < instructions.Count; i++)
        {
            if (instructions[i].Operand is not GenericInstanceMethod call) continue;

            // Call site of the mod's own FieldRefAccess wrapper, with a literal name.
            if (factories.Contains(call.ElementMethod.FullName) && call.GenericArguments.Count == 2)
            {
                if (i == 0 || instructions[i - 1].OpCode != OpCodes.Ldstr) continue;
                if (instructions[i - 1].Operand is not string wrapperField) continue;
                if (!TryField(module, call.GenericArguments[0], wrapperField, out var wrapperTarget)) continue;

                var wrapperReplacement = DelegateConstruction(module, wrapperTarget,
                    call.GenericArguments[0], call.GenericArguments[1], isStatic: false);
                if (wrapperReplacement == null) continue;

                var wrapperCall = instructions[i];
                il.Remove(instructions[i - 1]);
                il.InsertBefore(wrapperCall, wrapperReplacement[0]);
                il.InsertBefore(wrapperCall, wrapperReplacement[1]);
                il.InsertBefore(wrapperCall, wrapperReplacement[2]);
                il.Remove(wrapperCall);

                manifest.Add($"I\t{wrapperTarget.DeclaringType.FullName}\t{wrapperTarget.Name}\t{call.GenericArguments[0].FullName}");
                count++;
                i += 2;
                continue;
            }

            if (call.ElementMethod.DeclaringType?.FullName != "HarmonyLib.AccessTools") continue;

            if (call.ElementMethod.Name == "FieldRefAccess" && call.GenericArguments.Count == 2)
            {
                // ldstr "field" ; call FieldRefAccess<T,F>(string)
                if (i == 0 || instructions[i - 1].OpCode != OpCodes.Ldstr) continue;
                if (!(instructions[i - 1].Operand is string fieldName)) continue;
                if (!TryField(module, call.GenericArguments[0], fieldName, out var field)) continue;

                var replacement = DelegateConstruction(module, field,
                    call.GenericArguments[0], call.GenericArguments[1], isStatic: false);
                if (replacement == null) continue;

                var directCall = instructions[i];
                il.Remove(instructions[i - 1]);
                il.InsertBefore(directCall, replacement[0]);
                il.InsertBefore(directCall, replacement[1]);
                il.InsertBefore(directCall, replacement[2]);
                il.Remove(directCall);

                manifest.Add($"I\t{field.DeclaringType.FullName}\t{field.Name}\t{call.GenericArguments[0].FullName}");
                count++;
                i += 2;
            }
            else if (call.ElementMethod.Name == "StaticFieldRefAccess" && call.GenericArguments.Count == 1)
            {
                // ldtoken T ; call GetTypeFromHandle ; ldstr "field" ; call Field(Type,string)
                // ; call StaticFieldRefAccess<F>(FieldInfo)
                if (i < 4) continue;
                var fieldCall = instructions[i - 1];
                if (fieldCall.OpCode != OpCodes.Call || fieldCall.Operand is not MethodReference fm ||
                    fm.DeclaringType?.FullName != "HarmonyLib.AccessTools" || fm.Name != "Field") continue;
                if (instructions[i - 2].OpCode != OpCodes.Ldstr || instructions[i - 2].Operand is not string staticName) continue;
                if (instructions[i - 3].Operand is not MethodReference gh ||
                    gh.Name != "GetTypeFromHandle") continue;
                if (instructions[i - 4].OpCode != OpCodes.Ldtoken) continue;
                if (instructions[i - 4].Operand is not TypeReference staticType) continue;

                if (!TryField(module, staticType, staticName, out var field)) continue;

                var replacement = DelegateConstruction(module, field, null,
                    call.GenericArguments[0], isStatic: true);
                if (replacement == null) continue;

                var after = i + 1 < instructions.Count ? instructions[i + 1] : null;
                for (int k = 0; k < 5; k++) il.Remove(instructions[i - 4]);
                if (after == null)
                {
                    il.Append(replacement[0]);
                    il.Append(replacement[1]);
                    il.Append(replacement[2]);
                    i = instructions.Count;
                }
                else
                {
                    il.InsertBefore(after, replacement[0]);
                    il.InsertBefore(after, replacement[1]);
                    il.InsertBefore(after, replacement[2]);
                    i = Math.Max(0, i - 4);
                }

                manifest.Add($"S\t{field.DeclaringType.FullName}\t{field.Name}");
                count++;
            }
        }
        return count;
    }

    static bool TryField(ModuleDefinition module, TypeReference type, string name, out FieldDefinition field)
    {
        field = null;
        TypeDefinition definition;
        try { definition = type.Resolve(); }
        catch (Exception e)
        {
            Console.WriteLine($"  ! cannot resolve {type.FullName}: {e.Message}");
            return false;
        }
        if (definition == null)
        {
            Console.WriteLine($"  ! cannot resolve {type.FullName}");
            return false;
        }

        for (var current = definition; current != null;)
        {
            var found = current.Fields.FirstOrDefault(f => f.Name == name);
            if (found != null) { field = found; return true; }
            try { current = current.BaseType?.Resolve(); }
            catch { current = null; }
        }

        Console.WriteLine($"  ! no field {type.FullName}.{name}");
        return false;
    }

    // ldnull ; ldftn accessor ; newobj FieldRef<...>::.ctor(object, native int)
    static Instruction[] DelegateConstruction(ModuleDefinition module, FieldDefinition field,
        TypeReference instanceType, TypeReference fieldType, bool isStatic)
    {
        var harmonyRef = module.AssemblyReferences.FirstOrDefault(r => r.Name == "0Harmony");
        if (harmonyRef == null) { Console.WriteLine("  ! mod does not reference 0Harmony"); return null; }

        // Built by hand rather than imported from the resolved 0Harmony: importing the
        // delegate's TypeDefinition leaves the newobj scoped to the module that is being
        // written (a TypeDefinition's Scope is its own module), and IL2CPP then looks for
        // HarmonyLib.AccessTools/FieldRef inside the mod assembly.
        var accessTools = new TypeReference("HarmonyLib", "AccessTools", module, harmonyRef);
        var delegateType = new TypeReference("", isStatic ? "FieldRef`1" : "FieldRef`2", module, harmonyRef)
        {
            DeclaringType = accessTools,
        };

        var declaringType = module.ImportReference(field.DeclaringType);
        var valueType = module.ImportReference(field.FieldType);

        var accessor = new MethodReference(Prefix + field.Name, new ByReferenceType(valueType), declaringType)
        {
            HasThis = false,
            CallingConvention = MethodCallingConvention.Default,
        };
        if (!isStatic)
        {
            if (instanceType == null || instanceType is GenericParameter) return null;
            accessor.Parameters.Add(new ParameterDefinition(module.ImportReference(instanceType)));
        }

        var closed = new GenericInstanceType(delegateType);
        if (!isStatic) closed.GenericArguments.Add(module.ImportReference(instanceType));
        closed.GenericArguments.Add(valueType);

        var constructor = new MethodReference(".ctor", module.TypeSystem.Void, closed)
        {
            HasThis = true,
        };
        constructor.Parameters.Add(new ParameterDefinition(module.TypeSystem.Object));
        constructor.Parameters.Add(new ParameterDefinition(module.TypeSystem.IntPtr));

        return new[]
        {
            Instruction.Create(OpCodes.Ldnull),
            Instruction.Create(OpCodes.Ldftn, accessor),
            Instruction.Create(OpCodes.Newobj, constructor),
        };
    }
}
