using System;
using System.Collections.Generic;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

// Harmony patches are written by importing IL that was compiled against the *original*
// game assembly. That assembly is also called Assembly-CSharp, so importing a reference to
// one of its types does not land on the module's own TypeDefinition: Cecil creates a type
// reference scoped to an AssemblyNameReference that points at the module itself.
//
// A managed assembly that references itself survives the C# build, but IL2CPP's managed
// linker rewrites that table and hands the converter entries like
// "System.Int32, scope Assembly-CSharp.dll", which then fail with
// "Unresolved type reference ... with scope Assembly-CSharp.dll".
//
// There are three shapes of the same mistake:
//   * scope is an AssemblyNameReference named after the module -- point it at the module's
//     own definition (the game types);
//   * scope is the module itself (ModuleDefinition), which is what Cecil's importer
//     produces when it imports from another module with the same assembly name;
//   * scope is an AssemblyNameReference that is no longer in module.AssemblyReferences
//     (dropped as unused, or created by an importer and never registered). Such a scope has
//     MetadataToken.Zero, and Cecil writes resolution scope 0 for it -- which metadata
//     defines as "this module", producing the same broken entry.
internal static class SelfReferenceSupport
{
    public static int Collapse(ModuleDefinition module)
    {
        var self = module.AssemblyReferences
            .Where(r => r.Name == module.Assembly.Name.Name)
            .ToList();

        int changed = 0;
        var unresolvedSelf = new HashSet<string>(StringComparer.Ordinal);

        TypeReference Map(TypeReference type)
        {
            if (type == null) return null;

            // Already a definition in this module: nothing to re-scope.
            if (type is TypeDefinition definition && definition.Module == module) return type;

            switch (type)
            {
                case GenericParameter _:
                    return type;
                case GenericInstanceType instance:
                {
                    var element = Map(instance.ElementType);
                    var arguments = instance.GenericArguments.Select(Map).ToList();
                    if (element == instance.ElementType &&
                        arguments.SequenceEqual(instance.GenericArguments))
                        return instance;
                    var clone = new GenericInstanceType(element);
                    foreach (var argument in arguments) clone.GenericArguments.Add(argument);
                    changed++;
                    return clone;
                }
                case ByReferenceType byRef:
                {
                    var element = Map(byRef.ElementType);
                    return element == byRef.ElementType ? byRef : new ByReferenceType(element);
                }
                case ArrayType array:
                {
                    var element = Map(array.ElementType);
                    return element == array.ElementType ? array : new ArrayType(element, array.Rank);
                }
                case PointerType pointer:
                {
                    var element = Map(pointer.ElementType);
                    return element == pointer.ElementType ? pointer : new PointerType(element);
                }
                case PinnedType pinned:
                {
                    var element = Map(pinned.ElementType);
                    return element == pinned.ElementType ? pinned : new PinnedType(element);
                }
                case OptionalModifierType optional:
                    return new OptionalModifierType(Map(optional.ModifierType), Map(optional.ElementType));
                case RequiredModifierType required:
                    return new RequiredModifierType(Map(required.ModifierType), Map(required.ElementType));
            }

            var scope = type.Scope;
            while (scope is TypeReference parent) scope = parent.Scope;

            if (IsSelfScope(scope, module, self))
            {
                var local = module.GetType(type.FullName);
                if (local != null)
                {
                    changed++;
                    return local;
                }

                // A BCL type that Cecil scoped to the module while importing IL: find the
                // assembly that really defines it and build a proper reference from there.
                var external = ResolveExternal(module, type) ?? Rehome(module, type);
                if (external != null)
                {
                    changed++;
                    return external;
                }

                unresolvedSelf.Add(type.FullName);
                return type;
            }

            if (type.IsNested) return type;

            // A scope object that is not registered in the module never gets a metadata
            // token, and Cecil writes resolution scope 0 (= this module) for it.
            if (scope is AssemblyNameReference reference)
            {
                var registered = module.AssemblyReferences.FirstOrDefault(r =>
                    string.Equals(r.Name, reference.Name, StringComparison.OrdinalIgnoreCase));

                if (registered != null)
                {
                    // A runtime-core scope the module already carries (System.Private.CoreLib
                    // arrives through reflection Type imports) is not the assembly the
                    // player ships; move the type to the core library the module keeps.
                    if (IsRuntimeCore(registered.Name) &&
                        !string.Equals(registered.Name, CoreTarget(module)?.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        var moved = ResolveExternal(module, type) ?? Rehome(module, type);
                        if (moved != null)
                        {
                            changed++;
                            return moved;
                        }
                    }

                    if (!ReferenceEquals(registered, reference))
                    {
                        type.Scope = registered;
                        changed++;
                    }
                    return type;
                }

                // Dropped core assembly (System.Private.CoreLib, System.Runtime, ...): the
                // type itself belongs to the core library the module does keep.
                var external = ResolveExternal(module, type) ?? Rehome(module, type);
                if (external != null)
                {
                    changed++;
                    return external;
                }
                // Nothing else claims it; registering the scope is better than writing a
                // resolution scope of zero.
                module.AssemblyReferences.Add(reference);
                changed++;
            }
            else if (scope is ModuleReference moduleReference &&
                     !module.ModuleReferences.Any(r => r.Name == moduleReference.Name))
            {
                module.ModuleReferences.Add(moduleReference);
                changed++;
            }

            return type;
        }

        void MapMethod(MethodReference method)
        {
            if (method is GenericInstanceMethod generic)
            {
                // MethodSpecification forwards DeclaringType to its element method and
                // refuses assignment, so edit the definition and the type arguments.
                MapMethod(generic.ElementMethod);
                for (int i = 0; i < generic.GenericArguments.Count; i++)
                    generic.GenericArguments[i] = Map(generic.GenericArguments[i]);
                return;
            }

            method.DeclaringType = Map(method.DeclaringType);
            method.ReturnType = Map(method.ReturnType);
            foreach (var parameter in method.Parameters)
                parameter.ParameterType = Map(parameter.ParameterType);
        }

        // CustomAttribute's type and arguments are immutable in this Cecil version; only the
        // constructor reference can be re-pointed.
        void MapCustomAttribute(CustomAttribute attribute)
        {
            if (attribute.Constructor != null) MapMethod(attribute.Constructor);
        }

        foreach (var type in module.GetTypes())
        {
            type.BaseType = Map(type.BaseType);
            foreach (var iface in type.Interfaces)
                iface.InterfaceType = Map(iface.InterfaceType);
            foreach (var parameter in type.GenericParameters)
                foreach (var constraint in parameter.Constraints)
                    constraint.ConstraintType = Map(constraint.ConstraintType);
            foreach (var attribute in type.CustomAttributes)
                MapCustomAttribute(attribute);

            foreach (var field in type.Fields)
                field.FieldType = Map(field.FieldType);
            foreach (var property in type.Properties)
                property.PropertyType = Map(property.PropertyType);
            foreach (var @event in type.Events)
                @event.EventType = Map(@event.EventType);

            foreach (var method in type.Methods)
            {
                method.ReturnType = Map(method.ReturnType);
                foreach (var parameter in method.Parameters)
                    parameter.ParameterType = Map(parameter.ParameterType);
                foreach (var parameter in method.GenericParameters)
                    foreach (var constraint in parameter.Constraints)
                        constraint.ConstraintType = Map(constraint.ConstraintType);
                foreach (var @override in method.Overrides)
                    MapMethod(@override);
                foreach (var attribute in method.CustomAttributes)
                    MapCustomAttribute(attribute);

                if (!method.HasBody) continue;

                foreach (var variable in method.Body.Variables)
                    variable.VariableType = Map(variable.VariableType);
                foreach (var handler in method.Body.ExceptionHandlers)
                    if (handler.CatchType != null) handler.CatchType = Map(handler.CatchType);

                foreach (var instruction in method.Body.Instructions)
                {
                    switch (instruction.Operand)
                    {
                        case TypeReference operand:
                            instruction.Operand = Map(operand);
                            break;
                        case MethodReference call:
                            MapMethod(call);
                            break;
                        case FieldReference field:
                            field.DeclaringType = Map(field.DeclaringType);
                            field.FieldType = Map(field.FieldType);
                            break;
                        case CallSite site:
                            site.ReturnType = Map(site.ReturnType);
                            foreach (var parameter in site.Parameters)
                                parameter.ParameterType = Map(parameter.ParameterType);
                            break;
                    }
                }
            }
        }

        // Runtime-core references that survived the rewrite would make the player fail its
        // assembly check; drop the ones nothing points at any more.
        var coreTarget = CoreTarget(module);
        foreach (var reference in module.AssemblyReferences.ToList())
        {
            if (!IsRuntimeCore(reference.Name)) continue;
            if (string.Equals(reference.Name, coreTarget?.Name, StringComparison.OrdinalIgnoreCase)) continue;
            module.AssemblyReferences.Remove(reference);
        }

        // Anything left would keep the self reference alive; report it instead of writing a
        // module that references itself again.
        if (unresolvedSelf.Count > 0)
            Console.WriteLine($"  ! {unresolvedSelf.Count} type reference(s) still point at the module itself: " +
                              string.Join(", ", unresolvedSelf.Take(5)));

        if (self.Count > 0)
            foreach (var reference in self)
                module.AssemblyReferences.Remove(reference);

        if (changed > 0) Console.WriteLine($"  re-scoped {changed} type reference(s)");
        return changed;
    }

    // A dropped core assembly (System.Private.CoreLib, System.Runtime, ...) still has its
    // types reachable through the core library the module keeps. netstandard is a facade
    // whose types are forwarders, so they cannot be found by name in its metadata; pointing
    // the reference at it is exactly what the rest of the assembly does.
    static TypeReference Rehome(ModuleDefinition module, TypeReference type)
    {
        var core = CoreTarget(module);
        if (core == null || type is TypeSpecification) return null;

        string scope = type.Scope?.Name;
        string ns = type.Namespace ?? "";
        // Either the scope names a runtime core assembly, or the reference is a framework
        // type whose scope got lost (module-scoped, resolution scope zero).
        bool framework = IsRuntimeCore(scope) ||
                         ns.StartsWith("System", StringComparison.Ordinal) ||
                         ns.StartsWith("Microsoft", StringComparison.Ordinal) ||
                         ns.Length == 0;
        if (!framework) return null;

        if (type.IsNested)
        {
            var declaring = Rehome(module, type.DeclaringType);
            if (declaring == null) return null;
            return new TypeReference(type.Namespace, type.Name, module, core, type.IsValueType)
            {
                DeclaringType = declaring,
            };
        }

        return new TypeReference(type.Namespace, type.Name, module, core, type.IsValueType);
    }

    static AssemblyNameReference CoreTarget(ModuleDefinition module) =>
        module.AssemblyReferences.FirstOrDefault(r => r.Name == "netstandard")
        ?? module.AssemblyReferences.FirstOrDefault(r => r.Name == "mscorlib")
        ?? module.AssemblyReferences.FirstOrDefault(r => r.Name == "System.Runtime");

    static bool IsRuntimeCore(string name) => name != null && RuntimeCoreAssemblies.Contains(name);

    static readonly string[] RuntimeCoreAssemblies =
    {
        "System.Private.CoreLib", "System.Runtime", "System.Runtime.Extensions", "System.Core",
        "System.Collections", "System.Collections.Concurrent", "System.Threading",
        "System.Threading.Tasks", "System.Linq", "System.Memory", "System.Buffers",
    };

    static bool IsSelfScope(IMetadataScope scope, ModuleDefinition module, List<AssemblyNameReference> self)
    {
        switch (scope)
        {
            case AssemblyNameReference reference:
                return self.Contains(reference) || reference.Name == module.Assembly.Name.Name;
            case ModuleDefinition definition:
                return definition == module || definition.Assembly.Name.Name == module.Assembly.Name.Name;
            case ModuleReference reference:
                return reference.Name == module.Name;
            default:
                return false;
        }
    }

    static TypeReference ResolveExternal(ModuleDefinition module, TypeReference type)
    {
        var resolver = module.AssemblyResolver;
        if (resolver == null) return null;

        string fullName = type.FullName;
        foreach (var reference in module.AssemblyReferences.OrderBy(Priority))
        {
            try
            {
                var assembly = resolver.Resolve(reference);
                var definition = assembly.MainModule.GetType(fullName);
                if (definition == null) continue;
                return module.ImportReference(definition);
            }
            catch (AssemblyResolutionException)
            {
            }
        }
        return null;
    }

    // Core library first: that is where System.Int32 and friends live, and resolving it
    // once is cheap.
    static int Priority(AssemblyNameReference reference) => reference.Name switch
    {
        "mscorlib" => 0,
        "netstandard" => 1,
        "System.Runtime" => 2,
        "System.Private.CoreLib" => 3,
        "System.Core" => 4,
        "System" => 5,
        _ => 10,
    };

    static bool Uses(TypeReference type, ModuleDefinition module, List<AssemblyNameReference> self)
    {
        switch (type)
        {
            case GenericInstanceType instance:
                return Uses(instance.ElementType, module, self) || instance.GenericArguments.Any(a => Uses(a, module, self));
            case ByReferenceType byRef: return Uses(byRef.ElementType, module, self);
            case ArrayType array: return Uses(array.ElementType, module, self);
            case PointerType pointer: return Uses(pointer.ElementType, module, self);
            case PinnedType pinned: return Uses(pinned.ElementType, module, self);
            case OptionalModifierType optional: return Uses(optional.ElementType, module, self);
            case RequiredModifierType required: return Uses(required.ElementType, module, self);
            case GenericParameter: return false;
        }
        var scope = type.Scope;
        while (scope is TypeReference parent) scope = parent.Scope;
        return IsSelfScope(scope, module, self);
    }
}
