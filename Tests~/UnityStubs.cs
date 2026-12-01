// Just enough of UnityEngine for the SDK to compile and run its core outside the Unity editor.
// Never shipped: Unity's own assemblies replace these in a real project.
using System;
using System.Collections;
using System.Collections.Generic;

namespace UnityEngine
{
    public class Object
    {
        public static void DontDestroyOnLoad(Object target) { }
    }

    public class Component : Object { }

    public class MonoBehaviour : Component
    {
        public Coroutine StartCoroutine(IEnumerator routine) => new Coroutine();
    }

    public class Coroutine { }

    public class GameObject : Object
    {
        public string name;
        public GameObject(string name) { this.name = name; }
        public T AddComponent<T>() where T : Component, new() => new T();
    }

    public static class Application
    {
        public static readonly List<string> OpenedUrls = new List<string>();
        public static bool isFocused = true;
        public static bool isMobilePlatform = false;
        public static bool isEditor = false;
        public static string identifier = "com.Example.Game";
        public static string absoluteURL = "";
        public static event Action<string> deepLinkActivated;
        public static void OpenURL(string url) => OpenedUrls.Add(url);
        /// <summary>Test helper: the system opening the game with a link, as Unity reports it.</summary>
        public static void ActivateDeepLink(string url) => deepLinkActivated?.Invoke(url);
    }

    public static class PlayerPrefs
    {
        static readonly Dictionary<string, string> Values = new Dictionary<string, string>();
        public static bool HasKey(string key) => Values.ContainsKey(key);
        public static string GetString(string key) => Values.TryGetValue(key, out var v) ? v : "";
        public static void SetString(string key, string value) => Values[key] = value;
        public static void DeleteKey(string key) => Values.Remove(key);
        public static void Save() { }
    }

    public class WaitForSecondsRealtime
    {
        public WaitForSecondsRealtime(float seconds) { }
    }

    [AttributeUsage(AttributeTargets.Field)]
    public class TooltipAttribute : Attribute
    {
        public TooltipAttribute(string text) { }
    }
}

namespace UnityEngine.Events
{
    public class UnityEvent<T>
    {
        readonly List<Action<T>> _listeners = new List<Action<T>>();
        public void AddListener(Action<T> listener) => _listeners.Add(listener);
        public void Invoke(T value) { foreach (var l in _listeners) l(value); }
    }
}

namespace UnityEngine.EventSystems
{
    public class PointerEventData { }

    public interface IPointerDownHandler
    {
        void OnPointerDown(PointerEventData eventData);
    }
}
