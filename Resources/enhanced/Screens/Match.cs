using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HSAEnhanced.Core;
using UnityEngine;

namespace HSAEnhanced
{
    // Without Hearthstone Access: the match screen (docs/combat-spec-2-actions.md, our own way).
    // Navigation and card reading are Combat's (part 1). Actions call the game directly, no mouse:
    // - Enter on a card: what the game allows for it now (play, attack, use), or why not;
    //   a minion or location from hand first asks where (Left/Right, Home/End, numbers; Ctrl+Up/Down
    //   for a card that can go to the opponent's side), Enter places it;
    // - target mode: "Choose a target", Tab / zone keys, Enter, Backspace cancels;
    // - Choose One and Discover-type choices: a list (Left/Right, Home/End, Tab), Enter chooses;
    //   Choose One can be cancelled with Backspace; Tab hides / shows a Discover;
    // - mulligan: the starting cards, Space marks (the game's own state is read back), Enter confirms;
    // - E ends the turn (asking first while plays are left, as the setting says), Shift+E at once;
    //   Ctrl+F: the focused minion attacks the enemy hero; Shift+F: every minion that can;
    // - T trades / forges / prepares the focused hand card;
    // - game over: the result; Enter continues on the end screen.
    static class Match
    {
        static MatchUI s_ui;

        internal static Core.Screen Screen { get { return s_ui; } }

        internal static bool InMatch
        {
            get
            {
                var gs = GameState.Get();
                return gs != null && SceneMgr.Get() != null && SceneMgr.Get().GetMode() == SceneMgr.Mode.GAMEPLAY;
            }
        }

        // every frame
        internal static void Tick()
        {
            if (s_ui != null && !s_ui.Alive) s_ui = null;
            if (s_ui == null && InMatch)
            {
                s_ui = new MatchUI();
                Generic.Yield();
                Focus.PushBase(s_ui);
                Log.Info("match: ours");
            }
            if (s_ui != null) s_ui.Tick();
        }

        // the game's error line (not enough mana, ...): spoken
        internal static void GameError(string message)
        {
            if (s_ui != null && !string.IsNullOrEmpty(message)) s_ui.Say(message);
        }
    }

    class MatchUI : Core.Screen
    {
        enum Mode { Browse, Place, Choices, Mulligan, Assemble }

        Mode m_mode;
        Entity m_placing;
        bool m_opposingSide;
        int m_slot;
        List<Card> m_list = new List<Card>();
        int m_at;
        int m_line;
        bool m_confirmEndTurn;
        GameState.ResponseMode? m_lastResponse;
        int m_targetChoice;
        bool m_mulliganSeen, m_gameOverSaid, m_choicesShown, m_rewindBrowsing;
        object m_choiceKey;
        AssembleUIManager m_assembleManager;
        AssembleChoiceParams[] m_assembleChoiceData;
        readonly List<AssemblePartChoice> m_assembleChoices = new List<AssemblePartChoice>();
        int m_assembleAt, m_assembleLine;
        Entity m_assembleTarget;
        string m_assembleTargetName, m_assembleTargetHeader, m_assembleOrigTop, m_assembleOrigBottom;

        static readonly System.Reflection.FieldInfo s_assembleInstanceField =
            typeof(AssembleUIManager).GetField("m_instance", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);

        static AssembleUIManager ActiveAssembleManager()
        {
            // Never call AssembleUIManager.Get(): it lazily instantiates AssembleUI.prefab
            // with uninitialized placeholder text ("ERROR: Card text cannot be parsed for Assemble.").
            if (s_assembleInstanceField == null) return null;
            var inst = s_assembleInstanceField.GetValue(null) as AssembleUIManager;
            return inst == null ? null : inst;
        }

        static bool AssembleAlive(AssembleUIManager manager)
        {
            return manager != null
                && !Ref.Get<bool>(manager, "m_isPerformingOutroSequence")
                && !Ref.Get<bool>(manager, "m_choicesConcealed");
        }

        sealed class AssemblePartChoice
        {
            internal string CardName, PartText;
            internal bool IsTop;
            internal UIBButton Button;
            internal Entity Entity;
        }

        internal override bool Alive { get { return Match.InMatch; } }

        static GameState GS { get { return GameState.Get(); } }

        #region Every frame: what the game is doing
        internal void Tick()
        {
            var gs = GS;
            if (gs == null) return;
            if (gs.IsGameOver()) { GameOver(); return; }
            if (BgPlay.Active)
            {
                BgPlay.Tick(this);
                if (gs.IsMulliganPhase()) return;
            }

            var assemble = ActiveAssembleManager();
            if (AssembleAlive(assemble) && Ref.Get<bool>(assemble, "m_isShowingAssembleUI"))
            {
                var choices = Ref.Get<AssembleChoiceParams[]>(assemble, "m_assembleCardProperties");
                if (m_mode != Mode.Assemble || !ReferenceEquals(m_assembleManager, assemble) || !ReferenceEquals(m_assembleChoiceData, choices))
                    BeginAssemble(assemble, choices);
                return;
            }
            if (m_mode == Mode.Assemble)
            {
                m_mode = Mode.Browse;
                m_assembleManager = null;
                m_assembleChoiceData = null;
                m_assembleTarget = null;
                m_assembleChoices.Clear();
            }

            // the mulligan
            var ccm = ChoiceCardMgr.Get();
            if (gs.IsMulliganPhase() && MulliganCards() != null && (ccm == null || !ccm.IsFriendlyShown()))
            {
                if (!m_mulliganSeen && MulliganReady())
                {
                    m_mulliganSeen = true;
                    m_mode = Mode.Mulligan;
                    m_list = new List<Card>(MulliganCards());
                    m_at = 0; m_line = 0;
                    Say(Str.Join(Str.Word("GAMEPLAY_MULLIGAN_STARTING_HAND"), Str.Word("GAMEPLAY_MULLIGAN_SUBTITLE")));
                    ReadListItem();
                }
                return;
            }
            if (m_mode == Mode.Mulligan) { m_mode = Mode.Browse; m_list.Clear(); }

            // Choose One / Discover: a list of the cards the game shows
            var cards = ChoiceCardMgr.Get() == null ? null : ChoiceCardMgr.Get().GetFriendlyCards();
            // a Rewind choice is two buttons (Rewind / Keep) instead of cards on show: a choice all the same
            bool shown = cards != null && cards.Count > 0 && (ChoiceCardMgr.Get().IsFriendlyShown() || RewindUIManager.IsShowingRewindUI);
            // a Choose One option that needs a target (Wrath...): the game keeps its choice until the
            // target is chosen, but the cards are gone and the target is what is asked
            var targeting = gs.GetResponseMode() == GameState.ResponseMode.OPTION_TARGET || gs.GetResponseMode() == GameState.ResponseMode.OPTION_REVERSE_TARGET;
            if (shown && targeting && ChoiceCardMgr.Get().HasSubOption()) shown = false;
            if (shown && (!m_choicesShown || !Equals(m_choiceKey, cards[0])))
            {
                m_choicesShown = true;
                m_choiceKey = cards[0];
                m_mode = Mode.Choices;
                m_rewindBrowsing = false;
                m_list = new List<Card>(cards);
                m_at = 0; m_line = 0;
                Say(RewindUIManager.IsShowingRewindUI ? Speech.S("ACCESSIBILITY_GAMEPLAY_QUERY_REWIND") : gs.IsInSubOptionMode() ? Str.Word("GAMEPLAY_CHOOSE_ONE") : ChoiceTitle());
                bool reroll = AddReroll();
                ReadListItem();
                if (reroll) SayRerollHelp();
            }
            else if (shown && m_mode == Mode.Choices && AddReroll()) SayRerollHelp();
            else if (!shown && m_choicesShown)
            {
                m_choicesShown = false;
                m_choiceKey = null;
                m_rewindBrowsing = false;
                if (m_mode == Mode.Choices) m_mode = Mode.Browse;
                if (gs.IsInChoiceMode() && !gs.IsInSubOptionMode() && !Combat.ChoosingTarget(gs)) Say(Speech.S(K.GAMEPLAY_CHOICES_HIDDEN));
            }

            // a target to choose (an attack, a battlecry, a spell)
            var response = gs.GetResponseMode();
            if (response != m_lastResponse)
            {
                if ((response == GameState.ResponseMode.OPTION_TARGET || response == GameState.ResponseMode.OPTION_REVERSE_TARGET) && m_mode != Mode.Choices && !m_attackingFace)
                    Say(Speech.S(K.GAMEPLAY_CHOOSE_TARGET));
                m_lastResponse = response;
            }
            // a target the server asks for as a choice (C'Thun's Glare...): the mode stays CHOICE
            int targetChoice = Combat.ChoosingTarget(gs) ? gs.GetFriendlyEntityChoices().ID : 0;
            if (targetChoice != m_targetChoice)
            {
                m_targetChoice = targetChoice;
                if (targetChoice != 0)
                {
                    Log.Info("match: target choice " + targetChoice);
                    Say(Speech.S(K.GAMEPLAY_CHOOSE_TARGET));
                }
            }
            if (m_mode == Mode.Place && (m_placing == null || !gs.IsInMainOptionMode() || m_placing.GetZone() != TAG_ZONE.HAND)) m_mode = Mode.Browse;
            if (m_confirmEndTurn && !gs.IsInMainOptionMode()) m_confirmEndTurn = false;
        }

