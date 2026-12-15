using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Mono.Cecil;
using Mono.Cecil.Cil;

// Some mods keep static caches whose size is decided while their transpilers run: the
// transpiler counts its own call sites and grows the cache with Array.Resize. That works
// when the mod patches at runtime, because the transpiler really runs. Here it runs once
// inside the converter and is then baked away, so at runtime the type starts from its
// declared (too small) array again and every rewritten call site indexes past the end.
//
// After patching, each mod's live static arrays are compared with the length its own
// .cctor gives them. Where the patch-time run grew one, the bootstrap allocates it at the
// observed length instead. Only arrays that actually differ are touched, so precomputed
// tables are never replaced by empty ones.
internal static class StaticStateSupport
{
    public sealed class Bake
    {
        public FieldDefinition Field;
        public TypeReference ElementType;
        public int Length;
    }

    public static List<Bake> Collect(ModuleDefinition module, Assembly runtime)
    {
        var bakes = new List<Bake>();

        foreach (var type in module.GetTypes())
        {
            Type runtimeType;
            try
            {
                runtimeType = runtime.GetType(type.FullName.Replace('/', '+'), throwOnError: false);
            }
            catch
            {
                continue;
            }
            if (runtimeType == null) continue;

            var cctor = type.Methods.FirstOrDefault(m => m.Name == ".cctor" && m.IsStatic);
            foreach (var field in type.Fields)
            {
                if (!field.IsStatic) continue;
                if (field.FieldType is not ArrayType arrayType) continue;
                if (field.HasConstant) continue;

                FieldInfo info;
                try
                {
                    info = runtimeType.GetField(field.Name,
                        BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                }
                catch
                {
                    continue;
                }
                if (info == null) continue;

                Array value;
                try { value = info.GetValue(null) as Array; }
                catch { continue; }
                if (value == null) continue;

                int declared = DeclaredLength(cctor, field);
                if (declared < 0 || declared == value.Length) continue;

                bakes.Add(new Bake { Field = field, ElementType = arrayType.ElementType, Length = value.Length });
                Console.WriteLine($"  static state: {type.FullName}.{field.Name} {declared} -> {value.Length} (patch-time growth)");
            }
        }

        return bakes;
    }

    // The length the .cctor itself produces: `ldc.i4 N; newarr T; stsfld F`.
    static int DeclaredLength(MethodDefinition cctor, FieldDefinition field)
    {
        if (cctor == null || !cctor.HasBody) return -1;
        var ins = cctor.Body.Instructions;

        for (int i = 0; i < ins.Count; i++)
        {
            if (ins[i].OpCode != OpCodes.Stsfld) continue;
            if (ins[i].Operand is not FieldReference target) continue;
            if (target.Name != field.Name) continue;
            if (target.DeclaringType?.FullName != field.DeclaringType?.FullName) continue;

            for (int j = i - 1; j >= 0 && j >= i - 4; j--)
            {
                if (ins[j].OpCode != OpCodes.Newarr) continue;
                if (j > 0 && ReadInt(ins[j - 1], out int length)) return length;
            }
        }

        return -1;
    }

    static bool ReadInt(Instruction code, out int value)
    {
        switch (code.OpCode.Code)
        {
            case Code.Ldc_I4_0: value = 0; return true;
            case Code.Ldc_I4_1: value = 1; return true;
            case Code.Ldc_I4_2: value = 2; return true;
            case Code.Ldc_I4_3: value = 3; return true;
            case Code.Ldc_I4_4: value = 4; return true;
            case Code.Ldc_I4_5: value = 5; return true;
            case Code.Ldc_I4_6: value = 6; return true;
            case Code.Ldc_I4_7: value = 7; return true;
            case Code.Ldc_I4_8: value = 8; return true;
            case Code.Ldc_I4_M1: value = -1; return true;
            case Code.Ldc_I4_S: value = (sbyte)code.Operand; return true;
            case Code.Ldc_I4: value = (int)code.Operand; return true;
            default: value = 0; return false;
        }
    }
}
