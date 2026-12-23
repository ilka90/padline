using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Windows.Input;

namespace Padline
{
    [DataContract]
    class Hotkey
    {
        [DataMember] public int Modifiers; // Win32 values: Alt 1, Ctrl 2, Shift 4, Win 8
        [DataMember] public int Key;

        public bool Same(Hotkey other) { return other != null && other.Modifiers == Modifiers && other.Key == Key; }

        public override string ToString()
        {
            var parts = new List<string>();
            if ((Modifiers & 2) != 0) parts.Add("Ctrl");
            if ((Modifiers & 1) != 0) parts.Add("Alt");
            if ((Modifiers & 4) != 0) parts.Add("Shift");
            if ((Modifiers & 8) != 0) parts.Add("Win");
            parts.Add(KeyName(KeyInterop.KeyFromVirtualKey(Key)));
            return string.Join("+", parts);
        }

        static string KeyName(Key k)
        {
            if (k >= System.Windows.Input.Key.D0 && k <= System.Windows.Input.Key.D9) return ((int)(k - System.Windows.Input.Key.D0)).ToString();
            if (k >= System.Windows.Input.Key.NumPad0 && k <= System.Windows.Input.Key.NumPad9) return "Num " + (int)(k - System.Windows.Input.Key.NumPad0);
            return k.ToString();
        }

        // Plain letters, digits and editing keys would stop working everywhere else in Windows.
        public static bool NeedsModifier(Key k)
        {
            bool function = k >= System.Windows.Input.Key.F1 && k <= System.Windows.Input.Key.F24;
            bool numpad = k >= System.Windows.Input.Key.NumPad0 && k <= System.Windows.Input.Key.Divide;
            bool spare = k == System.Windows.Input.Key.Pause || k == System.Windows.Input.Key.Scroll || k == System.Windows.Input.Key.Insert;
            return !function && !numpad && !spare;
        }
    }

    [DataContract]
    class Sound
    {
        [DataMember] public string Id = Guid.NewGuid().ToString("N");
        [DataMember] public string Name;
        [DataMember] public string Path;
        [DataMember] public string Category;
        [DataMember] public bool Favorite;
        [DataMember] public double Volume = 1;
        [DataMember] public double Seconds;
        [DataMember] public double From, To; // the part to play, in seconds; To 0 means until the end
        [DataMember] public Hotkey Hotkey;

        // How long it plays; 0 when the file has not been measured.
        public double Length { get { return To > 0 ? To - From : Math.Max(0, Seconds - From); } }
    }

    [DataContract]
    class Settings
    {
        public static readonly string[] Extensions = { ".mp3", ".wav", ".ogg", ".flac", ".m4a", ".aac", ".wma" };

        [DataMember] public string MicId, MonitorId, CableId, Language, Theme, Accent;
        [DataMember] public bool MicOn, Overlap, CloseToTray, RenameFiles;
        [DataMember] public double VoiceVolume, SendVolume, MonitorVolume, Scale;
        [DataMember] public Hotkey StopKey;
        [DataMember] public List<string> Categories;
        [DataMember] public List<Sound> Sounds;

        public Settings() { Defaults(); }

        [OnDeserializing] void OnDeserializing(StreamingContext c) { Defaults(); }

        void Defaults()
        {
            Theme = "dark"; Accent = "teal";
            MicOn = true;
            VoiceVolume = 1; SendVolume = 0.8; MonitorVolume = 0.5; Scale = 1;
            Language = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "en" ? "en" : "uk";
            Categories = new List<string>();
            Sounds = new List<Sound>();
        }

        public static string Folder
        {
            get
            {
                return Environment.GetEnvironmentVariable("PADLINE_DATA")
                    ?? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Padline");
            }
        }

        static string FilePath { get { return System.IO.Path.Combine(Folder, "library.json"); } }

        public static Settings Load()
        {
            if (!File.Exists(FilePath)) return new Settings();
            try
            {
                using (var f = File.OpenRead(FilePath))
                    return (Settings)new DataContractJsonSerializer(typeof(Settings)).ReadObject(f);
            }
            catch (SerializationException)
            {
                // Keep the damaged file so nothing is lost, and start clean.
                File.Copy(FilePath, FilePath + ".broken", true);
                return new Settings();
            }
        }

        public void Save()
        {
            Directory.CreateDirectory(Folder);
            string temp = FilePath + ".tmp";
            using (var f = File.Create(temp)) new DataContractJsonSerializer(typeof(Settings)).WriteObject(f, this);
            if (File.Exists(FilePath)) File.Replace(temp, FilePath, null);
            else File.Move(temp, FilePath);
        }
    }

