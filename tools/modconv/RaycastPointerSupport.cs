using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

// On PC a Harmony patch on Input.mousePosition is global, so mod code sees the pad cursor
// too. Here only call sites inside Assembly-CSharp are redirected to PortEngine. The
// ComfortsUnknown and QoL prefixes on UIUtil.GetEventSystemRaycastResults live in their
// own assemblies and, when pos is null, read the real (last touch) position. So every UI
// raycast ignored the pad cursor. Fill pos from PortEngine before the prefixes run.
//
// PlayerCamera.Update also raycasts before its first Input.GetKey call, which is what
// makes GamepadSupport resolve the frame (and warp the cursor onto a slot). Resolve at
// the top of that method so the raycast sees this frame's cursor.
internal static class RaycastPointerSupport
{
    public static int Apply(ModuleDefinition module)
    {
        TypeDefinition proxy = module.GetType("PortEngine");
        MethodDefinition raycast = module.GetType("UIUtil")?.Methods.FirstOrDefault(
            m => m.Name == "GetEventSystemRaycastResults" && m.Parameters.Count == 1);
        MethodDefinition update = module.GetType("PlayerCamera")?.Methods.FirstOrDefault(
            m => m.Name == "Update" && m.Parameters.Count == 0);
        MethodDefinition mouse = proxy?.Methods.FirstOrDefault(m => m.Name == "get_mousePosition");
        MethodDefinition getKey = proxy?.Methods.FirstOrDefault(m => m.Name == "GetKeyDown");
        if (raycast == null || update == null || mouse == null || getKey == null)
            return 0;

        var code = raycast.Body.Instructions;
        MethodReference Find(string name, string owner) => code
            .Select(i => i.Operand).OfType<MethodReference>()
            .FirstOrDefault(m => m.Name == name && m.DeclaringType.FullName.Contains(owner));
        MethodReference hasValue = Find("get_HasValue", "Nullable");
        MethodReference wrap = Find(".ctor", "Nullable`1<UnityEngine.Vector2>");
        MethodReference toVector2 = Find("op_Implicit", "UnityEngine.Vector2");
        MethodReference prefix = getKey.Body.Instructions
            .Select(i => i.Operand).OfType<MethodReference>()
            .FirstOrDefault(m => m.DeclaringType.FullName == "GamepadSupport.Patch_GetKeyDown");
        if (hasValue == null || wrap == null || toVector2 == null || prefix == null)
        {
            System.Console.WriteLine("  ! raycast pointer: expected references not found");
            return 0;
        }

        var bindings = new TypeReference("GamepadSupport", "Bindings", module, prefix.DeclaringType.Scope);
        var resolve = new MethodReference("EnsureResolved", module.TypeSystem.Void, bindings);

        ParameterDefinition pos = raycast.Parameters[0];
        ILProcessor il = raycast.Body.GetILProcessor();
        Instruction first = raycast.Body.Instructions[0];
        il.InsertBefore(first, il.Create(OpCodes.Ldarga, pos));
        il.InsertBefore(first, il.Create(OpCodes.Call, hasValue));
        il.InsertBefore(first, il.Create(OpCodes.Brtrue, first));
        il.InsertBefore(first, il.Create(OpCodes.Call, mouse));
        il.InsertBefore(first, il.Create(OpCodes.Call, toVector2));
        il.InsertBefore(first, il.Create(OpCodes.Newobj, wrap));
        il.InsertBefore(first, il.Create(OpCodes.Starg, pos));
        if (raycast.Body.MaxStackSize < 2) raycast.Body.MaxStackSize = 2;

        il = update.Body.GetILProcessor();
        il.InsertBefore(update.Body.Instructions[0], il.Create(OpCodes.Call, resolve));
        return 1;
    }
}
