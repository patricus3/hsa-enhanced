using System;
using System.Collections.Generic;
using Hearthstone.UI;
using HSAEnhanced.Core;
using UnityEngine;

namespace HSAEnhanced
{
    // Without Hearthstone Access: what nothing of ours reads yet, read from the game's objects.
    // - the game's popup or dialog on top: its texts, then its buttons;
    // - a screen with no reader of its own: every button it shows, in reading order.
    // Both stay current while shown (keeping the place), and step aside for screens of ours.
    static class Generic
    {
        static PopupBase s_popup;
        static PanelUI s_screen;
        static float s_next;
        static readonly List<GameObject> s_dismissedPopups = new List<GameObject>();
        static string s_optionsTrace;
        static float s_optionsRetryUntil, s_optionsRetryAt;

        // popups our own screens read themselves (the friends list's own popups, ...)
        internal static readonly List<Func<GameObject, bool>> Claims = new List<Func<GameObject, bool>>();

        internal static void RememberDismissedPopup(GameObject root)
        {
            if (root == null) return;
            foreach (var dismissed in s_dismissedPopups)
                if (ReferenceEquals(dismissed, root)) return;
            s_dismissedPopups.Add(root);
        }

        static bool WasDismissed(GameObject root)
        {
            for (int i = s_dismissedPopups.Count - 1; i >= 0; i--)
            {
                var dismissed = s_dismissedPopups[i];
                if (dismissed == null) { s_dismissedPopups.RemoveAt(i); continue; }
                if (ReferenceEquals(dismissed, root)) return true;
            }
            return false;
        }

        internal static void Tick()
        {
            if (Time.unscaledTime < s_next) return;
            s_next = Time.unscaledTime + 0.3f;

            RetryOptionsOpen();

            var popup = TopPopup();
            if (popup != null && WasDismissed(popup))
            {
                Log.Once("popup: keeping dismissed popup instance closed (" + popup.name + ")");
                popup.SetActive(false);
                popup = null;
            }
            if (s_popup != null && !Focus.Has(s_popup)) s_popup = null;
            if (s_popup != null && (popup == null || s_popup.Root != popup)) { var old = s_popup; s_popup = null; Focus.Pop(old); }
            // a card that shows up after the popup (a reward scroll's card loads late): read as a
            // card, not as loose texts (its cost, name, text and stats each an item of their own)
            if (s_popup != null && !(s_popup is CardsPopupUI) && CardsPopupUI.HasCards(popup))
            {
                var old = s_popup; s_popup = null; Focus.Pop(old);
                Log.Info("popup: its cards came, read as cards");
            }
            if (popup != null && s_popup == null)
            {
                if (CardsPopupUI.HasCards(popup))
                {
                    var cards = new CardsPopupUI(popup);
                    if (cards.Refresh()) { s_popup = cards; Log.Info("popup with cards: " + popup.name); Focus.Push(cards); cards.Read(); }
                }
                else
                {
                    var ui = new PanelUI(popup, true);
                    if (ui.Refresh()) { s_popup = ui; Log.Info("popup: " + popup.name); Focus.Push(ui); ui.Read(); }
                }
            }
            if (s_popup != null) s_popup.Refresh();

            // a screen: only when nothing of ours is open
            var scenes = SceneMgr.Get();
            bool ready = scenes != null && !scenes.IsTransitioning() && scenes.IsSceneLoaded() && GameState.Get() == null
                         && scenes.GetMode() != SceneMgr.Mode.STARTUP && scenes.GetMode() != SceneMgr.Mode.FATAL_ERROR;
            if (s_screen != null && !Focus.Has(s_screen)) s_screen = null;     // a screen of ours took its place
            if (s_screen != null && (!ready || s_screen.Mode != scenes.GetMode())) { var old = s_screen; s_screen = null; Focus.Pop(old); }
            if (ready && s_screen == null && !Focus.HasBase && !Specific(scenes.GetMode()) && BlackMarketWatcher.Active == 0 && LuckyDrawWatcher.Active == 0
                && CreditsWatcher.Active == 0 && Mercenaries.Active == 0)
            {
                var ui = new PanelUI(null, false) { Mode = scenes.GetMode() };
                if (ui.Refresh()) { s_screen = ui; Log.Info("screen: " + ui.Mode); Focus.PushBase(ui); if (ui.Focused) ui.Read(); }
            }
            if (s_screen != null) s_screen.Refresh();
        }

        internal static void RequestOptionsOpen(float delay = 0.35f)
        {
            s_optionsRetryUntil = Time.unscaledTime + 4f;
            s_optionsRetryAt = Time.unscaledTime + delay;
        }

        internal static void CancelOptionsOpen()
        {
            s_optionsRetryUntil = 0f;
        }

        static void RetryOptionsOpen()
        {
            if (s_optionsRetryUntil <= 0f) return;
            if (Time.unscaledTime > s_optionsRetryUntil) { s_optionsRetryUntil = 0f; return; }
            if (Time.unscaledTime < s_optionsRetryAt) return;
            if (ShownOptionsMenu() != null || ShownSoundOptionsMenu() != null) { s_optionsRetryUntil = 0f; return; }
            foreach (var m in UnityEngine.Object.FindObjectsByType<ButtonListMenu>(FindObjectsSortMode.None))
                if (m != null && m.IsShown()) { s_optionsRetryUntil = 0f; return; }
            var gameMenu = GameMenu.Get();
            if (gameMenu != null && gameMenu.GameMenuIsShown()) { s_optionsRetryUntil = 0f; return; }
            s_optionsRetryAt = Time.unscaledTime + 0.75f;
            if (gameMenu == null) { Log.Info("options trace: retry waiting; GameMenu is null"); return; }
            Log.Info("options trace: retry GameMenu.ShowOptionsMenu");
            gameMenu.GameMenuShowOptionsMenu();
        }

