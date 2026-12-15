using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;

// Runtime Harmony surface for mods whose patches were already baked into the game
// assembly at build time. Patching entry points are inert: the IL they would have
// produced is already in Assembly-CSharp. What must actually work here is the
// reflection helpers the patch bodies call while the game runs.
namespace HarmonyLib
{
    public static class AccessTools
    {
        // Not const: mods compiled against the real Harmony read this with ldsfld, and
        // IL2CPP refuses to generate code for a field access that lands on a literal.
        public static readonly BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance |
                                                  BindingFlags.Static | BindingFlags.GetField | BindingFlags.SetField |
                                                  BindingFlags.GetProperty | BindingFlags.SetProperty;

        public delegate ref F FieldRef<T, F>(T instance);
        public delegate ref F FieldRef<F>();

        public static Type TypeByName(string name)
        {
            var type = Type.GetType(name, false);
            if (type != null) return type;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                type = asm.GetType(name, false);
                if (type != null) return type;
            }
            return null;
        }

        public static FieldInfo Field(Type type, string name) => type?.GetField(name, all);

        public static PropertyInfo Property(Type type, string name) => type?.GetProperty(name, all);

        public static MethodInfo Method(Type type, string name, Type[] parameters = null, Type[] generics = null)
        {
            if (type == null) return null;
            MethodInfo method;
            if (parameters == null)
            {
                method = type.GetMethods(all).FirstOrDefault(m => m.Name == name && (!m.IsGenericMethodDefinition || generics != null));
            }
            else
            {
                method = type.GetMethod(name, all, null, parameters, null);
                if (method == null)
                {
                    foreach (var candidate in type.GetMethods(all).Where(m => m.Name == name))
                    {
                        var ps = candidate.GetParameters();
                        if (ps.Length != parameters.Length) continue;
                        bool ok = true;
                        for (int i = 0; i < ps.Length; i++)
                            if (ps[i].ParameterType != parameters[i] && ps[i].ParameterType.Name != parameters[i]?.Name) { ok = false; break; }
                        if (ok) { method = candidate; break; }
                    }
                }
            }
            if (method != null && generics != null && method.IsGenericMethodDefinition)
                method = method.MakeGenericMethod(generics);
            return method;
        }

