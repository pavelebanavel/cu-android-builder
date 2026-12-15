using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEngine;
using BepInEx.Logging;

// Minimal BepInEx 5 API for the port. The mods' Harmony patches are baked into the game
// assembly at build time, so this assembly only has to keep the plugin classes alive:
// metadata attributes, logging, configuration and the plugin registry.
namespace BepInEx
{
    [AttributeUsage(AttributeTargets.Class)]
    public class BepInPlugin : Attribute
    {
        public string GUID { get; }
        public string Name { get; }
        public Version Version { get; }

        public BepInPlugin(string guid, string name, string version)
        {
            GUID = guid;
            Name = name;
            Version = ParseVersion(version);
        }

        static System.Version ParseVersion(string version) =>
            System.Version.TryParse(version, out var v) ? v : new System.Version(0, 0, 0, 0);
    }

    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    public class BepInDependency : Attribute
    {
        [Flags]
        public enum DependencyFlags { HardDependency = 1, SoftDependency = 2 }

        public string DependencyGUID { get; }
        public DependencyFlags Flags { get; }

        public BepInDependency(string dependencyGUID, DependencyFlags flags = DependencyFlags.HardDependency)
        {
            DependencyGUID = dependencyGUID;
            Flags = flags;
        }
    }

    [AttributeUsage(AttributeTargets.Class)]
    public class BepInProcess : Attribute { public BepInProcess(string processName) { } }

    [AttributeUsage(AttributeTargets.Class)]
    public class BepInIncompatibility : Attribute { public BepInIncompatibility(string incompatibility) { } }

    public class PluginInfo
    {
        public BepInPlugin Metadata { get; internal set; }
        public string Location { get; internal set; }
        public Type Type { get; internal set; }
    }

    public static class Paths
    {
        static string _root;
        static string _config;

        public static string BepInExRootPath => _root ??= Path.Combine(Application.persistentDataPath, "BepInEx");

        public static string ConfigPath
        {
            get
            {
                if (_config == null)
                {
                    _config = Path.Combine(BepInExRootPath, "config");
                }
                // Retried on every access: the app's external files directory can be
                // unmounted for a moment early in startup, and a cached failure would
                // make every later config write fail for the rest of the process.
                try { Directory.CreateDirectory(_config); } catch { }
                return _config;
            }
        }

        public static string PluginPath => Path.Combine(BepInExRootPath, "plugins");
        public static string GameRootPath => Application.persistentDataPath;
    }

    public abstract class BaseUnityPlugin : MonoBehaviour
    {
        ManualLogSource _logger;
        Configuration.ConfigFile _config;

        public PluginInfo Info { get; internal set; }

        public ManualLogSource Logger => _logger ??= new Logging.ManualLogSource(
            Info?.Metadata?.GUID ?? GetType().FullName);

        public Configuration.ConfigFile Config => _config ??= new Configuration.ConfigFile(
            Path.Combine(Paths.ConfigPath, (Info?.Metadata?.GUID ?? GetType().Name) + ".cfg"), true);

        protected BaseUnityPlugin()
        {
            var metadata = GetType().GetCustomAttribute<BepInPlugin>();
            if (metadata != null)
                Info = new PluginInfo { Metadata = metadata, Type = GetType() };
        }
    }
}

namespace BepInEx.Logging
{
    public enum LogLevel { None, Fatal, Error, Warning, Message, Info, Debug, All }

    public class ManualLogSource
    {
        readonly string _name;

        public ManualLogSource(string name) { _name = name; }

        public void Log(LogLevel level, object data) =>
            Debug.Log("[" + _name + "] " + data);

        public void LogFatal(object data) => Log(LogLevel.Fatal, data);
        public void LogError(object data) => Log(LogLevel.Error, data);
        public void LogWarning(object data) => Log(LogLevel.Warning, data);
        public void LogMessage(object data) => Log(LogLevel.Message, data);
        public void LogInfo(object data) => Log(LogLevel.Info, data);
        public void LogDebug(object data) => Log(LogLevel.Debug, data);
    }

    public static class Logger
    {
        public static ManualLogSource CreateLogSource(string sourceName) => new ManualLogSource(sourceName);
    }
}

namespace BepInEx.Bootstrap
{
    using BepInEx.Logging;

    public static class Chainloader
    {
        static Dictionary<string, PluginInfo> _pluginInfos;

        public static Dictionary<string, PluginInfo> PluginInfos
        {
            get
            {
                if (_pluginInfos != null) return _pluginInfos;
                _pluginInfos = new Dictionary<string, PluginInfo>(StringComparer.OrdinalIgnoreCase);
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    Type[] types;
                    try { types = assembly.GetTypes(); }
                    catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray(); }
                    foreach (var type in types)
                    {
                        var metadata = type.GetCustomAttribute<BepInPlugin>();
                        if (metadata == null) continue;
                        _pluginInfos[metadata.GUID] = new PluginInfo { Metadata = metadata, Type = type, Location = assembly.Location };
                    }
                }
                return _pluginInfos;
            }
        }

        public static void Start() { }
    }
}