        // a screen of ours takes over from the generic one
        internal static void Yield()
        {
            if (s_screen == null) return;
            var old = s_screen; s_screen = null; Focus.Pop(old);
        }

        // modes with a screen of ours
        static bool Specific(SceneMgr.Mode mode) { return mode == SceneMgr.Mode.HUB || mode == SceneMgr.Mode.JOURNAL; }

        static GameObject TopPopup()
        {
            // The game exposes its emote tray as a popup too. EmoteUI owns keyboard focus while
            // that tray is open; letting the generic popup reader claim it sends arrows back to
            // the match screen (where the focused hero gets read again).
            if (EmoteUI.IsOpen) return null;
            TraceOptionsState();
            var dialog = Dialogs.Shown;
            if (dialog != null && !Claimed(dialog.gameObject)) return dialog.gameObject;
            // Journey is presented by JournalUI. Its native page hierarchy contains unrelated
            // tabs, card rewards and profile widgets that the generic popup reader would flatten.
            if (Journal.OwnsJourneyScene) return null;
            // SoundOptionsMenu and OptionsMenu are overlays rather than Dialogs popups. The Game Menu
            // button list stays shown underneath them, so prefer the active overlay over that old menu.
            var soundOptions = ShownSoundOptionsMenu();
            if (soundOptions != null) return soundOptions.gameObject;
            var options = ShownOptionsMenu();
            if (options != null) return options.gameObject;
            // the game's button-list menus: the Escape menu and those it opens
            foreach (var m in UnityEngine.Object.FindObjectsByType<ButtonListMenu>(FindObjectsSortMode.None))
            {
                if (m == null || !m.IsShown()) continue;
                var def = Ref.Get<Component>(m, "m_menu");
                var root = def != null ? def.gameObject : m.gameObject;
                if (root.activeInHierarchy && !Claimed(root)) return root;
            }
            var ctx = UIContext.GetRoot();
            if (ctx != null && ctx.ShowingPopups())
            {
                var latest = ctx.GetLatestPopup();
                var go = latest == null ? null : latest.PopupInstance;
                if (go != null && go.activeInHierarchy && !Claimed(go)) return go;
            }
            // a reward scroll (a quest's reward: event loot, a track level...) is a UIContext popup
            // only outside a match; on the end screen it is just an overlay
            foreach (var scroll in UnityEngine.Object.FindObjectsByType<Hearthstone.Progression.RewardScroll>(FindObjectsSortMode.None))
                if (scroll != null && scroll.gameObject.activeInHierarchy && !Claimed(scroll.gameObject)) return scroll.gameObject;
            return null;
        }

        static bool Claimed(GameObject go)
        {
            foreach (var c in Claims) { try { if (c(go)) return true; } catch { } }
            return false;
        }

        // OptionsMenu.Get() can still point at a hidden instance while the visible overlay is a
        // newly instantiated prefab. Search the live scene too so the old Game Menu cannot mask it.
        internal static OptionsMenu ShownOptionsMenu()
        {
            var options = OptionsMenu.Get();
            if (options != null && options.gameObject.activeInHierarchy) return options;
            foreach (var candidate in UnityEngine.Object.FindObjectsByType<OptionsMenu>(FindObjectsSortMode.None))
                if (candidate != null && candidate.gameObject.activeInHierarchy) return candidate;
            return null;
        }

        internal static SoundOptionsMenu ShownSoundOptionsMenu()
        {
            var sound = SoundOptionsMenu.Get();
            if (sound != null && sound.gameObject.activeInHierarchy && sound.IsShown()) return sound;
            foreach (var candidate in UnityEngine.Object.FindObjectsByType<SoundOptionsMenu>(FindObjectsSortMode.None))
                if (candidate != null && candidate.gameObject.activeInHierarchy && candidate.IsShown()) return candidate;
            return null;
        }

        static void TraceOptionsState()
        {
            var singleton = OptionsMenu.Get();
            var candidates = UnityEngine.Object.FindObjectsByType<OptionsMenu>(FindObjectsSortMode.None);
            var live = new List<string>();
            foreach (var candidate in candidates)
                if (candidate != null)
                    live.Add(candidate.gameObject.name + " shown=" + candidate.IsShown() + " active=" + candidate.gameObject.activeInHierarchy);
            var gameMenu = GameMenu.Get();
            var state = "singleton=" + (singleton == null ? "null" : singleton.gameObject.name + " shown=" + singleton.IsShown() + " active=" + singleton.gameObject.activeInHierarchy)
                + "; scene=" + (live.Count == 0 ? "none" : string.Join(", ", live.ToArray()))
                + "; GameMenu=" + (gameMenu == null ? "null" : gameMenu.GameMenuIsShown().ToString());
            if (state == s_optionsTrace) return;
            s_optionsTrace = state;
            Log.Info("options trace: " + state);
        }
    }

    // a popup (Root) or the whole screen (no Root): texts and buttons as a menu
    // a popup reader: its root, kept current
    abstract class PopupBase : Core.Screen
    {
        internal abstract GameObject Root { get; }
        internal abstract bool Refresh();
    }

    // a popup that shows cards (cards that changed, rewards...): the cards read as in a match.
    // Left / Right go through the cards (Home / End), Up / Down through the card's lines, Shift+Down
    // reads the rest; Tab goes through the popup's buttons, Enter presses the one chosen (the first);
    // its other texts are read first.
    class CardsPopupUI : PopupBase
    {
        readonly GameObject m_root;
        List<EntityDef> m_cards = new List<EntityDef>();
        List<GameButton> m_buttons = new List<GameButton>();
        readonly List<string> m_texts = new List<string>();
        int m_at, m_line, m_button;
        float m_next;

        internal CardsPopupUI(GameObject root) { m_root = root; }

        internal override GameObject Root { get { return m_root; } }

