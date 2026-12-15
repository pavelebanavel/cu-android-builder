using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Mono.Cecil;
using Mono.Cecil.Cil;

internal static class PluginMergeSupport
{
    public const string ShimNamespace = "BepInEx";
    public const string HarmonyShimNamespace = "HarmonyLib";

    public static int Merge(ModuleDefinition gameModule, IEnumerable<AssemblyDefinition> modAssemblies, IEnumerable<TypeDefinition> pluginTypes)
    {
        int merged = 0;
        var typeMap = new Dictionary<string, TypeDefinition>(StringComparer.Ordinal);
        var copiedTypes = new HashSet<TypeDefinition>(ReferenceEqualityComparer.Default);

        // Build a map of all types in the game module for quick lookup
        foreach (var t in GetAllTypes(gameModule))
            typeMap[t.FullName] = t;

        // Get shim type references
        var baseUnityPluginRef = GetOrCreateTypeRef(gameModule, "BepInEx.BaseUnityPlugin");
        var manualLogSourceRef = GetOrCreateTypeRef(gameModule, "BepInEx.Logging.ManualLogSource");
        var configFileRef = GetOrCreateTypeRef(gameModule, "BepInEx.Configuration.ConfigFile");
        var pluginInfoRef = GetOrCreateTypeRef(gameModule, "BepInEx.PluginInfo");
        var bepInPluginAttrRef = GetOrCreateTypeRef(gameModule, "BepInEx.BepInPlugin");
        var bepInDependencyAttrRef = GetOrCreateTypeRef(gameModule, "BepInEx.BepInDependency");
        var logLevelRef = GetOrCreateTypeRef(gameModule, "BepInEx.Logging.LogLevel");
        var loggerRef = GetOrCreateTypeRef(gameModule, "BepInEx.Logging.Logger");
        var pathsRef = GetOrCreateTypeRef(gameModule, "BepInEx.Paths");
        var harmonyRef = GetOrCreateTypeRef(gameModule, "HarmonyLib.Harmony");
        var accessToolsRef = GetOrCreateTypeRef(gameModule, "HarmonyLib.AccessTools");
        var harmonyPatchAttrRef = GetOrCreateTypeRef(gameModule, "HarmonyLib.HarmonyPatch");
        var patchClassProcessorRef = GetOrCreateTypeRef(gameModule, "HarmonyLib.PatchClassProcessor");

        foreach (var pluginType in pluginTypes)
        {
            var sourceModule = pluginType.Module;
            var sourceAssembly = sourceModule.Assembly;

            // Copy the plugin type and all its nested types
            var cloned = CloneTypeRecursive(gameModule, pluginType, typeMap, copiedTypes,
                baseUnityPluginRef, manualLogSourceRef, configFileRef, pluginInfoRef,
                bepInPluginAttrRef, bepInDependencyAttrRef, logLevelRef, loggerRef, pathsRef,
                harmonyRef, accessToolsRef, harmonyPatchAttrRef, patchClassProcessorRef);

            if (cloned != null)
            {
                gameModule.Types.Add(cloned);
                typeMap[cloned.FullName] = cloned;
                merged++;
                Console.WriteLine($"  merged plugin type: {cloned.FullName}");
            }
        }

        return merged;
    }

    public static IEnumerable<TypeDefinition> GetAllTypes(ModuleDefinition module)
    {
        foreach (var t in module.Types)
        {
            yield return t;
            foreach (var nested in GetNestedTypes(t))
                yield return nested;
        }
    }

    static IEnumerable<TypeDefinition> GetNestedTypes(TypeDefinition type)
    {
        foreach (var nested in type.NestedTypes)
        {
            yield return nested;
            foreach (var deeper in GetNestedTypes(nested))
                yield return deeper;
        }
    }