        void GameOver()
        {
            if (m_gameOverSaid) { return; }
            m_gameOverSaid = true;
            var me = GS.GetFriendlySidePlayer();
            var state = me == null ? TAG_PLAYSTATE.INVALID : (TAG_PLAYSTATE)me.GetTag(GAME_TAG.PLAYSTATE);
            string key = state == TAG_PLAYSTATE.WON ? K.GAMEPLAY_GAME_OVER_WON
                       : state == TAG_PLAYSTATE.LOST || state == TAG_PLAYSTATE.CONCEDED ? K.GAMEPLAY_GAME_OVER_LOST
                       : state == TAG_PLAYSTATE.TIED ? K.GAMEPLAY_GAME_OVER_TIED : K.GAMEPLAY_GAME_OVER_GENERIC;
            Log.Info("match: game over " + state);
            Say(Speech.S(key));
        }
        #endregion

        #region Keys
        internal override bool HandleKey()
        {
            if (!Input.anyKeyDown) return false;
            var gs = GS;
            if (gs == null) return false;
            if (Bind.SEE_HISTORY.Pressed) { HistoryLog.Open(); return true; }
            // I: the keywords of the card looked at (a choice or mulligan card in those lists)
            if (Bind.READ_TOOLTIP.Pressed && m_mode != Mode.Assemble && !(BgPlay.Active && gs.IsMulliganPhase()))
            {
                var looked = ((m_mode == Mode.Choices && !m_rewindBrowsing) || m_mode == Mode.Mulligan) && m_at >= 0 && m_at < m_list.Count ? m_list[m_at] : Combat.FocusedCard;
                var e = looked == null ? null : looked.GetEntity();
                if (e != null) CombatCards.SayKeywords(e);
                return true;
            }

            // the end screen: Enter goes on
            var end = EndGameScreen.Get();
            if (gs.IsGameOver() || (end != null && end.m_hitbox != null && end.m_hitbox.gameObject.activeInHierarchy))
            {
                if (Keys.Enter.Pressed && end != null && end.m_hitbox != null && end.m_hitbox.gameObject.activeInHierarchy) { Log.Info("match: continue"); Core.Click.Peg(end.m_hitbox); return true; }
                return Combat.StatusKeys(this);
            }
            if (m_mode == Mode.Assemble) return AssembleKeys();
            if (BgPlay.Active && m_mode != Mode.Choices && m_mode != Mode.Place && BgPlay.HandleKey(this)) return true;
            if (Is2v2 && Bind.BATTLEGROUNDS_DUOS_SWITCH_TO_TEAMMATES_BOARD.Pressed) { ToggleTeammateBoard(); return true; }
            if (m_mode == Mode.Mulligan) return MulliganKeys();
            // Z: the pet and the board's clickable decorations
            if (Core.Key.Of(KeyCode.Z).Pressed) { BoardObjects.Open(); return true; }
            if (m_mode == Mode.Choices && ChoiceKeys()) return true;
            if (m_mode == Mode.Place) return PlaceKeys();

            // E in the opponent's turn (also right after yours ended, while the game still finishes it):
            // "Opponent's turn", never the end-turn question
            if ((Bind.END_TURN.Pressed || Bind.FORCE_END_TURN.Pressed) && OpponentsTurn(gs))
            {
                m_confirmEndTurn = false;
                Say(Speech.S(K.GAMEPLAY_OPPONENT_TURN));
                return true;
            }

            // the end-turn question: Enter or E ends the turn, any other key cancels it (and does nothing else)
            if (m_confirmEndTurn)
            {
                m_confirmEndTurn = false;
                if (Keys.Enter.Pressed || Bind.END_TURN.Pressed) { EndTurn(); return true; }
                return true;
            }

            bool choiceTarget = Combat.ChoosingTarget(gs);
            if (m_mode == Mode.Browse && Keys.Tab.Pressed)
            {
                var hiddenAssemble = ActiveAssembleManager();
                if (AssembleAlive(hiddenAssemble) && !Ref.Get<bool>(hiddenAssemble, "m_isShowingAssembleUI"))
                {
                    var hideBtn = Ref.Get<UIBButton>(hiddenAssemble, "m_hideAssembleChoiceButton");
                    if (hideBtn != null && hideBtn.gameObject.activeInHierarchy) { Core.Click.Peg(hideBtn); return true; }
                }
            }
            if (m_mode == Mode.Browse && gs.IsInChoiceMode() && !gs.IsInSubOptionMode() && !choiceTarget && Keys.Tab.Pressed)
            {
                var mgr = ChoiceCardMgr.Get();
                var toggle = mgr == null ? null : mgr.GetToggleButton();
                if (toggle != null && toggle.gameObject.activeInHierarchy) { Core.Click.Peg(toggle); return true; }
            }
            bool target = gs.IsInTargetMode() || gs.GetResponseMode() == GameState.ResponseMode.OPTION_TARGET
                || gs.GetResponseMode() == GameState.ResponseMode.OPTION_REVERSE_TARGET || choiceTarget;
            // the shared combat handlers were written as Hearthstone Access hooks ("true": skip HSA's
            // handler), so they claim every key: each gets only the keys it handles
            if (ZoneKey())
            {
                if (m_mode == Mode.Choices && RewindUIManager.IsShowingRewindUI) m_rewindBrowsing = true;
                if (Combat.ZoneKeys(this, target && !gs.CanTargetCardsInHand())) return true;
            }
            if (MoveKey() && Combat.ZoneMove(this)) return true;
            if ((Bind.READ_NEXT_VALID_ITEM.Pressed || Bind.READ_PREV_VALID_ITEM.Pressed) && Combat.ValidItems(this)) return true;
            if (LineKey() && Combat.CardLines(this)) return true;
            if (Combat.StatusKeys(this)) return true;

            if (target || gs.IsInSubOptionMode())
            {
                if (Keys.Enter.Pressed) { Combat.ConfirmTarget(this, true); return true; }
                if (Keys.Back.Pressed) { if (!choiceTarget) Cancel(); return true; }      // a choice cannot be backed out of
                return false;
            }
            if (Keys.Back.Pressed && gs.IsInChoiceMode()) return true;      // a choice cannot be backed out of

            // Space on a hero in play: your hero gives your emotes, the enemy hero its squelch option
            var card = Combat.FocusedCard;
            var entity = card == null ? null : card.GetEntity();
            if (Keys.Space.Pressed && entity != null && entity.IsHero() && entity.GetZone() == TAG_ZONE.PLAY
                && (gs.IsInMainOptionMode() || !gs.IsFriendlySidePlayerTurn()) && !(GameMgr.Get() != null && GameMgr.Get().IsSpectator()))
            {
                if (entity.IsControlledByFriendlySidePlayer()) EmoteUI.Open(); else EnemyEmoteUI.Open();
                return true;
            }

            if (!gs.IsInMainOptionMode()) return false;
            if (ObservingTeammate)
            {
                if (Keys.Enter.Pressed || Bind.END_TURN.Pressed || Bind.FORCE_END_TURN.Pressed
                    || Bind.SEND_MINION_TO_FACE.Pressed || Bind.SEND_ALL_MINIONS_TO_FACE.Pressed
                    || Bind.PERFORM_DECK_ACTION.Pressed || (Is2v2 && Bind.BATTLEGROUNDS_DUOS_PASS_CARD.Pressed))
                { Say(Str.Unavailable); return true; }
                return false;
            }
            if (Is2v2 && Bind.BATTLEGROUNDS_DUOS_PASS_CARD.Pressed) { PassCard(card); return true; }
            if (Keys.Enter.Pressed) { if (card != null) Act(card); return true; }
            if (Bind.FORCE_END_TURN.Pressed) { EndTurn(); return true; }
            if (Bind.END_TURN.Pressed) { AskEndTurn(); return true; }
            if (Bind.SEND_MINION_TO_FACE.Pressed) { MinionToFace(card); return true; }
            if (Bind.SEND_ALL_MINIONS_TO_FACE.Pressed) { AllToFace(); return true; }
            if (Bind.PERFORM_DECK_ACTION.Pressed) { DeckAction(card); return true; }
            return false;
        }