        internal override bool Alive { get { return m_root != null && m_root.activeInHierarchy; } }

        // part of a card's picture (its name, cost, text...)
        internal static bool InCard(Component c)
        {
            return c != null && (c.GetComponentInParent<Actor>() != null || c.GetComponentInParent<Hearthstone.UI.Card>() != null);
        }

        // the cards shown, in reading order: card pictures, and the game's card widgets (whose card
        // comes from their data)
        static List<EntityDef> Cards(GameObject root)
        {
            var found = new List<GameButton>();
            var defs = new Dictionary<Component, EntityDef>();
            foreach (var w in root.GetComponentsInChildren<Hearthstone.UI.Card>())
            {
                if (w == null || !w.gameObject.activeInHierarchy) continue;
                EntityDef def = null;
                try { var dm = w.GetCardDataModel(); if (dm != null && !string.IsNullOrEmpty(dm.CardId)) def = DefLoader.Get().GetEntityDef(dm.CardId); } catch { }
                if (def == null && w.CardActor != null) def = w.CardActor.GetEntityDef();
                if (def == null) continue;
                defs[w] = def; found.Add(new GameButton { Target = w });
            }
            foreach (var a in root.GetComponentsInChildren<Actor>())
            {
                if (a == null || !a.gameObject.activeInHierarchy || a.GetEntityDef() == null) continue;
                if (a.GetComponentInParent<Hearthstone.UI.Card>() != null) continue;
                defs[a] = a.GetEntityDef(); found.Add(new GameButton { Target = a });
            }
            Ui.SortByScreen(found);
            return found.ConvertAll(b => defs[b.Target]);
        }

        internal static bool HasCards(GameObject root) { return Cards(root).Count > 0; }

        internal override bool Refresh()
        {
            if (Time.unscaledTime < m_next) return m_cards.Count > 0;
            m_next = Time.unscaledTime + 0.5f;
            var cards = Cards(m_root);
            if (cards.Count == 0) return false;
            m_cards = cards;
            if (m_at >= m_cards.Count) { m_at = m_cards.Count - 1; m_line = 0; }
            m_buttons = Ui.ClickablesUnder(m_root, null);
            m_buttons.RemoveAll(b => InCard(b.Target));
            if (m_button >= m_buttons.Count) m_button = 0;
            m_texts.Clear();
            var title = PanelUI.PopupTitle(m_root);
            if (!string.IsNullOrEmpty(title)) m_texts.Add(title);
            foreach (var r in RewardText.ScrollItems(m_root)) if (!m_texts.Contains(r)) m_texts.Add(r);
            foreach (var t in Ui.TextsUnder(m_root))
            {
                if (InCard(t.Key)) continue;
                if (m_buttons.Exists(b => b.Label == t.Value) || m_texts.Contains(t.Value)) continue;
                m_texts.Add(t.Value);
            }
            return true;
        }

        List<string> Lines() { return m_at >= 0 && m_at < m_cards.Count ? CombatCards.Lines(m_cards[m_at]) : new List<string>(); }

        string First()
        {
            var lines = Lines();
            return lines.Count == 0 ? "" : Speech.S(K.MENU_OPTION_FORMAT, lines[0], m_at + 1, m_cards.Count);
        }

        void ReadCard() { m_line = 0; Say(First(), true); }

        internal override void Read()
        {
            Say(Str.Join(string.Join(". ", m_texts.ToArray()), First()), true);
            Log.Info("popup cards: " + string.Join(" | ", m_texts.ToArray()) + " | " + m_cards.Count + " cards | buttons: " + GameButton.Describe(m_buttons));
        }

        internal override bool HandleKey()
        {
            Refresh();
            int n = m_cards.Count;
            if (n == 0) return false;
            if (Keys.Right.Pressed) { if (m_at + 1 < n) { m_at++; ReadCard(); } return true; }
            if (Keys.Left.Pressed) { if (m_at > 0) { m_at--; ReadCard(); } return true; }
            if (Keys.Home.Pressed) { m_at = 0; ReadCard(); return true; }
            if (Keys.End.Pressed) { m_at = n - 1; ReadCard(); return true; }
            var lines = Lines();
            if (Keys.ShiftUp.Pressed) { if (lines.Count > 0) Say(lines[Math.Min(m_line, lines.Count - 1)], true); return true; }
            if (Keys.ShiftDown.Pressed) { for (int i = m_line; i < lines.Count; i++) Say(lines[i]); m_line = Math.Max(0, lines.Count - 1); return true; }
            if (Keys.Down.Pressed) { if (m_line + 1 < lines.Count) Say(lines[++m_line], true); return true; }
            if (Keys.Up.Pressed) { if (m_line > 0) Say(lines[--m_line], true); return true; }
            if (Keys.ShiftTab.Pressed || Keys.Tab.Pressed)
            {
                if (m_buttons.Count == 0) { Say(string.Join(". ", m_texts.ToArray()), true); return true; }
                m_button = (m_button + (Keys.ShiftTab.Pressed ? m_buttons.Count - 1 : 1)) % m_buttons.Count;
                Say(m_buttons[m_button].Label, true);
                return true;
            }
            if (Keys.Enter.Pressed || Keys.Space.Pressed)
            {
                if (m_buttons.Count == 0) { Core.Click.Mouse(m_root); return true; }
                var b = m_buttons[Math.Min(m_button, m_buttons.Count - 1)];
                Log.Info("press: " + b.Label);
                b.Click();
                return true;
            }
            if (Keys.Back.Pressed || Keys.Escape.Pressed)
            {
                foreach (var b in m_buttons) if (Labels.IsBack(b.Label)) { b.Click(); return true; }
                var rewardScroll = m_root == null ? null : m_root.GetComponentInParent<Hearthstone.Progression.RewardScroll>() ?? m_root.GetComponentInChildren<Hearthstone.Progression.RewardScroll>();
                if (rewardScroll != null) { Log.Info("popup: hidden RewardScroll"); rewardScroll.Hide(false); return true; }
                if (m_buttons.Count == 1) { m_buttons[0].Click(); return true; }
                return Keys.Back.Pressed;
            }
            return false;
        }