    static TypeDefinition CloneTypeRecursive(ModuleDefinition gameModule, TypeDefinition sourceType,
        Dictionary<string, TypeDefinition> typeMap, HashSet<TypeDefinition> copiedTypes,
        TypeReference baseUnityPluginRef, TypeReference manualLogSourceRef, TypeReference configFileRef,
        TypeReference pluginInfoRef, TypeReference bepInPluginAttrRef, TypeReference bepInDependencyAttrRef,
        TypeReference logLevelRef, TypeReference loggerRef, TypeReference pathsRef,
        TypeReference harmonyRef, TypeReference accessToolsRef, TypeReference harmonyPatchAttrRef,
        TypeReference patchClassProcessorRef)
    {
        if (copiedTypes.Contains(sourceType))
            return typeMap.GetValueOrDefault(sourceType.FullName);

        // Check if this type is already in the game module
        if (typeMap.TryGetValue(sourceType.FullName, out var existing))
            return existing;

        // Clone the type
        var baseTypeRef = gameModule.ImportReference(sourceType.BaseType);
        if (baseTypeRef.FullName == "BepInEx.BaseUnityPlugin")
            baseTypeRef = baseUnityPluginRef;

        var cloned = new TypeDefinition(
            sourceType.Namespace,
            sourceType.Name,
            sourceType.Attributes & ~TypeAttributes.NotPublic | TypeAttributes.Public,
            baseTypeRef);

        copiedTypes.Add(sourceType);

        // Copy generic parameters
        foreach (var gp in sourceType.GenericParameters)
        {
            var clonedGp = new GenericParameter(gp.Name, cloned);
            clonedGp.Attributes = gp.Attributes;
            foreach (var constraint in gp.Constraints)
                clonedGp.Constraints.Add(new GenericParameterConstraint(gameModule.ImportReference(constraint.ConstraintType)));
            cloned.GenericParameters.Add(clonedGp);
        }

        // Copy interfaces
        foreach (var iface in sourceType.Interfaces)
        {
            var ifaceRef = gameModule.ImportReference(iface.InterfaceType);
            ifaceRef = RewriteTypeRef(gameModule, ifaceRef);
            cloned.Interfaces.Add(new InterfaceImplementation(ifaceRef));
        }

        // Copy fields
        foreach (var field in sourceType.Fields)
        {
            var clonedField = new FieldDefinition(field.Name, field.Attributes, gameModule.ImportReference(field.FieldType));
            clonedField.FieldType = RewriteTypeRef(gameModule, clonedField.FieldType);
            cloned.Fields.Add(clonedField);
        }

        // Copy methods
        foreach (var method in sourceType.Methods)
        {
            var clonedMethod = CloneMethod(gameModule, method, cloned, typeMap, copiedTypes);
            if (clonedMethod != null)
                cloned.Methods.Add(clonedMethod);
        }

        // Copy properties
        foreach (var prop in sourceType.Properties)
        {
            var clonedProp = new PropertyDefinition(prop.Name, prop.Attributes, gameModule.ImportReference(prop.PropertyType));
            clonedProp.PropertyType = RewriteTypeRef(gameModule, clonedProp.PropertyType);
            if (prop.GetMethod != null)
            {
                var getter = cloned.Methods.FirstOrDefault(m => m.Name == prop.GetMethod.Name && m.Parameters.Count == 0);
                if (getter != null) clonedProp.GetMethod = getter;
            }
            if (prop.SetMethod != null)
            {
                var setter = cloned.Methods.FirstOrDefault(m => m.Name == prop.SetMethod.Name && m.Parameters.Count == 1);
                if (setter != null) clonedProp.SetMethod = setter;
            }
            cloned.Properties.Add(clonedProp);
        }

        // Copy events
        foreach (var evt in sourceType.Events)
        {
            var clonedEvent = new EventDefinition(evt.Name, evt.Attributes, gameModule.ImportReference(evt.EventType));
            clonedEvent.EventType = RewriteTypeRef(gameModule, clonedEvent.EventType);
            cloned.Events.Add(clonedEvent);
        }

        // Copy custom attributes
        foreach (var attr in sourceType.CustomAttributes)
        {
            var clonedAttr = CloneCustomAttribute(gameModule, attr);
            if (clonedAttr != null)
                cloned.CustomAttributes.Add(clonedAttr);
        }

        // Recursively clone nested types
        foreach (var nested in sourceType.NestedTypes)
        {
            var clonedNested = CloneTypeRecursive(gameModule, nested, typeMap, copiedTypes,
                baseUnityPluginRef, manualLogSourceRef, configFileRef, pluginInfoRef,
                bepInPluginAttrRef, bepInDependencyAttrRef, logLevelRef, loggerRef, pathsRef,
                harmonyRef, accessToolsRef, harmonyPatchAttrRef, patchClassProcessorRef);
            if (clonedNested != null)
                cloned.NestedTypes.Add(clonedNested);
        }

        typeMap[cloned.FullName] = cloned;
        return cloned;
    }