        static bool ZoneKey()
        {
            return Bind.SEE_PLAYER_HAND.Pressed || Bind.SEE_PLAYER_SECRETS.Pressed || Bind.SEE_OPPONENT_SECRETS.Pressed || Bind.SEE_PLAYER_MINIONS.Pressed
                || Bind.SEE_OPPONENT_MINIONS.Pressed || Bind.SEE_OPPONENT_HERO.Pressed || Bind.SEE_PLAYER_HERO.Pressed || Bind.SEE_PLAYER_HERO_POWER.Pressed
                || Bind.SEE_OPPONENT_HERO_POWER.Pressed || Bind.SEE_PLAYER_WEAPON.Pressed || Bind.SEE_OPPONENT_WEAPON.Pressed;
        }

        static bool MoveKey()
        {
            return Bind.READ_NEXT_ITEM.Pressed || Bind.READ_PREV_ITEM.Pressed || Bind.READ_FIRST_ITEM.Pressed || Bind.READ_LAST_ITEM.Pressed || Keys.Number().HasValue;
        }

        static bool LineKey()
        {
            return Bind.READ_NEXT_LINE.Pressed || Bind.READ_PREV_LINE.Pressed || Bind.READ_CUR_LINE.Pressed || Bind.READ_TO_END.Pressed || Bind.READ_ORIGINAL_CARD_STATS.Pressed;
        }

        internal override string Help()
        {
            var gs = GS;
            if (gs == null) return "";
            if (BgPlay.Active && m_mode == Mode.Browse && !gs.IsInTargetMode() && !gs.IsGameOver()) return BgPlay.Help();
            if (m_mode == Mode.Assemble)
            {
                return Speech.S("HSA_ENHANCED_ASSEMBLE_PARTS_HELP", Bind.READ_PREV_ITEM.Name, Bind.READ_NEXT_ITEM.Name,
                    Keys.Up.Name, Keys.Down.Name, Keys.Enter.Name, Keys.Tab.Name, Bind.ASSEMBLE_VIEW_TARGET.Name);
            }
            if (m_mode == Mode.Choices && RewindUIManager.IsShowingRewindUI) return Speech.S("ACCESSIBILITY_GAMEPLAY_REWIND_MODE_HELP", Bind.REWIND.Name, Bind.REWIND_KEEP.Name);
            if (m_mode == Mode.Browse && gs.IsInChoiceMode() && !gs.IsInSubOptionMode() && !Combat.ChoosingTarget(gs))
                return Speech.S(K.GAMEPLAY_HIDDEN_CHOICE_HELP, Keys.Tab.Name);
            if (m_mode == Mode.Mulligan) return Speech.S(K.GAMEPLAY_MULLIGAN_HELP, Keys.Space.Name, Keys.Enter.Name);
            if (m_confirmEndTurn) return Speech.S(K.GAMEPLAY_CONFIRM_END_TURN_HELP, Keys.Enter.Name, Bind.END_TURN.Name);
            if (gs.IsInTargetMode() || gs.GetResponseMode() == GameState.ResponseMode.OPTION_TARGET
                || gs.GetResponseMode() == GameState.ResponseMode.OPTION_REVERSE_TARGET || Combat.ChoosingTarget(gs))
                return Speech.S(K.GAMEPLAY_CHOOSE_TARGET_HELP, Keys.Tab.Name, Keys.Enter.Name, Keys.Back.Name);
            if (gs.IsGameOver()) return Speech.S(K.PRESS_KEY_TO_CONTINUE, Keys.Enter.Name);
            if (Is2v2 && m_mode == Mode.Browse)
                return Str.Join(Str.Join(Bind.BATTLEGROUNDS_DUOS_SWITCH_TO_TEAMMATES_BOARD.Name, Speech.S(K.BATTLEGROUNDS_DUOS_GAMEPLAY_SWITCH_TO_TEAMMATES_BOARD)),
                    Str.Join(Bind.BATTLEGROUNDS_DUOS_PASS_CARD.Name, Str.Word("GLOBAL_KEYWORD_BACON_PASS_TEXT")));
            return "";
        }

        internal override void Read() { }
        #endregion

        #region Assemble
        void BeginAssemble(AssembleUIManager manager, AssembleChoiceParams[] choices)
        {
            m_mode = Mode.Assemble;
            m_assembleManager = manager;
            m_assembleChoiceData = choices;
            m_assembleChoices.Clear();
            m_assembleAt = 0;
            m_assembleLine = 0;

            m_assembleTarget = Ref.Get<Entity>(manager, "m_assembleTarget");
            m_assembleTargetName = m_assembleTarget == null ? "" : Str.Clean(m_assembleTarget.GetName());
            m_assembleTargetHeader = DescribeAssembleTarget(m_assembleTarget);
            m_assembleOrigTop = ReadAssembleText(Ref.Get<UberText>(manager, "m_assembleTargetTopHalfText"));
            m_assembleOrigBottom = ReadAssembleText(Ref.Get<UberText>(manager, "m_assembleTargetBottomHalfText"));
            if ((string.IsNullOrEmpty(m_assembleOrigTop) || string.IsNullOrEmpty(m_assembleOrigBottom)) && m_assembleTarget != null)
            {
                try
                {
                    var raw = CardTextBuilder.GetAssembleRawCardTextInHand(m_assembleTarget.GetCardId());
                    if (!string.IsNullOrEmpty(raw))
                    {
                        var halves = raw.Split('&');
                        if (halves.Length >= 2)
                        {
                            if (string.IsNullOrEmpty(m_assembleOrigTop)) m_assembleOrigTop = Str.Clean(TextUtils.TransformCardText(halves[0]));
                            if (string.IsNullOrEmpty(m_assembleOrigBottom)) m_assembleOrigBottom = Str.Clean(TextUtils.TransformCardText(halves[1]));
                        }
                    }
                }
                catch { }
            }

            var cachedState = Ref.Get(manager, "m_cachedChoiceState");
            var cards = (cachedState == null ? null : Ref.Get<List<Card>>(cachedState, "m_cards"))
                ?? (ChoiceCardMgr.Get() == null ? null : ChoiceCardMgr.Get().GetFriendlyCards());
            if (choices != null && cards != null)
            {
                for (int i = 0; i < choices.Length && i * 2 + 1 < cards.Count; i++)
                {
                    var choice = choices[i];
                    if (choice == null) continue;
                    var firstHalf = cards[i * 2] == null ? null : cards[i * 2].GetEntity();
                    var secondHalf = cards[i * 2 + 1] == null ? null : cards[i * 2 + 1].GetEntity();
                    var cardName = firstHalf != null ? Str.Clean(firstHalf.GetName()) : (secondHalf != null ? Str.Clean(secondHalf.GetName()) : "");

                    var topText = ReadAssemblePartText(Ref.Get<UberText>(choice, "m_choiceFirstHalfText"), firstHalf);
                    var topBtn = Ref.Get<UIBButton>(choice, "m_choiceFirstHalfButton");
                    if (firstHalf != null && topBtn != null)
                        m_assembleChoices.Add(new AssemblePartChoice { CardName = cardName, IsTop = true, PartText = topText, Button = topBtn, Entity = firstHalf });

                    var bottomText = ReadAssemblePartText(Ref.Get<UberText>(choice, "m_choiceSecondHalfText"), secondHalf);
                    var bottomBtn = Ref.Get<UIBButton>(choice, "m_choiceSecondHalfButton");
                    if (secondHalf != null && bottomBtn != null)
                        m_assembleChoices.Add(new AssemblePartChoice { CardName = cardName, IsTop = false, PartText = bottomText, Button = bottomBtn, Entity = secondHalf });
                }
            }
            Log.Info("match: Assemble shown for " + m_assembleTargetName + " with " + m_assembleChoices.Count + " replacement halves");
            var targetSummary = Str.Join(m_assembleTargetHeader,
                string.IsNullOrEmpty(m_assembleOrigTop) ? null : "Top half: " + m_assembleOrigTop,
                string.IsNullOrEmpty(m_assembleOrigBottom) ? null : "Bottom half: " + m_assembleOrigBottom);
            Say(Speech.S("ACCESSIBILITY_GAMEPLAY_QUERY_ASSEMBLE", targetSummary));
            ReadAssembleChoice();
        }

        static string DescribeAssembleTarget(Entity target)
        {
            if (target == null) return "";
            var parts = new List<string> { Str.Clean(target.GetName()) };
            if (!target.HasTag(GAME_TAG.HIDE_COST)) parts.Add(Speech.S(K.READ_CARD_COST, target.GetCost()));
            if (!target.HasTag(GAME_TAG.HIDE_STATS))
            {
                if (target.IsMinion()) parts.Add(Speech.S(K.READ_CARD_ATK_HEALTH, target.GetATK(), target.GetHealth()));
                else if (target.IsWeapon()) parts.Add(Speech.S(K.READ_CARD_ATK_DURABILITY, target.GetATK(), target.GetHealth()));
                else if (target.IsLocation()) parts.Add(Speech.S(K.READ_CARD_DURABILITY, target.GetHealth()));
            }
            return Str.Join(parts.ToArray());
        }

