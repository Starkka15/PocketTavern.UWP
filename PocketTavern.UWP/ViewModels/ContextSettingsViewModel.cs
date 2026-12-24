namespace PocketTavern.UWP.ViewModels
{
    public class ContextSettingsViewModel : ViewModelBase
    {
        private string _authorsNoteContent = "";
        private int _authorsNoteInterval = 1;
        private int _authorsNoteDepth = 4;
        private int _authorsNotePosition = 0;
        private int _authorsNoteRole = 0;

        private bool _autoContinueEnabled = false;
        private int _autoContinueMinLength = 200;

        private bool _memoryEnabled = true;
        private bool _noSpeakForUser = false;
        private bool _enterSends = true;
        private string _responseLanguage = "";

        public string AuthorsNoteContent   { get => _authorsNoteContent;   set => Set(ref _authorsNoteContent,   value); }
        public int    AuthorsNoteInterval  { get => _authorsNoteInterval;  set => Set(ref _authorsNoteInterval,  value); }
        public int    AuthorsNoteDepth     { get => _authorsNoteDepth;     set => Set(ref _authorsNoteDepth,     value); }
        public int    AuthorsNotePosition  { get => _authorsNotePosition;  set => Set(ref _authorsNotePosition,  value); }
        public int    AuthorsNoteRole      { get => _authorsNoteRole;      set => Set(ref _authorsNoteRole,      value); }

        public bool   AutoContinueEnabled   { get => _autoContinueEnabled;   set => Set(ref _autoContinueEnabled,   value); }
        public int    AutoContinueMinLength { get => _autoContinueMinLength; set => Set(ref _autoContinueMinLength, value); }

        /// <summary>Long-term memory (auto-summarize) toggle.</summary>
        public bool   MemoryEnabled    { get => _memoryEnabled;    set => Set(ref _memoryEnabled,    value); }
        /// <summary>"Don't speak or act for user" roleplay constraint.</summary>
        public bool   NoSpeakForUser   { get => _noSpeakForUser;   set => Set(ref _noSpeakForUser,   value); }
        /// <summary>Enter key sends the message instead of starting a new line.</summary>
        public bool   EnterSends       { get => _enterSends;       set => Set(ref _enterSends,       value); }
        /// <summary>"" = English, "system" = system language, otherwise a BCP-47 tag.</summary>
        public string ResponseLanguage { get => _responseLanguage; set => Set(ref _responseLanguage, value); }

        public void Load()
        {
            AuthorsNoteContent  = App.Settings.GetGlobalAuthorsNoteContent();
            AuthorsNoteInterval = App.Settings.GetGlobalAuthorsNoteInterval();
            AuthorsNoteDepth    = App.Settings.GetGlobalAuthorsNoteDepth();
            AuthorsNotePosition = App.Settings.GetGlobalAuthorsNotePosition();
            AuthorsNoteRole     = App.Settings.GetGlobalAuthorsNoteRole();

            AutoContinueEnabled   = App.Settings.GetAutoContinueEnabled();
            AutoContinueMinLength = App.Settings.GetAutoContinueMinLength();

            MemoryEnabled    = App.Settings.GetMemoryEnabled();
            NoSpeakForUser   = App.Settings.GetNoSpeakForUser();
            EnterSends       = App.Settings.GetEnterSends();
            ResponseLanguage = App.Settings.GetResponseLanguage() ?? "";
        }

        public void Save()
        {
            App.Settings.SaveGlobalAuthorsNote(
                AuthorsNoteContent, AuthorsNoteDepth, AuthorsNoteInterval,
                AuthorsNotePosition, AuthorsNoteRole);
            App.Settings.SaveAutoContinueConfig(AutoContinueEnabled, AutoContinueMinLength);
            App.Settings.SetMemoryEnabled(MemoryEnabled);
            App.Settings.SaveNoSpeakForUser(NoSpeakForUser);
            App.Settings.SaveEnterSends(EnterSends);
            App.Settings.SaveResponseLanguage(ResponseLanguage ?? "");
            App.Navigation.GoBack();
        }
    }
}