        internal override string Help() { return Str.Join(Speech.S(K.MENU_HORIZONTAL_HELP_WITH_BACK_BUTTON, Keys.Enter.Name, Keys.Back.Name), Speech.S(K.GAMEPLAY_READ_CARDS_HELP)); }
    }

    class PanelUI : PopupBase
    {
        readonly GameObject m_rootObject;
        internal override GameObject Root { get { return m_rootObject; } }
        internal SceneMgr.Mode Mode;
        readonly bool m_popup;
        Menu m_menu;
        ScrollbarControl m_adjustingSlider;
        float m_next;
        float m_nextStoryPreview;
        string m_storyPreview;
        string m_signature;

        internal PanelUI(GameObject root, bool popup) { m_rootObject = root; m_popup = popup; }

        internal override bool Alive { get { return !m_popup || (Root != null && Root.activeInHierarchy); } }

        string Title()
        {
            if (!m_popup) return SceneNames.Of(Mode);
            return PopupTitle(Root);
        }

        // a popup's title: the text the game names a title or header, else the topmost text
        internal static string PopupTitle(GameObject root)
        {
            if (root != null && root.GetComponent<SoundOptionsMenu>() != null)
            {
                var soundTitle = Speech.S(K.SOUND_OPTIONS_MENU_TITLE);
                if (!string.IsNullOrEmpty(soundTitle)) return soundTitle;
            }
            var texts = Ui.TextsUnder(root);
            texts.RemoveAll(t => CardsPopupUI.InCard(t.Key));
            foreach (var t in texts)
            {
                var name = t.Key == null ? "" : t.Key.name.ToLowerInvariant();
                var parentName = t.Key == null || t.Key.transform.parent == null ? "" : t.Key.transform.parent.name.ToLowerInvariant();
                if (name.Contains("title") || name.Contains("header") || name.Contains("headline")
                    || parentName.Contains("title") || parentName.Contains("header") || parentName.Contains("headline"))
                    return t.Value;
            }
            var sorted = texts.ConvertAll(t => new GameButton { Target = t.Key, Label = t.Value });
            Ui.SortByScreen(sorted);
            return sorted.Count == 0 ? "" : sorted[0].Label;
        }

        List<GameButton> Items()
        {
            var found = Root != null ? Ui.ClickablesUnder(Root, null) : Ui.ScreenButtons();
            var sliderTexts = new HashSet<Component>();
            var sliderNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (Root != null)
            {
                found.RemoveAll(b => b.Target != null && b.Target.GetComponentInParent<ScrollbarControl>() != null);
                foreach (var slider in Root.GetComponentsInChildren<ScrollbarControl>(false))
                {
                    if (slider == null || !slider.isActiveAndEnabled || !slider.gameObject.activeInHierarchy) continue;
                    CollectSliderTexts(Root, slider, sliderTexts);
                    var sliderName = SliderName(Root, slider);
                    if (!Ui.HasWords(sliderName)) continue;
                    sliderNames.Add(sliderName);
                    var s = slider;
                    var labelName = sliderName;
                    found.Add(new GameButton
                    {
                        Target = s,
                        Key = s,
                        Label = SliderLabel(labelName, s),
                        DynamicLabel = () => SliderLabel(labelName, s),
                        Click = () => BeginSliderAdjust(s)
                    });
                }
            }
            foreach (var b in found)
            {
                var box = b.Target as CheckBox;
                if (box != null) b.Label = Str.Join(b.Label, Friends.Checked(box.IsChecked()));
                var dropdown = b.Target as DropdownControl;
                if (dropdown != null)
                {
                    var name = dropdown.name.ToLowerInvariant();
                    if (name.Contains("quality")) b.Label = Str.Join(Speech.S(K.OPTIONS_MENU_GRAPHICS_QUALITY_OPTION), b.Label);
                    else if (name.Contains("fps")) b.Label = Str.Join(Speech.S(K.OPTIONS_MENU_FRAME_RATE_OPTION), b.Label);
                    else if (name.Contains("resolution")) b.Label = Str.Join(Speech.S(K.OPTIONS_MENU_GRAPHICS_RESOLUTION_OPTION), b.Label);
                }
            }
            if (m_popup)
            {
                var options = Generic.ShownOptionsMenu();
                if (options != null && Root == options.gameObject)
                {
                    var label = OptionsBattleLogsLabel();
                    found.Add(new GameButton
                    {
                        Target = options,
                        Label = label,
                        Click = () =>
                        {
                            Settings.SaveBattleLogs = !Settings.SaveBattleLogs;
                            Say(OptionsBattleLogsLabel(), true);
                        }
                    });
                }
                var labels = new List<string>();
                foreach (var b in found) labels.Add(b.Label);
                var title = Title();
                bool titleSkipped = false;
                foreach (var t in Ui.TextsUnder(Root))
                {
                    if (!titleSkipped && t.Value == title) { titleSkipped = true; continue; }
                    if (sliderTexts.Contains(t.Key) || sliderNames.Contains(t.Value)) continue;
                    if (labels.Contains(t.Value)) continue;
                    var text = t.Value;
                    // Advanced is a group heading in OptionsMenu, not an actionable button.
                    if (Root.GetComponent<OptionsMenu>() != null && string.Equals(text, "Advanced", StringComparison.OrdinalIgnoreCase)) continue;
                    labels.Add(text);
                    found.Add(new GameButton { Target = t.Key, Label = text, Click = () => Say(text) });
                }
                Ui.SortByScreen(found);
                var soundOptions = Root == null ? null : Root.GetComponent<SoundOptionsMenu>();
                if (soundOptions != null) SortSoundOptions(soundOptions, found);
                // a new player's tip popup (deck styles, reward track): its OK (and any button on it)
                // closes it the game's way
                var tip = NewPlayerTip(Dialog());
                if (tip != null)
                    foreach (var b in found)
                        if (!(b.Target is UberText)) b.Click = () => CloseTip(tip);
                // nothing to press: a click on the popup usually goes on
                if (!found.Exists(b => !(b.Target is UberText)))
                {
                    var root = Root;
                    // Some popups use a graphic-only button with no text (the Arena's first-time
                    // slides: a next arrow). The normal scanner omits it, so Continue presses the
                    // best one by its name; a click blocker (a layer that swallows clicks) is never it
                    var best = GraphicButton(root);
                    if (best != null)
                    {
                        var target = best;
                        found.Add(new GameButton { Target = target, Label = Str.Word("GLOBAL_CONTINUE"), Click = () => { Log.Info("popup: continue by " + target.gameObject.name); Ui.Press(target); } });
                    }
                    else
                        found.Add(new GameButton { Target = root == null ? null : root.transform, Label = Str.Word("GLOBAL_CONTINUE"), Click = () => Core.Click.Mouse(root) });
                }
                if (Root != null && Root.name == "ClosedEnvelopeParent")
                {
                    var preview = new List<string>();
                    if (Time.unscaledTime >= m_nextStoryPreview)
                    {
                        m_nextStoryPreview = Time.unscaledTime + 1f;
                        m_storyPreview = JournalUI.StoryPreview();
                    }
                    if (!string.IsNullOrEmpty(m_storyPreview)) preview.Add(m_storyPreview);
                    foreach (var t in Ui.TextsUnder(Root, true))
                        if (!labels.Contains(t.Value) && !preview.Contains(t.Value)) preview.Add(t.Value);
                    string text;
                    if (preview.Count == 0)
                        text = "No readable story preview is available. Continue is still available if you choose to proceed.";
                    else text = Str.Join("Story preview", string.Join(". ", preview.ToArray()));
                    found.Insert(0, new GameButton
                    {
                        Target = Root.transform,
                        Label = text,
                        Click = () => Say(text, true)
                    });
                }
                // a reward scroll: what it gives first, from its data
                var rewards = RewardText.ScrollItems(Root);
                for (int i = rewards.Count - 1; i >= 0; i--)
                {
                    var said = rewards[i];
                    if (labels.Contains(said)) continue;
                    found.Insert(0, new GameButton { Target = Root.transform, Label = said, Click = () => Say(said) });
                }
            }
            return found;
        }