        static string ReadAssembleText(UberText text)
        {
            return text == null ? "" : Str.Clean(Ui.ShownText(text.Text));
        }

        static string ReadAssemblePartText(UberText text, Entity entity)
        {
            var s = ReadAssembleText(text);
            if (!string.IsNullOrEmpty(s)) return s;
            if (entity == null) return "";
            try { return Str.Clean(entity.GetCardTextInHand(true)); } catch { return ""; }
        }

        Entity CurrentAssembleSelection()
        {
            var manager = ActiveAssembleManager();
            return manager == null ? null : Ref.Get<Entity>(manager, "m_currentAssembleChoice");
        }

        AssemblePartChoice SelectedAssembleOption()
        {
            var sel = CurrentAssembleSelection();
            if (sel == null) return null;
            for (int i = 0; i < m_assembleChoices.Count; i++)
                if (m_assembleChoices[i].Entity == sel) return m_assembleChoices[i];
            return null;
        }

        string AssemblePreviewText(AssemblePartChoice option)
        {
            string top = option != null && option.IsTop ? option.PartText : m_assembleOrigTop;
            string bottom = option != null && !option.IsTop ? option.PartText : m_assembleOrigBottom;
            return Str.Join(top, bottom);
        }

        List<string> AssembleChoiceLines(AssemblePartChoice item, int index)
        {
            bool selected = item.Entity != null && CurrentAssembleSelection() == item.Entity;
            string halfLabel = item.IsTop ? "Replace top half" : "Replace bottom half";
            string fromCard = string.IsNullOrEmpty(item.CardName) ? null : "from " + item.CardName;
            string headline = Str.Join(halfLabel + ": " + item.PartText, fromCard, selected ? "selected" : null);
            var lines = new List<string>
            {
                Speech.S(K.MENU_OPTION_FORMAT, headline, index + 1, m_assembleChoices.Count),
                "Resulting card: " + Str.Join(m_assembleTargetName, AssemblePreviewText(item)),
                "Replaces: " + (item.IsTop ? m_assembleOrigTop : m_assembleOrigBottom),
                "Keeps: " + (item.IsTop ? m_assembleOrigBottom : m_assembleOrigTop),
                "Original card: " + Str.Join(m_assembleTargetHeader,
                    string.IsNullOrEmpty(m_assembleOrigTop) ? null : "Top half: " + m_assembleOrigTop,
                    string.IsNullOrEmpty(m_assembleOrigBottom) ? null : "Bottom half: " + m_assembleOrigBottom),
            };
            return lines;
        }

        void ReadAssembleChoice()
        {
            if (m_assembleChoices.Count == 0)
            {
                Say(Speech.S("ACCESSIBILITY_LIST_NO_ITEMS"));
                return;
            }
            m_assembleAt = Math.Max(0, Math.Min(m_assembleAt, m_assembleChoices.Count - 1));
            m_assembleLine = 0;
            Say(AssembleChoiceLines(m_assembleChoices[m_assembleAt], m_assembleAt)[0]);
        }

        void SayAssembleTargetSummary()
        {
            var manager = ActiveAssembleManager();
            var selected = SelectedAssembleOption();
            string timer = null;
            if (manager != null)
            {
                int secs = (int)manager.ComputeCountdownRemainingSec();
                if (secs > 0 && secs <= (int)AssembleUIManager.m_countdownMaxTime) timer = secs + " seconds left";
            }
            if (selected != null)
            {
                Say(Str.Join("Selected result: " + m_assembleTargetHeader, AssemblePreviewText(selected), "Press " + Keys.Enter.Name + " to confirm", timer));
                return;
            }
            Say(Str.Join("Target card: " + m_assembleTargetHeader,
                string.IsNullOrEmpty(m_assembleOrigTop) ? null : "Top half: " + m_assembleOrigTop,
                string.IsNullOrEmpty(m_assembleOrigBottom) ? null : "Bottom half: " + m_assembleOrigBottom,
                "No replacement selected yet", timer));
        }

        void SelectAssembleOption(int index)
        {
            if (index < 0 || index >= m_assembleChoices.Count) return;
            var item = m_assembleChoices[index];
            if (item.Button == null || !item.Button.isActiveAndEnabled) { Say("That card part is unavailable"); return; }
            m_assembleAt = index;
            m_assembleLine = 0;
            if (CurrentAssembleSelection() != item.Entity)
            {
                Core.Click.Peg(item.Button);
                Log.Info("match: Assemble selected " + (item.IsTop ? "top" : "bottom") + " half from " + item.CardName);
            }
            Say(Str.Join("Selected", "Resulting card: " + Str.Join(m_assembleTargetName, AssemblePreviewText(item)), "Press " + Keys.Enter.Name + " again to confirm"));
        }

        bool AssembleKeys()
        {
            var manager = ActiveAssembleManager();
            if (Keys.Tab.Pressed)
            {
                var hideBtn = manager == null ? null : Ref.Get<UIBButton>(manager, "m_hideAssembleChoiceButton");
                if (hideBtn != null && hideBtn.gameObject.activeInHierarchy) { Core.Click.Peg(hideBtn); return true; }
            }
            if (Bind.ASSEMBLE_VIEW_TARGET.Pressed) { SayAssembleTargetSummary(); return true; }
            if (Bind.READ_TOOLTIP.Pressed)
            {
                var e = m_assembleAt >= 0 && m_assembleAt < m_assembleChoices.Count ? m_assembleChoices[m_assembleAt].Entity : m_assembleTarget;
                if (e != null) CombatCards.SayKeywords(e);
                return true;
            }
            if (m_assembleChoices.Count > 0)
            {
                if (Keys.Right.Pressed) { if (m_assembleAt + 1 < m_assembleChoices.Count) { m_assembleAt++; ReadAssembleChoice(); } return true; }
                if (Keys.Left.Pressed) { if (m_assembleAt > 0) { m_assembleAt--; ReadAssembleChoice(); } return true; }
                if (Keys.Home.Pressed) { m_assembleAt = 0; ReadAssembleChoice(); return true; }
                if (Keys.End.Pressed) { m_assembleAt = m_assembleChoices.Count - 1; ReadAssembleChoice(); return true; }
                var num = Keys.Number();
                if (num.HasValue && num.Value >= 1 && num.Value <= m_assembleChoices.Count)
                {
                    m_assembleAt = num.Value - 1;
                    ReadAssembleChoice();
                    return true;
                }
                if (Bind.ASSEMBLE_SELECT_TOP.Pressed || Bind.ASSEMBLE_SELECT_BOTTOM.Pressed)
                {
                    bool wantTop = Bind.ASSEMBLE_SELECT_TOP.Pressed;
                    int targetIdx = m_assembleAt;
                    if (m_assembleChoices[targetIdx].IsTop != wantTop)
                    {
                        // jump to the matching half of the same source card
                        var cardName = m_assembleChoices[targetIdx].CardName;
                        for (int i = 0; i < m_assembleChoices.Count; i++)
                            if (m_assembleChoices[i].CardName == cardName && m_assembleChoices[i].IsTop == wantTop) { targetIdx = i; break; }
                    }
                    SelectAssembleOption(targetIdx);
                    return true;
                }
                var lines = AssembleChoiceLines(m_assembleChoices[m_assembleAt], m_assembleAt);
                if (m_assembleLine >= lines.Count) m_assembleLine = lines.Count - 1;
                if (Keys.Down.Pressed) { if (m_assembleLine + 1 < lines.Count) Say(lines[++m_assembleLine]); return true; }
                if (Keys.Up.Pressed) { if (m_assembleLine > 0) Say(lines[--m_assembleLine]); return true; }
                if (Keys.ShiftUp.Pressed) { Say(lines[m_assembleLine]); return true; }
                if (Keys.ShiftDown.Pressed) { for (int i = m_assembleLine; i < lines.Count; i++) Say(lines[i]); m_assembleLine = lines.Count - 1; return true; }

                if (Keys.Enter.Pressed)
                {
                    var item = m_assembleChoices[m_assembleAt];
                    var selected = CurrentAssembleSelection();
                    if (selected != item.Entity)
                    {
                        SelectAssembleOption(m_assembleAt);
                        return true;
                    }
                    var confirm = manager == null ? null : Ref.Get<UIBButton>(manager, "m_confirmAssembleChoiceButton");
                    if (confirm != null && confirm.isActiveAndEnabled)
                    {
                        Log.Info("match: Assemble confirmed " + (item.IsTop ? "top" : "bottom") + " half from " + item.CardName);
                        Core.Click.Peg(confirm);
                    }
                    else Say("The assembly cannot be confirmed right now");
                    return true;
                }
            }
            if (Combat.StatusKeys(this)) return true;
            return true;
        }
        #endregion