    static MethodDefinition CloneMethod(ModuleDefinition gameModule, MethodDefinition sourceMethod, TypeDefinition declaringType,
        Dictionary<string, TypeDefinition> typeMap, HashSet<TypeDefinition> copiedTypes)
    {
        var cloned = new MethodDefinition(sourceMethod.Name, sourceMethod.Attributes, gameModule.ImportReference(sourceMethod.ReturnType));
        cloned.ImplAttributes = sourceMethod.ImplAttributes;
        cloned.SemanticsAttributes = sourceMethod.SemanticsAttributes;

        // Copy generic parameters
        foreach (var gp in sourceMethod.GenericParameters)
        {
            var clonedGp = new GenericParameter(gp.Name, cloned);
            clonedGp.Attributes = gp.Attributes;
            foreach (var constraint in gp.Constraints)
                clonedGp.Constraints.Add(new GenericParameterConstraint(gameModule.ImportReference(constraint.ConstraintType)));
            cloned.GenericParameters.Add(clonedGp);
        }

        // Copy parameters
        foreach (var param in sourceMethod.Parameters)
        {
            var clonedParam = new ParameterDefinition(param.Name, param.Attributes, gameModule.ImportReference(param.ParameterType));
            clonedParam.ParameterType = RewriteTypeRef(gameModule, clonedParam.ParameterType);
            cloned.Parameters.Add(clonedParam);
        }

        // Copy custom attributes
        foreach (var attr in sourceMethod.CustomAttributes)
        {
            var clonedAttr = CloneCustomAttribute(gameModule, attr);
            if (clonedAttr != null)
                cloned.CustomAttributes.Add(clonedAttr);
        }

        // Copy method body
        if (sourceMethod.HasBody)
        {
            cloned.Body = new MethodBody(cloned);
            cloned.Body.InitLocals = sourceMethod.Body.InitLocals;
            cloned.Body.MaxStackSize = sourceMethod.Body.MaxStackSize;

            // Copy local variables
            foreach (var var in sourceMethod.Body.Variables)
            {
                var clonedVar = new VariableDefinition(gameModule.ImportReference(var.VariableType));
                clonedVar.VariableType = RewriteTypeRef(gameModule, clonedVar.VariableType);
                cloned.Body.Variables.Add(clonedVar);
            }

            // Copy instructions with type reference rewriting
            var il = cloned.Body.GetILProcessor();
            var labelMap = new Dictionary<Instruction, Instruction>();

            // First pass: create instructions and labels
            foreach (var instr in sourceMethod.Body.Instructions)
            {
                Instruction newInstr;
                var operand = instr.Operand;
                if (operand is TypeReference tr)
                    newInstr = Instruction.Create(instr.OpCode, tr);
                else if (operand is MethodReference mr)
                    newInstr = Instruction.Create(instr.OpCode, mr);
                else if (operand is FieldReference fr)
                    newInstr = Instruction.Create(instr.OpCode, fr);
                else if (operand is string s)
                    newInstr = Instruction.Create(instr.OpCode, s);
                else if (operand is int i)
                    newInstr = Instruction.Create(instr.OpCode, i);
                else if (operand is long l)
                    newInstr = Instruction.Create(instr.OpCode, l);
                else if (operand is float f)
                    newInstr = Instruction.Create(instr.OpCode, f);
                else if (operand is double d)
                    newInstr = Instruction.Create(instr.OpCode, d);
                else if (operand is byte b)
                    newInstr = Instruction.Create(instr.OpCode, b);
                else if (operand is short sh)
                    newInstr = Instruction.Create(instr.OpCode, sh);
                else if (operand is Instruction target)
                    newInstr = Instruction.Create(instr.OpCode, target);
                else if (operand is Instruction[] targets)
                    newInstr = Instruction.Create(instr.OpCode, targets);
                else if (operand is uint ui)
                    newInstr = Instruction.Create(instr.OpCode, ui);
                else if (operand is ulong ul)
                    newInstr = Instruction.Create(instr.OpCode, ul);
                else if (operand is ushort us)
                    newInstr = Instruction.Create(instr.OpCode, us);
                else if (operand is sbyte sb)
                    newInstr = Instruction.Create(instr.OpCode, sb);
                else if (operand is char ch)
                    newInstr = Instruction.Create(instr.OpCode, ch);
                else if (operand == null)
                    newInstr = Instruction.Create(instr.OpCode);
                else
                {
                    // Fallback: try to create instruction with operand using dynamic
                    try
                    {
                        dynamic dynOperand = operand;
                        newInstr = Instruction.Create(instr.OpCode, dynOperand);
                    }
                    catch
                    {
                        // If we can't create the instruction, skip it (use nop)
                        newInstr = Instruction.Create(OpCodes.Nop);
                    }
                }
                il.Append(newInstr);
                labelMap[instr] = newInstr;
            }

            // Second pass: fix branch targets and rewrite operands
            var newInstructions = cloned.Body.Instructions.ToList();
            for (int i = 0; i < newInstructions.Count; i++)
            {
                var oldInstr = sourceMethod.Body.Instructions[i];
                var newInstr = newInstructions[i];

                // Fix branch targets
                if (oldInstr.Operand is Instruction targetInstr)
                {
                    newInstr.Operand = labelMap[targetInstr];
                }
                else if (oldInstr.Operand is Instruction[] targetArray)
                {
                    newInstr.Operand = targetArray.Select(t => labelMap[t]).ToArray();
                }

                // Rewrite type/method/field references in operands
                RewriteOperand(newInstr, gameModule, typeMap);
            }

            // Copy exception handlers
            foreach (var eh in sourceMethod.Body.ExceptionHandlers)
            {
                var newEh = new ExceptionHandler(eh.HandlerType)
                {
                    CatchType = eh.CatchType != null ? gameModule.ImportReference(eh.CatchType) : null,
                    TryStart = labelMap[eh.TryStart],
                    TryEnd = labelMap[eh.TryEnd],
                    HandlerStart = labelMap[eh.HandlerStart],
                    HandlerEnd = labelMap[eh.HandlerEnd],
                    FilterStart = eh.FilterStart != null ? labelMap[eh.FilterStart] : null
                };
                if (newEh.CatchType != null)
                    newEh.CatchType = RewriteTypeRef(gameModule, newEh.CatchType);
                cloned.Body.ExceptionHandlers.Add(newEh);
            }
        }

        return cloned;
    }

