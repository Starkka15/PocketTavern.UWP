using System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Navigation;
using PocketTavern.UWP.Services;
using PocketTavern.UWP.ViewModels;

namespace PocketTavern.UWP.Views
{
    public sealed partial class ContextSettingsPage : Page
    {
        private readonly ContextSettingsViewModel _vm = new ContextSettingsViewModel();

        public ContextSettingsPage() { this.InitializeComponent(); }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _vm.Load();

            AuthorsNoteBox.Text          = _vm.AuthorsNoteContent ?? "";
            NotePositionCombo.SelectedIndex = Math.Max(0, Math.Min(2, _vm.AuthorsNotePosition));
            NoteDepthSlider.Value        = Math.Max(0, Math.Min(10, _vm.AuthorsNoteDepth));
            UpdateNoteDepthLabel();
            NoteIntervalBox.Text         = _vm.AuthorsNoteInterval.ToString();
            NoteRoleCombo.SelectedIndex  = Math.Max(0, Math.Min(2, _vm.AuthorsNoteRole));
            UpdateNoteDepthVisibility(NotePositionCombo.SelectedIndex);
            UpdateIntervalHint(_vm.AuthorsNoteInterval);

            AutoContinueToggle.IsOn = _vm.AutoContinueEnabled;
            AutoContinueMinLengthBox.Text = _vm.AutoContinueMinLength.ToString();
            UpdateAutoContinueMinLengthVisibility(_vm.AutoContinueEnabled);

            MemoryToggle.IsOn = _vm.MemoryEnabled;
            NoSpeakToggle.IsOn = _vm.NoSpeakForUser;
            EnterSendsToggle.IsOn = _vm.EnterSends;

            // Response language choices
            ResponseLanguageCombo.Items.Clear();
            var selected = 0;
            for (int i = 0; i < ResponseLanguageHelper.Choices.Count; i++)
            {
                var choice = ResponseLanguageHelper.Choices[i];
                ResponseLanguageCombo.Items.Add(new ComboBoxItem { Content = choice.Value, Tag = choice.Key });
                if (string.Equals(choice.Key, _vm.ResponseLanguage, StringComparison.OrdinalIgnoreCase))
                    selected = i;
            }
            ResponseLanguageCombo.SelectedIndex = selected;
        }

        private void OnNotePositionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (NoteDepthRow == null) return;
            UpdateNoteDepthVisibility(NotePositionCombo.SelectedIndex);
        }

        private void UpdateNoteDepthVisibility(int position)
            => NoteDepthRow.Visibility = position == 1 ? Visibility.Visible : Visibility.Collapsed;

        private void OnNoteDepthChanged(object sender, RangeBaseValueChangedEventArgs e)
            => UpdateNoteDepthLabel();

        private void UpdateNoteDepthLabel()
        {
            if (NoteDepthLabel == null || NoteDepthSlider == null) return;
            NoteDepthLabel.Text = $"Depth (messages from bottom): {(int)Math.Round(NoteDepthSlider.Value)}";
        }

        private void OnNoteIntervalChanged(object sender, TextChangedEventArgs e)
        {
            if (NoteIntervalHint == null) return;
            if (int.TryParse(NoteIntervalBox.Text, out int interval))
                UpdateIntervalHint(Math.Max(0, Math.Min(100, interval)));
        }

        private void OnAutoContinueToggled(object sender, RoutedEventArgs e)
        {
            if (AutoContinueMinLengthRow == null) return;
            UpdateAutoContinueMinLengthVisibility(AutoContinueToggle.IsOn);
        }

        // Long-term memory keeps applying at once, as it did before; Save writes it too.
        private void OnMemoryToggled(object sender, RoutedEventArgs e)
        {
            _vm.MemoryEnabled = MemoryToggle.IsOn;
            App.Settings.SetMemoryEnabled(MemoryToggle.IsOn);
        }

        private void UpdateAutoContinueMinLengthVisibility(bool enabled)
            => AutoContinueMinLengthRow.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;

        private void UpdateIntervalHint(int interval)
            => NoteIntervalHint.Text = interval <= 1 ? "every message" : $"every {interval} messages";

        private void OnBackClick(object sender, RoutedEventArgs e) => App.Navigation.GoBack();

        private void OnSaveClick(object sender, RoutedEventArgs e)
        {
            _vm.AuthorsNoteContent  = AuthorsNoteBox.Text;
            _vm.AuthorsNotePosition = Math.Max(0, NotePositionCombo.SelectedIndex);
            _vm.AuthorsNoteDepth    = (int)Math.Round(NoteDepthSlider.Value);
            if (int.TryParse(NoteIntervalBox.Text, out int i)) _vm.AuthorsNoteInterval = Math.Max(0, Math.Min(100, i));
            _vm.AuthorsNoteRole = Math.Max(0, NoteRoleCombo.SelectedIndex);

            _vm.AutoContinueEnabled = AutoContinueToggle.IsOn;
            if (int.TryParse(AutoContinueMinLengthBox.Text, out int ml))
                _vm.AutoContinueMinLength = Math.Max(0, Math.Min(5000, ml));

            _vm.MemoryEnabled  = MemoryToggle.IsOn;
            _vm.NoSpeakForUser = NoSpeakToggle.IsOn;
            _vm.EnterSends     = EnterSendsToggle.IsOn;
            _vm.ResponseLanguage =
                (ResponseLanguageCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "";

            _vm.Save();
        }
    }
}
