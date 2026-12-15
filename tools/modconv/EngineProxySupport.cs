using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib.Public.Patching;
using Mono.Cecil;
using Mono.Cecil.Cil;
using MonoMod.Cil;

// Some mods patch engine methods (UnityEngine.Input.GetKey, ...). Those live in Unity's
// own assemblies, which are not part of the build, so there is nothing to rewrite.
//
// Instead a proxy with the engine method's exact signature is emitted into the game
// assembly, the mod's patch is baked into the proxy, and every call the game makes to the
// engine method is pointed at the proxy. The proxy body still calls the real engine method,
// so behaviour without a patch is unchanged.
//
// Only static engine methods are handled: an instance method such as Light2D.OnEnable is
// invoked by the engine itself (message dispatch), not by game code, so there is no call
// site to redirect.
internal static class EngineProxySupport
{
    public const string TypeName = "PortEngine";

    sealed class Proxy
    {
        public MethodDefinition Method;
        public string Signature;
    }

    public static bool IsEngineMethod(MethodBase method)
    {
        var assembly = method.DeclaringType?.Assembly.GetName().Name ?? "";
        return assembly.StartsWith("UnityEngine", StringComparison.Ordinal) ||
               assembly.StartsWith("Unity.", StringComparison.Ordinal);
    }

    public static MethodDefinition Emit(ModuleDefinition module, MethodInfo original, out string signature)
    {
        signature = null;
        if (!original.IsStatic)
        {
            Console.WriteLine($"  ! {original.DeclaringType?.FullName}.{original.Name}: engine instance methods cannot be patched (the engine calls them itself)");
            return null;
        }

        var holder = module.Types.FirstOrDefault(t => t.FullName == TypeName);
        if (holder == null)
        {
            holder = new TypeDefinition("", TypeName,
                Mono.Cecil.TypeAttributes.Class | Mono.Cecil.TypeAttributes.Abstract | Mono.Cecil.TypeAttributes.Sealed |
                Mono.Cecil.TypeAttributes.NotPublic | Mono.Cecil.TypeAttributes.BeforeFieldInit,
                module.TypeSystem.Object);
            module.Types.Add(holder);
        }

        string name = original.Name;
        var proxy = new MethodDefinition(name,
            Mono.Cecil.MethodAttributes.Assembly | Mono.Cecil.MethodAttributes.Static | Mono.Cecil.MethodAttributes.HideBySig,
            module.ImportReference(original.ReturnType));
        foreach (var parameter in original.GetParameters())
            proxy.Parameters.Add(new ParameterDefinition(parameter.Name, Mono.Cecil.ParameterAttributes.None,
                module.ImportReference(parameter.ParameterType)));
        holder.Methods.Add(proxy);

        var engine = module.ImportReference(original);
        var il = proxy.Body.GetILProcessor();
        for (int i = 0; i < proxy.Parameters.Count; i++)
            il.Emit(Mono.Cecil.Cil.OpCodes.Ldarg, proxy.Parameters[i]);
        il.Emit(Mono.Cecil.Cil.OpCodes.Call, engine);
        il.Emit(Mono.Cecil.Cil.OpCodes.Ret);

        signature = engine.FullName;
        return proxy;
    }

    // Runs after the proxies are wrapped: every call to a patched engine method in the game
    // assembly is redirected to its proxy. The proxy bodies are skipped, or they would call
    // themselves.
    public static int Redirect(ModuleDefinition module, IReadOnlyDictionary<string, MethodDefinition> proxies)
    {
        if (proxies.Count == 0) return 0;

        var holder = module.Types.FirstOrDefault(t => t.FullName == TypeName);
        int redirected = 0;

        foreach (var type in module.Types)
        {
            if (type == holder) continue;
            foreach (var method in type.Methods)
            {
                if (!method.HasBody) continue;
                foreach (var instruction in method.Body.Instructions)
                {
                    if (instruction.Operand is not MethodReference call) continue;
                    if (!proxies.TryGetValue(call.FullName, out var proxy)) continue;
                    instruction.Operand = proxy;
                    redirected++;
                }
            }
        }
        return redirected;
    }
}
