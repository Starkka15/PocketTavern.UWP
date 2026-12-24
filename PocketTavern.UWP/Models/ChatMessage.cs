using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;

namespace PocketTavern.UWP.Models
{

    public class ChatMessageMetadata
    {
        public string NotePrompt { get; set; }
        public int? NoteInterval { get; set; }
        public int? NoteDepth { get; set; }
        public int? NotePosition { get; set; }
        public int? NoteRole { get; set; }
    }

    public class ChatMessage : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        private void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        public string Id { get; set; } = Guid.NewGuid().ToString();

        private string _content = "";
        public string Content
        {
            get => _content;
            set
            {
                if (_content == value) return;
                _content = value;
                Notify(nameof(Content));
                Notify(nameof(HasContent));
                Notify(nameof(ShowBubble));
            }
        }
        public bool IsUser { get; set; }
        public bool IsNarrator { get; set; } = false;
        public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.Now;
        public string IntegritySlug { get; set; }
        public ChatMessageMetadata ChatMetadata { get; set; }
        public string SenderName { get; set; }
        // Avatar file of the sender in group chats (null in 1-on-1 chats).
        public string SenderAvatar { get; set; }
        public string RawContent { get; set; }

        private List<MessageHeaderEntry> _extensionHeaders = new List<MessageHeaderEntry>();
        public List<MessageHeaderEntry> ExtensionHeaders
        {
            get => _extensionHeaders;
            set
            {
                _extensionHeaders = value ?? new List<MessageHeaderEntry>();
                Notify(nameof(ExtensionHeaders));
                Notify(nameof(HasHeaders));
                Notify(nameof(HeaderText));
            }
        }

        private bool _headersExpanded;
        /// <summary>UI only: header collapsible text is shown (toggled by tapping the header).</summary>
        public bool HeadersExpanded
        {
            get => _headersExpanded;
            set
            {
                if (_headersExpanded == value) return;
                _headersExpanded = value;
                Notify(nameof(HeadersExpanded));
                Notify(nameof(HeaderText));
            }
        }

        /// <summary>True when any header carries collapsible text.</summary>
        public bool HasCollapsibleHeaders => ExtensionHeaders != null
            && ExtensionHeaders.Exists(h => !string.IsNullOrWhiteSpace(h.CollapsibleText));

        private string _imagePath;
        public string ImagePath
        {
            get => _imagePath;
            set
            {
                if (_imagePath == value) return;
                _imagePath = value;
                Notify(nameof(ImagePath));
                Notify(nameof(HasImage));
                Notify(nameof(ShowBubble));
                Notify(nameof(ImageUri));
            }
        }

        public List<string> Alternates { get; set; } = new List<string>();

        private int _currentSwipeIndex = 0;
        public int CurrentSwipeIndex
        {
            get => _currentSwipeIndex;
            set
            {
                if (_currentSwipeIndex == value) return;
                _currentSwipeIndex = value;
                NotifySwipeChanged();
            }
        }

        // Reasoning/thinking content from models like DeepSeek R1 (shown collapsed in UI).
        // Persisted with the message the way Android does ("reasoning" in the message extras).
        private string _reasoning;
        public string Reasoning
        {
            get => _reasoning;
            set
            {
                if (_reasoning == value) return;
                _reasoning = value;
                Notify(nameof(Reasoning));
                Notify(nameof(HasReasoning));
                Notify(nameof(ShowReasoningBlock));
                Notify(nameof(ShowBubble));
            }
        }

        // UI-only state for the collapsible reasoning block (never persisted).
        private bool _reasoningExpanded;
        public bool ReasoningExpanded
        {
            get => _reasoningExpanded;
            set
            {
                if (_reasoningExpanded == value) return;
                _reasoningExpanded = value;
                Notify(nameof(ReasoningExpanded));
                Notify(nameof(ReasoningChevron));
            }
        }

        // UI-only: false when the user picked "Hide Reasoning" in the chat menu.
        private bool _reasoningBubblesEnabled = true;
        public bool ReasoningBubblesEnabled
        {
            get => _reasoningBubblesEnabled;
            set
            {
                if (_reasoningBubblesEnabled == value) return;
                _reasoningBubblesEnabled = value;
                Notify(nameof(ReasoningBubblesEnabled));
                Notify(nameof(ShowReasoningBlock));
                Notify(nameof(ShowBubble));
            }
        }

        // UI-only: true while this message's reasoning is still streaming in.
        private bool _isReasoningStreaming;
        public bool IsReasoningStreaming
        {
            get => _isReasoningStreaming;
            set
            {
                if (_isReasoningStreaming == value) return;
                _isReasoningStreaming = value;
                Notify(nameof(IsReasoningStreaming));
                Notify(nameof(ReasoningLabel));
            }
        }

        public bool HasReasoning => !string.IsNullOrWhiteSpace(_reasoning);
        public bool ShowReasoningBlock => !IsUser && HasReasoning && _reasoningBubblesEnabled;
        public string ReasoningChevron => _reasoningExpanded ? "\u25BE" : "\u25B8";
        public string ReasoningLabel => _isReasoningStreaming ? "Reasoning..." : "Reasoning";

