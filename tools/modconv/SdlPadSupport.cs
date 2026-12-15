using System;
using System.Collections.Generic;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

// GamepadSupport ships two pad backends: XInput (Windows DLLs) and SDL2, both loaded
// through [DllImport] on libraries that only exist on a desktop. The XInput path fails
// harmlessly on Android and falls through; the SDL path is the one that has to work,
// because everything above it -- axis mapping, deadzones, bindings, menu navigation,
// rumble shaping -- is the mod's own code and is worth keeping.
//
// So instead of reimplementing the backend, the P/Invoke bodies are replaced with calls
// into PortPad (Assets/Game/Port/PortPad.cs), which forwards to the Java bridge that reads
// Android's own gamepad events. SdlPad keeps its fields, its control flow and its
// thresholds; only the seam where it used to talk to libSDL2 changes.
internal static class SdlPadSupport
{
    public const string TypeName = "GamepadSupport.SdlPad";
    public const string BridgeTypeName = "PortPad";
    public const string GameAssembly = "Assembly-CSharp";

    // Every P/Invoke the mod declares, and the PortPad method that replaces it. A method
    // missing from this table is left alone (and reported), so a mod update that adds a
    // call shows up in the build log instead of failing silently at runtime.
    static readonly Dictionary<string, string> Map = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        { "SDL_Init", "Init" },
        { "SDL_NumJoysticks", "JoystickCount" },
        { "SDL_IsGameController", "JoystickCount" },
        { "SDL_GameControllerOpen", "Handle" },
        { "SDL_GameControllerName", "NamePointer" },
        { "SDL_GameControllerUpdate", "Refresh" },
        { "SDL_GameControllerGetButton", "Button" },
        { "SDL_GameControllerGetAxis", "Axis" },
        { "SDL_GameControllerGetAttached", "Attached" },
        { "SDL_GameControllerRumble", "Rumble" },
        { "SDL_GameControllerGetBindForAxis", "BindType" },
        { "SDL_JoystickOpen", "Handle" },
        { "SDL_JoystickNameForIndex", "NamePointer" },
        { "SDL_JoystickNumAxes", "AxisCount" },
        { "SDL_JoystickNumButtons", "ButtonCount" },
        { "SDL_JoystickGetAxis", "RawAxis" },
        { "SDL_JoystickUpdate", "Refresh" },
    };

    // Which PortPad argument list each replacement takes: the SDL call's parameters that
    // carry information the bridge needs. -1 means "no arguments".
    static readonly Dictionary<string, int[]> Arguments = new Dictionary<string, int[]>(StringComparer.Ordinal)
    {
        { "Button", new[] { 1 } },        // (pad, button)
        { "Axis", new[] { 1 } },          // (pad, axis)
        { "RawAxis", new[] { 1 } },       // (joy, axis)
        { "Rumble", new[] { 1, 2 } },     // (pad, low, high, ms)
        { "BindType", new[] { 1 } },      // (pad, axis)
    };

    public static int Apply(ModuleDefinition module)
    {
        var type = module.GetType(TypeName);
        if (type == null) return 0;

        var bridge = BridgeType(module);
        int rewritten = 0;

        foreach (var method in type.Methods.ToList())
        {
            if (!method.IsPInvokeImpl && !method.CustomAttributes.Any(a => a.AttributeType.FullName == "System.Runtime.InteropServices.DllImportAttribute"))
                continue;

            if (!Map.TryGetValue(method.Name, out var target))
            {
                Console.WriteLine($"  ! {TypeName}.{method.Name}: no PortPad replacement, left as a P/Invoke");
                continue;
            }

            Rewrite(module, method, bridge, target);
            rewritten++;
        }

        if (rewritten > 0)
            Console.WriteLine($"  {TypeName}: {rewritten} P/Invoke(s) routed to {BridgeTypeName}");

        return rewritten;
    }

    static void Rewrite(ModuleDefinition module, MethodDefinition method, TypeReference bridge, string target)
    {
        // Drop the pinvoke: flag, implementation attributes and the DllImport attribute
        // itself, so nothing downstream still thinks the body lives in a native library.
        // (Do not touch PInvokeInfo: its setter turns IsPInvokeImpl back on.)
        method.IsPInvokeImpl = false;
        method.ImplAttributes = MethodImplAttributes.IL;
        for (int i = method.CustomAttributes.Count - 1; i >= 0; i--)
        {
            var name = method.CustomAttributes[i].AttributeType.FullName;
            if (name == "System.Runtime.InteropServices.DllImportAttribute")
                method.CustomAttributes.RemoveAt(i);
        }

        // Cecil keeps a pinvoke method's body null even after the flag is cleared, so the
        // body is built and attached explicitly.
        var body = new MethodBody(method);
        method.Body = body;
        var il = body.GetILProcessor();

        // SDL_GameControllerGetBindForAxis returns a struct by value. A zeroed SdlBind has
        // BindType 0, which the mod reads as "this axis is analog" -- the truth on Android,
        // where triggers arrive as axes.
        if (method.ReturnType.MetadataType == MetadataType.ValueType)
        {
            var local = new VariableDefinition(method.ReturnType);
            body.Variables.Add(local);
            il.Emit(OpCodes.Ldloca, local);
            il.Emit(OpCodes.Initobj, method.ReturnType);
            il.Emit(OpCodes.Ldloca, local);
            EmitArguments(il, method, target);
            il.Emit(OpCodes.Call, BridgeMethod(module, bridge, target, module.TypeSystem.Int32, method));
            il.Emit(OpCodes.Stfld, Field(method.ReturnType, "BindType"));
            il.Emit(OpCodes.Ldloc, local);
            il.Emit(OpCodes.Ret);
            body.InitLocals = true;
            return;
        }

        EmitArguments(il, method, target);
        var call = BridgeMethod(module, bridge, target, ReturnType(module, target), method);
        il.Emit(OpCodes.Call, call);
        Narrow(il, method.ReturnType);
        il.Emit(OpCodes.Ret);
    }

    static void EmitArguments(ILProcessor il, MethodDefinition method, string target)
    {
        if (!Arguments.TryGetValue(target, out var indices)) return;
        foreach (int index in indices)
            il.Emit(OpCodes.Ldarg, method.Parameters[index]);
    }

    static TypeReference[] ArgumentTypes(MethodDefinition method, string target)
    {
        if (!Arguments.TryGetValue(target, out var indices)) return Array.Empty<TypeReference>();
        return indices.Select(i => method.Parameters[i].ParameterType).ToArray();
    }

    // The CLR stack carries small integers as int32, but the declared return type still
    // has to be narrowed explicitly or the IL does not verify.
    static void Narrow(ILProcessor il, TypeReference returnType)
    {
        switch (returnType.MetadataType)
        {
            case MetadataType.SByte: il.Emit(OpCodes.Conv_I1); break;
            case MetadataType.Byte: il.Emit(OpCodes.Conv_U1); break;
            case MetadataType.Int16: il.Emit(OpCodes.Conv_I2); break;
            case MetadataType.UInt16: il.Emit(OpCodes.Conv_U2); break;
        }
    }

    static TypeReference ReturnType(ModuleDefinition module, string target)
    {
        switch (target)
        {
            case "Init":
            case "JoystickCount":
            case "Axis":
            case "RawAxis":
            case "AxisCount":
            case "ButtonCount":
            case "BindType":
            case "Rumble":
                return module.TypeSystem.Int32;
            case "Handle":
            case "NamePointer":
                return module.TypeSystem.IntPtr;
            case "Button":
            case "Attached":
                return module.TypeSystem.Boolean;
            case "Refresh":
                return module.TypeSystem.Void;
            default:
                throw new InvalidOperationException("no return type for " + target);
        }
    }

    static TypeReference BridgeType(ModuleDefinition module)
    {
        var scope = module.AssemblyReferences.FirstOrDefault(r => r.Name == GameAssembly);
        if (scope == null)
        {
            scope = new AssemblyNameReference(GameAssembly, new Version(0, 0, 0, 0));
            module.AssemblyReferences.Add(scope);
        }
        return new TypeReference(string.Empty, BridgeTypeName, module, scope, false);
    }

    static MethodReference BridgeMethod(ModuleDefinition module, TypeReference bridge, string name,
                                        TypeReference returnType, MethodDefinition source)
    {
        // The parameter types come from the SDL method, not from a generic int: PortPad's
        // Rumble takes ushorts, and a member reference whose signature disagrees with the
        // definition does not resolve.
        var method = new MethodReference(name, returnType, bridge) { HasThis = false };
        foreach (var type in ArgumentTypes(source, name))
            method.Parameters.Add(new ParameterDefinition(type));
        return method;
    }

    static FieldReference Field(TypeReference type, string name)
    {
        var definition = type.Resolve();
        var field = definition?.Fields.FirstOrDefault(f => f.Name == name);
        if (field == null)
            throw new InvalidOperationException($"{type.FullName} has no field {name}");
        return new FieldReference(field.Name, field.FieldType, type);
    }
}