        public static MethodInfo DeclaredMethod(Type type, string name, Type[] parameters = null, Type[] generics = null)
        {
            if (type == null) return null;
            var methods = type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance |
                                          BindingFlags.Static | BindingFlags.DeclaredOnly);
            var method = methods.FirstOrDefault(m => m.Name == name &&
                (parameters == null || m.GetParameters().Length == parameters.Length));
            if (method != null && generics != null && method.IsGenericMethodDefinition)
                method = method.MakeGenericMethod(generics);
            return method;
        }

        public static ConstructorInfo Constructor(Type type, Type[] parameters = null, bool searchForStatic = false)
        {
            if (type == null) return null;
            var flags = BindingFlags.Public | BindingFlags.NonPublic | (searchForStatic ? BindingFlags.Static : BindingFlags.Instance);
            return parameters == null
                ? type.GetConstructors(flags).FirstOrDefault()
                : type.GetConstructor(flags, null, parameters, null);
        }

        public static MethodInfo PropertyGetter(Type type, string name) => Property(type, name)?.GetGetMethod(true);

        public static MethodInfo PropertySetter(Type type, string name) => Property(type, name)?.GetSetMethod(true);

        public static Type Inner(Type type, string name) => type?.GetNestedType(name, all);

        public static MethodInfo EnumeratorMoveNext(MethodBase method)
        {
            var type = method?.DeclaringType;
            if (type == null) return null;
            var nested = type.GetNestedTypes(all).FirstOrDefault(t => t.Name.Contains("<" + method.Name + ">"));
            return nested?.GetMethod("MoveNext", all);
        }

        public static Type[] GetTypesFromAssembly(Assembly assembly)
        {
            try { return assembly.GetTypes(); }
            catch (ReflectionTypeLoadException e) { return e.Types.Where(t => t != null).ToArray(); }
        }

        public static List<MethodInfo> GetDeclaredMethods(Type type) =>
            type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance |
                            BindingFlags.Static | BindingFlags.DeclaredOnly).ToList();

        // Rewritten into direct ref accessors by tools/modconv before the build.
        public static FieldRef<T, F> FieldRefAccess<T, F>(string fieldName)
            => throw new NotSupportedException("FieldRefAccess was not rewritten at build time: " + typeof(T) + "." + fieldName);

        public static FieldRef<object, F> FieldRefAccess<F>(Type type, string fieldName)
            => throw new NotSupportedException("FieldRefAccess was not rewritten at build time: " + type + "." + fieldName);

        public static FieldRef<F> StaticFieldRefAccess<F>(FieldInfo fieldInfo)
            => throw new NotSupportedException("StaticFieldRefAccess was not rewritten at build time: " + fieldInfo);

        public static T MethodDelegate<T>(MethodInfo method, object instance = null, bool throwOnBindFailure = true) where T : Delegate
        {
            if (method == null) return null;
            return (T)Delegate.CreateDelegate(typeof(T), instance, method, throwOnBindFailure);
        }
    }

    public class CodeInstruction
    {
        public OpCode opcode;
        public object operand;

        public CodeInstruction(OpCode opcode, object operand = null)
        {
            this.opcode = opcode;
            this.operand = operand;
        }

        public CodeInstruction(CodeInstruction instruction)
        {
            opcode = instruction.opcode;
            operand = instruction.operand;
        }
    }

    public static class CodeInstructionExtensions
    {
        public static bool Calls(this CodeInstruction instruction, MethodInfo method) =>
            instruction != null && (instruction.opcode == OpCodes.Call || instruction.opcode == OpCodes.Callvirt) &&
            instruction.operand is MethodInfo m && m == method;

        public static bool LoadsField(this CodeInstruction instruction, FieldInfo field, bool byAddress = false) =>
            instruction != null && instruction.operand is FieldInfo f && f == field &&
            (byAddress ? instruction.opcode == OpCodes.Ldflda : instruction.opcode == OpCodes.Ldfld);
    }

    public class HarmonyMethod
    {
        public MethodInfo method;
        public Type declaringType;
        public string methodName;
        public MethodType? methodType;
        public Type[] argumentTypes;
        public int priority = -1;
        public string[] before;
        public string[] after;
        public bool? debug;
        public string[] argumentNames;

        public HarmonyMethod() { }
        public HarmonyMethod(MethodInfo method) { this.method = method; }
        public HarmonyMethod(MethodInfo method, int priority, string[] before, string[] after, bool? debug)
        {
            this.method = method;
            this.priority = priority;
            this.before = before;
            this.after = after;
            this.debug = debug;
        }
        public HarmonyMethod(Type declaringType, string methodName, Type[] argumentTypes)
        {
            this.declaringType = declaringType;
            this.methodName = methodName;
            this.argumentTypes = argumentTypes;
        }
    }

    public enum MethodType { Normal, Getter, Setter, Constructor, StaticConstructor, Enumerator, Async }

    public enum HarmonyPatchType { All, Prefix, Postfix, Transpiler, Finalizer, ILManipulator }

    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
    public class HarmonyPatch : Attribute
    {
        public HarmonyPatch() { }
        public HarmonyPatch(Type declaringType) { }
        public HarmonyPatch(Type declaringType, MethodType methodType, params Type[] argumentTypes) { }
        public HarmonyPatch(Type declaringType, string methodName) { }
        public HarmonyPatch(Type declaringType, string methodName, MethodType methodType) { }
        public HarmonyPatch(Type declaringType, string methodName, params Type[] argumentTypes) { }
        public HarmonyPatch(string methodName) { }
        public HarmonyPatch(string methodName, params Type[] argumentTypes) { }
    }

    [AttributeUsage(AttributeTargets.Method)]
    public class HarmonyPrefix : Attribute { }
    [AttributeUsage(AttributeTargets.Method)]
    public class HarmonyPostfix : Attribute { }
    [AttributeUsage(AttributeTargets.Method)]
    public class HarmonyTranspiler : Attribute { }
    [AttributeUsage(AttributeTargets.Method)]
    public class HarmonyFinalizer : Attribute { }
    [AttributeUsage(AttributeTargets.Method)]
    public class HarmonyReversePatch : Attribute { }
    [AttributeUsage(AttributeTargets.Method)]
    public class HarmonyPrepare : Attribute { }
    [AttributeUsage(AttributeTargets.Method)]
    public class HarmonyCleanup : Attribute { }
    [AttributeUsage(AttributeTargets.Method)]
    public class HarmonyTargetMethod : Attribute { }
    [AttributeUsage(AttributeTargets.Method)]
    public class HarmonyTargetMethods : Attribute { }

    [AttributeUsage(AttributeTargets.Method)]
    public class HarmonyPriority : Attribute { public HarmonyPriority(int priority) { } }
    [AttributeUsage(AttributeTargets.Method)]
    public class HarmonyBefore : Attribute { public HarmonyBefore(params string[] before) { } }
    [AttributeUsage(AttributeTargets.Method)]
    public class HarmonyAfter : Attribute { public HarmonyAfter(params string[] after) { } }
    [AttributeUsage(AttributeTargets.Method)]
    public class HarmonyArgument : Attribute
    {
        public HarmonyArgument(int index) { }
        public HarmonyArgument(string name) { }
    }

    public class Patch
    {
        public int priority;
        public string owner;
        public string[] before;
        public string[] after;
        public MethodInfo PatchMethod { get; internal set; }
    }

    public class Patches
    {
        public static readonly ReadOnlyCollection<Patch> Empty = new ReadOnlyCollection<Patch>(Array.Empty<Patch>());
        // Fields, not properties: mods read them with ldfld.
        public ReadOnlyCollection<Patch> Prefixes = Empty;
        public ReadOnlyCollection<Patch> Postfixes = Empty;
        public ReadOnlyCollection<Patch> Transpilers = Empty;
        public ReadOnlyCollection<Patch> Finalizers = Empty;
        // A property: QoL reads it through get_Owners.
        public ReadOnlyCollection<string> Owners { get; } = new ReadOnlyCollection<string>(Array.Empty<string>());
    }

    public class PatchClassProcessor
    {
        public List<MethodInfo> Patch() => new List<MethodInfo>();
    }

    public class PatchProcessor
    {
        public static IEnumerable<KeyValuePair<OpCode, object>> ReadMethodBody(MethodBase method) =>
            Array.Empty<KeyValuePair<OpCode, object>>();
    }

    public class Harmony
    {
        public string Id { get; }

        public Harmony(string id) { Id = id; }

        // Patches are baked into the game assembly before IL2CPP runs; nothing to apply.
        public MethodInfo Patch(MethodBase original, HarmonyMethod prefix = null, HarmonyMethod postfix = null,
            HarmonyMethod transpiler = null, HarmonyMethod finalizer = null, HarmonyMethod ilmanipulator = null) => null;

        public void PatchAll() { }
        public void PatchAll(Type type) { }

        public void Unpatch(MethodBase original, HarmonyPatchType type, string harmonyID = null) { }
        public void Unpatch(MethodBase original, MethodInfo patch) { }
        public void UnpatchSelf() { }

        public PatchClassProcessor CreateClassProcessor(Type type) => new PatchClassProcessor();
        // Static, like the real Harmony: patches read patch info through
        // `Harmony.GetPatchInfo(original)`. An instance method with the same signature here
        // makes IL2CPP pop an extra `this` and fail with "Stack empty"; a second overload
        // with an extra parameter makes it pop that too.
        public static Patches GetPatchInfo(MethodBase method) => new Patches();
        public IEnumerable<MethodBase> GetPatchedMethods() => Array.Empty<MethodBase>();

        // Static in the real Harmony; Comforts reads it through Harmony.GetAllPatchedMethods().
        public static IEnumerable<MethodBase> GetAllPatchedMethods() => Array.Empty<MethodBase>();
    }

    public static class HarmonyExtensions
    {
        public static Patches GetPatchInfo(this MethodBase method) => new Patches();
    }
}