    static void RewriteOperand(Instruction instr, ModuleDefinition gameModule, Dictionary<string, TypeDefinition> typeMap)
    {
        if (instr.Operand is TypeReference typeRef)
        {
            instr.Operand = RewriteTypeRef(gameModule, typeRef);
        }
        else if (instr.Operand is MethodReference methodRef)
        {
            instr.Operand = RewriteMethodRef(gameModule, methodRef);
        }
        else if (instr.Operand is FieldReference fieldRef)
        {
            instr.Operand = RewriteFieldRef(gameModule, fieldRef);
        }
    }

    static TypeReference RewriteTypeRef(ModuleDefinition gameModule, TypeReference typeRef)
    {
        string fullName = typeRef.FullName;

        // Rewrite BepInEx types to shim
        if (fullName.StartsWith("BepInEx."))
        {
            var existing = gameModule.GetType(fullName);
            if (existing != null) return gameModule.ImportReference(existing);
            return GetOrCreateTypeRef(gameModule, fullName);
        }

        // Rewrite HarmonyLib types to shim
        if (fullName.StartsWith("HarmonyLib."))
        {
            var existing = gameModule.GetType(fullName);
            if (existing != null) return gameModule.ImportReference(existing);
            return GetOrCreateTypeRef(gameModule, fullName);
        }

        // Rewrite MonoMod types - skip for now
        if (fullName.StartsWith("MonoMod."))
        {
            return typeRef;
        }

        return typeRef;
    }

