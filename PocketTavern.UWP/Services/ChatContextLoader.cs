using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json;
using PocketTavern.UWP.Data;
using PocketTavern.UWP.Models;

namespace PocketTavern.UWP.Services
{
    /// <summary>
    /// Loads the full <see cref="ChatContext"/> needed by <see cref="PromptBuilder"/>.
    /// Port of Android LocalRepository.loadChatContext: merges persona, Author's Note,
    /// World Info (attached lorebook + embedded character book) and the selected templates.
    /// </summary>
    public static class ChatContextLoader
    {
        /// <param name="character">The character being chatted with.</param>
        /// <param name="chatNote">Per-chat Author's Note metadata (first message's ChatMetadata).
        /// Takes priority over the global note when its prompt is not blank.</param>
        /// <param name="personaLorebook">Optional lorebook attached to the active persona; its
        /// entries are scanned together with the character's.</param>
        public static async Task<ChatContext> LoadAsync(
            Character character,
            ChatMessageMetadata chatNote = null,
            string personaLorebook = null)
        {
            if (character == null) throw new ArgumentNullException(nameof(character));
            var settings = App.Settings;

            // Templates
            InstructTemplate instructTemplate = null;
            ContextTemplate contextTemplate = null;
            var systemPrompt = "";
            try
            {
                var selectedInstruct = settings.GetSelectedInstructPreset();
                var selectedContext = settings.GetSelectedContextPreset();
                var selectedSysprompt = settings.GetSelectedSyspromptPreset();
                if (!string.IsNullOrEmpty(selectedInstruct))
                    instructTemplate = await App.Presets.GetInstructTemplateAsync(selectedInstruct);
                if (!string.IsNullOrEmpty(selectedContext))
                    contextTemplate = await App.Presets.GetContextTemplateAsync(selectedContext);
                if (!string.IsNullOrEmpty(selectedSysprompt))
                    systemPrompt = (await App.Presets.GetSyspromptPresetAsync(selectedSysprompt))?.Content ?? "";
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("ChatContextLoader", "Failed to load templates", ex);
            }

            // Persona
            var persona = new UserPersonaInfo
            {
                Name = settings.GetUserPersonaName(),
                Description = settings.GetUserPersonaDesc(),
                Position = settings.GetUserPersonaPosition(),
                Depth = settings.GetUserPersonaDepth(),
                Role = settings.GetUserPersonaRole(),
                NoSpeakForUser = settings.GetNoSpeakForUser()
            };

            // Author's Note: per-chat metadata takes priority, falls back to the global note
            AuthorsNote authorsNote;
            if (chatNote != null && !string.IsNullOrWhiteSpace(chatNote.NotePrompt))
            {
                authorsNote = new AuthorsNote
                {
                    Content = chatNote.NotePrompt,
                    Interval = chatNote.NoteInterval ?? 1,
                    Depth = chatNote.NoteDepth ?? 4,
                    Position = chatNote.NotePosition ?? 0,
                    Role = chatNote.NoteRole ?? 0
                };
            }
            else
            {
                authorsNote = new AuthorsNote
                {
                    Content = settings.GetGlobalAuthorsNoteContent(),
                    Depth = settings.GetGlobalAuthorsNoteDepth(),
                    Interval = settings.GetGlobalAuthorsNoteInterval(),
                    Position = settings.GetGlobalAuthorsNotePosition(),
                    Role = settings.GetGlobalAuthorsNoteRole()
                };
            }

            // Embedded character book — entries feed WorldInfoEntries and the book's own scan
            // settings feed WorldInfoSettings below.
            CharacterBook characterBook = null;
            if (!string.IsNullOrWhiteSpace(character.CharacterBookJson))
            {
                try { characterBook = JsonConvert.DeserializeObject<CharacterBook>(character.CharacterBookJson); }
                catch (Exception ex) { DebugLogger.LogError("ChatContextLoader", "Failed to parse character book", ex); }
            }

            var worldInfoEntries = new List<WorldInfoEntry>();
            var loreBooks = new LoreBookStorage();

            // 1. Attached global lorebook
            if (!string.IsNullOrWhiteSpace(character.AttachedWorldInfo))
                worldInfoEntries.AddRange(await loreBooks.LoadLorebookAsync(character.AttachedWorldInfo));

            // 2. Embedded character book
            if (characterBook?.Entries != null)
            {
                foreach (var entry in characterBook.Entries)
                {
                    if (entry == null) continue;
                    worldInfoEntries.Add(new WorldInfoEntry
                    {
                        Uid = (entry.Id ?? 0).ToString(),
                        Keys = entry.Keys ?? new List<string>(),
                        SecondaryKeys = entry.SecondaryKeys ?? new List<string>(),
                        Content = entry.Content ?? "",
                        Comment = string.IsNullOrWhiteSpace(entry.Comment) ? (entry.Name ?? "") : entry.Comment,
                        Constant = entry.Constant,
                        Selective = entry.Selective,
                        Order = entry.InsertionOrder,
                        Position = entry.Position == "after_char" ? 1 : 0,
                        Depth = 4,
                        Probability = 100,
                        Enabled = entry.Enabled,
                        CaseSensitive = entry.CaseSensitive
                    });
                }
            }

            // 3. Persona-attached lorebook (skipped when it is the same book as the character's)
            if (!string.IsNullOrWhiteSpace(personaLorebook) &&
                !string.Equals(personaLorebook, character.AttachedWorldInfo, StringComparison.OrdinalIgnoreCase))
            {
                worldInfoEntries.AddRange(await loreBooks.LoadLorebookAsync(personaLorebook));
            }

            // Embedded book's own scan settings (scan_depth / token_budget / recursive_scanning)
            // override the defaults.
            var worldInfoSettings = new WorldInfoSettings();
            if (characterBook != null)
            {
                worldInfoSettings.Depth = characterBook.ScanDepth ?? worldInfoSettings.Depth;
                worldInfoSettings.BudgetCap = characterBook.TokenBudget ?? 0;
                worldInfoSettings.Recursive = characterBook.RecursiveScanning;
            }

            return new ChatContext
            {
                CharacterName = character.Name ?? "",
                CharacterDescription = character.Description ?? "",
                CharacterPersonality = character.Personality ?? "",
                CharacterScenario = character.Scenario ?? "",
                CharacterFirstMessage = character.FirstMessage ?? "",
                CharacterMessageExamples = character.MessageExample ?? "",
                CharacterSystemPrompt = character.SystemPrompt ?? "",
                CharacterPostHistoryInstructions = character.PostHistoryInstructions ?? "",
                UserPersona = persona,
                AuthorsNote = authorsNote,
                WorldInfoEntries = worldInfoEntries,
                WorldInfoSettings = worldInfoSettings,
                InstructTemplate = instructTemplate,
                ContextTemplate = contextTemplate,
                SystemPromptPreset = systemPrompt,
                IsLoaded = true,
                LastModified = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            };
        }
    }
}