        static string OptionsBattleLogsLabel()
        {
            var name = Speech.S(K.OPTIONS_MENU_SAVE_BATTLE_LOGS);
            var checkbox = Speech.S(K.OPTIONS_MENU_CHECKBOX_LABEL, name);
            var state = Speech.S(Settings.SaveBattleLogs ? K.OPTIONS_MENU_CHECKBOX_CHECKED : K.OPTIONS_MENU_CHECKBOX_NOT_CHECKED);
            return Str.Join(checkbox, state);
        }

        static int SliderPercent(ScrollbarControl slider)
        {
            return slider == null || !slider ? 0 : Mathf.Clamp(Mathf.RoundToInt(slider.GetValue() * 100f), 0, 100);
        }

        static string SliderLabel(string name, ScrollbarControl slider)
        {
            return Str.Join(name, SliderPercent(slider).ToString());
        }

        static void CollectSliderTexts(GameObject root, ScrollbarControl slider, HashSet<Component> sliderTexts)
        {
            var t = slider.transform;
            for (int up = 0; t != null && (root == null || t != root.transform) && up <= 2; up++, t = t.parent)
            {
                if (t.GetComponentsInChildren<ScrollbarControl>(false).Length > 1) break;
                foreach (var ut in t.GetComponentsInChildren<UberText>(false))
                    if (ut != null) sliderTexts.Add(ut);
            }
        }

        static string KnownSliderName(object owner, ScrollbarControl slider)
        {
            if (owner == null || slider == null) return null;
            if (Ref.Get<ScrollbarControl>(owner, "m_masterVolume") == slider) return Speech.S(K.SOUND_OPTIONS_MENU_MASTER_VOLUME_OPTION);
            if (Ref.Get<ScrollbarControl>(owner, "m_musicVolume") == slider) return Speech.S(K.SOUND_OPTIONS_MENU_MUSIC_VOLUME_OPTION);
            if (Ref.Get<ScrollbarControl>(owner, "m_ambienceVolume") == slider) return Speech.S(K.SOUND_OPTIONS_AMBIENT_SOUNDS_VOLUME_OPTION);
            if (Ref.Get<ScrollbarControl>(owner, "m_dialogVolume") == slider) return Speech.S(K.SOUND_OPTIONS_MENU_DIALOG_VOLUME_OPTION);
            if (Ref.Get<ScrollbarControl>(owner, "m_soundEffectVolume") == slider) return Speech.S(K.SOUND_OPTIONS_MENU_SOUND_EFFECT_VOLUME_OPTION);
            return null;
        }

        static string SliderName(GameObject root, ScrollbarControl slider)
        {
            if (root != null)
            {
                var known = KnownSliderName(root.GetComponent<SoundOptionsMenu>(), slider)
                         ?? KnownSliderName(root.GetComponent<OptionsMenu>(), slider);
                if (Ui.HasWords(known)) return known;
            }
            var t = slider.transform;
            for (int up = 0; t != null && (root == null || t != root.transform) && up <= 2; up++, t = t.parent)
            {
                if (t.GetComponentsInChildren<ScrollbarControl>(false).Length > 1) break;
                foreach (var ut in t.GetComponentsInChildren<UberText>(false))
                {
                    if (ut == null || !ut.isActiveAndEnabled) continue;
                    var s = Ui.ShownText(ut.Text);
                    if (Ui.HasWords(s)) return s;
                }
            }
            return Ui.LabelOf(slider);
        }

