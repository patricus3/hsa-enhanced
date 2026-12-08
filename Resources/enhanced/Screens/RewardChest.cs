using System;
using System.Collections.Generic;
using HSAEnhanced.Core;
using UnityEngine;

namespace HSAEnhanced
{
    // A reward chest (Mercenaries, Tavern Brawl, a league promotion, quest rewards) and the reward
    // boxes it opens into, wherever the game shows them:
    //   the chest: its banner, Open (as a click on the chest does)
    //   the boxes: each box still closed (Enter opens it and says what was in it), what the opened
    //     ones gave, Next (bonus rewards) and Done once the game shows them
    static class RewardChest
    {
        static RewardChestUI s_ui;
        static bool s_claimed;

        internal static ChestRewardDisplay Chest()
        {
            foreach (var c in UnityEngine.Object.FindObjectsByType<ChestRewardDisplay>(FindObjectsSortMode.None))
                if (c != null && c.gameObject.activeInHierarchy && c.m_rewardChest != null && c.m_rewardChest.gameObject.activeInHierarchy) return c;
            return null;
        }

        internal static RewardBoxesDisplay Boxes()
        {
            foreach (var b in UnityEngine.Object.FindObjectsByType<RewardBoxesDisplay>(FindObjectsSortMode.None))
                if (b != null && b.gameObject.activeInHierarchy && !b.IsClosing && Started(b)) return b;
            return null;
        }

        // the game has put its boxes (or the rewards they gave) out: before that the display is only
        // loaded, with its box templates hidden (Arena loads it before its chest is claimed)
        static bool Started(RewardBoxesDisplay b)
        {
            var objects = Ref.Get<GameObject[]>(b, "m_RewardObjects");
            if (objects != null && objects.Length > 0) return true;
            return Packages(b).Count > 0;
        }

        // the boxes the game put out (not its templates)
        internal static List<RewardPackage> Packages(RewardBoxesDisplay b)
        {
            var list = new List<RewardPackage>();
            var made = Ref.Get<List<GameObject>>(b, "m_rewardPackageInstances");
            if (made == null) return list;
            foreach (var go in made)
            {
                var p = go == null || !go.activeInHierarchy ? null : go.GetComponent<RewardPackage>();
                if (p != null && p.enabled) list.Add(p);
            }
            list.Sort((x, y) => x.m_RewardIndex.CompareTo(y.m_RewardIndex));
            return list;
        }

        // a single reward on show (a pack, gold, a card, a card back...): it waits for a click.
        // Rewards nested inside a QuestToast (e.g. DeckReward in QuestToast/RootObject/RewardBone)
        // are owned and dismissed by QuestToast's own ClickCatcher via PanelUI, not by RewardChestUI.
        internal static Reward Single()
        {
            foreach (var r in UnityEngine.Object.FindObjectsByType<Reward>(FindObjectsSortMode.None))
                if (r != null && r.gameObject.activeInHierarchy && r.IsShown && r.GetComponentInParent<QuestToast>() == null) return r;
            return null;
        }

        internal static bool Shown { get { return Boxes() != null || Single() != null || Chest() != null; } }

        internal static void Tick()
        {
            if (!s_claimed)
            {
                s_claimed = true;
                Generic.Claims.Add(go => Shown && (go.GetComponentInChildren<ChestRewardDisplay>(true) != null || go.GetComponentInParent<ChestRewardDisplay>() != null
                    || go.GetComponentInChildren<RewardBoxesDisplay>(true) != null || go.GetComponentInParent<RewardBoxesDisplay>() != null
                    || (go.GetComponent<QuestToast>() == null && go.GetComponentInParent<QuestToast>() == null
                        && (go.GetComponentInChildren<Reward>(true) != null || go.GetComponentInParent<Reward>() != null))));
            }
            bool shown = Shown;
            if (s_ui != null && !shown) { var old = s_ui; s_ui = null; Focus.Pop(old); }
            if (s_ui == null && shown)
            {
                var ui = new RewardChestUI();
                if (ui.Refresh(true)) { s_ui = ui; Focus.Push(ui); ui.Read(); }
            }
            if (s_ui != null) s_ui.Refresh(false);
        }
    }

    class RewardChestUI : Core.Screen
    {
        Menu m_menu;
        string m_key, m_signature;
        float m_next;
        float m_openingUntil;

        internal override bool Alive { get { return RewardChest.Shown; } }

        static string A(string key, params object[] args) { return Speech.S("ACCESSIBILITY_" + key, args); }

        static string Describe(RewardData r)
        {
            try { return Str.Join(RewardText.Describe(r).ToArray()); } catch { return ""; }
        }

