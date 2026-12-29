using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using YLFramework.Core;

namespace YLFramework.Editor.Core
{
    internal enum UIScriptKind
    {
        Panel,
        PanelWithArgs,
        View,
        MonoBehaviour,
        Item
    }

    internal sealed class UIScriptRequest
    {
        internal GameObject Root;
        internal string Directory = "Assets";
        internal string Namespace = "";
        internal string ClassName;
        internal UIScriptKind Kind;
        internal Type ArgsType;
        internal bool Attach = true;
        internal bool Bind = true;
        internal UIWindowPreset Preset;
        internal readonly List<UIScriptField> Fields = new();

        internal string Path => $"{Directory}/{ClassName}.cs";
        internal string FullName => string.IsNullOrEmpty(Namespace) ? ClassName : $"{Namespace}.{ClassName}";
        internal bool IsPanel => Kind is UIScriptKind.Panel or UIScriptKind.PanelWithArgs;
        internal bool IsView => IsPanel || Kind == UIScriptKind.View;
        internal Type BaseType => Kind switch
        {
            UIScriptKind.Panel => typeof(Panel),
            UIScriptKind.PanelWithArgs => typeof(Panel<>),
            UIScriptKind.View => typeof(View),
            _ => typeof(MonoBehaviour)
        };
    }

    internal sealed class UIScriptField
    {
        internal readonly Component Component;
        internal string Name;
        internal bool GenerateEvent;

        internal UIScriptField(Component component, string name, bool generateEvent = false)
        {
            Component = component;
            Name = name;
            GenerateEvent = generateEvent;
        }

        internal string Handler => "Handle" + char.ToUpperInvariant(Name[0]) + Name.Substring(1);
        internal string EventName => Component is Button ? "onClick" : "onValueChanged";
        internal string Parameter => Component switch
        {
            Toggle => "bool value",
            InputField => "string value",
            Slider or Scrollbar => "float value",
            Dropdown => "int value",
            _ => ""
        };

        internal Type EventOwner => Component switch
        {
            Button => typeof(Button),
            Toggle => typeof(Toggle),
            InputField => typeof(InputField),
            Slider => typeof(Slider),
            Scrollbar => typeof(Scrollbar),
            Dropdown => typeof(Dropdown),
            _ => null
        };

        internal bool SupportsEvent => EventOwner != null;
        internal bool HasPersistentListener => Component switch
        {
            Button button => button.onClick.GetPersistentEventCount() != 0,
            Toggle toggle => toggle.onValueChanged.GetPersistentEventCount() != 0,
            InputField input => input.onValueChanged.GetPersistentEventCount() != 0,
            Slider slider => slider.onValueChanged.GetPersistentEventCount() != 0,
            Scrollbar scrollbar => scrollbar.onValueChanged.GetPersistentEventCount() != 0,
            Dropdown dropdown => dropdown.onValueChanged.GetPersistentEventCount() != 0,
            _ => false
        };
    }
}
