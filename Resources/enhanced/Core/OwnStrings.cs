using System.Collections.Generic;

namespace HSAEnhanced.Core
{
    // Our own wording for the few texts the core needs that the game's tables lack. Used only when
    // Hearthstone Access (whose table normally has them) is not installed. English only.
    static class OwnStrings
    {
        static readonly Dictionary<string, string> Texts = new Dictionary<string, string>
        {
            { "ACCESSIBILITY_FORMATTING_PERIOD", "." },
            { "ACCESSIBILITY_FORMATTING_SENTENCE_ENDING_CHARACTERS", ".!?;" },
            { "ACCESSIBILITY_FORMATTING_LIST_SEPARATOR", "," },
            { "ACCESSIBILITY_FORMATTING_LIST_FINAL_SEPARATOR", "and" },
            { "ACCESSIBILITY_INPUT_COMMAND_WITH_CTRL_FORMAT", "Control {0}" },
            { "ACCESSIBILITY_INPUT_COMMAND_WITH_MODIFIER_FORMAT", "Shift {0}" },
            { "ACCESSIBILITY_INPUT_KEY_OVERRIDE_Return", "Enter" },
            { "ACCESSIBILITY_INPUT_KEY_OVERRIDE_LeftBracket", "Left bracket" },
            { "ACCESSIBILITY_INPUT_KEY_OVERRIDE_RightBracket", "Right bracket" },
            { "ACCESSIBILITY_INPUT_KEY_OVERRIDE_Semicolon", "Semicolon" },
            { "ACCESSIBILITY_LIST_NO_ITEMS", "Empty" },
            { "ACCESSIBILITY_MENU_OPTION_FORMAT", "{0}, {1} of {2}" },
            { "HSA_ENHANCED_ASSEMBLE_PARTS_HELP", "{0} and {1} move between cards. {2} and {3} read the selected card. {4} selects its top part; {5} selects its bottom part. {6} reads the assembled target. {7} confirms it." },
            { "HSA_ENHANCED_ASSEMBLE_TARGET_HELP", "{0} and {1} read the assembled target. {2} returns to the card parts. {3} confirms the assembly." },
            { "ACCESSIBILITY_GAMEPLAY_QUERY_ASSEMBLE", "Assemble a card. Current target: {0}" },
            { "ACCESSIBILITY_GAMEPLAY_ASSEMBLE_NO_SELECTION", "Select a card part before confirming" },
            { "ACCESSIBILITY_MENU_HELP_NO_BACK_BUTTON", "Up and down arrows move through the list. {0} chooses" },
            { "ACCESSIBILITY_MENU_HELP_WITH_BACK_BUTTON", "Up and down arrows move through the list. {0} chooses, {1} returns" },
            { "ACCESSIBILITY_PRESS_KEY_TO_GO_BACK", "{0} returns" },
            { "ACCESSIBILITY_OPTIONS_MENU_CHECKBOX_CHECKED", "on" },
            { "ACCESSIBILITY_OPTIONS_MENU_CHECKBOX_NOT_CHECKED", "off" },
            { "ACCESSIBILITY_SCREEN_MISSION_COMPLETED", "Done" },
            { "ACCESSIBILITY_SCREEN_MISSION_LOCKED", "Locked" },
            { "ACCESSIBILITY_UI_SOCIAL_MENU_NAME", "Friends" },
            { "ACCESSIBILITY_HUB_MAIN_MENU_TITLE", "Main menu" },
            { "ACCESSIBILITY_GLOBAL_SWITCH_FORMAT", "Format" },
            { "ACCESSIBILITY_UI_SOCIAL_BATTLETAG_COPIED_TO_CLIPBOARD", "Copied" },
            { "ACCESSIBILITY_UI_SOCIAL_CHAT_MESSAGE_RECEIVED", "{0} said: {1}" },
            { "ACCESSIBILITY_UI_SOCIAL_CHAT_MESSAGE_SENT", "You said to {0}: {1}" },
            { "ACCESSIBILITY_UI_SOCIAL_CHAT_SEND_MESSAGE", "Write a message" },
            { "ACCESSIBILITY_UI_SOCIAL_CHAT_TYPE_MESSAGE_PROMPT", "Message. Enter sends, Escape cancels" },
            { "ACCESSIBILITY_UI_SOCIAL_INVITE_FRIEND_TO_BG", "Invite to your Battlegrounds party" },
        };

        // Hearthstone Access's own table (Strings/<language>/ACCESSIBILITY.txt, the game's file format),
        // which the installer puts in the game folder from its download also when HSA itself is not
        // installed: the game does not load it then, so we read it (English under the player's language)
        static Dictionary<string, string> s_table;

        static Dictionary<string, string> Table()
        {
            if (s_table != null) return s_table;
            s_table = new Dictionary<string, string>();
            Load(Locale.enUS);
            try { var locale = Localization.GetLocale(); if (locale != Locale.enUS) Load(locale); } catch (System.Exception e) { Log.Error(e); }
            Log.Info("strings: " + s_table.Count + " texts of Hearthstone Access's table");
            return s_table;
        }

