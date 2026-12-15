using System;
using System.Collections.Generic;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

// The mods are ordinary BepInEx plugins: their Harmony patches are baked in, but the
// plugin component itself (settings, config, coroutines, UI) only ever runs if something
// instantiates it. BepInEx's chainloader is gone, so the game assembly gets a bootstrap
// that creates one GameObject and adds every converted plugin to it at startup.
internal static class BootstrapSupport
{
    public const string TypeName = "PortMods.Bootstrap";

    public static int Emit(ModuleDefinition module, IReadOnlyList<Type> pluginTypes,
        IReadOnlyList<StaticStateSupport.Bake> staticState = null)
    {
        staticState ??= Array.Empty<StaticStateSupport.Bake>();
        if (pluginTypes.Count == 0 && staticState.Count == 0) return 0;
        if (module.GetType(TypeName) != null)
        {
            Console.WriteLine("  bootstrap already present");
            return 0;
        }

        var gameObject = Ref(module, "UnityEngine.GameObject");
        var unityObject = Ref(module, "UnityEngine.Object");
        var component = Ref(module, "UnityEngine.Component");
        var systemType = Ref(module, "System.Type");
        var typeHandle = Ref(module, "System.RuntimeTypeHandle");
        var attributeType = Ref(module, "UnityEngine.RuntimeInitializeOnLoadMethodAttribute");
        var loadType = Ref(module, "UnityEngine.RuntimeInitializeLoadType");
        if (gameObject == null || unityObject == null || component == null || systemType == null ||
            typeHandle == null || attributeType == null || loadType == null)
        {
            Console.WriteLine("  ! bootstrap: missing UnityEngine/System types in the game assembly");
            return 0;
        }

        var type = new TypeDefinition("PortMods", "Bootstrap",
            TypeAttributes.Class | TypeAttributes.Abstract | TypeAttributes.Sealed |
            TypeAttributes.NotPublic | TypeAttributes.BeforeFieldInit,
            module.TypeSystem.Object);
        module.Types.Add(type);

        var started = new FieldDefinition("_started", FieldAttributes.Private | FieldAttributes.Static,
            module.TypeSystem.Boolean);
        type.Fields.Add(started);

        // Internal, not private: PortEntry.Boot calls it from another type.
        var init = new MethodDefinition("Init",
            MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig,
            module.TypeSystem.Void);
        type.Methods.Add(init);

        var gameObjectCtor = new MethodReference(".ctor", module.TypeSystem.Void, gameObject) { HasThis = true };
        gameObjectCtor.Parameters.Add(new ParameterDefinition(module.TypeSystem.String));

        var dontDestroy = new MethodReference("DontDestroyOnLoad", module.TypeSystem.Void, unityObject)
        {
            HasThis = false,
            Parameters = { new ParameterDefinition(unityObject) },
        };

        var addComponent = new MethodReference("AddComponent", component, gameObject)
        {
            HasThis = true,
            Parameters = { new ParameterDefinition(systemType) },
        };

        var getTypeFromHandle = new MethodReference("GetTypeFromHandle", systemType, systemType)
        {
            HasThis = false,
            Parameters = { new ParameterDefinition(typeHandle) },
        };

        var il = init.Body.GetILProcessor();
        init.Body.InitLocals = true;
        init.Body.MaxStackSize = 3;
        var go = new VariableDefinition(gameObject);
        init.Body.Variables.Add(go);

        var proceed = Instruction.Create(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ldsfld, started);
        il.Emit(OpCodes.Brfalse, proceed);
        il.Emit(OpCodes.Ret);

        il.Append(proceed);
        il.Emit(OpCodes.Stsfld, started);

        // Static caches a mod's transpilers grew while the converter applied its patches.
        // Assigning a static field runs the declaring type's .cctor first, so the array
        // this replaces is the one the .cctor just allocated.
        foreach (var bake in staticState)
        {
            var field = module.ImportReference(bake.Field);
            var element = module.ImportReference(bake.ElementType);
            il.Emit(OpCodes.Ldc_I4, bake.Length);
            il.Emit(OpCodes.Newarr, element);
            il.Emit(OpCodes.Stsfld, field);
        }

        il.Emit(OpCodes.Ldstr, "PortMods");
        il.Emit(OpCodes.Newobj, gameObjectCtor);
        il.Emit(OpCodes.Stloc, go);
        il.Emit(OpCodes.Ldloc, go);
        il.Emit(OpCodes.Call, dontDestroy);

        foreach (var plugin in pluginTypes)
        {
            il.Emit(OpCodes.Ldloc, go);
            il.Emit(OpCodes.Ldtoken, module.ImportReference(plugin));
            il.Emit(OpCodes.Call, getTypeFromHandle);
            il.Emit(OpCodes.Callvirt, addComponent);
            il.Emit(OpCodes.Pop);
        }
        il.Emit(OpCodes.Ret);

        var attributeCtor = new MethodReference(".ctor", module.TypeSystem.Void, attributeType)
        {
            HasThis = true,
            Parameters = { new ParameterDefinition(loadType) },
        };
        var attribute = new CustomAttribute(attributeCtor);
        attribute.ConstructorArguments.Add(new CustomAttributeArgument(loadType, 1)); // BeforeSceneLoad
        init.CustomAttributes.Add(attribute);

        // The attribute alone is not enough: Unity's RuntimeInitializeOnLoads.json is
        // written from the assembly as compiled, before this type existed. PortEntry.Boot
        // is in that list, so the call goes there.
        Hook(module, init);

        return pluginTypes.Count;
    }

