using System;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

// GamepadSupport's rumble path assumes the pad plays the rumble:
//
//   Rumble.Send reads PadInput.Slot and returns when it is -1 (no pad open);
//   SdlPad.Write returns when no controller is open;
//   PadInput.BindRumble binds Rumble.Writer to SdlPad.Write.
//
// On Android the motor that plays the rumble is the phone's, so none of those gates
// should depend on a pad. This pass keeps SdlPad.Slot at 0 while PortPad.RumbleAllowed
// says the phone may rumble, lets SdlPad.Write through under the same condition, and
// points Writer at PortPad.WriteRumble, which talks to the phone directly. A device with
// no vibration motor, or one where Port Settings forced vibration off, keeps the desktop
// behaviour and stays silent.
//
// Rumble.Send used to read XInput.Slot, which stays -1 on the SDL/Android path, so the
// first rewrite below (pointing it at PadInput.Slot) is still needed.
internal static class RumbleSlotSupport
{
    const string RumbleType = "GamepadSupport.Rumble";
    const string SdlPadType = "GamepadSupport.SdlPad";
    const string PadInputType = "GamepadSupport.PadInput";
    const string XInputType = "GamepadSupport.XInput";
    const string BridgeTypeName = "PortPad";
    const string GameAssembly = "Assembly-CSharp";

    public static int Apply(ModuleDefinition module)
    {
        var rumble = module.GetType(RumbleType);
        var padInput = module.GetType(PadInputType);
        var sdlPad = module.GetType(SdlPadType);
        if (rumble == null || padInput == null || sdlPad == null) return 0;

        var bridge = BridgeType(module);
        var allowed = Property(module, bridge, "RumbleAllowed");

        int changed = 0;
        changed += RewriteSlotReads(rumble, padInput);
        changed += AllowSlotWithoutPad(sdlPad, allowed);
        changed += AllowWriterWithoutPad(sdlPad, allowed);
        changed += BindPortWriter(module, padInput, bridge);
        return changed;
    }

    static int RewriteSlotReads(TypeDefinition rumble, TypeDefinition padInput)
    {
        var slot = padInput.Methods.FirstOrDefault(m => m.Name == "get_Slot" && m.Parameters.Count == 0);
        if (slot == null) return 0;

        int changed = 0;
        foreach (var method in rumble.Methods)
        {
            if (!method.HasBody) continue;
            foreach (var instruction in method.Body.Instructions)
            {
                if (instruction.OpCode != OpCodes.Call && instruction.OpCode != OpCodes.Callvirt)
                    continue;
                if (instruction.Operand is not MethodReference target)
                    continue;
                if (target.DeclaringType?.FullName != XInputType || target.Name != "get_Slot")
                    continue;

                // Same assembly, so the definition is the reference; Cecil writes its token.
                instruction.Operand = slot;
                changed++;
            }
        }

        if (changed > 0)
            Console.WriteLine($"  {RumbleType}: {changed} slot read(s) follow {PadInputType}");

        return changed;
    }

    // SdlPad.Slot is 0 while a controller is open and -1 without one. When the phone can
    // rumble on its own, -1 would make Rumble.Send drop the request, so return 0 too.
    static int AllowSlotWithoutPad(TypeDefinition sdlPad, MethodReference allowed)
    {
        var getter = sdlPad.Methods.FirstOrDefault(m => m.Name == "get_Slot" && m.Parameters.Count == 0 && m.HasBody);
        if (getter == null) return 0;

        var instructions = getter.Body.Instructions;
        var branch = instructions.FirstOrDefault(i => i.OpCode == OpCodes.Brtrue || i.OpCode == OpCodes.Brtrue_S);
        var minusOne = instructions.FirstOrDefault(i => i.OpCode == OpCodes.Ldc_I4_M1);
        var zero = instructions.FirstOrDefault(i => i.OpCode == OpCodes.Ldc_I4_0
            && i.Next != null && i.Next.OpCode == OpCodes.Ret);
        if (branch == null || minusOne == null || zero == null)
        {
            Console.WriteLine($"  ! {SdlPadType}.get_Slot: shape not recognised, left alone");
            return 0;
        }

        // The existing branch jumps to the -1 return when no pad is open. Send it through
        // the port gate first: true falls through to -1, false falls through to 0.
        var il = getter.Body.GetILProcessor();
        var check = il.Create(OpCodes.Call, allowed);
        il.InsertBefore(minusOne, check);
        il.InsertBefore(minusOne, il.Create(OpCodes.Brtrue_S, zero));
        branch.Operand = check;

        Console.WriteLine($"  {SdlPadType}.get_Slot: 0 without a pad while PortPad allows rumble");
        return 1;
    }

    // SdlPad.Write returns false when no controller is open. Keep that path usable too:
    // if a future mod version binds Writer somewhere else, it still reaches the phone.
    static int AllowWriterWithoutPad(TypeDefinition sdlPad, MethodReference allowed)
    {
        var write = sdlPad.Methods.FirstOrDefault(m => m.Name == "Write" && m.HasBody);
        if (write == null) return 0;

        var instructions = write.Body.Instructions;
        var zero = instructions.FirstOrDefault(i => i.OpCode == OpCodes.Ldc_I4_0
            && i.Next != null && i.Next.OpCode == OpCodes.Ret);
        if (zero == null || zero.Next.Next == null)
        {
            Console.WriteLine($"  ! {SdlPadType}.Write: shape not recognised, left alone");
            return 0;
        }

        // With no pad open the method is about to return false; let the port gate decide
        // whether to continue into the rumble call instead. A pad skips this branch.
        var il = write.Body.GetILProcessor();
        il.InsertBefore(zero, il.Create(OpCodes.Call, allowed));
        il.InsertBefore(zero, il.Create(OpCodes.Brtrue_S, zero.Next.Next));

        Console.WriteLine($"  {SdlPadType}.Write: allowed without a pad while PortPad allows rumble");
        return 1;
    }

    // PadInput.BindRumble builds the Writer delegate from SdlPad.Write. Point it at
    // PortPad.WriteRumble instead: it has the same shape and no pad check at all.
    static int BindPortWriter(ModuleDefinition module, TypeDefinition padInput, TypeReference bridge)
    {
        var bind = padInput.Methods.FirstOrDefault(m => m.Name == "BindRumble" && m.HasBody);
        if (bind == null) return 0;

        var writer = new MethodReference("WriteRumble", module.TypeSystem.Boolean, bridge) { HasThis = false };
        writer.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
        writer.Parameters.Add(new ParameterDefinition(module.TypeSystem.Single));
        writer.Parameters.Add(new ParameterDefinition(module.TypeSystem.Single));

        int changed = 0;
        foreach (var instruction in bind.Body.Instructions)
        {
            if (instruction.OpCode != OpCodes.Ldftn && instruction.OpCode != OpCodes.Ldvirtftn)
                continue;
            if (instruction.Operand is not MethodReference target)
                continue;
            if (target.DeclaringType?.FullName != SdlPadType || target.Name != "Write")
                continue;

            instruction.Operand = writer;
            changed++;
        }

        if (changed > 0)
            Console.WriteLine($"  {PadInputType}.BindRumble: writer follows {BridgeTypeName}.WriteRumble");

        return changed;
    }

    static MethodReference Property(ModuleDefinition module, TypeReference bridge, string name)
    {
        return new MethodReference("get_" + name, module.TypeSystem.Boolean, bridge) { HasThis = false };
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
}