namespace BepInEx.Configuration
{
    public abstract class AcceptableValueBase
    {
        protected AcceptableValueBase(Type valueType) { ValueType = valueType; }
        public Type ValueType { get; }
    }

    public class AcceptableValueList<T> : AcceptableValueBase where T : IEquatable<T>
    {
        public AcceptableValueList(params T[] acceptableValues) : base(typeof(T)) { AcceptableValues = acceptableValues; }
        public T[] AcceptableValues { get; }
    }

    public class AcceptableValueRange<T> : AcceptableValueBase where T : IComparable
    {
        public AcceptableValueRange(T minValue, T maxValue) : base(typeof(T))
        {
            MinValue = minValue;
            MaxValue = maxValue;
        }
        public T MinValue { get; }
        public T MaxValue { get; }
    }

    public class ConfigDescription
    {
        public ConfigDescription(string description, AcceptableValueBase acceptableValues = null, params object[] tags)
        {
            Description = description;
            AcceptableValues = acceptableValues;
            Tags = tags ?? Array.Empty<object>();
        }

        public string Description { get; }
        public AcceptableValueBase AcceptableValues { get; }
        public object[] Tags { get; }
    }

    // A class in BepInEx 5.4, not a struct: the mods' IL calls get_Key with callvirt and
    // stores it in object-typed locals, so a struct here makes IL2CPP emit code that casts
    // a struct value to a pointer.
    public class ConfigDefinition : IEquatable<ConfigDefinition>
    {
        public ConfigDefinition(string section, string key)
        {
            Section = section ?? string.Empty;
            Key = key ?? string.Empty;
        }

        public string Section { get; }
        public string Key { get; }

        public bool Equals(ConfigDefinition other) => Section == other.Section && Key == other.Key;
        public override bool Equals(object obj) => obj is ConfigDefinition d && Equals(d);
        public override int GetHashCode() => (Section?.GetHashCode() ?? 0) * 397 ^ (Key?.GetHashCode() ?? 0);
        public override string ToString() => "[" + Section + "] " + Key;
    }

    public class SettingChangedEventArgs : EventArgs
    {
        public SettingChangedEventArgs(ConfigEntryBase changedSetting) { ChangedSetting = changedSetting; }
        public ConfigEntryBase ChangedSetting { get; }
    }

    public abstract class ConfigEntryBase
    {
        protected ConfigEntryBase(ConfigFile configFile, ConfigDefinition definition, ConfigDescription description, object defaultValue)
        {
            ConfigFile = configFile;
            Definition = definition;
            Description = description;
            DefaultValue = defaultValue;
        }

        public ConfigFile ConfigFile { get; }
        public ConfigDefinition Definition { get; }
        public ConfigDescription Description { get; }
        public object DefaultValue { get; }

        public abstract object BoxedValue { get; set; }
        public abstract string SerializedValue { get; }
        public abstract void SetSerializedValue(string value);

        protected void OnSettingChanged()
        {
            ConfigFile?.OnSettingChanged(this);
            SettingChanged?.Invoke(this, EventArgs.Empty);
        }

        public event EventHandler SettingChanged;
    }

    public class ConfigEntry<T> : ConfigEntryBase
    {
        T _value;

        public ConfigEntry(ConfigFile configFile, ConfigDefinition definition, ConfigDescription description, T defaultValue)
            : base(configFile, definition, description, defaultValue)
        {
            _value = defaultValue;
        }

        public T Value
        {
            get => _value;
            set
            {
                if (EqualityComparer<T>.Default.Equals(_value, value)) return;
                _value = value;
                ConfigFile?.Save();
                OnSettingChanged();
            }
        }

        // BepInEx declares the event on ConfigEntry<T> itself, so mods emit a member
        // reference to ConfigEntry<T>::add_SettingChanged rather than the base class.
        public new event EventHandler SettingChanged
        {
            add => base.SettingChanged += value;
            remove => base.SettingChanged -= value;
        }

        public override object BoxedValue
        {
            get => _value;
            set => Value = (T)ConvertValue(value, typeof(T));
        }

        public override string SerializedValue => Serialize(_value);
        public override void SetSerializedValue(string value) => _value = (T)Parse(value);

        static object ConvertValue(object value, Type type)
        {
            if (value == null) return null;
            if (type.IsInstanceOfType(value)) return value;
            if (type.IsEnum) return Enum.Parse(type, value.ToString(), true);
            return Convert.ChangeType(value, type, CultureInfo.InvariantCulture);
        }

        internal static string Serialize(object value)
        {
            if (value == null) return string.Empty;
            if (value is bool b) return b ? "true" : "false";
            if (value is float f) return f.ToString("R", CultureInfo.InvariantCulture);
            if (value is double d) return d.ToString("R", CultureInfo.InvariantCulture);
            if (value is IFormattable formattable) return formattable.ToString(null, CultureInfo.InvariantCulture);
            return value.ToString();
        }

