using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

// GamepadSupport replaces the EventSystem's BaseInput with its own PadBaseInput so the
// virtual pointer can drive uGUI. PadBaseInput overrides the mouse position and buttons
// but not mousePresent, and StandaloneInputModule.Process skips every mouse event while
// input.mousePresent is false:
//
//     if (!ProcessTouchEvents() && input.mousePresent) ProcessMouseEvent();
//
// A PC always reports a mouse. A phone with a pad does not, so the mod's pointer hovers
// and clicks would never reach the game even though its position is perfect. The override
// below is baked into the mod at conversion time: the player's Harmony shim applies no
// patches at runtime, so this cannot be done from the port's own code.
internal static class PadBaseInputSupport
{
    public const string TypeName = "GamepadSupport.PadBaseInput";

    public static int Apply(ModuleDefinition module)
    {
        TypeDefinition type = module.GetType(TypeName);
        if (type == null)
        {
            return 0;
        }
        if (type.Properties.Any(p => p.Name == "mousePresent"))
        {
            return 0;
        }

        var property = new PropertyDefinition("mousePresent", PropertyAttributes.None,
            module.TypeSystem.Boolean);
        var getter = new MethodDefinition("get_mousePresent",
            MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig |
            MethodAttributes.SpecialName,
            module.TypeSystem.Boolean);
        getter.IsGetter = true;
        ILProcessor il = getter.Body.GetILProcessor();
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ret);

        property.GetMethod = getter;
        type.Properties.Add(property);
        type.Methods.Add(getter);
        return 1;
    }
}
