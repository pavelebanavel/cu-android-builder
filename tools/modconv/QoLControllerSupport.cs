using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

// QoL ships its own controller stack next to GamepadSupport's. It reads the same pad
// through Unity's legacy joystick input, forces Cursor.visible on whenever a stick moves,
// and moves the pointer through SetCursorPos -- a user32 call that does not exist on
// Android and throws once a frame (thousands of exceptions per minute). Two cursor owners
// on one pad is exactly the "presses land somewhere else" the port has to avoid, so QoL's
// half is switched off: GamepadSupport owns the pad on this platform.
//
// Only Update is emptied. Instance, Awake and the public state stay intact, and every QoL
// feature that reads the controller is gated on IsControllerActive, which stays false.
internal static class QoLControllerSupport
{
    public const string TypeName = "QoL_Unknown.ControllerInputManager";

    public static int Apply(ModuleDefinition module)
    {
        TypeDefinition type = module.GetType(TypeName);
        if (type == null)
        {
            return 0;
        }
        MethodDefinition update = type.Methods.FirstOrDefault(
            m => m.Name == "Update" && m.Parameters.Count == 0 && !m.IsStatic);
        if (update == null)
        {
            return 0;
        }

        update.Body = new MethodBody(update);
        ILProcessor il = update.Body.GetILProcessor();
        il.Emit(OpCodes.Ret);
        update.Body.MaxStackSize = 1;
        return 1;
    }
}