        static void SortSoundOptions(SoundOptionsMenu sound, List<GameButton> found)
        {
            var order = new Component[]
            {
                Ref.Get<Component>(sound, "m_masterVolume"),
                Ref.Get<Component>(sound, "m_musicVolume"),
                Ref.Get<Component>(sound, "m_ambienceVolume"),
                Ref.Get<Component>(sound, "m_dialogVolume"),
                Ref.Get<Component>(sound, "m_soundEffectVolume"),
                Ref.Get<Component>(sound, "m_monoSound"),
                Ref.Get<Component>(sound, "m_backgroundSound"),
                Ref.Get<Component>(sound, "m_resetDefaultsButton"),
                Ref.Get<Component>(sound, "m_doneButton"),
                Ref.Get<Component>(sound, "m_backButton"),
            };
            var keyed = new List<KeyValuePair<int, GameButton>>();
            for (int i = 0; i < found.Count; i++)
            {
                int rank = Array.IndexOf(order, found[i].Target);
                keyed.Add(new KeyValuePair<int, GameButton>(rank >= 0 ? rank : order.Length + i, found[i]));
            }
            keyed.Sort((a, b) => a.Key.CompareTo(b.Key));
            found.Clear();
            foreach (var kv in keyed) found.Add(kv.Value);
        }

        // true when there is something to read; rebuilt at most twice a second, on the same option
        internal override bool Refresh()
        {
            if (m_menu != null && Time.unscaledTime < m_next) return true;
            m_next = Time.unscaledTime + 0.5f;
            List<GameButton> items;
            try { items = Items(); } catch (Exception e) { Log.Error(e); return m_menu != null; }
            if (items.Count == 0 && m_menu == null)
            {
                if (m_popup && Root != null && Root.GetComponent<OptionsMenu>() != null)
                    Log.Info("options trace: active OptionsMenu produced no readable items; texts=" + Ui.TextsUnder(Root).Count);
                return false;
            }
            var sig = new System.Text.StringBuilder(Title());
            foreach (var b in items) sig.Append('\n').Append(b.Label);
            if (m_menu != null && sig.ToString() == m_signature) return true;
            m_signature = sig.ToString();
            var key = m_menu == null ? null : m_menu.KeyAt(m_menu.Index);
            var at = m_menu == null ? 0 : m_menu.Index;
            var menu = new Menu(this, Title(), Back);
            foreach (var b in items)
            {
                var button = b;
                Action onPress = () =>
                {
                    Log.Info("press: " + button.Label);
                    var gameMenu = GameMenu.Get();
                    if (m_popup && gameMenu != null && Root != null && Root.transform.IsChildOf(gameMenu.transform)
                        && button.Label == Str.Game("GLOBAL_OPTIONS")) Generic.RequestOptionsOpen();
                    var options = Generic.ShownOptionsMenu();
                    if (m_popup && options != null && Root == options.gameObject)
                    {
                        if (button.Target is CheckBox) Generic.RequestOptionsOpen(0.75f);
                        else if (button.Target != options && !(button.Target is DropdownControl) && !(button.Target is ScrollbarControl)) Generic.CancelOptionsOpen();
                    }
                    var dropdown = button.Target as DropdownControl;
                    if (dropdown != null)
                    {
                        Log.Info("options: open dropdown " + button.Label);
                        dropdown.onUserPressedButton();
                        return;
                    }
                    button.Click();
                };
                var optionKey = button.Key ?? button.Label;
                if (button.DynamicLabel != null) menu.AddOption(button.DynamicLabel, onPress, optionKey);
                else menu.AddOption(button.Label, onPress, optionKey);
            }
            // a popup with no Back / Close button of its own on the list (an icon with no text): Close
            if (m_popup && (Dialog() != null || Root != null && Root.GetComponent<PopupRoot>() != null)
                && !items.Exists(b => Labels.IsBack(b.Label)))
                menu.AddOption(Str.Word("GLOBAL_BUTTON_CLOSE"), () => TryClose(), "close");
            var k = menu.IndexOfKey(key);
            menu.Index = k >= 0 ? k : at;
            m_menu = menu;
            if (m_menu.Count > 0) Log.Once((m_popup ? "popup" : "screen") + " '" + Title() + "': " + GameButton.Describe(items));
            return true;
        }

        // the game's own way back (Escape), else a Back / Cancel / Close button
        void Back()
        {
            if (m_popup)
            {
                if (!TryClose()) try { Navigation.GoBack(); } catch (Exception e) { Log.Error(e); }
                return;
            }
            foreach (var b in Items())
                if (Labels.IsBack(b.Label)) { Log.Info("back: " + b.Label); b.Click(); return; }
            try { Navigation.GoBack(); } catch (Exception e) { Log.Error(e); }
        }

        // a popup's graphic-only button: the active Clickables and PegUIElements under it, click
        // blockers left out, the one whose name says next / continue / OK first; all are logged once
        static Component GraphicButton(GameObject root)
        {
            if (root == null) return null;
            var all = new List<Component>();
            foreach (var c in root.GetComponentsInChildren<Component>(false))
            {
                if (!(c is Clickable || c is PegUIElement) || c is UberText) continue;
                if (all.Exists(x => x.gameObject == c.gameObject)) continue;
                var n = c.gameObject.name.ToLowerInvariant();
                if (n.Contains("blocker") || n.Contains("block")) continue;
                all.Add(c);
            }
            if (all.Count == 0) return null;
            string[] good = { "next", "continue", "forward", "arrow", "right", "ok", "done", "confirm", "start", "close", "button" };
            Func<Component, int> score = c =>
            {
                var n = c.gameObject.name.ToLowerInvariant();
                for (int i = 0; i < good.Length; i++) if (n.Contains(good[i])) return i;
                return good.Length;
            };
            all.Sort((x, y) => score(x) - score(y));
            Log.Once("popup: graphic buttons " + string.Join(", ", all.ConvertAll(c => c.gameObject.name + " (" + c.GetType().Name + ")").ToArray()));
            return all[0];
        }

