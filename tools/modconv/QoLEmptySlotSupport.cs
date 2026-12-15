using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

// QoL's ContainerTransferPatcher dereferences the target slot's item (and dragItem)
// without a null check once "expanddesc" reads as held. On the port that throws when a
// carried item is released on an empty hand with LB/RB, which aborts the vanilla move.
// With either item missing there is no container transfer to do: let the game handle it.
internal static class QoLEmptySlotSupport
{
    public static int Apply(ModuleDefinition module)
    {
        MethodDefinition method = module.GetType("QoL_Unknown.ContainerTransferPatcher")?
            .Methods.FirstOrDefault(m => m.Name == "TryPerformInventoryAction_Prefix");
        if (method == null)
            return 0;

        var code = method.Body.Instructions;
        Instruction get = code.FirstOrDefault(i => i.Operand is MethodReference m
            && m.Name == "GetItem" && m.DeclaringType.Name == "InvButton");
        MethodReference equals = code.Select(i => i.Operand).OfType<MethodReference>()
            .FirstOrDefault(m => m.Name == "op_Equality" && m.DeclaringType.Name == "Object");
        FieldReference drag = code.Select(i => i.Operand).OfType<FieldReference>()
            .FirstOrDefault(f => f.Name == "dragItem");
        if (get?.Next == null || equals == null || drag == null)
        {
            System.Console.WriteLine("  ! QoL empty slot: pattern not found");
            return 0;
        }

        // Insert after the store of the target item, where the stack is empty.
        Instruction next = get.Next.Next;
        ILProcessor il = method.Body.GetILProcessor();
        Instruction pass = il.Create(OpCodes.Ldc_I4_1);
        Instruction checkDrag = il.Create(OpCodes.Ldarg_0);

        // The target item: duplicate the value before it is stored.
        VariableDefinition target = new VariableDefinition(((MethodReference)get.Operand).ReturnType);
        method.Body.Variables.Add(target);
        method.Body.InitLocals = true;
        il.InsertAfter(get, il.Create(OpCodes.Stloc, target));
        il.InsertAfter(get.Next, il.Create(OpCodes.Ldloc, target));

        foreach (Instruction i in new[]
        {
            il.Create(OpCodes.Ldloc, target), il.Create(OpCodes.Ldnull),
            il.Create(OpCodes.Call, equals), il.Create(OpCodes.Brfalse, checkDrag),
            pass, il.Create(OpCodes.Ret),
            checkDrag, il.Create(OpCodes.Ldfld, drag), il.Create(OpCodes.Ldnull),
            il.Create(OpCodes.Call, equals), il.Create(OpCodes.Brfalse, next),
            il.Create(OpCodes.Ldc_I4_1), il.Create(OpCodes.Ret),
        })
            il.InsertBefore(next, i);
        method.Body.MaxStackSize += 2;
        return 1;
    }
}
