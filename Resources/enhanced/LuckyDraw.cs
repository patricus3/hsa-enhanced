using System;
using System.Collections.Generic;
using System.Text;
using Hearthstone.DataModels;
using Hearthstone.UI;
using UnityEngine;

namespace HSAEnhanced
{
    // Lives on the LuckyDrawDisplay object (the Darkmoon Faire Treasures and other lucky draws):
    // sets the accessible screen once the draw's widget is up and goes away with the scene.
    class LuckyDrawWatcher : MonoBehaviour
    {
        internal static int Active;     // the fallback menu leaves the lucky draw scene to us
        internal LuckyDrawDisplay Display;
        AccessibleLuckyDraw m_screen;
        float m_next;

        void OnEnable() { Active++; }
        void OnDisable() { Active--; }

        void Update()
        {
            if (Time.unscaledTime < m_next) return;
            m_next = Time.unscaledTime + 0.5f;
            try
            {
                if (m_screen == null)
                {
                    var widget = Ref.Get<LuckyDrawWidget>(Display, "m_luckyDrawWidget");
                    if (widget == null || !widget.isActiveAndEnabled || AccessibleLuckyDraw.Model(widget) == null) return;
                    m_screen = new AccessibleLuckyDraw(widget);
                    Core.Focus.SetScreen(m_screen);
                }
                m_screen.Poll();
            }
            catch (Exception e) { Log.Error(e); enabled = false; }
        }

        void OnDestroy()
        {
            if (m_screen != null) Core.Focus.Pop(m_screen);
        }
    }

    // The draw from its data model: what it is, time left, the draw with its price, the rewards
    class AccessibleLuckyDraw : Core.Screen
    {
        readonly LuckyDrawWidget m_widget;
        Core.Menu m_menu;
        string m_signature;

        internal AccessibleLuckyDraw(LuckyDrawWidget widget) { m_widget = widget; Build(); }

        internal static LuckyDrawDataModel Model(LuckyDrawWidget w)
        {
            var widget = Ref.Get<Widget>(w, "m_widget");
            return widget == null ? null : widget.GetDataModel<LuckyDrawDataModel>();
        }

        void Build()
        {
            var keep = m_menu == null ? 0 : m_menu.Index;
            var dm = Model(m_widget);
            m_menu = new Core.Menu(this, dm == null ? "" : Str.Clean(dm.Name), Close);
            if (dm != null)
            {
                if (dm.IsClosed) m_menu.AddOption(Str.Clean(dm.ClosedReason), () => Output(Str.Clean(dm.ClosedReason)));
                else if (!dm.IsAllRewardsOwned)
                    m_menu.AddOption(() => Str.Join(Str.Word("GLUE_LUCKY_DRAW_LEGAL_POPUP_PULL"), Str.Game("GLUE_LUCKY_DRAW_REQUIRED_AMOUNT_SINGLE", PriceText(dm)) ?? PriceText(dm)), Draw);
                Func<string> owned = () =>
                {
                    var m = Model(m_widget);
                    return m == null ? "" : Str.Words(Str.Word("GLUE_LUCKY_COLLECTED"), Str.Of(m.OwnedRewardCount, m.Rewards == null ? 0 : m.Rewards.Count));
                };
                m_menu.AddOption(owned, () => Output(owned()));
                if (!string.IsNullOrEmpty(Str.Clean(dm.TimeLeft)))
                {
                    Func<string> time = () => { var m = Model(m_widget); return m == null ? "" : Str.Clean(m.TimeLeft); };
                    m_menu.AddOption(time, () => Output(time()));
                }
                if (dm.Rewards != null)
                    foreach (var r in dm.Rewards)
                    {
                        var reward = r;
                        if (reward == null) continue;
                        var label = Str.Join(Str.Clean(reward.Name), reward.IsPurchased ? Str.Word("GLUE_LUCKY_COLLECTED") : null);
                        var details = Str.Join(Str.Clean(reward.Name), Str.Clean(reward.Description),
                                               reward.RewardList == null ? null : Str.Clean(reward.RewardList.Description));
                        m_menu.AddOption(label, () => Output(details));
                    }
            }
            m_menu.AddOption(Str.Back, Close);
            m_menu.SetIndex(Math.Min(keep, m_menu.GetNumItems() - 1));
            m_signature = Signature();
        }

        static string PriceText(LuckyDrawDataModel dm)
        {
            var product = dm.NextPullProduct;
            if (product != null && product.Prices != null)
                foreach (var price in product.Prices)
                {
                    if (price == null || string.IsNullOrEmpty(price.DisplayText)) continue;
                    switch (price.Currency)
                    {
                        case CurrencyType.GOLD: return Str.Words(Str.Clean(price.DisplayText), Str.Word("GLUE_SHOP_GOLD"));
                        case CurrencyType.ROW_RUNESTONES:
                        case CurrencyType.CN_RUNESTONES: return Str.Words(Str.Clean(price.DisplayText), Str.Word("GLUE_SHOP_RUNESTONES"));
                        default: return Str.Clean(price.DisplayText);
                    }
                }
            return dm.DrawPrice.ToString();
        }

        // what the draw's own button does: the game's purchase flow (with its confirmation)
        void Draw()
        {
            Log.Info("lucky draw: draw");
            Ref.Call(m_widget, "HandleEvent", "LUCKY_DRAW_BUY_PULL");
        }

        void Close()
        {
            if (!Navigation.GoBack()) Ref.Call(m_widget, "Close");
        }

        string Signature()
        {
            var dm = Model(m_widget);
            if (dm == null) return "";
            var sb = new StringBuilder();
            sb.Append(dm.IsClosed).Append(dm.IsAllRewardsOwned).Append(dm.OwnedRewardCount).Append('|');
            if (dm.Rewards != null) foreach (var r in dm.Rewards) if (r != null) sb.Append(r.Name).Append(r.IsPurchased).Append('|');
            return sb.ToString();
        }

        internal void Poll()
        {
            if (Signature() == m_signature) return;
            Build();
        }

        void Output(string text) { Say(text); }

        internal override bool HandleKey() { return m_menu != null && m_menu.HandleKey(); }

        internal override string Help() { return m_menu == null ? "" : m_menu.GetHelp(); }

        internal override void Read()
        {
            Build();
            m_menu.StartReading();
        }
    }
}