        internal object Parse(string text)
        {
            var type = typeof(T);
            if (type == typeof(string)) return text;
            if (type.IsEnum) return Enum.Parse(type, text, true);
            if (type == typeof(bool)) return bool.Parse(text);
            if (type == typeof(int)) return int.Parse(text, CultureInfo.InvariantCulture);
            if (type == typeof(float)) return float.Parse(text, CultureInfo.InvariantCulture);
            if (type == typeof(double)) return double.Parse(text, CultureInfo.InvariantCulture);
            return Convert.ChangeType(text, type, CultureInfo.InvariantCulture);
        }
    }

    public class ConfigFile : IEnumerable<KeyValuePair<ConfigDefinition, ConfigEntryBase>>
    {
        readonly Dictionary<ConfigDefinition, ConfigEntryBase> _entries = new Dictionary<ConfigDefinition, ConfigEntryBase>();
        readonly Dictionary<ConfigDefinition, string> _raw = new Dictionary<ConfigDefinition, string>();

        public ConfigFile(string configPath, bool saveOnInit)
        {
            ConfigFilePath = configPath;
            SaveOnConfigSet = true;
            try
            {
                var dir = Path.GetDirectoryName(configPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            }
            catch { }
            Reload();
        }

        public string ConfigFilePath { get; }
        public bool SaveOnConfigSet { get; set; }
        public ICollection<ConfigDefinition> Keys => _entries.Keys;

        public ConfigEntryBase this[ConfigDefinition definition] =>
            _entries.TryGetValue(definition, out var entry) ? entry : null;

        public event EventHandler<SettingChangedEventArgs> SettingChanged;

        public ConfigEntry<T> Bind<T>(string section, string key, T defaultValue, ConfigDescription description = null)
        {
            var definition = new ConfigDefinition(section, key);
            if (_entries.TryGetValue(definition, out var existing))
                return (ConfigEntry<T>)existing;

            var entry = new ConfigEntry<T>(this, definition, description ?? new ConfigDescription(string.Empty), defaultValue);
            if (_raw.TryGetValue(definition, out var raw))
            {
                try { entry.SetSerializedValue(raw); }
                catch { entry.SetSerializedValue(ConfigEntry<T>.Serialize(defaultValue)); }
            }
            _entries[definition] = entry;
            return entry;
        }

        public ConfigEntry<T> Bind<T>(string section, string key, T defaultValue, string description) =>
            Bind(section, key, defaultValue, new ConfigDescription(description));

        public void Reload()
        {
            _raw.Clear();
            if (!File.Exists(ConfigFilePath)) return;
            string section = string.Empty;
            foreach (var line in File.ReadAllLines(ConfigFilePath))
            {
                var trimmed = line.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith("#") || trimmed.StartsWith(";")) continue;
                if (trimmed.StartsWith("[") && trimmed.EndsWith("]"))
                {
                    section = trimmed.Substring(1, trimmed.Length - 2);
                    continue;
                }
                int eq = trimmed.IndexOf('=');
                if (eq <= 0) continue;
                var key = trimmed.Substring(0, eq).Trim();
                var value = trimmed.Substring(eq + 1).Trim();
                var definition = new ConfigDefinition(section, key);
                _raw[definition] = value;
                if (_entries.TryGetValue(definition, out var entry))
                {
                    try { entry.SetSerializedValue(value); } catch { }
                }
            }
        }

        public void Save()
        {
            if (!SaveOnConfigSet) return;
            var text = new StringBuilder();
            foreach (var section in _entries.Values.GroupBy(e => e.Definition.Section))
            {
                text.Append('[').Append(section.Key).Append("]\n");
                foreach (var entry in section)
                    text.Append(entry.Definition.Key).Append(" = ").Append(entry.SerializedValue).Append('\n');
                text.Append('\n');
            }
            // A plugin's Awake calls this. Losing the file must not take the plugin down
            // with it: the values already bound in memory are the ones the plugin runs
            // with, and the next save will pick the file up again.
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    var dir = Path.GetDirectoryName(ConfigFilePath);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    File.WriteAllText(ConfigFilePath, text.ToString());
                    return;
                }
                catch (Exception e)
                {
                    if (attempt == 2)
                        Debug.LogWarning("[BepInEx] could not save " + ConfigFilePath + ": " + e.GetType().Name + ": " + e.Message);
                    else
                        System.Threading.Thread.Sleep(15);
                }
            }
        }

        internal void OnSettingChanged(ConfigEntryBase entry) =>
            SettingChanged?.Invoke(this, new SettingChangedEventArgs(entry));

        public IEnumerator<KeyValuePair<ConfigDefinition, ConfigEntryBase>> GetEnumerator() => _entries.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
