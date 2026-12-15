using System;
using UnityEngine;

// The shipped game calls GetComponent/AddComponent/GetOrAddComponent on UnityEngine.Object
// (and AddComponent on a Component), which are not engine methods: they come from
// Unity.VisualScripting.ComponentHolderProtocol as extension methods. The port does not need
// the Visual Scripting package -- only these extensions -- so they are reproduced here with
// the original semantics (the shipped assembly is the source of truth).
public static class PortComponentExtensions
{
    public static T AddComponent<T>(this UnityEngine.Object uo) where T : Component
    {
        if (uo is GameObject go) return go.AddComponent<T>();
        if (uo is Component c) return c.gameObject.AddComponent<T>();
        throw new NotSupportedException();
    }

    public static T GetOrAddComponent<T>(this UnityEngine.Object uo) where T : Component
    {
        return uo.GetComponent<T>() ?? uo.AddComponent<T>();
    }

    public static T GetComponent<T>(this UnityEngine.Object uo)
    {
        if (uo is GameObject go) return go.GetComponent<T>();
        if (uo is Component c) return c.GetComponent<T>();
        throw new NotSupportedException();
    }

    public static T GetComponentInChildren<T>(this UnityEngine.Object uo)
    {
        if (uo is GameObject go) return go.GetComponentInChildren<T>();
        if (uo is Component c) return c.GetComponentInChildren<T>();
        throw new NotSupportedException();
    }

    public static T GetComponentInParent<T>(this UnityEngine.Object uo)
    {
        if (uo is GameObject go) return go.GetComponentInParent<T>();
        if (uo is Component c) return c.GetComponentInParent<T>();
        throw new NotSupportedException();
    }

    public static T[] GetComponents<T>(this UnityEngine.Object uo)
    {
        if (uo is GameObject go) return go.GetComponents<T>();
        if (uo is Component c) return c.GetComponents<T>();
        throw new NotSupportedException();
    }

    public static T[] GetComponentsInChildren<T>(this UnityEngine.Object uo)
    {
        if (uo is GameObject go) return go.GetComponentsInChildren<T>();
        if (uo is Component c) return c.GetComponentsInChildren<T>();
        throw new NotSupportedException();
    }

    public static T[] GetComponentsInParent<T>(this UnityEngine.Object uo)
    {
        if (uo is GameObject go) return go.GetComponentsInParent<T>();
        if (uo is Component c) return c.GetComponentsInParent<T>();
        throw new NotSupportedException();
    }

    public static Component GetComponent(this UnityEngine.Object uo, Type type)
    {
        if (uo is GameObject go) return go.GetComponent(type);
        if (uo is Component c) return c.GetComponent(type);
        throw new NotSupportedException();
    }

    public static Component[] GetComponents(this UnityEngine.Object uo, Type type)
    {
        if (uo is GameObject go) return go.GetComponents(type);
        if (uo is Component c) return c.GetComponents(type);
        throw new NotSupportedException();
    }
}
