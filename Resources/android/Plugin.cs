using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace HSAAndroid
{
    [BepInPlugin("org.hearthstoneaccess.mobile", "Hearthstone Access Mobile", "0.1.0")]
    public sealed class Plugin : BasePlugin
    {
        public override void Load()
        {
            ClassInjector.RegisterTypeInIl2Cpp<AccessibilityHost>();
            var host = new GameObject("HearthstoneAccessMobile");
            UnityEngine.Object.DontDestroyOnLoad(host);
            host.AddComponent<AccessibilityHost>();
            Log.LogInfo("Mobile accessibility touch controller loaded");
        }
    }

    [RegisterTypeInIl2Cpp]
    internal sealed class AccessibilityHost : MonoBehaviour
    {
        const int TouchDown = 0, TouchUp = 1, PointerDown = 5, PointerUp = 6;
        const float SwipeThreshold = 55f;
        const float DoubleTapSeconds = 0.38f;
        const string PanelTag = "HSAAndroidTouchPanel";

        AndroidJavaObject _activity;
        AndroidJavaObject _tts;
        AndroidJavaObject _panel;
        float _downX, _downY, _downAt, _lastTapAt = -1f, _pendingTapDeadline = -1f;
        bool _multiTouch, _ttsReady;
        int _focusIndex = -1;
        string _lastSpokenSelection = "";
        string _pendingSpeech;

        public AccessibilityHost(IntPtr ptr) : base(ptr) { }

        void Update()
        {
            if (_pendingTapDeadline >= 0f && Time.realtimeSinceStartup >= _pendingTapDeadline)
            {
                _pendingTapDeadline = -1f;
                ReadCurrent();
            }
        }

        void Start()
        {
            try
            {
                var unity = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                _activity = unity.GetStatic<AndroidJavaObject>("currentActivity");
                if (_activity == null) { Speak("Hearthstone Access could not find the game activity."); return; }
                InitSpeech();
                _activity.Call("runOnUiThread", new AndroidJavaRunnable(CreatePanel));
            }
            catch (Exception e) { Debug.LogError("HSA Android startup: " + e); }
        }

        void InitSpeech()
        {
            try
            {
                var listener = new TtsInitListener(this);
                _tts = new AndroidJavaObject("android.speech.tts.TextToSpeech", _activity, listener);
            }
            catch (Exception e) { Debug.LogError("HSA Android TTS: " + e); }
        }

        void CreatePanel()
        {
            try
            {
                var decor = _activity.Call<AndroidJavaObject>("getWindow").Call<AndroidJavaObject>("getDecorView");
                var context = _activity;
                var panel = new AndroidJavaObject("android.widget.TextView", context);
                panel.Call("setTag", PanelTag);
                panel.Call("setText", "HSA\nSwipe up/down: read\nDouble tap: activate\nTwo fingers: back");
                panel.Call("setTextColor", unchecked((int)0xffffffff));
                panel.Call("setTextSize", 12.0f);
                panel.Call("setGravity", 17); // CENTER
                panel.Call("setBackgroundColor", unchecked((int)0xc9000000));
                panel.Call("setPadding", Dp(5), Dp(8), Dp(5), Dp(8));
                panel.Call("setOnTouchListener", new TouchListener(this));

                var lp = new AndroidJavaObject("android.widget.FrameLayout$LayoutParams", Dp(72), -1);
                lp.Set<int>("gravity", 0x00800003 | 0x10); // START | CENTER_VERTICAL
                decor.Call("addView", panel, lp);
                _panel = panel;
                Speak("Hearthstone Access ready. Swipe up or down on the left edge to move through controls. Double tap to activate. Two finger tap to go back.");
            }
            catch (Exception e) { Debug.LogError("HSA Android panel: " + e); }
        }

        int Dp(int value)
        {
            using (var resources = _activity.Call<AndroidJavaObject>("getResources"))
            using (var metrics = resources.Call<AndroidJavaObject>("getDisplayMetrics"))
                return Mathf.RoundToInt(value * metrics.Get<float>("density"));
        }

        internal bool Touch(AndroidJavaObject motion)
        {
            try
            {
                int action = motion.Call<int>("getActionMasked");
                if (action == TouchDown)
                {
                    _downX = motion.Call<float>("getX");
                    _downY = motion.Call<float>("getY");
                    _downAt = Time.realtimeSinceStartup;
                    _multiTouch = false;
                }
                else if (action == PointerDown) _multiTouch = true;
                else if (action == TouchUp || action == PointerUp)
                {
                    float dx = motion.Call<float>("getX") - _downX;
                    float dy = motion.Call<float>("getY") - _downY;
                    float held = Time.realtimeSinceStartup - _downAt;
                    if (_multiTouch)
                    {
                        if (action == TouchUp) { _pendingTapDeadline = -1f; _lastTapAt = -1f; GoBack(); _multiTouch = false; }
                    }
                    else if (Mathf.Abs(dy) >= SwipeThreshold && Mathf.Abs(dy) > Mathf.Abs(dx))
                    {
                        _pendingTapDeadline = -1f;
                        _lastTapAt = -1f;
                        Move(dy > 0 ? 1 : -1);
                    }
                    else if (Mathf.Abs(dx) >= SwipeThreshold)
                    {
                        _pendingTapDeadline = -1f;
                        _lastTapAt = -1f;
                        Move(dx > 0 ? 1 : -1);
                    }
                    else if (held >= 0.85f)
                    {
                        _pendingTapDeadline = -1f;
                        _lastTapAt = -1f;
                        Speak("Swipe up or down to move through visible controls. Tap to read the selected control. Double tap to activate it. Two finger tap to go back.");
                    }
                    else
                    {
                        float now = Time.realtimeSinceStartup;
                        if (_lastTapAt >= 0f && now - _lastTapAt <= DoubleTapSeconds)
                        {
                            _pendingTapDeadline = -1f;
                            _lastTapAt = -1f;
                            Activate();
                        }
                        else
                        {
                            _lastTapAt = now;
                            _pendingTapDeadline = now + DoubleTapSeconds;
                        }
                    }
                }
            }
            catch (Exception e) { Debug.LogError("HSA Android touch: " + e); }
            return true;
        }

        void Move(int direction)
        {
            var items = Selectables();
            if (items.Count == 0) { Speak("No visible controls found on this screen."); return; }
            var selected = EventSystem.current == null ? null : EventSystem.current.currentSelectedGameObject;
            int current = selected == null ? _focusIndex : items.FindIndex(x => x.gameObject == selected);
            if (current < 0) current = direction > 0 ? -1 : items.Count;
            _focusIndex = (current + direction + items.Count) % items.Count;
            var item = items[_focusIndex];
            if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(item.gameObject);
            _lastSpokenSelection = Label(item);
            Speak(_lastSpokenSelection);
        }

        void Activate()
        {
            var item = Current();
            if (item == null) { Speak("Select a control first."); return; }
            var button = item.GetComponent<Button>();
            if (button != null && button.interactable) { button.onClick.Invoke(); Speak(Label(item)); return; }
            if (EventSystem.current != null)
            {
                var data = new BaseEventData(EventSystem.current);
                ExecuteEvents.Execute(item.gameObject, data, ExecuteEvents.submitHandler);
                Speak(Label(item));
            }
            else Speak("This control cannot be activated here.");
        }

        void ReadCurrent()
        {
            _lastTapAt = -1f;
            var item = Current();
            if (item == null) { Move(1); return; }
            _lastSpokenSelection = Label(item);
            Speak(_lastSpokenSelection);
        }

        void GoBack()
        {
            var items = Selectables();
            var back = items.FirstOrDefault(item =>
            {
                string label = Label(item).ToLowerInvariant();
                return label == "back" || label == "cancel" || label == "close";
            });
            if (back != null)
            {
                var button = back.GetComponent<Button>();
                if (button != null && button.interactable) { button.onClick.Invoke(); Speak(Label(back)); return; }
            }
            Speak("There is no visible back or cancel control on this screen.");
        }

        Selectable Current()
        {
            var items = Selectables();
            var selected = EventSystem.current == null ? null : EventSystem.current.currentSelectedGameObject;
            if (selected != null)
            {
                var found = items.FirstOrDefault(x => x.gameObject == selected);
                if (found != null) return found;
            }
            return _focusIndex >= 0 && _focusIndex < items.Count ? items[_focusIndex] : null;
        }

        static List<Selectable> Selectables()
        {
            return Resources.FindObjectsOfTypeAll<Selectable>()
                .Where(x => x != null && x.isActiveAndEnabled && x.interactable && x.gameObject.activeInHierarchy && x.gameObject.scene.IsValid())
                .OrderByDescending(x => x.transform.position.y)
                .ThenBy(x => x.transform.position.x)
                .ToList();
        }

        static string Label(Selectable item)
        {
            if (item == null) return "";
            var text = item.GetComponentInChildren<Text>(true);
            if (text != null && !string.IsNullOrWhiteSpace(text.text)) return text.text.Trim();
            foreach (var component in item.GetComponentsInChildren<Component>(true))
            {
                if (component == null) continue;
                var type = component.GetType();
                if (!type.Name.Contains("TMP_Text")) continue;
                var property = type.GetProperty("text");
                var value = property == null ? null : property.GetValue(component, null) as string;
                if (!string.IsNullOrWhiteSpace(value)) return value.Trim();
            }
            return item.gameObject.name.Replace('_', ' ').Trim();
        }

        internal void Speak(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            if (!_ttsReady || _tts == null) { _pendingSpeech = text; return; }
            try { _tts.Call<int>("speak", text, 0, null, "hsa-" + Time.frameCount); }
            catch (Exception e) { Debug.LogError("HSA Android speech: " + e); }
        }

        internal void TtsStarted(int status)
        {
            _ttsReady = status == 0;
            if (_ttsReady && !string.IsNullOrWhiteSpace(_pendingSpeech))
            {
                var message = _pendingSpeech;
                _pendingSpeech = null;
                Speak(message);
            }
        }

        void OnDestroy()
        {
            try { if (_panel != null) _activity.Call("runOnUiThread", new AndroidJavaRunnable(RemovePanel)); } catch { }
            try { if (_tts != null) { _tts.Call("stop"); _tts.Call("shutdown"); } } catch { }
        }

        void RemovePanel()
        {
            try
            {
                var parent = _panel.Call<AndroidJavaObject>("getParent");
                if (parent != null) parent.Call("removeView", _panel);
            }
            catch { }
        }

        sealed class TouchListener : AndroidJavaProxy
        {
            readonly AccessibilityHost _host;
            internal TouchListener(AccessibilityHost host) : base("android.view.View$OnTouchListener") { _host = host; }
            public bool onTouch(AndroidJavaObject view, AndroidJavaObject motion) { return _host.Touch(motion); }
        }

        sealed class TtsInitListener : AndroidJavaProxy
        {
            readonly AccessibilityHost _host;
            internal TtsInitListener(AccessibilityHost host) : base("android.speech.tts.TextToSpeech$OnInitListener") { _host = host; }
            public void onInit(int status) { _host.TtsStarted(status); }
        }
    }
}
