using System;
using System.Threading.Tasks;
using Windows.Media.SpeechRecognition;

namespace PocketTavern.UWP.Services
{
    public class VoiceInputResult
    {
        /// <summary>Recognized text, or "" when nothing was heard or the user canceled.</summary>
        public string Text { get; set; } = "";
        /// <summary>User-facing error message, or null when there was no error.</summary>
        public string Error { get; set; }
    }

    /// <summary>
    /// Speech-to-text for the chat input bar (Android: RecognizerIntent.ACTION_RECOGNIZE_SPEECH,
    /// free-form language model). Uses the system dictation grammar and the system listening UI.
    /// Needs the "microphone" DeviceCapability in Package.appxmanifest.
    /// Must be called on the UI thread.
    /// </summary>
    public static class VoiceInputService
    {
        // HRESULT returned when the user has not accepted the speech privacy policy
        // (Settings > Privacy > Speech), which the online dictation grammar requires.
        private const int HResultPrivacyStatementDeclined = unchecked((int)0x80045509);
        // HRESULT for "no audio capture device" (no microphone present)
        private const int HResultNoCaptureDevices = unchecked((int)0xC00DABE0);

        private static bool _busy;

        public static bool IsBusy => _busy;

        public static async Task<VoiceInputResult> RecognizeAsync()
        {
            var output = new VoiceInputResult();
            if (_busy) return output;
            _busy = true;

            SpeechRecognizer recognizer = null;
            try
            {
                recognizer = new SpeechRecognizer();
                recognizer.Constraints.Add(
                    new SpeechRecognitionTopicConstraint(SpeechRecognitionScenario.Dictation, "dictation"));

                var compiled = await recognizer.CompileConstraintsAsync();
                if (compiled.Status != SpeechRecognitionResultStatus.Success)
                {
                    output.Error = "Voice input is not available (" + compiled.Status + ").";
                    return output;
                }

                recognizer.UIOptions.AudiblePrompt = "Speak now";
                recognizer.UIOptions.ExampleText = "";
                recognizer.UIOptions.IsReadBackEnabled = false;
                recognizer.UIOptions.ShowConfirmation = false;

                var result = await recognizer.RecognizeWithUIAsync();
                if (result.Status == SpeechRecognitionResultStatus.Success)
                {
                    output.Text = (result.Text ?? "").Trim();
                }
                else if (result.Status != SpeechRecognitionResultStatus.UserCanceled)
                {
                    output.Error = "Voice input failed (" + result.Status + ").";
                }
            }
            catch (UnauthorizedAccessException)
            {
                output.Error = "Microphone access was denied. Allow the microphone for PocketTavern in Settings > Privacy > Microphone.";
            }
            catch (TaskCanceledException)
            {
                // Listening UI dismissed — not an error
            }
            catch (Exception ex)
            {
                if (ex.HResult == HResultPrivacyStatementDeclined)
                    output.Error = "Speech recognition is turned off. Turn on the speech service in Settings > Privacy > Speech, inking & typing, then try again.";
                else if (ex.HResult == unchecked((int)0x80070005))
                    output.Error = "Microphone access was denied. Allow the microphone for PocketTavern in Settings > Privacy > Microphone.";
                else if (ex.HResult == HResultNoCaptureDevices)
                    output.Error = "No microphone was found.";
                else
                    output.Error = "Voice input failed: " + ex.Message;
            }
            finally
            {
                try { recognizer?.Dispose(); } catch { }
                _busy = false;
            }
            return output;
        }

        /// <summary>Android behavior: recognized text is appended to whatever is already typed.</summary>
        public static string AppendToInput(string current, string spoken)
        {
            if (string.IsNullOrWhiteSpace(spoken)) return current ?? "";
            return string.IsNullOrWhiteSpace(current) ? spoken : current + " " + spoken;
        }
    }
}