    static void Hook(ModuleDefinition module, MethodDefinition init)
    {
        // Primary hook: PortEntry.Boot (has RuntimeInitializeOnLoadMethodAttribute)
        var entry = module.Types.FirstOrDefault(t => t.Name == "PortEntry" && t.Namespace.Length == 0)
                    ?? module.Types.FirstOrDefault(t => t.Name == "PortEntry");
        var boot = entry?.Methods.FirstOrDefault(m => m.Name == "Boot" && m.IsStatic && m.Parameters.Count == 0);
        if (boot != null && boot.HasBody)
        {
            var il = boot.Body.GetILProcessor();
            var first = boot.Body.Instructions[0];
            il.InsertBefore(first, Instruction.Create(OpCodes.Call, init));
            Console.WriteLine("  bootstrap hooked into PortEntry.Boot");
        }
        else
        {
            Console.WriteLine("  ! bootstrap: no PortEntry.Boot to hook");
        }

        // Fallback hook: PreRunScript.Start (runs early, definitely called)
        var preRun = module.Types.FirstOrDefault(t => t.Name == "PreRunScript");
        var start = preRun?.Methods.FirstOrDefault(m => m.Name == "Start" && m.HasBody && !m.IsStatic);
        if (start != null)
        {
            var il = start.Body.GetILProcessor();
            var first = start.Body.Instructions[0];
            il.InsertBefore(first, Instruction.Create(OpCodes.Call, init));
            Console.WriteLine("  bootstrap hooked into PreRunScript.Start (fallback)");
        }
        else
        {
            Console.WriteLine("  ! bootstrap: no PreRunScript.Start for fallback hook");
        }
    }

    static TypeReference Ref(ModuleDefinition module, string fullName)
    {
        var existing = module.GetTypeReferences().FirstOrDefault(t => t.FullName == fullName);
        if (existing != null) return existing;

        var defined = module.GetType(fullName);
        if (defined != null) return defined;

        // System.* types the game has not touched: scope them like the rest of the assembly.
        var core = module.AssemblyReferences.FirstOrDefault(r => r.Name == "netstandard")
                   ?? module.AssemblyReferences.FirstOrDefault(r => r.Name == "mscorlib");
        if (core == null) return null;

        int dot = fullName.LastIndexOf('.');
        if (dot <= 0) return null;
        return new TypeReference(fullName.Substring(0, dot), fullName.Substring(dot + 1), module, core);
    }
}