        internal bool Refresh(bool now)
        {
            if (!now && Time.unscaledTime < m_next) return m_menu != null;
            m_next = Time.unscaledTime + 0.4f;
            string key, title; var items = new List<GameButton>();
            if (!Build(out key, out title, items)) return m_menu != null;
            var sig = key + "\n" + title + "\n" + string.Join("\n", items.ConvertAll(b => b.Label).ToArray());
            bool newStep = key != m_key;
            if (!newStep && sig == m_signature) return true;
            var at = m_menu == null || newStep ? 0 : m_menu.Index;
            // Backspace: the way on the screen offers (Continue, Done / Next, Open)
            GameButton way = null;
            foreach (var b in items) if (b.Way) way = b;
            // reward boxes still closed and no Done yet: Back opens the next one
            if (way == null) foreach (var b in items) if (b.Target is RewardPackage) { way = b; break; }
            var menu = new Menu(this, title, way == null ? (Action)(() => Say(Str.Unavailable)) : () => { Log.Info("rewards: back = " + way.Label); way.Click(); });
            foreach (var b in items) { var click = b.Click; menu.AddOption(b.Label, () => click()); }
            menu.Index = Math.Max(0, Math.Min(at, items.Count - 1));
            m_menu = menu;
            m_signature = sig;
            m_key = key;
            if (newStep)
            {
                Log.Info("rewards: " + key + " '" + title + "': " + GameButton.Describe(items));
                if (Focused) m_menu.StartReading();
            }
            return true;
        }

        bool Build(out string key, out string title, List<GameButton> items)
        {
            key = null; title = "";
            var boxes = RewardChest.Boxes();
            if (boxes != null) return BoxItems(boxes, ref key, ref title, items);
            var single = RewardChest.Single();
            if (single != null) return SingleItems(single, ref key, ref title, items);
            var chest = RewardChest.Chest();
            if (chest == null) return false;
            key = "chest";
            title = chest.m_bannerUberText != null && chest.m_bannerUberText.gameObject.activeInHierarchy ? Str.Clean(Ui.ShownText(chest.m_bannerUberText.Text)) : "";
            if (string.IsNullOrEmpty(title)) title = A("UI_REWARD_TYPE_REWARD_PACKAGE");
            var desc = chest.m_descText == null || !chest.m_descText.activeInHierarchy ? null : chest.m_descText.GetComponent<UberText>();
            if (desc != null) { var t = Str.Clean(Ui.ShownText(desc.Text)); if (!string.IsNullOrEmpty(t)) items.Add(new GameButton { Target = chest, Label = t, Click = () => Say(t) }); }
            var c = chest;
            items.Add(new GameButton { Target = chest.m_rewardChest, Way = true, Label = Str.Word("GLUE_LOADINGSCREEN_OPEN_APP_STORE"), Click = () =>
            {
                if (Time.unscaledTime < m_openingUntil) return;
                if (c.m_rewardChest == null || !c.m_rewardChest.IsEnabled()) { Say(Str.Unavailable); return; }
                m_openingUntil = Time.unscaledTime + 1.5f;
                Log.Info("rewards: open the chest");
                Core.Click.Peg(c.m_rewardChest);
            } });
            return true;
        }

        bool BoxItems(RewardBoxesDisplay boxes, ref string key, ref string title, List<GameButton> items)
        {
            m_openingUntil = 0f;
            var rewards = (Ref.Invoke(boxes, "get_CurrentPageRewards") as List<RewardData>)
                ?? Ref.Get<List<RewardData>>(boxes, "m_rewards")
                ?? new List<RewardData>();
            var packages = RewardChest.Packages(boxes);
            int page = Ref.Get<int>(boxes, "m_currentPageNum");
            bool bonus = Ref.Get<bool>(boxes, "m_showingBonusRewards");
            key = "boxes:" + page + ":" + bonus;
            title = A("UI_REWARD_TYPE_REWARD_PACKAGE");
            // a reward is opened once the game shows its reward object
            var shownObjects = Ref.Get<GameObject[]>(boxes, "m_RewardObjects");
            Func<int, bool> opened = i => shownObjects != null && i >= 0 && i < shownObjects.Length && shownObjects[i] != null && shownObjects[i].activeInHierarchy;
            for (int i = 0; i < packages.Count; i++)
            {
                var p = packages[i];
                int n = p.m_RewardIndex + 1;
                items.Add(new GameButton { Target = p, Label = Str.Words(A("UI_REWARD_TYPE_REWARD_PACKAGE"), n.ToString()), Click = () =>
                {
                    Log.Info("rewards: open box " + p.m_RewardIndex);
                    Core.Click.Peg(p);
                    var r = p.m_RewardIndex >= 0 && p.m_RewardIndex < rewards.Count ? rewards[p.m_RewardIndex] : null;
                    if (r != null) Say(Describe(r));
                } });
            }
            // what the opened boxes gave
            for (int i = 0; i < rewards.Count; i++)
            {
                if (!opened(i) || rewards[i] == null) continue;
                var text = Describe(rewards[i]);
                if (!string.IsNullOrEmpty(text)) items.Add(new GameButton { Target = boxes, Label = text, Click = () => Say(text) });
            }
            if (Ref.Get<bool>(boxes, "m_doneButtonFinishedShown"))
            {
                foreach (var b in new[] { boxes.m_BonusLootNextButton, boxes.m_DoneButton })
                {
                    if (b == null || !b.gameObject.activeInHierarchy) continue;
                    var button = b;
                    var label = Str.Clean(Ui.LabelOf(button));
                    if (string.IsNullOrEmpty(label)) label = Str.Word(button == boxes.m_DoneButton ? "GLOBAL_DONE" : "GLOBAL_BUTTON_NEXT");
                    items.Add(new GameButton { Target = button, Way = true, Label = label, Click = () => { Log.Info("rewards: " + label); Core.Click.Peg(button); } });
                }
            }
            return true;
        }