        #region Acting on a card
        // what the game allows for the card now; why not, in the game's words, when nothing
        internal void Act(Card card)
        {
            var gs = GS;
            var e = card.GetEntity();
            if (e == null) return;
            if (MercBattle.OnEnter(card)) return;
            if (!gs.IsValidOption(e))
            {
                // as a click does: the game's error (the hero says it, the message is spoken by our hook)
                var type = PlayErrors.ErrorType.NONE;
                try { type = gs.GetErrorType(e); } catch { }
                if (type != PlayErrors.ErrorType.NONE)
                {
                    try { PlayErrors.DisplayPlayError(type, gs.GetErrorParam(e), e); return; }
                    catch (Exception ex) { Log.Error(ex); }
                }
                Say(WhyNot(e) ?? Str.Join(Str.Clean(e.GetName()), Str.Unavailable));
                return;
            }
            // a card in hand that can also be traded, forged or prepared counts as valid even when its
            // cost is out of reach: then say so, and which key does the other action
            if (e.GetZone() == TAG_ZONE.HAND && e.HasDeckAction() && !e.IsPassable() && Unaffordable(e))
            {
                Log.Info("match: " + e.GetName() + " costs too much to play; deck action only");
                Say(Str.Join(Str.Word("GAMEPLAY_PlayErrors_REQ_ENOUGH_MANA"), DeckActionHelp(e)));
                return;
            }
            // the sounds a click makes: picking a card up from the hand, an attacker getting ready
            try
            {
                if (e.GetZone() == TAG_ZONE.HAND)
                    SoundManager.Get().LoadAndPlay((AssetReference)"FX_MinionSummon01_DrawFromHand_01.prefab:c8adc026a7f5d0a4cb0706627a980c58", card.gameObject);
                else if (e.GetZone() == TAG_ZONE.PLAY && e.IsCharacter() && !e.IsInteractableObject())
                    AttackCry(card);
            }
            catch (Exception ex) { Log.Error(ex); }
            // from hand, a minion or location goes somewhere on the board: ask where first
            if (e.GetZone() == TAG_ZONE.HAND && (e.IsMinion() || e.IsLocation()))
            {
                m_placing = e;
                m_opposingSide = false;
                m_slot = Zone(false) == null ? 1 : Zone(false).GetCards().Count + 1;
                m_mode = Mode.Place;
                SayPlace();
                return;
            }
            Respond(e, GAME_TAG.TAG_NOT_SET);
        }

        void Respond(Entity e, GAME_TAG keyword)
        {
            Log.Info("match: " + e.GetName() + (keyword == GAME_TAG.TAG_NOT_SET ? "" : " (" + keyword + ")"));
            Combat.WhenReady(this, e, () =>
            {
                if (!InputManager.Get().DoNetworkResponse(e, true, keyword)) { Log.Info("match: the game refused " + e.GetName()); SayRefused(e); }
            });
        }

        // the card's cost is more mana than the player has now
        static bool Unaffordable(Entity e)
        {
            try
            {
                var me = GS.GetFriendlySidePlayer();
                return me != null && e.GetAlternateCost() == TAG_CARD_ALTERNATE_COST.MANA && !e.GetRealTimeCardCostsHealth() && e.GetCost() > me.GetNumAvailableResources();
            }
            catch { return false; }
        }

        // "Press T to trade this card", or the forge / prepare keyword with the key
        static string DeckActionHelp(Entity e)
        {
            if (e.IsForgeable()) return Str.Join(Str.Word("GLOBAL_KEYWORD_FORGE"), Bind.PERFORM_DECK_ACTION.Name);
            if (e.IsPrepareable()) return Str.Join(Str.Word("GLOBAL_KEYWORD_PREPARE"), Bind.PERFORM_DECK_ACTION.Name);
            return Speech.S(K.GAMEPLAY_TRADE_CARD_HELP, Bind.PERFORM_DECK_ACTION.Name);
        }

        // the game would not take the action: why, in the game's words when it has them
        void SayRefused(Entity e)
        {
            if (e.GetZone() == TAG_ZONE.HAND && e.HasDeckAction() && !e.IsPassable() && Unaffordable(e))
            { Say(Str.Join(Str.Word("GAMEPLAY_PlayErrors_REQ_ENOUGH_MANA"), DeckActionHelp(e))); return; }
            if (Unaffordable(e) && e.GetZone() == TAG_ZONE.HAND) { Say(Str.Word("GAMEPLAY_PlayErrors_REQ_ENOUGH_MANA")); return; }
            Say(WhyNot(e) ?? Str.Join(Str.Clean(e.GetName()), Str.Unavailable));
        }

        static readonly MethodInfo ErrorDescription = typeof(PlayErrors).GetMethod("GetErrorDescription", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);

        static string WhyNot(Entity e)
        {
            try
            {
                var gs = GS;
                var type = gs.GetErrorType(e);
                if (type == PlayErrors.ErrorType.NONE || ErrorDescription == null) return null;
                var text = Str.Clean(ErrorDescription.Invoke(null, new object[] { type, gs.GetErrorParam(e), e, null }) as string);
                return text.Length == 0 ? null : text;
            }
            catch { return null; }
        }

        // cancels what is under way (a target, a Choose One)
        void Cancel()
        {
            Log.Info("match: cancel");
            var cancel = Ref.Method(typeof(InputManager), "CancelOption", 1);
            try
            {
                if (cancel != null) cancel.Invoke(InputManager.Get(), new object[] { false });
                else { InputManager.Get().CancelTargetMode(); InputManager.Get().CancelSubOptionMode(false); }
            }
            catch (Exception ex) { Log.Error(ex); }
        }
        #endregion

        #region Placing a minion or location
        ZonePlay Zone(bool opposing) { return ZoneMgr.Get().FindZoneOfType<ZonePlay>(opposing ? Player.Side.OPPOSING : Player.Side.FRIENDLY); }

        bool PlaceKeys()
        {
            var zone = Zone(m_opposingSide);
            int last = zone == null ? 1 : zone.GetCards().Count + 1;
            int was = m_slot;
            if (Keys.Left.Pressed) m_slot = Math.Max(1, m_slot - 1);
            else if (Keys.Right.Pressed) m_slot = Math.Min(last, m_slot + 1);
            else if (Keys.Home.Pressed) { m_slot = 1; SayPlace(); return true; }
            else if (Keys.End.Pressed) { m_slot = last; SayPlace(); return true; }
            else if (Keys.Number().HasValue) { m_slot = Math.Min(last, Keys.Number().Value); SayPlace(); return true; }
            else if (Bind.SWITCH_TO_OPPOSING_SUMMONING_SIDE.Pressed && m_placing.HasDisguisedAction()) { m_opposingSide = true; m_slot = Zone(true) == null ? 1 : Zone(true).GetCards().Count + 1; SayPlace(); return true; }
            else if (Bind.SWITCH_TO_FRIENDLY_SUMMONING_SIDE.Pressed && m_opposingSide) { m_opposingSide = false; m_slot = Zone(false).GetCards().Count + 1; SayPlace(); return true; }
            else if (Keys.Enter.Pressed) { Place(); return true; }
            else if (Keys.Back.Pressed) { m_mode = Mode.Browse; Say(Str.Clean(m_placing.GetName())); return true; }
            else if ((LineKey() && Combat.CardLines(this)) || Combat.StatusKeys(this)) return true;
            else return true;
            if (m_slot != was) SayPlace();
            return true;
        }

        void SayPlace()
        {
            var zone = Zone(m_opposingSide);
            var cards = zone == null ? new List<Card>() : zone.GetCards();
            int last = cards.Count + 1;
            string key;
            object[] args = new object[0];
            if (cards.Count == 0) key = m_opposingSide ? K.GAMEPLAY_QUERY_SUMMON_MINION_OPPOSING_SIDE : K.GAMEPLAY_QUERY_SUMMON_MINION;
            else if (m_slot >= last) key = m_opposingSide ? K.GAMEPLAY_QUERY_SUMMON_MINION_AT_THE_RIGHT_OPPOSING_SIDE : K.GAMEPLAY_QUERY_SUMMON_MINION_AT_THE_RIGHT;
            else if (m_slot <= 1) key = m_opposingSide ? K.GAMEPLAY_QUERY_SUMMON_MINION_AT_THE_LEFT_OPPOSING_SIDE : K.GAMEPLAY_QUERY_SUMMON_MINION_AT_THE_LEFT;
            else
            {
                key = m_opposingSide ? K.GAMEPLAY_QUERY_SUMMON_MINION_BETWEEN_OPPOSING_SIDE : K.GAMEPLAY_QUERY_SUMMON_MINION_BETWEEN;
                args = new object[] { Str.Clean(cards[m_slot - 2].GetEntity().GetName()), Str.Clean(cards[m_slot - 1].GetEntity().GetName()) };
            }
            Say(Speech.S(key, args));
        }