    static MethodReference RewriteMethodRef(ModuleDefinition gameModule, MethodReference methodRef)
    {
        try
        {
            var declaringType = RewriteTypeRef(gameModule, methodRef.DeclaringType);
            var newMethod = new MethodReference(methodRef.Name, gameModule.ImportReference(methodRef.ReturnType), declaringType)
            {
                HasThis = methodRef.HasThis,
                ExplicitThis = methodRef.ExplicitThis,
                CallingConvention = methodRef.CallingConvention
            };
            foreach (var gp in methodRef.GenericParameters)
                newMethod.GenericParameters.Add(new GenericParameter(gp.Name, newMethod));
            foreach (var param in methodRef.Parameters)
                newMethod.Parameters.Add(new ParameterDefinition(param.Name, param.Attributes, gameModule.ImportReference(param.ParameterType)));
            return newMethod;
        }
        catch
        {
            return methodRef;
        }
    }

    static FieldReference RewriteFieldRef(ModuleDefinition gameModule, FieldReference fieldRef)
    {
        try
        {
            var declaringType = RewriteTypeRef(gameModule, fieldRef.DeclaringType);
            var fieldType = gameModule.ImportReference(fieldRef.FieldType);
            return new FieldReference(fieldRef.Name, fieldType, declaringType);
        }
        catch
        {
            // If we can't rewrite, return the original (will fail later but won't crash)
            return fieldRef;
        }
    }

    static CustomAttribute CloneCustomAttribute(ModuleDefinition gameModule, CustomAttribute attr)
    {
        var attrType = attr.AttributeType;
        string fullName = attrType.FullName;

        // Rewrite BepInEx/HarmonyLib attribute types
        TypeReference ctorDeclaringType;
        if (fullName.StartsWith("BepInEx.") || fullName.StartsWith("HarmonyLib."))
        {
            ctorDeclaringType = RewriteTypeRef(gameModule, attrType);
        }
        else
        {
            ctorDeclaringType = gameModule.ImportReference(attrType);
        }

        var ctor = ctorDeclaringType.Resolve()?.Methods.FirstOrDefault(m => m.Name == ".ctor" && 
            m.Parameters.Count == attr.ConstructorArguments.Count);
        if (ctor == null)
        {
            ctor = ctorDeclaringType.Resolve()?.Methods.FirstOrDefault(m => m.Name == ".ctor");
        }
        if (ctor == null)
            return null;

        var newAttr = new CustomAttribute(gameModule.ImportReference(ctor));
        foreach (var arg in attr.ConstructorArguments)
            newAttr.ConstructorArguments.Add(new CustomAttributeArgument(gameModule.ImportReference(arg.Type), arg.Value));
        foreach (var field in attr.Fields)
            newAttr.Fields.Add(new CustomAttributeNamedArgument(field.Name, new CustomAttributeArgument(gameModule.ImportReference(field.Argument.Type), field.Argument.Value)));
        return newAttr;
    }

    static TypeReference GetOrCreateTypeRef(ModuleDefinition module, string fullName)
    {
        // Try to find existing type in module
        var existing = module.GetType(fullName);
        if (existing != null)
            return module.ImportReference(existing);

        // Try to find in assembly references
        foreach (var asmRef in module.AssemblyReferences)
        {
            try
            {
                var resolver = new DefaultAssemblyResolver();
                resolver.AddSearchDirectory(Path.GetDirectoryName(module.FullyQualifiedName) ?? ".");
                var asm = AssemblyDefinition.ReadAssembly(asmRef.Name + ".dll", new ReaderParameters { AssemblyResolver = resolver });
                var type = asm.MainModule.GetType(fullName);
                if (type != null)
                    return module.ImportReference(type);
            }
            catch { }
        }

        // Create a type reference pointing to the current module (shim types are in the game assembly)
        var parts = fullName.Split('.');
        string ns = string.Join(".", parts.Take(parts.Length - 1));
        string name = parts[parts.Length - 1];
        return new TypeReference(ns, name, module, module.Assembly.Name);
    }
}

static class ReferenceEqualityComparer
{
    public static readonly IEqualityComparer<object> Default = new RefEqualityComparer();

    class RefEqualityComparer : IEqualityComparer<object>
    {
        public bool Equals(object x, object y) => ReferenceEquals(x, y);
        public int GetHashCode(object obj) => RuntimeHelpers.GetHashCode(obj);
    }
}