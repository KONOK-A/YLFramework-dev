using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace YLFramework.Core.Tests
{
    public sealed class UIBindingTarget : MonoBehaviour
    {
        [Serializable]
        public abstract class BaseAction
        {
            [SerializeReference] public BaseAction next;
        }

        [Serializable]
        public sealed class ClickAction : BaseAction
        {
            public UnityEvent clicked = new();
        }

        [SerializeReference] public BaseAction action;
        public Button closeButton;
        public Button buyButton;
        public Button presentButton;
        public GameObject content;
        public RectTransform itemPrefab;
        public UIBindingTarget recordPrefab;
        public Button[] actions = Array.Empty<Button>();
        public List<Button> shortcuts = new();
        public Texture icon;
        public ScriptableObject data;
        public UnityEvent clicked = new();
        public UnityEvent<int> changed = new();

        [NonSerialized] public int Count;

        public void Select() => Count++;

        public void Select(int index) => Count = index;

        public void SelectBoxed(object value) => Count = (int)value;

        public void SelectGeneric<T>(int index) => Count = index;
    }
}
