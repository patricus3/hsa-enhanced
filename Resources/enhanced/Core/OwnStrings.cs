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
            { "ACCESSIBILITY_LIST_NO_ITEMS", "Empty" },
            { "ACCESSIBILITY_MENU_OPTION_FORMAT", "{0}, {1} of {2}" },
            { "HSA_ENHANCED_ASSEMBLE_PARTS_HELP", "{0} and {1} move between the 4 replacement halves. {2} and {3} preview the resulting card. {4} selects a replacement, and {4} again confirms it. {5} hides or shows the assembly. {6} reads the target card." },
            { "ACCESSIBILITY_GAMEPLAY_QUERY_ASSEMBLE", "Assemble {0}" },
            { "ACCESSIBILITY_GAMEPLAY_ASSEMBLE_NO_SELECTION", "Select a replacement half before confirming" },
            { "ACCESSIBILITY_MENU_HELP_NO_BACK_BUTTON", "Up and down arrows move through the list. {0} chooses" },
            { "ACCESSIBILITY_MENU_HELP_WITH_BACK_BUTTON", "Up and down arrows move through the list. {0} chooses, {1} returns" },
            { "ACCESSIBILITY_PRESS_KEY_TO_GO_BACK", "{0} returns" },
            { "ACCESSIBILITY_PRESS_KEY_ONCE_DONE", "Press {0} once you're done" },
            { "ACCESSIBILITY_OPTIONS_MENU_ADJUST_VOLUME", "Use the left and right arrow keys to adjust the volume" },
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

        // texts only this mod uses (no table of the game or of Hearthstone Access has them), in every
        // language the game offers; by language code (zhTW its own), English for any other
        static Dictionary<string, string> L(params string[] pairs)
        {
            var d = new Dictionary<string, string>();
            for (int i = 0; i + 1 < pairs.Length; i += 2) d[pairs[i]] = pairs[i + 1];
            return d;
        }

        static readonly Dictionary<string, Dictionary<string, string>> Ours = new Dictionary<string, Dictionary<string, string>>
        {
            { "HSA_ENHANCED_SUNSET_MESSAGE", L(
                "en", "Patricus Productions is sunsetting Hearthstone Access Enhanced. Arctic Labs makes Hearthstone Maccess, a newer accessibility mod that works much better and is not made by us. On Windows, choose the main-menu option to install it and remove Hearthstone Access Enhanced.",
                "pl", "Patricus Productions kończy rozwój Hearthstone Access Enhanced. Arctic Labs tworzy Hearthstone Maccess, nowszy mod dostępności, który działa znacznie lepiej i nie jest naszym dziełem. W systemie Windows wybierz opcję w menu głównym, aby go zainstalować i usunąć Hearthstone Access Enhanced.") },
            { "HSA_ENHANCED_SUNSET_ACTION", L(
                "en", "Install Hearthstone Maccess and remove Hearthstone Access Enhanced",
                "pl", "Zainstaluj Hearthstone Maccess i usuń Hearthstone Access Enhanced") },
            { "ACCESSIBILITY_INPUT_KEY_OVERRIDE_LeftBracket", L(
                "en", "Left bracket", "pl", "Lewy nawias kwadratowy", "de", "Eckige Klammer links", "es", "Corchete izquierdo",
                "fr", "Crochet gauche", "it", "Parentesi quadra sinistra", "pt", "Colchete esquerdo", "ru", "Левая квадратная скобка",
                "ja", "左角かっこ", "ko", "왼쪽 대괄호", "zh", "左方括号", "zhTW", "左方括號", "th", "วงเล็บเหลี่ยมซ้าย") },
            { "ACCESSIBILITY_INPUT_KEY_OVERRIDE_RightBracket", L(
                "en", "Right bracket", "pl", "Prawy nawias kwadratowy", "de", "Eckige Klammer rechts", "es", "Corchete derecho",
                "fr", "Crochet droit", "it", "Parentesi quadra destra", "pt", "Colchete direito", "ru", "Правая квадратная скобка",
                "ja", "右角かっこ", "ko", "오른쪽 대괄호", "zh", "右方括号", "zhTW", "右方括號", "th", "วงเล็บเหลี่ยมขวา") },
            { "ACCESSIBILITY_INPUT_KEY_OVERRIDE_Semicolon", L(
                "en", "Semicolon", "pl", "Średnik", "de", "Semikolon", "es", "Punto y coma", "fr", "Point-virgule",
                "it", "Punto e virgola", "pt", "Ponto e vírgula", "ru", "Точка с запятой", "ja", "セミコロン",
                "ko", "세미콜론", "zh", "分号", "zhTW", "分號", "th", "อัฒภาค") },
            { "HSA_ENHANCED_ADVENTURE_BOOK_HELP", L(
                "en", "Up and down arrows move through the list, {0} chooses. {1} and {2} turn the book's pages. {3} goes back to the chapters.",
                "pl", "Strzałki w górę i w dół poruszają po liście, {0} wybiera. {1} i {2} przewracają strony księgi. {3} wraca do spisu rozdziałów.",
                "de", "Die Pfeiltasten nach oben und unten bewegen durch die Liste, {0} wählt aus. {1} und {2} blättern die Seiten des Buches um. {3} kehrt zu den Kapiteln zurück.",
                "es", "Las flechas arriba y abajo recorren la lista, {0} elige. {1} y {2} pasan las páginas del libro. {3} vuelve a los capítulos.",
                "fr", "Les flèches haut et bas parcourent la liste, {0} choisit. {1} et {2} tournent les pages du livre. {3} revient aux chapitres.",
                "it", "Le frecce su e giù scorrono l'elenco, {0} sceglie. {1} e {2} girano le pagine del libro. {3} torna ai capitoli.",
                "pt", "As setas para cima e para baixo percorrem a lista, {0} escolhe. {1} e {2} viram as páginas do livro. {3} volta aos capítulos.",
                "ru", "Стрелки вверх и вниз перемещают по списку, {0} выбирает. {1} и {2} листают страницы книги. {3} возвращает к главам.",
                "ja", "上下の矢印キーでリストを移動し、{0}で選択します。{1}と{2}で本のページをめくります。{3}で章の一覧に戻ります。",
                "ko", "위아래 화살표로 목록을 이동하고 {0}(으)로 선택합니다. {1}와 {2}(으)로 책장을 넘깁니다. {3}(으)로 장 목록으로 돌아갑니다.",
                "zh", "上下方向键浏览列表，{0}选择。{1}和{2}翻动书页。{3}返回章节列表。",
                "zhTW", "上下方向鍵瀏覽清單，{0}選擇。{1}和{2}翻動書頁。{3}返回章節清單。",
                "th", "ลูกศรขึ้นและลงเลื่อนไปในรายการ {0} เลือก {1} และ {2} พลิกหน้าหนังสือ {3} กลับไปยังรายการบท") },
            { "HSA_ENHANCED_ADVENTURE_CHAPTERS", L(
                "en", "Chapters", "pl", "Rozdziały", "de", "Kapitel", "es", "Capítulos", "fr", "Chapitres", "it", "Capitoli",
                "pt", "Capítulos", "ru", "Главы", "ja", "章", "ko", "장", "zh", "章节", "zhTW", "章節", "th", "บท") },
            { "HSA_ENHANCED_ADVENTURE_NO_MORE_PAGES", L(
                "en", "No more pages", "pl", "Nie ma więcej stron", "de", "Keine weiteren Seiten", "es", "No hay más páginas",
                "fr", "Plus de pages", "it", "Non ci sono altre pagine", "pt", "Não há mais páginas", "ru", "Больше страниц нет",
                "ja", "これ以上ページはありません", "ko", "더 이상 페이지가 없습니다", "zh", "没有更多页面", "zhTW", "沒有更多頁面", "th", "ไม่มีหน้าเพิ่มเติม") },
            { "HSA_ENHANCED_PREVIOUS_PAGE", L(
                "en", "Previous page", "pl", "Poprzednia strona", "de", "Vorherige Seite", "es", "Página anterior", "fr", "Page précédente",
                "it", "Pagina precedente", "pt", "Página anterior", "ru", "Предыдущая страница", "ja", "前のページ", "ko", "이전 페이지",
                "zh", "上一页", "zhTW", "上一頁", "th", "หน้าก่อนหน้า") },
            { "HSA_ENHANCED_NEXT_PAGE", L(
                "en", "Next page", "pl", "Następna strona", "de", "Nächste Seite", "es", "Página siguiente", "fr", "Page suivante",
                "it", "Pagina successiva", "pt", "Próxima página", "ru", "Следующая страница", "ja", "次のページ", "ko", "다음 페이지",
                "zh", "下一页", "zhTW", "下一頁", "th", "หน้าถัดไป") },
            { "HSA_ENHANCED_N_OF_M", L("en", "{0} of {1}", "pl", "{0} z {1}") },
            { "HSA_ENHANCED_PROFILE_BEST", L("en", "Best: {0}", "pl", "Najlepszy wynik: {0}") },
            { "HSA_ENHANCED_FUNNY_MUSTACHE", L("en", "Has a funny mustache", "pl", "Ma śmieszne wąsy") },
            { "HSA_ENHANCED_REPORT_PROMPT", L(
                "en", "Report a problem. Type what went wrong and press Enter, or Escape to cancel. Your game logs and BattleTag go to the mod's author.",
                "pl", "Zgłoś problem. Napisz, co poszło nie tak, i naciśnij Enter, albo Escape, aby anulować. Logi gry i twój BattleTag trafią do autora moda.") },
            { "HSA_ENHANCED_REPORT_SENDING", L("en", "Sending the report", "pl", "Wysyłanie zgłoszenia") },
            { "HSA_ENHANCED_REPORT_SENT", L("en", "Report sent. Thank you!", "pl", "Zgłoszenie wysłane. Dziękujemy!") },
            { "HSA_ENHANCED_REPORT_FAILED", L("en", "The report could not be sent: {0}", "pl", "Nie udało się wysłać zgłoszenia: {0}") },
            { "HSA_ENHANCED_REPORT_CANCELLED", L("en", "Report cancelled", "pl", "Zgłoszenie anulowane") },
            { "HSA_ENHANCED_REPORT_BUSY", L("en", "A report is already being sent", "pl", "Zgłoszenie jest już wysyłane") },
            { "HSA_ENHANCED_UPDATE_CHECKING", L("en", "Checking for updates", "pl", "Sprawdzanie aktualizacji") },
            { "HSA_ENHANCED_UPDATE_BUSY", L("en", "Already checking for updates", "pl", "Sprawdzanie aktualizacji jest już w toku") },
            { "HSA_ENHANCED_UPDATE_LATEST", L("en", "You have the latest version, {0}", "pl", "Masz najnowszą wersję, {0}") },
            { "HSA_ENHANCED_UPDATE_STARTING", L("en", "Updating to version {0}. Hearthstone will close.", "pl", "Aktualizowanie do wersji {0}. Hearthstone zostanie zamknięty.") },
            { "HSA_ENHANCED_UPDATE_IN_MATCH", L("en", "Cannot update during a match", "pl", "Nie można aktualizować podczas walki") },
            { "HSA_ENHANCED_UPDATE_FAILED", L("en", "Could not check for updates: {0}", "pl", "Nie udało się sprawdzić aktualizacji: {0}") },
            { "HSA_ENHANCED_RANDOM_CARD", L("en", "Random {0} card", "pl", "Losowa karta: {0}") },
            { "HSA_ENHANCED_SHOP_QUANTITY", L(
                "en", "Quantity: {0}", "pl", "Ilość: {0}", "de", "Menge: {0}", "es", "Cantidad: {0}", "fr", "Quantité : {0}",
                "it", "Quantità: {0}", "pt", "Quantidade: {0}", "ru", "Количество: {0}", "ja", "数量: {0}", "ko", "수량: {0}",
                "zh", "数量：{0}", "zhTW", "數量：{0}", "th", "จำนวน: {0}") },
        };

        static string OursText(string key)
        {
            Dictionary<string, string> texts;
            if (!Ours.TryGetValue(key, out texts)) return null;
            string code = "en";
            try { code = Localization.GetLocale().ToString(); } catch { }
            string text;
            if (texts.TryGetValue(code, out text)) return text;
            if (code.Length >= 2 && texts.TryGetValue(code.Substring(0, 2), out text)) return text;
            return texts["en"];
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