        static void Load(Locale locale)
        {
            try
            {
                var path = GameStrings.GetAssetPath(locale, "ACCESSIBILITY.txt");
                if (!System.IO.File.Exists(path)) return;
                foreach (var line in System.IO.File.ReadAllLines(path))
                {
                    var tab = line.IndexOf('\t');
                    if (tab <= 0 || line.StartsWith("TAG\t") || line.StartsWith("#")) continue;
                    var end = line.IndexOf('\t', tab + 1);
                    var text = end < 0 ? line.Substring(tab + 1) : line.Substring(tab + 1, end - tab - 1);
                    if (text.Length == 0) continue;
                    s_table[line.Substring(0, tab)] = text.Replace("\\n", "\n");
                }
            }
            catch (System.Exception e) { Log.Error(e); }
        }

        // texts only this mod uses (no table has them): English and Polish
        static readonly Dictionary<string, string[]> Ours = new Dictionary<string, string[]>
        {
            { "HSA_ENHANCED_ADVENTURE_BOOK_HELP", new[] {
                "Up and down arrows move through the list, {0} chooses. {1} and {2} turn the book's pages. {3} goes back to the chapters.",
                "Strzałki w górę i w dół poruszają po liście, {0} wybiera. {1} i {2} przewracają strony księgi. {3} wraca do spisu rozdziałów." } },
            { "HSA_ENHANCED_ADVENTURE_CHAPTERS", new[] { "Chapters", "Rozdziały" } },
            { "HSA_ENHANCED_ADVENTURE_NO_MORE_PAGES", new[] { "No more pages", "Nie ma więcej stron" } },
            { "HSA_ENHANCED_N_OF_M", new[] { "{0} of {1}", "{0} z {1}" } },
            { "HSA_ENHANCED_PROFILE_BEST", new[] { "Best: {0}", "Najlepszy wynik: {0}" } },
            { "HSA_ENHANCED_FUNNY_MUSTACHE", new[] { "Has a funny mustache", "Ma śmieszne wąsy" } },
            { "HSA_ENHANCED_REPORT_PROMPT", new[] { "Report a problem. Type what went wrong and press Enter, or Escape to cancel. Your game logs and BattleTag go to the mod's author.", "Zgłoś problem. Napisz, co poszło nie tak, i naciśnij Enter, albo Escape, aby anulować. Logi gry i twój BattleTag trafią do autora moda." } },
            { "HSA_ENHANCED_REPORT_SENDING", new[] { "Sending the report", "Wysyłanie zgłoszenia" } },
            { "HSA_ENHANCED_REPORT_SENT", new[] { "Report sent. Thank you!", "Zgłoszenie wysłane. Dziękujemy!" } },
            { "HSA_ENHANCED_REPORT_FAILED", new[] { "The report could not be sent: {0}", "Nie udało się wysłać zgłoszenia: {0}" } },
            { "HSA_ENHANCED_REPORT_CANCELLED", new[] { "Report cancelled", "Zgłoszenie anulowane" } },
            { "HSA_ENHANCED_REPORT_BUSY", new[] { "A report is already being sent", "Zgłoszenie jest już wysyłane" } },
            { "HSA_ENHANCED_RANDOM_CARD", new[] { "Random {0} card", "Losowa karta: {0}" } },
            { "HSA_ENHANCED_SHOP_QUANTITY", new[] { "Quantity: {0}", "Ilość: {0}" } },
            { "HSA_ENHANCED_SHOP_QUANTITY_PROMPT", new[] {
                "Quantity, from {0} to {1}. Type a number, Enter confirms, Escape cancels",
                "Ilość, od {0} do {1}. Wpisz liczbę, Enter zatwierdza, Escape anuluje" } },
            { "HSA_ENHANCED_SHOP_QUANTITY_ERROR", new[] { "Type a number from {0} to {1}", "Wpisz liczbę od {0} do {1}" } },
        };

        static string OursText(string key)
        {
            string[] texts;
            if (!Ours.TryGetValue(key, out texts)) return null;
            bool polish = false;
            try { polish = Localization.GetLocale() == Locale.plPL; } catch { }
            return polish ? texts[1] : texts[0];
        }

        // null when we have no text for it either
        internal static string Get(string key, params object[] args)
        {
            string text = OursText(key);
            if (text != null)
            {
                if (args == null || args.Length == 0) return text;
                try { return string.Format(text, args); } catch { return text; }
            }
            if (Table().TryGetValue(key, out text))
            {
                try { return args == null || args.Length == 0 ? GameStrings.ParseLanguageRules(text) : GameStrings.FormatLocalizedString(text, args); }
                catch { return text; }
            }
            if (!Texts.TryGetValue(key, out text)) return null;
            if (args == null || args.Length == 0) return text;
            try { return string.Format(text, args); } catch { return text; }
        }
    }
}