        // Template helpers: which of the three bubble layouts this message uses.
        public bool IsCharacterBubble => !IsUser && !IsNarrator;
        public bool IsNarratorBubble => !IsUser && IsNarrator;
        public bool HasContent => !string.IsNullOrWhiteSpace(_content);
        // False for a still-empty streaming placeholder, so no blank bubble is drawn.
        public bool ShowBubble => HasContent || HasImage || ShowReasoningBlock;

        public int SwipeCount => Alternates?.Count ?? 0;
        public bool HasPrevSwipe => CurrentSwipeIndex > 0;
        public bool HasNextSwipe => Alternates != null && CurrentSwipeIndex < Alternates.Count - 1;
        public string SwipeLabel => (CurrentSwipeIndex + 1) + "/" + SwipeCount;

        public void NotifySwipeChanged()
        {
            Notify(nameof(CurrentSwipeIndex));
            Notify(nameof(SwipeCount));
            Notify(nameof(HasPrevSwipe));
            Notify(nameof(HasNextSwipe));
            Notify(nameof(SwipeLabel));
        }

        public bool HasHeaders => ExtensionHeaders != null && ExtensionHeaders.Count > 0
            && ExtensionHeaders.Exists(h => !string.IsNullOrEmpty(h.Text));
        public string HeaderText
        {
            get
            {
                if (ExtensionHeaders == null) return "";
                var parts = new List<string>();
                foreach (var h in ExtensionHeaders)
                {
                    if (string.IsNullOrEmpty(h.Text)) continue;
                    if (string.IsNullOrWhiteSpace(h.CollapsibleText))
                        parts.Add(h.Text);
                    else if (_headersExpanded)
                        parts.Add("\u25BE " + h.Text + "\n" + h.CollapsibleText);
                    else
                        parts.Add("\u25B8 " + h.Text);
                }
                // One header per line once any of them is opened; otherwise a single compact line
                return string.Join(_headersExpanded && HasCollapsibleHeaders ? "\n" : "  ·  ", parts);
            }
        }

        public bool HasImage => !string.IsNullOrEmpty(ImagePath);
        public string ImageFullPath => HasImage
            ? System.IO.Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, ImagePath)
            : null;
        public Uri ImageUri => HasImage
            ? new Uri("file:///" + ImageFullPath.Replace('\\', '/'))
            : null;

        /// <summary>Field-for-field copy that keeps the Id (mirrors Kotlin's data-class copy()).</summary>
        public ChatMessage Clone()
        {
            return new ChatMessage
            {
                Id = Id,
                Content = Content,
                IsUser = IsUser,
                IsNarrator = IsNarrator,
                Timestamp = Timestamp,
                IntegritySlug = IntegritySlug,
                ChatMetadata = ChatMetadata,
                SenderName = SenderName,
                SenderAvatar = SenderAvatar,
                RawContent = RawContent,
                ExtensionHeaders = ExtensionHeaders != null
                    ? new List<MessageHeaderEntry>(ExtensionHeaders) : new List<MessageHeaderEntry>(),
                ImagePath = ImagePath,
                Alternates = Alternates != null ? new List<string>(Alternates) : new List<string>(),
                CurrentSwipeIndex = CurrentSwipeIndex,
                Reasoning = Reasoning,
                ReasoningBubblesEnabled = ReasoningBubblesEnabled
            };
        }

        public void AddAlternate(string text)
        {
            if (Alternates == null) Alternates = new List<string>();
            if (CurrentSwipeIndex < Alternates.Count)
                Alternates[CurrentSwipeIndex] = Content;
            else
                Alternates.Add(Content);
            Alternates.Add(text);
            CurrentSwipeIndex = Alternates.Count - 1;
            Content = text;
            NotifySwipeChanged();
        }

        public void StoreCurrentAsAlternate()
        {
            if (Alternates == null) Alternates = new List<string>();
            if (Alternates.Count == 0)
            {
                Alternates.Add(Content);
                NotifySwipeChanged();
            }
        }

        public string SwipeLeft()
        {
            if (!HasPrevSwipe) return Content;
            Alternates[CurrentSwipeIndex] = Content;
            CurrentSwipeIndex--;
            Content = Alternates[CurrentSwipeIndex];
            return Content;
        }

        public string SwipeRight()
        {
            if (!HasNextSwipe) return Content;
            Alternates[CurrentSwipeIndex] = Content;
            CurrentSwipeIndex++;
            Content = Alternates[CurrentSwipeIndex];
            return Content;
        }
    }

    public class GroupChatMessage
    {
        public string Id { get; set; } = Guid.NewGuid().ToString();
        public string Content { get; set; } = "";
        public bool IsUser { get; set; }
        public bool IsSystem { get; set; } = false;
        public string SenderName { get; set; }
        public string SenderAvatar { get; set; }
        public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.Now;
        public string ImagePath { get; set; }
    }
}