namespace HarmonyLib.Public.Patching
{
    // The patched IL calls this from the finalizer wrappers Harmony emitted at build time.
    public class HarmonyManipulator
    {
        public static void LogPatchException(object wrapper, string message) { }
    }
}

namespace HarmonyLib
{

    public class Traverse
    {
        readonly object root;
        readonly Type type;
        readonly MemberInfo member;
        readonly object[] index;

        Traverse(object root, Type type, MemberInfo member, object[] index)
        {
            this.root = root;
            this.type = type;
            this.member = member;
            this.index = index;
        }

        public static Traverse Create(object root) => new Traverse(root, root?.GetType(), null, null);
        public static Traverse Create(Type type) => new Traverse(null, type, null, null);
        public static Traverse CreateWithType(object root, Type type) => new Traverse(root, type, null, null);

        public Traverse Field(string name) =>
            new Traverse(root, type, type?.GetField(name, AccessTools.all), null);

        public Traverse Property(string name, object[] index = null) =>
            new Traverse(root, type, type?.GetProperty(name, AccessTools.all), index);

        public object GetValue()
        {
            if (member is FieldInfo f) return f.GetValue(root);
            if (member is PropertyInfo p) return p.GetValue(root, index);
            return root;
        }

        public T GetValue<T>() => (T)GetValue();

        public Traverse SetValue(object value)
        {
            if (member is FieldInfo f) f.SetValue(root, value);
            else if (member is PropertyInfo p) p.SetValue(root, value, index);
            return this;
        }
    }
}