    static class L
    {
        public static string Language = "uk";
        static readonly Dictionary<string, string[]> texts = new Dictionary<string, string[]>
        {
            { "all", new[] { "Усі звуки", "All sounds" } },
            { "favorites", new[] { "Обране", "Favorites" } },
            { "categories", new[] { "Категорії", "Categories" } },
            { "newCategory", new[] { "Нова категорія", "New category" } },
            { "categoryName", new[] { "Назва категорії", "Category name" } },
            { "noCategory", new[] { "Без категорії", "No category" } },
            { "deleteCategory", new[] { "Видалити категорію", "Delete category" } },
            { "search", new[] { "Пошук", "Search" } },
            { "add", new[] { "Додати звуки", "Add sounds" } },
            { "settings", new[] { "Налаштування", "Settings" } },
            { "stopAll", new[] { "Зупинити все", "Stop all" } },
            { "voice", new[] { "Мій голос", "My voice" } },
            { "voiceOn", new[] { "Голос увімкнено", "Voice on" } },
            { "voiceOff", new[] { "Голос вимкнено", "Voice off" } },
            { "toMic", new[] { "У мікрофон", "To microphone" } },
            { "toEars", new[] { "Мені", "To me" } },
            { "empty", new[] { "Перетягни сюди аудіофайли", "Drop audio files here" } },
            { "emptyHint", new[] { "або натисни «Додати звуки». Підходять MP3, WAV, FLAC, OGG, M4A.", "or press Add sounds. MP3, WAV, FLAC, OGG and M4A work." } },
            { "nothing", new[] { "Тут поки порожньо", "Nothing here yet" } },
            { "nothingHint", new[] { "Спробуй інший запит або розділ.", "Try another search or section." } },
            { "playing", new[] { "Відтворюється", "Playing" } },
            { "play", new[] { "Відтворити", "Play" } },
            { "stop", new[] { "Зупинити", "Stop" } },
            { "favorite", new[] { "Додати в обране", "Add to favorites" } },
            { "unfavorite", new[] { "Прибрати з обраного", "Remove from favorites" } },
            { "rename", new[] { "Перейменувати", "Rename" } },
            { "name", new[] { "Назва", "Name" } },
            { "hotkey", new[] { "Гаряча клавіша", "Hotkey" } },
            { "volume", new[] { "Гучність звуку", "Sound volume" } },
            { "trim", new[] { "Обрізати", "Trim" } },
            { "opening", new[] { "Відкриваю звук…", "Opening the sound…" } },
            { "tooShort", new[] { "Звук закороткий, щоб його обрізати.", "The sound is too short to trim." } },
            { "trimGone", new[] { "Файл став коротшим, і обраної частини в ньому немає. Відкрий «Обрізати» й обери іншу.", "The file became shorter and no longer has the chosen part. Open Trim and choose another." } },
            { "listen", new[] { "Прослухати", "Listen" } },
            { "zoomIn", new[] { "Наблизити", "Zoom in" } },
            { "zoomOut", new[] { "Віддалити", "Zoom out" } },
            { "start", new[] { "Початок", "Start" } },
            { "end", new[] { "Кінець", "End" } },
            { "length", new[] { "Залишиться ", "Keeps " } },
            { "wholeSound", new[] { "Увесь звук", "Whole sound" } },
            { "timeHelp", new[] { "Стрілки вгору та вниз: 0,1 с. Із Shift: 1 с, із Ctrl: 0,01 с.", "Up and down arrows: 0.1 s. With Shift: 1 s, with Ctrl: 0.01 s." } },
            { "trimHint", new[] { "Потягни межі. Клацни на хвилю, щоб послухати з цього місця, а коліщатком наближай. Тут звук чуєш лише ти. Файл на диску не змінюється.", "Drag the edges. Click the wave to listen from there, and use the wheel to zoom. Only you hear the sound here. The file on disk does not change." } },
            { "category", new[] { "Категорія", "Category" } },
            { "remove", new[] { "Прибрати зі списку", "Remove from list" } },
            { "ok", new[] { "Зберегти", "Save" } },
            { "cancel", new[] { "Скасувати", "Cancel" } },
            { "clear", new[] { "Очистити", "Clear" } },
            { "close", new[] { "Закрити", "Close" } },
            { "pressKeys", new[] { "Натисни клавішу або комбінацію", "Press a key or a combination" } },
            { "needModifier", new[] { "Додай Ctrl, Alt або Shift, інакше ця клавіша перестане працювати в інших програмах.", "Add Ctrl, Alt or Shift, otherwise this key stops working in other apps." } },
            { "hotkeyUsed", new[] { "Уже зайнято: ", "Already used by: " } },
            { "hotkeyBusy", new[] { "Клавішу зайняла інша програма: ", "Another app is using this hotkey: " } },
            { "noCable", new[] { "Звуки чуєш лише ти. Підключи мікрофон, щоб їх чули інші.", "Only you can hear the sounds. Connect a microphone so others can too." } },
            { "effectReady", new[] { "Звуки додаються прямо в мікрофон: ", "Sounds go straight into the microphone: " } },
            { "connectMic", new[] { "Підключити мікрофон", "Connect microphone" } },
            { "change", new[] { "Змінити", "Change" } },
            { "soundMic", new[] { "Мікрофон, у який ідуть звуки", "Microphone that receives the sounds" } },
            { "connect", new[] { "Підключити", "Connect" } },
            { "update", new[] { "Оновити", "Update" } },
            { "connected", new[] { "Підключено", "Connected" } },
            { "disconnect", new[] { "Відключити від мікрофона", "Disconnect from the microphone" } },
            { "connectHint", new[] { "Обери той самий мікрофон, що й у Discord або грі. Під час підключення звук у всіх програмах зникне на кілька секунд.", "Choose the same microphone as in Discord or your game. While connecting, sound in all apps stops for a few seconds." } },
            { "noMics", new[] { "Мікрофонів не знайдено.", "No microphones found." } },
            { "connecting", new[] { "Підключаю мікрофон…", "Connecting the microphone…" } },
            { "disconnecting", new[] { "Відключаю мікрофон…", "Disconnecting the microphone…" } },
            { "confirmUac", new[] { "Підтверди запит Windows. Звук на кілька секунд зникне, а потім Padline перевірить мікрофон.", "Confirm the Windows prompt. Sound stops for a few seconds, then Padline checks the microphone." } },
            { "done", new[] { "Готово", "Done" } },
            { "failed", new[] { "Не вийшло", "That did not work" } },
            { "testMic", new[] { "Перевірити мікрофон", "Test the microphone" } },
            { "testing", new[] { "Перевіряю мікрофон…", "Testing the microphone…" } },
            { "testingText", new[] { "Це триває кілька секунд. У мікрофоні пролунає тихий сигнал, ти його не почуєш. Запис не зберігається.", "This takes a few seconds. A quiet tone goes into the microphone; you will not hear it. Nothing is recorded." } },
            { "testOk", new[] { "Звуки доходять у мікрофон і в звичайному режимі, і в режимі дзвінків.\n\nЯкщо в Discord їх не чути: перезапусти Discord, обери там цей самий мікрофон, вимкни шумозаглушення та автоматичну чутливість.", "Sounds reach the microphone both in normal mode and in call mode.\n\nIf Discord does not play them: restart Discord, choose this same microphone there, and turn off noise suppression and automatic sensitivity." } },
            { "testCallsFail", new[] { "Звуки доходять лише у звичайному режимі. У режимі дзвінків, який може використовувати Discord, їх глушить або обходить драйвер мікрофона. Натисни «Скопіювати звіт», щоб надіслати деталі.", "Sounds arrive only in normal mode. In call mode, which Discord may use, the microphone driver mutes or bypasses them. Press Copy report to send the details." } },
            { "testNormalFail", new[] { "Звуки доходять лише в режимі дзвінків. Програми, що записують мікрофон напряму, їх можуть не чути.", "Sounds arrive only in call mode. Apps that record the microphone directly may not hear them." } },
            { "micClosed", new[] { "Не вдалося відкрити мікрофон. Дозволь доступ до нього в параметрах конфіденційності Windows і закрий програми, що його займають.", "The microphone could not be opened. Allow access in the Windows privacy settings and close apps that occupy it." } },
            { "copyReport", new[] { "Скопіювати звіт", "Copy report" } },
            { "copied", new[] { "Скопійовано", "Copied" } },
            { "disconnected", new[] { "Мікрофон відключено, його попередні налаштування відновлено.", "The microphone is disconnected and its previous settings are restored." } },
            { "uacDeclined", new[] { "Запит Windows відхилено, нічого не змінилося.", "The Windows prompt was declined. Nothing changed." } },
            { "slotsTaken", new[] { "Цей мікрофон уже використовує інші аудіоефекти, вільного місця немає. Нічого не змінилося.", "Other audio effects already use this microphone and there is no free slot. Nothing changed." } },
            { "noEffects", new[] { "Цей мікрофон не підтримує аудіоефекти. Нічого не змінилося.", "This microphone does not support audio effects. Nothing changed." } },
            { "installError", new[] { "Встановлення не вдалося, зміни скасовано. Мікрофон відключено.", "Installation failed and was undone. The microphone is disconnected." } },
            { "notLoaded", new[] { "Windows не завантажила ефект для цього мікрофона. Відключи його в налаштуваннях і спробуй інший.", "Windows did not load the effect for this microphone. Disconnect it in Settings and try another one." } },
            { "noInstaller", new[] { "Поруч із Padline немає файлу install.ps1.", "install.ps1 is missing next to Padline." } },
            { "actions", new[] { "Дії", "Actions" } },
            { "renameFile", new[] { "Також перейменувати файл на диску", "Also rename the file on disk" } },
            { "badName", new[] { "Файл не можна так назвати. Не використовуй \\ / : * ? \" < > |", "A file cannot have this name. Do not use \\ / : * ? \" < > |" } },
            { "nameTaken", new[] { "Файл із такою назвою вже є в цій папці.", "A file with this name already exists in the folder." } },
            { "howTo", new[] { "Як це зробити", "Show me how" } },
            { "cableReady", new[] { "У Discord або грі обери мікрофон «CABLE Output».", "In Discord or your game, choose the microphone “CABLE Output”." } },
            { "guideTitle", new[] { "Щоб звуки чули інші", "Let others hear your sounds" } },
            { "guide", new[] {
                "1. Завантаж VB-CABLE з офіційного сайту й розпакуй архів.\n2. Запусти VBCABLE_Setup_x64.exe від імені адміністратора.\n3. Перезавантаж комп'ютер.\n4. У Discord або грі обери мікрофон «CABLE Output».\n\nТвій справжній мікрофон обирається в налаштуваннях Padline. VB-CABLE розробляє VB-Audio, це donationware: можна підтримати авторів.",
                "1. Download VB-CABLE from its official site and unzip it.\n2. Run VBCABLE_Setup_x64.exe as administrator.\n3. Restart your computer.\n4. In Discord or your game, choose the microphone “CABLE Output”.\n\nPick your real microphone in the Padline settings. VB-CABLE is made by VB-Audio and is donationware: you can support its authors." } },
            { "openSite", new[] { "Відкрити сайт VB-CABLE", "Open the VB-CABLE site" } },
            { "mic", new[] { "Мій мікрофон", "My microphone" } },
            { "headphones", new[] { "Мої навушники", "My headphones" } },
            { "cable", new[] { "Віртуальний кабель", "Virtual cable" } },
            { "default", new[] { "Автоматично", "Automatic" } },
            { "notFound", new[] { "Не знайдено", "Not found" } },
            { "stopKey", new[] { "Клавіша «Зупинити все»", "“Stop all” hotkey" } },
            { "notSet", new[] { "Не задано", "Not set" } },
            { "overlap", new[] { "Дозволити кілька звуків одночасно", "Allow several sounds at once" } },
            { "tray", new[] { "Після закриття вікна працювати в треї", "Keep running in the tray after closing" } },
            { "language", new[] { "Мова", "Language" } },
            { "theme", new[] { "Тема", "Theme" } },
            { "system", new[] { "Як у Windows", "Same as Windows" } },
            { "dark", new[] { "Темна", "Dark" } },
            { "light", new[] { "Світла", "Light" } },
            { "accent", new[] { "Колір", "Color" } },
            { "teal", new[] { "Бірюзовий", "Teal" } },
            { "blue", new[] { "Синій", "Blue" } },
            { "violet", new[] { "Фіолетовий", "Violet" } },
            { "pink", new[] { "Рожевий", "Pink" } },
            { "orange", new[] { "Помаранчевий", "Orange" } },
            { "scale", new[] { "Розмір інтерфейсу", "Interface size" } },
            { "show", new[] { "Відкрити Padline", "Open Padline" } },
            { "exit", new[] { "Вийти", "Quit" } },
            { "fileMissing", new[] { "Файл не знайдено. Можливо, його перемістили.", "File not found. It may have been moved." } },
            { "badFile", new[] { "Windows не може прочитати цей аудіофайл.", "Windows cannot read this audio file." } },
            { "tooLong", new[] { "Файл довший за 20 хвилин.", "The file is longer than 20 minutes." } },
            { "noOutput", new[] { "Немає доступного аудіопристрою.", "No audio device is available." } },
            { "unsupported", new[] { "Цей формат не підтримується.", "This format is not supported." } },
            { "audioFiles", new[] { "Аудіофайли", "Audio files" } },
        };

        public static string T(string key) { return texts[key][Language == "en" ? 1 : 0]; }
    }
}