        void Place()
        {
            var e = m_placing;
            var zone = Zone(m_opposingSide);
            m_mode = Mode.Browse;
            if (e == null || zone == null) return;
            if (!m_opposingSide && zone.GetCards().Count >= 7) { Say(Str.Word("GAMEPLAY_PlayErrors_REQ_MINION_CAP")); return; }
            int pos = ZoneMgr.Get().PredictZonePosition(e, zone, m_slot);
            Log.Info("match: place " + e.GetName() + " at " + m_slot + (m_opposingSide ? " (opponent's side)" : ""));
            Combat.WhenReady(this, e, () =>
            {
                GS.SetSelectedOptionPosition(pos);
                if (!InputManager.Get().DoNetworkResponse(e, true, m_opposingSide ? GAME_TAG.DISGUISED : GAME_TAG.TAG_NOT_SET)) { Log.Info("match: the game refused the placement"); GS.SetSelectedOptionPosition(0); SayRefused(e); }
            });
        }
        #endregion

        #region Choices (Discover, Choose One)
        string ChoiceTitle()
        {
            try
            {
                var banner = Ref.Get(ChoiceCardMgr.Get(), "m_choiceBanner");
                var headline = banner == null ? null : Ref.Get(banner, "m_headline") as UberText;
                var text = headline == null ? null : Ui.ShownText(headline.Text);
                if (!string.IsNullOrEmpty(text)) return text;
            }
            catch { }
            return Str.Word("GAMEPLAY_CHOOSE_ONE");
        }

        bool ChoiceKeys()
        {
            if (m_list.Count == 0) return false;
            // Rewind: U rewinds, J keeps (the zone keys still look at the board)
            if (RewindUIManager.IsShowingRewindUI)
            {
                if (Bind.REWIND.Pressed || Bind.REWIND_KEEP.Pressed)
                {
                    var hud = RewindUIManager.Get();
                    var button = hud == null ? null : Ref.Get<UIBButton>(hud, Bind.REWIND.Pressed ? "m_rewindButton" : "m_keepButton");
                    Log.Info("match: " + (Bind.REWIND.Pressed ? "rewind" : "keep"));
                    if (button != null && button.gameObject.activeInHierarchy) Core.Click.Peg(button);
                    return true;
                }
                if (m_rewindBrowsing)
                {
                    if (Keys.Tab.Pressed) { m_rewindBrowsing = false; ReadListItem(); return true; }
                    return false;
                }
            }
            if (ListKeys(Keys.Tab.Pressed && GS.IsInSubOptionMode())) return true;
            if (Keys.Enter.Pressed)
            {
                var e = m_list[m_at].GetEntity();
                if (RerollEntity() == e) { Reroll(); return true; }
                Log.Info("match: chose " + e.GetName());
                // Rewind / Keep: the game's own button (its animation goes with it)
                if (RewindUIManager.IsShowingRewindUI)
                {
                    var hud = RewindUIManager.Get();
                    var button = hud == null ? null : Ref.Get<UIBButton>(hud, e.GetCardId() == RewindUIManager.REWIND_CHOICE_CARDID ? "m_rewindButton" : "m_keepButton");
                    if (button != null && button.gameObject.activeInHierarchy) { Core.Click.Peg(button); return true; }
                }
                if (GS.IsInSubOptionMode()) InputManager.Get().HandleClickOnSubOption(e);
                else InputManager.Get().DoNetworkResponse(e);
                return true;
            }
            if (Keys.Back.Pressed && GS.IsInSubOptionMode()) { Cancel(); return true; }
            if (Keys.Tab.Pressed && !GS.IsInSubOptionMode())
            {
                var toggle = ChoiceCardMgr.Get().GetToggleButton();
                if (toggle != null && toggle.gameObject.activeInHierarchy) { Core.Click.Peg(toggle); return true; }
            }
            if (Bind.REROLL_CHOICE.Pressed && RerollEntity() != null) { Reroll(); return true; }
            return Combat.StatusKeys(this) || Keys.Back.Pressed;
        }

        // The Skeleton Key's refresh: the game takes its card out of the choices and shows a button
        static Entity RerollEntity()
        {
            var reroll = UnityEngine.Object.FindObjectOfType<RerollUIManager>();
            return reroll == null || !reroll.gameObject.activeInHierarchy ? null : Ref.Get<Entity>(reroll, "m_rerollEntity");
        }

        static void Reroll()
        {
            var reroll = UnityEngine.Object.FindObjectOfType<RerollUIManager>();
            var button = reroll == null ? null : Ref.Get(reroll, "m_rerollButton") as PegUIElement;
            Log.Info("match: reroll");
            if (button != null && button.gameObject.activeInHierarchy) Core.Click.Peg(button);
        }

        // the refresh as the last of the choices (once the game shows its button)
        bool AddReroll()
        {
            var e = RerollEntity();
            var card = e == null ? null : e.GetCard();
            if (card == null || m_list.Contains(card)) return false;
            m_list.Add(card);
            return true;
        }

        void SayRerollHelp() { Say(Speech.S(K.GAMEPLAY_REROLL_CHOICE_HELP, Bind.REROLL_CHOICE.Name)); }

        // Left/Right, Home/End (and Tab, wrapping, when asked), and the focused card's lines
        bool ListKeys(bool tabMoves)
        {
            int n = m_list.Count;
            if (Keys.Right.Pressed) { if (m_at + 1 < n) { m_at++; ReadListItem(); } return true; }
            if (Keys.Left.Pressed) { if (m_at > 0) { m_at--; ReadListItem(); } return true; }
            if (Keys.Home.Pressed) { m_at = 0; ReadListItem(); return true; }
            if (Keys.End.Pressed) { m_at = n - 1; ReadListItem(); return true; }
            if (tabMoves) { m_at = (m_at + 1) % n; ReadListItem(); return true; }
            if (Keys.ShiftTab.Pressed && GS.IsInSubOptionMode()) { m_at = (m_at + n - 1) % n; ReadListItem(); return true; }
            var lines = CombatCards.Lines(m_list[m_at]);
            if (lines.Count == 0) return false;
            if (Keys.Down.Pressed) { if (m_line + 1 < lines.Count) Say(lines[++m_line]); return true; }
            if (Keys.Up.Pressed) { if (m_line > 0) Say(lines[--m_line]); return true; }
            if (Keys.ShiftUp.Pressed) { Say(lines[Math.Min(m_line, lines.Count - 1)]); return true; }
            if (Keys.ShiftDown.Pressed) { for (int i = m_line; i < lines.Count; i++) Say(lines[i]); m_line = lines.Count - 1; return true; }
            return false;
        }

        void ReadListItem()
        {
            m_line = 0;
            if (m_at < 0 || m_at >= m_list.Count) return;
            var lines = CombatCards.Lines(m_list[m_at]);
            var first = lines.Count > 0 ? lines[0] : Str.Clean(m_list[m_at].GetEntity().GetName());
            var extra = m_mode == Mode.Mulligan && !ObservingTeammate ? Marked(m_at) : null;
            Say(Str.Join(Speech.S(K.MENU_OPTION_FORMAT, first, m_at + 1, m_list.Count), extra));
        }
        #endregion

        #region Mulligan
        static List<Card> MulliganCards()
        {
            var m = MulliganManager.Get();
            return m == null ? null : Ref.Get(m, "m_startingCards") as List<Card>;
        }

        // the cards are dealt and the confirm button is up
        static bool MulliganReady()
        {
            var m = MulliganManager.Get();
            var button = m == null ? null : Ref.Get(m, "mulliganButton") as NormalButton;
            var cards = MulliganCards();
            return button != null && button.gameObject.activeInHierarchy && cards != null && cards.Count > 0
                && Ref.Get<bool>(m, "m_waitingForUserInput");
        }

        // the game's own mark: replaced or kept
        string Marked(int i)
        {
            var marks = Ref.Get(MulliganManager.Get(), "m_handCardsMarkedForReplace") as bool[];
            bool marked = marks != null && i < marks.Length && marks[i];
            return Speech.S(marked ? K.GAMEPLAY_MULLIGAN_WILL_BE_REPLACED : K.GAMEPLAY_MULLIGAN_WILL_NOT_BE_REPLACED);
        }