        // one reward: its banner (headline, details, where it came from), what it is, Continue
        bool SingleItems(Reward reward, ref string key, ref string title, List<GameButton> items)
        {
            key = "reward:" + reward.GetInstanceID();
            var banner = reward.m_rewardBanner;
            string head = null, details = null, source = null;
            if (banner != null && banner.gameObject.activeInHierarchy)
            {
                head = Str.Clean(Ui.ShownText(banner.HeadlineText));
                details = Str.Clean(Ui.ShownText(banner.DetailsText));
                if (banner.m_sourceText != null && banner.m_sourceText.gameObject.activeInHierarchy) source = Str.Clean(Ui.ShownText(banner.SourceText));
            }
            var what = reward.Data == null ? null : Describe(reward.Data);
            title = !string.IsNullOrEmpty(head) ? head : what ?? "";
            var r = reward;
            Action accept = () =>
            {
                if (Time.unscaledTime < m_openingUntil) return;
                Log.Info("rewards: continue past " + r.name);
                // after a match the end screen shows the reward and listens for its own continue
                // click (the reward's catcher has no listener there): click the end screen instead
                var end = EndGameScreen.Get();
                if (end != null && Ref.Get<Reward>(end, "m_currentlyShowingReward") == r
                    && end.m_hitbox != null && end.m_hitbox.gameObject.activeInHierarchy)
                {
                    if (end.IsPlayingBlockingAnim())
                    {
                        m_openingUntil = Time.unscaledTime + 1.5f;
                        Log.Info("rewards: waiting for end screen blocking anim to continue");
                        Jobs.Run(ContinueEndScreenWhenReady(end, r));
                        return;
                    }
                    Log.Info("rewards: continue the end screen");
                    Core.Click.Peg(end.m_hitbox);
                    return;
                }
                // if this reward is mounted inside a QuestToast, dismiss the toast's click catcher
                var toast = r.GetComponentInParent<QuestToast>();
                if (toast != null && toast.m_clickCatcher != null && toast.m_clickCatcher.gameObject.activeInHierarchy)
                {
                    Log.Info("rewards: dismiss QuestToast for " + r.name);
                    Core.Click.Peg(toast.m_clickCatcher);
                    return;
                }
                // Reward's click catcher forwards RELEASE to this listener dispatcher.
                // Calling the dispatcher directly avoids a no-op when the catcher exists
                // but is not accepting Peg input (seen on earned card-back rewards).
                if (Ref.Call(r, "OnClickReleased", new object[] { null })) return;
                if (r.m_clickCatcher != null && r.m_clickCatcher.gameObject.activeInHierarchy) Core.Click.Peg(r.m_clickCatcher);
                else Core.Click.Mouse(r.gameObject);
            };
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(title)) seen.Add(title);
            foreach (var t in new[] { what, details, source })
            {
                if (string.IsNullOrEmpty(t) || !seen.Add(t)) continue;
                items.Add(new GameButton { Target = reward, Label = t, Click = accept });
            }
            items.Add(new GameButton { Target = reward, Way = true, Label = Str.Word("GLOBAL_CONTINUE"), Click = accept });
            return true;
        }

        System.Collections.IEnumerator ContinueEndScreenWhenReady(EndGameScreen end, Reward r)
        {
            float until = Time.unscaledTime + 1.5f;
            while (Time.unscaledTime < until && end != null && r != null && r.gameObject.activeInHierarchy
                && Ref.Get<Reward>(end, "m_currentlyShowingReward") == r && end.IsPlayingBlockingAnim())
                yield return null;
            m_openingUntil = 0f;
            if (end != null && r != null && r.gameObject.activeInHierarchy
                && Ref.Get<Reward>(end, "m_currentlyShowingReward") == r
                && end.m_hitbox != null && end.m_hitbox.gameObject.activeInHierarchy)
            {
                Log.Info("rewards: continue the end screen (after blocking anim)");
                Core.Click.Peg(end.m_hitbox);
            }
        }

        internal override bool HandleKey() { return m_menu != null && m_menu.HandleKey(); }

        internal override string Help() { return m_menu == null ? "" : m_menu.Help(); }

        internal override void Read() { if (m_menu != null) m_menu.StartReading(); }
    }
}