        DialogBase Dialog() { return Root == null ? null : Root.GetComponentInParent<DialogBase>() ?? Root.GetComponentInChildren<DialogBase>(); }

        // closes the popup: its Back / Close button; a close button that shows no text (found by its
        // name: Close, Exit, X); the dialog's own dismiss event; else the dialog is hidden
        internal bool TryClose()
        {
            if (!m_popup || Root == null) return false;
            foreach (var b in Items())
                if (Labels.IsBack(b.Label)) { Log.Info("popup: closed by " + b.Label); b.Click(); return true; }
            foreach (var c in Root.GetComponentsInChildren<Component>(false))
            {
                if (!(c is PegUIElement || c is Hearthstone.UI.Clickable)) continue;
                var n = c.gameObject.name.ToLowerInvariant();
                if (!(n.Contains("close") || n.Contains("exit") || n.Contains("dismiss") || n == "x" || n.StartsWith("x_") || n.EndsWith("_x"))) continue;
                Log.Info("popup: closed by " + c.gameObject.name);
                Ui.ClickOf(c)();
                return true;
            }
            var dialog = Dialog();
            if (dialog != null)
            {
                var tip = NewPlayerTip(dialog);
                if (tip != null) { CloseTip(tip); return true; }
                var widget = dialog.GetComponent<Hearthstone.UI.Widget>();
                if (widget != null) { Log.Info("popup: dismissed " + dialog.GetType().Name); widget.TriggerEvent("CODE_DISMISS"); }
                if (dialog.IsShown()) { Log.Info("popup: hidden " + dialog.GetType().Name); dialog.Hide(); }
                return true;
            }
            var soundOptions = Root.GetComponentInParent<SoundOptionsMenu>() ?? Root.GetComponentInChildren<SoundOptionsMenu>();
            if (soundOptions != null && soundOptions.IsShown())
            {
                Generic.CancelOptionsOpen();
                Log.Info("popup: hidden SoundOptionsMenu");
                soundOptions.Hide();
                return true;
            }
            var options = Root.GetComponentInParent<OptionsMenu>() ?? Root.GetComponentInChildren<OptionsMenu>();
            if (options != null && options.IsShown())
            {
                Generic.CancelOptionsOpen();
                Log.Info("popup: hidden OptionsMenu");
                options.Hide(true);
                return true;
            }
            var buttonList = Root.GetComponentInParent<ButtonListMenu>() ?? Root.GetComponentInChildren<ButtonListMenu>();
            if (buttonList != null && buttonList.IsShown())
            {
                Log.Info("popup: hidden " + buttonList.GetType().Name);
                buttonList.Hide();
                return true;
            }
            // Popups owned by PopupDisplayManager must be closed through their own Hide/Close methods
            // so their OnHidden callbacks clear PopupDisplayManager.s_isShowing (otherwise Box.OnButtonPressed
            // silently ignores all main-menu button clicks for the rest of the session).
            var rewardScroll = Root.GetComponentInParent<Hearthstone.Progression.RewardScroll>() ?? Root.GetComponentInChildren<Hearthstone.Progression.RewardScroll>();
            if (rewardScroll != null)
            {
                Log.Info("popup: hidden RewardScroll");
                rewardScroll.Hide(false);
                return true;
            }
            var questToast = Root.GetComponentInParent<QuestToast>() ?? Root.GetComponentInChildren<QuestToast>();
            if (questToast != null)
            {
                Log.Info("popup: closed QuestToast");
                questToast.CloseQuestToast();
                return true;
            }
            var spjToast = Root.GetComponentInParent<SpjMissionToast>() ?? Root.GetComponentInChildren<SpjMissionToast>();
            if (spjToast != null)
            {
                Log.Info("popup: hidden SpjMissionToast");
                SpjMissionToast.HideSpjMissionToast();
                return true;
            }
            var eventEnded = Root.GetComponentInParent<EventEndedPopup>() ?? Root.GetComponentInChildren<EventEndedPopup>();
            if (eventEnded != null)
            {
                Log.Info("popup: hidden EventEndedPopup");
                eventEnded.Hide();
                return true;
            }
            var seasonRoll = Root.GetComponentInParent<RewardTrackSeasonRoll>() ?? Root.GetComponentInChildren<RewardTrackSeasonRoll>();
            if (seasonRoll != null)
            {
                Log.Info("popup: hidden RewardTrackSeasonRoll");
                seasonRoll.Hide();
                return true;
            }
            var chooseOne = Root.GetComponentInParent<RewardListChooseOneItemPopup>() ?? Root.GetComponentInChildren<RewardListChooseOneItemPopup>();
            if (chooseOne != null)
            {
                Log.Info("popup: hidden RewardListChooseOneItemPopup");
                chooseOne.Hide();
                return true;
            }
            if (Root.GetComponent<PopupRoot>() != null)
            {
                if (Root.name != "ClosedEnvelopeParent")
                {
                    var interactives = Items().FindAll(b => b.Target is PegUIElement || b.Target is Hearthstone.UI.Clickable);
                    if (interactives.Count == 1)
                    {
                        Log.Info("popup: closed by single clickable " + interactives[0].Label);
                        interactives[0].Click();
                        return true;
                    }
                }
                Log.Info("popup: dismissed through PopupRoot " + Root.name);
                if (Root.name == "ClosedEnvelopeParent") Journal.MarkEventSeen(Root);
                Generic.RememberDismissedPopup(Root);
                try { var ctx = UIContext.GetRoot(); if (ctx != null) ctx.DismissPopup(Root); } catch (Exception e) { Log.Error(e); }
                Root.SetActive(false);
                return true;
            }
            return false;
        }