        bool MulliganKeys()
        {
            if (m_list.Count == 0) return false;
            if (Bind.MULLIGAN_MARK_CARD.Pressed)
            {
                if (ObservingTeammate) { Say(Str.Unavailable); return true; }
                var card = m_list[m_at];
                MulliganManager.Get().ToggleHoldState(card);
                int i = m_at;
                Jobs.Run(SayMarkLater(i));
                return true;
            }
            if (Keys.Enter.Pressed)
            {
                if (ObservingTeammate) { Say(Str.Unavailable); return true; }
                var button = Ref.Get(MulliganManager.Get(), "mulliganButton") as NormalButton;
                if (button != null && button.IsEnabled()) { Log.Info("match: mulligan confirmed"); GameStart.Confirmed = true; Core.Click.Peg(button); m_mode = Mode.Browse; m_list.Clear(); }
                return true;
            }
            if (Keys.Tab.Pressed) { m_at = (m_at + 1) % m_list.Count; ReadListItem(); return true; }
            if (Keys.ShiftTab.Pressed) { m_at = (m_at + m_list.Count - 1) % m_list.Count; ReadListItem(); return true; }
            if (ListKeys(false)) return true;
            if (Bind.READ_ANOMALIES.Pressed) return Combat.StatusKeys(this);
            return true;
        }

        IEnumerator SayMarkLater(int i)
        {
            yield return null;
            Say(Marked(i));
        }
        #endregion

        #region Turn, attacks on the hero, deck actions
        void AskEndTurn()
        {
            var button = EndTurnButton.Get();
            if (!Settings.ConfirmEndTurn || (button != null && button.HasNoMorePlays())) { EndTurn(); return; }
            var gs = GS;
            var me = gs.GetFriendlySidePlayer();
            string key = K.GAMEPLAY_QUERY_END_TURN_WHEN_VALID_PLAYS;
            bool attack = me.GetHero() != null && gs.HasResponse(me.GetHero());
            bool location = false;
            foreach (var c in me.GetBattlefieldZone().GetCards())
            {
                var e = c.GetEntity();
                if (e == null || !gs.HasResponse(e)) continue;
                if (e.IsLocation()) location = true; else attack = true;
            }
            var power = me.GetHeroPower();
            if (attack) key = K.GAMEPLAY_QUERY_END_TURN_WHEN_CAN_ATK;
            else if (location) key = K.GAMEPLAY_QUERY_END_TURN_WHEN_CAN_USE_LOCATION;
            else if (power != null && gs.HasResponse(power)) key = K.GAMEPLAY_QUERY_END_TURN_WHEN_CAN_USE_HERO_POWER;
            m_confirmEndTurn = true;
            Say(Speech.S(key));
        }

        // the opponent's turn, or yours already ended (the button waits for the opponent)
        static bool OpponentsTurn(GameState gs)
        {
            if (!gs.IsFriendlySidePlayerTurn()) return true;
            var button = EndTurnButton.Get();
            try { return button != null && button.IsInWaitingState(); } catch { return false; }
        }

        void EndTurn()
        {
            m_confirmEndTurn = false;
            Log.Info("match: end turn");
            InputManager.Get().DoEndTurnButton();
        }

        Entity EnemyHero { get { var p = GS.GetOpposingSidePlayer(); return p == null ? null : p.GetHero(); } }

        // minions of yours the game lets attack the enemy hero now (in its options' order)
        List<Entity> FaceAttackers()
        {
            var list = new List<Entity>();
            var gs = GS;
            var hero = EnemyHero;
            var packet = gs.GetOptionsPacket();
            if (hero == null || packet == null || packet.List == null) return list;
            foreach (var o in packet.List)
            {
                if (o == null || o.Type != Network.Options.Option.OptionType.POWER || o.Main == null || !o.Main.IsValidTarget(hero.GetEntityId())) continue;
                var e = gs.GetEntity(o.Main.ID);
                if (e != null && e.IsMinion() && e.IsControlledByFriendlySidePlayer() && e.GetZone() == TAG_ZONE.PLAY && !e.GetRealTimeTitanAbilityUsable()) list.Add(e);
            }
            return list;
        }

        string FaceProblem()
        {
            var hero = EnemyHero;
            if (hero == null || !CanBeAttacked(hero)) return Speech.S(K.GAMEPLAY_SEND_TO_FACE_HERO_CANT_BE_ATTACKED);
            if (!CanBeTargetedByOpponents(hero)) return Speech.S(K.GAMEPLAY_SEND_TO_FACE_HERO_CANT_BE_TARGETED);
            return null;
        }

        // from the game's own tags (the plain game has no such helpers)
        static bool CanBeAttacked(Entity e) { return !e.HasTag(GAME_TAG.CANT_BE_ATTACKED); }

        static bool CanBeTargetedByOpponents(Entity e) { return !e.HasTag(GAME_TAG.CANT_BE_TARGETED_BY_OPPONENTS) && !e.IsStealthed(); }

        // the attacker's cry, as picking it up with the mouse plays it (its sounds loaded first)
        static void AttackCry(Card card)
        {
            if (card == null) return;
            try { card.GetAttackSoundSpells(true); card.ActivateCharacterAttackEffects(); }
            catch (Exception ex) { Log.Error(ex); }
        }

        // when attacking the enemy hero is blocked (e.g. Taunt or Stealth), play the game's
        // own PlayError so the hero speaks its voice line and the error text is announced
        bool DisplayFaceTargetError(Entity only)
        {
            try
            {
                var gs = GS;
                var hero = EnemyHero;
                var packet = gs == null ? null : gs.GetOptionsPacket();
                if (hero == null || packet == null || packet.List == null) return false;
                int heroId = hero.GetEntityId();
                foreach (var o in packet.List)
                {
                    if (o == null || o.Type != Network.Options.Option.OptionType.POWER || o.Main == null) continue;
                    var e = gs.GetEntity(o.Main.ID);
                    if (e == null || !e.IsMinion() || !e.IsControlledByFriendlySidePlayer() || e.GetZone() != TAG_ZONE.PLAY) continue;
                    if (only != null && e != only) continue;
                    if (o.Main.PlayErrorInfo == null || !o.Main.PlayErrorInfo.IsValid()) continue;
                    var err = o.Main.GetErrorForTarget(heroId);
                    if (err != PlayErrors.ErrorType.NONE && err != PlayErrors.ErrorType.INVALID)
                    {
                        PlayErrors.DisplayPlayError(err, o.Main.GetErrorParamForTarget(heroId), e, hero);
                        return true;
                    }
                }
            }
            catch (Exception ex) { Log.Error(ex); }
            return false;
        }

        void MinionToFace(Card card)
        {
            if (card == null) return;
            var e = card.GetEntity();
            if (e == null || !e.IsControlledByFriendlySidePlayer() || e.GetZone() != TAG_ZONE.PLAY) { Say(Speech.S(K.GAMEPLAY_SEND_TO_FACE_NOT_FRIENDLY_MINION)); return; }
            if (!e.IsMinion()) { Say(Speech.S(K.GAMEPLAY_SEND_TO_FACE_NOT_MINION)); return; }
            var problem = FaceProblem();
            if (problem != null) { Say(problem); return; }
            if (!FaceAttackers().Contains(e))
            {
                if (!DisplayFaceTargetError(e)) Say(Speech.S(K.GAMEPLAY_SEND_TO_FACE_NOT_VALID_ATTACKER));
                return;
            }
            Jobs.Run(Attack(new List<Entity> { e }));
        }

        void AllToFace()
        {
            var me = GS.GetFriendlySidePlayer();
            if (me.GetBattlefieldZone().GetCards().Count == 0) { Say(Speech.S(K.GAMEPLAY_SEND_TO_FACE_NO_MINIONS)); return; }
            var problem = FaceProblem();
            if (problem != null) { Say(problem); return; }
            if (FaceAttackers().Count == 0)
            {
                if (!DisplayFaceTargetError(null)) Say(Speech.S(K.GAMEPLAY_SEND_TO_FACE_HERO_NO_VALID_ATTACKERS));
                return;
            }
            Jobs.Run(Attack(null));
        }

        bool m_attackingFace;      // Shift+F / Ctrl+F at work: suppress "Choose a target" between clicks

        // each attacker (null: every one the game allows, asked again after each attack) at the enemy hero
        IEnumerator Attack(List<Entity> only)
        {
            m_attackingFace = true;
            try
            {
                for (int guard = 0; guard < 10; guard++)
                {
                    var gs = GS;
                    if (gs == null || !gs.IsFriendlySidePlayerTurn() || gs.IsGameOver()) yield break;
                    // wait until the game takes input again (the last attack is done)
                    float until = Time.unscaledTime + 6f;
                    while (Time.unscaledTime < until && !(gs.IsInMainOptionMode() && InputManager.Get().PermitDecisionMakingInput())) yield return null;
                    var list = FaceAttackers();
                    if (only != null) list = list.FindAll(only.Contains);
                    if (list.Count == 0) yield break;
                    var attacker = list[0];
                    var hero = EnemyHero;
                    Log.Info("match: " + attacker.GetName() + " attacks the hero");
                    AttackCry(attacker.GetCard());
                    if (!InputManager.Get().DoNetworkResponse(attacker)) yield break;
                    yield return null;
                    if (GS.IsInTargetMode()) InputManager.Get().DoNetworkResponse(hero);
                    if (only != null) only.Remove(attacker);
                    yield return new WaitForSecondsRealtime(0.5f);
                }
            }
            finally { m_attackingFace = false; }
        }