        // The new player's tip popups (NPPG_ prefabs): the deck styles popup in front of the deck
        // picker (Aggro: Hunter, Control: Mage) and the reward track tip after the second match.
        // Their OK is a widget event whose hide animation then calls Hide(); their Show() does not
        // call the base one, so IsShown() is false. The button press did not reach the widget and
        // CODE_DISMISS is not their event, so they never closed. The OK event, then Hide() if the
        // popup is still there (Hide() tells the popup manager it is done).
        static BasicPopup NewPlayerTip(DialogBase dialog)
        {
            if (dialog is DeckArchetypesIntroPopup || dialog is RewardTrackInfographic) return (BasicPopup)dialog;
            var popup = dialog as BasicPopup;
            if (popup == null) return null;
            for (var t = popup.transform; t != null; t = t.parent)
                if (t.name.StartsWith("NPPG_")) return popup;
            return null;
        }

        static void CloseTip(BasicPopup popup)
        {
            Log.Info("popup: tip OK " + popup.GetType().Name);
            var widget = popup.GetComponent<Hearthstone.UI.Widget>();
            try { if (widget != null) widget.TriggerEvent("OKAY_CLICKED"); } catch (Exception e) { Log.Error(e); }
            Core.Jobs.Run(HideTip(popup));
        }

        static System.Collections.IEnumerator HideTip(BasicPopup popup)
        {
            yield return new WaitForSecondsRealtime(1.5f);
            if (popup == null || !popup || !popup.gameObject.activeInHierarchy) yield break;
            Log.Info("popup: tip hidden " + popup.GetType().Name);
            try { popup.Hide(); } catch (Exception e) { Log.Error(e); }
        }

        ScrollbarControl CurrentSlider()
        {
            if (m_menu == null || m_menu.Count == 0) return null;
            var slider = m_menu.KeyAt(m_menu.Index) as ScrollbarControl;
            return slider != null && slider && slider.gameObject.activeInHierarchy ? slider : null;
        }

        void BeginSliderAdjust(ScrollbarControl slider)
        {
            if (slider == null || !slider || !slider.gameObject.activeInHierarchy) return;
            m_adjustingSlider = slider;
            Say(Speech.S(K.OPTIONS_MENU_ADJUST_VOLUME), true);
        }

        void AdjustSlider(ScrollbarControl slider, int delta)
        {
            if (slider == null || !slider || !slider.gameObject.activeInHierarchy) return;
            int current = SliderPercent(slider);
            int next = Mathf.Clamp(current + delta, 0, 100);
            if (next != current)
            {
                slider.SetValue(next / 100f);
                try { var onUpdate = slider.GetUpdateHandler(); if (onUpdate != null) onUpdate(slider.GetValue()); } catch (Exception e) { Log.Error(e); }
                try { var onFinish = slider.GetFinishHandler(); if (onFinish != null) onFinish(); } catch (Exception e) { Log.Error(e); }
                Log.Info("slider: " + slider.name + " -> " + next);
            }
            Say(next.ToString(), true);
        }

        internal override bool HandleKey()
        {
            if (m_adjustingSlider != null && (!m_adjustingSlider || !m_adjustingSlider.gameObject.activeInHierarchy))
                m_adjustingSlider = null;
            if (m_adjustingSlider != null)
            {
                if (Keys.Left.Pressed) { AdjustSlider(m_adjustingSlider, -10); return true; }
                if (Keys.Right.Pressed) { AdjustSlider(m_adjustingSlider, 10); return true; }
                if (Keys.ShiftLeft.Pressed) { AdjustSlider(m_adjustingSlider, -1); return true; }
                if (Keys.ShiftRight.Pressed) { AdjustSlider(m_adjustingSlider, 1); return true; }
                if (Keys.ShiftUp.Pressed) { if (m_menu != null) m_menu.ReadCurrent(); return true; }
                if (Keys.Enter.Pressed || Keys.Space.Pressed || Keys.Back.Pressed || Keys.Escape.Pressed)
                {
                    m_adjustingSlider = null;
                    if (m_menu != null) m_menu.ReadCurrent();
                    return true;
                }
                if (Keys.Up.Pressed || Keys.Down.Pressed || Keys.Tab.Pressed || Keys.ShiftTab.Pressed || Keys.Home.Pressed || Keys.End.Pressed)
                    m_adjustingSlider = null;
            }
            else
            {
                var slider = CurrentSlider();
                if (slider != null)
                {
                    if (Keys.Left.Pressed) { AdjustSlider(slider, -10); return true; }
                    if (Keys.Right.Pressed) { AdjustSlider(slider, 10); return true; }
                    if (Keys.ShiftLeft.Pressed) { AdjustSlider(slider, -1); return true; }
                    if (Keys.ShiftRight.Pressed) { AdjustSlider(slider, 1); return true; }
                }
            }
            return m_menu != null && m_menu.HandleKey();
        }

        internal override string Help()
        {
            if (m_adjustingSlider != null && m_adjustingSlider && m_adjustingSlider.gameObject.activeInHierarchy)
                return Speech.S(K.OPTIONS_MENU_ADJUST_VOLUME) + ". " + Speech.S(K.PRESS_KEY_ONCE_DONE, Keys.Enter.Name);
            if (m_menu == null) return "";
            if (CurrentSlider() != null)
                return m_menu.Help() + ". " + Speech.S(K.OPTIONS_MENU_ADJUST_VOLUME);
            return m_menu.Help();
        }

        internal override void Read()
        {
            m_adjustingSlider = null;
            if (m_menu != null) m_menu.StartReading();
        }
    }
}