        void DeckAction(Card card)
        {
            var e = card == null ? null : card.GetEntity();
            if (e == null) return;
            if (Is2v2 && e.IsPassable()) { PassCard(card); return; }
            if (e.GetZone() != TAG_ZONE.HAND || !e.HasDeckAction() || e.IsPassable()) return;
            GAME_TAG keyword = e.IsForgeable() ? GAME_TAG.FORGE : e.IsPrepareable() ? GAME_TAG.PREPARE : GAME_TAG.TRADEABLE;
            Respond(e, keyword);
        }

        static bool Is2v2 { get { return GameMgr.Get() != null && GameMgr.Get().Is2v2Game(); } }

        static bool ObservingTeammate
        {
            get
            {
                var d = Is2v2 ? HSDuosViewer.Get() : null;
                return d != null && d.IsObservingTeammate();
            }
        }

        void ToggleTeammateBoard()
        {
            var duos = HSDuosViewer.Get();
            if (duos == null || GS.IsMulliganBusy()) { Say(Str.Unavailable); return; }
            duos.OnPortalClicked();
            bool obs = duos.IsObservingTeammate();
            Log.Info("match: 2v2 board -> " + (obs ? "teammate" : "self"));
            Say(Speech.S(obs ? K.BATTLEGROUNDS_DUOS_GAMEPLAY_SWITCH_TO_TEAMMATES_BOARD : K.BATTLEGROUNDS_DUOS_GAMEPLAY_SWITCH_TO_PLAYERS_BOARD), true);
            if (m_mode == Mode.Mulligan)
            {
                var cards = obs ? Ref.Get<List<Card>>(duos, "m_teammateMulliganCards") : MulliganCards();
                m_list = cards == null ? new List<Card>() : new List<Card>(cards);
                m_at = 0; m_line = 0;
                if (m_list.Count > 0) ReadListItem();
            }
        }

        void PassCard(Card card)
        {
            if (ObservingTeammate) { Say(Str.Unavailable); return; }
            var e = card == null ? null : card.GetEntity();
            var me = GS.GetFriendlySidePlayer();
            var portal = me == null ? null : me.GetPassingPortal();
            if (e == null || portal == null) { Say(Str.Unavailable); return; }
            if (e.GetZone() != TAG_ZONE.HAND && (e.GetZone() != TAG_ZONE.PLAY || !e.IsMinion() || !e.IsControlledByFriendlySidePlayer()))
            { Say(Str.Unavailable); return; }
            int cd = portal.GetTag(GAME_TAG.LOCATION_ACTION_COOLDOWN);
            if (cd > 0) { Say(Str.Game("GAMEPLAY_PlayErrors_REQ_NOT_IN_COOLDOWN", cd)); return; }
            bool valid = e.GetZone() == TAG_ZONE.HAND ? e.IsPassable() : GS.IsValidPotentialOptionTarget(portal, e);
            if (!valid) { Say(WhyNot(e) ?? Str.Join(Str.Clean(e.GetName()), Str.Unavailable)); return; }
            Log.Info("match: 2v2 pass " + e.GetName());
            Combat.WhenReady(this, e, () =>
            {
                var input = InputManager.Get();
                if (!input.DoNetworkResponse(portal, true) || !input.DoNetworkResponse(e, true))
                {
                    Log.Info("match: 2v2 pass refused " + e.GetName());
                    SayRefused(e);
                }
            });
        }
        #endregion
    }
}

namespace HSAEnhanced
{
    // the emotes (Space on your hero): the game's emote options as a menu; Enter says it, as clicking does
    class EmoteUI : Core.Screen
    {
        static EmoteUI s_open;
        Core.Menu m_menu;

        internal static bool IsOpen
        {
            get
            {
                if (s_open != null && (!Core.Focus.Has(s_open) || !s_open.Alive)) s_open = null;
                return s_open != null;
            }
        }

        internal override bool Alive
        {
            get
            {
                var h = EmoteHandler.Get();
                bool alive = h != null && h.AreEmotesActive();
                if (!alive && s_open == this) s_open = null;
                return alive;
            }
        }

        internal static void Open()
        {
            var handler = EmoteHandler.Get();
            if (handler == null || GameState.Get() == null) { Core.Speech.Say(Str.Unavailable); return; }
            handler.ShowEmotes();
            if (!handler.AreEmotesActive()) { Core.Speech.Say(Str.Unavailable); return; }
            if (s_open != null) Core.Focus.Pop(s_open);
            s_open = new EmoteUI();
            s_open.Build(handler);
            Core.Focus.Push(s_open);
            s_open.Read();
        }

        void Build(EmoteHandler handler)
        {
            var menu = new Core.Menu(this, "", Close);
            menu.SpaceSelects = true;
            var options = Ref.Get<System.Collections.Generic.List<EmoteOption>>(handler, "m_availableEmotes");
            if (options != null)
                foreach (var o in options)
                {
                    if (o == null || !o.gameObject.activeInHierarchy) continue;
                    var option = o;
                    string label = o.m_Text == null ? null : Str.Clean(Ui.ShownText(o.m_Text.Text));
                    if (string.IsNullOrEmpty(label)) label = o.m_EmoteType.ToString();
                    menu.AddOption(label, () =>
                    {
                        if (handler.EmoteSpamBlocked()) { Core.Speech.Say(Str.Unavailable); return; }
                        Log.Info("match: emote " + option.m_EmoteType);
                        option.DoClick();
                        Close();
                    });
                }
            m_menu = menu;
        }

        void Close()
        {
            var handler = EmoteHandler.Get();
            if (handler != null && handler.AreEmotesActive()) handler.HideEmotes();
            Core.Focus.Pop(this);
            if (s_open == this) s_open = null;
        }

        internal override bool HandleKey() { return m_menu != null && m_menu.HandleKey(); }

        internal override string Help() { return m_menu == null ? "" : m_menu.Help(); }

        internal override void Read() { if (m_menu != null) m_menu.StartReading(); }
    }

    // Space on the enemy hero: the game's squelch option (Squelch / Unsquelch) as a one-option menu
    class EnemyEmoteUI : Core.Screen
    {
        static EnemyEmoteUI s_open;
        Core.Menu m_menu;

        internal static bool IsOpen { get { return s_open != null; } }

        internal override bool Alive
        {
            get
            {
                var h = EnemyEmoteHandler.Get();
                bool alive = h != null && h.AreEmotesActive();
                if (!alive && s_open == this) s_open = null;
                return alive;
            }
        }

        internal static void Open()
        {
            var handler = EnemyEmoteHandler.Get();
            if (handler == null || GameState.Get() == null) { Core.Speech.Say(Str.Unavailable); return; }
            handler.ShowEmotes();
            if (!handler.AreEmotesActive()) { Core.Speech.Say(Str.Unavailable); return; }
            if (s_open != null) Core.Focus.Pop(s_open);
            s_open = new EnemyEmoteUI();
            s_open.Build(handler);
            Core.Focus.Push(s_open);
            s_open.Read();
        }

        void Build(EnemyEmoteHandler handler)
        {
            var menu = new Core.Menu(this, "", Close);
            menu.SpaceSelects = true;
            var emote = Ref.Get(handler, "m_emote1");
            var text = emote == null ? null : Ref.Get(emote, "m_SquelchEmoteText") as UberText;
            var label = text == null ? null : Str.Clean(Ui.ShownText(text.Text));
            if (string.IsNullOrEmpty(label)) label = Str.Word("GAMEPLAY_EMOTE_SQUELCH");
            menu.AddOption(label, () =>
            {
                Log.Info("match: squelch");
                if (emote != null) Ref.Invoke(handler, "DoSquelchClick", emote);
                Close();
            });
            m_menu = menu;
        }

        void Close()
        {
            var handler = EnemyEmoteHandler.Get();
            if (handler != null && handler.AreEmotesActive()) handler.HideEmotes();
            Core.Focus.Pop(this);
            if (s_open == this) s_open = null;
        }

        internal override bool HandleKey() { return m_menu != null && m_menu.HandleKey(); }

        internal override string Help() { return m_menu == null ? "" : m_menu.Help(); }

        internal override void Read() { if (m_menu != null) m_menu.StartReading(); }
    }
}
