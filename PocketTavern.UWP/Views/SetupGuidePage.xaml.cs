using System;
using Windows.UI;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace PocketTavern.UWP.Views
{
    /// <summary>
    /// Help / setup guide. Mirrors Android's SetupGuideScreen: a list of collapsible topics.
    /// Content lives in <see cref="GuideSections"/>; each line is one of
    ///   "# text"  sub-heading
    ///   "- text"  bullet
    ///   "? text"  question / problem title
    ///   "text"    paragraph
    /// </summary>
    public sealed partial class SetupGuidePage : Page
    {
        private sealed class GuideSection
        {
            public GuideSection(string title, bool expanded, params string[] lines)
            {
                Title = title;
                Expanded = expanded;
                Lines = lines;
            }

            public string Title { get; }
            public bool Expanded { get; }
            public string[] Lines { get; }
        }

        private static readonly GuideSection[] GuideSections =
        {
            new GuideSection("Getting Started", true,
                "# Step 1 — Get Some Characters",
                "- Import a card — Go to Characters, tap the import button, and pick a .png or .charx character card from your device.",
                "- Create a character — Tap \"Create Character\" on the home screen to build one from scratch with name, description, personality, scenario, and messages.",
                "- Browse online — Tap \"Search Cards\" on the home screen to search and import community characters from CharaVault and the other card sites.",
                "- Coming from SillyTavern? Use Settings → Import from SillyTavern to bring your characters, chats, and lorebooks over.",
                "# Step 2 — Connect an LLM Backend",
                "Open Settings → API Configuration and select your API type.",
                "- Local backends (KoboldCpp, llama.cpp, Ollama, etc.): Enter your PC's local IP address and port (e.g. http://192.168.1.100:5001). Your device must be on the same Wi-Fi network.",
                "- Cloud APIs (OpenAI, Claude, Groq, etc.): Select Chat Completion, pick the provider, enter your API key, then refresh the model list and pick a model.",
                "- Tap Test Connection to verify.",
                "# Step 3 — Start Chatting",
                "- Go to Characters and tap a character to open a chat.",
                "- Type a message and tap Send. The AI response streams in as it is written.",
                "- Your chat is saved automatically. Find it again under Recent Chats or by tapping the character."),

            new GuideSection("Home Screen", false,
                "The home screen is your main hub:",
                "- Characters — Browse, import, and manage your character cards.",
                "- Recent Chats — Your latest conversations, most recently active first. Tap any chat to jump back in.",
                "- Create Character — Jumps directly to the character creation form.",
                "- Search Cards — Browse and import community characters.",
                "- Settings — All app settings and configuration.",
                "The active theme can replace the logo, add a background, particle effects, and music here.",
                "When a newer version of PocketTavern has been released, a prompt appears with a button that opens the release page."),

            new GuideSection("Chat", false,
                "# Sending Messages",
                "- Type in the message box at the bottom and tap Send. The reply streams in while it is being generated.",
                "- By default the keyboard's Enter key also sends. Turn that off under Settings → Context Settings → Chat Input to have Enter start a new line instead.",
                "- Voice input — Tap the microphone next to the message box and speak. The recognized text is added to what you have typed; nothing is sent until you tap Send. Windows asks for microphone permission the first time.",
                "# Chat Commands",
                "Type these in the message box instead of a normal message:",
                "- /sys text — Insert a narrator message without asking the AI for a reply.",
                "- /ooc text — Give the AI an out-of-character instruction. The instruction itself is not added to the chat; the reply is.",
                "- /persona name — Use a different persona name for the rest of this session.",
                "- /addlore text — Add a dated entry to the shared world book of the group this character belongs to.",
                "- /scanlore [N] — Have the AI read the last N messages (30 if you leave N out) and suggest world book entries. You can edit or uncheck each one before adding them.",
                "/addlore and /scanlore need the character to be a member of a group, because the entries go into that group's world book.",
                "- A reply keeps generating if you switch apps or the screen turns off, for as long as Windows allows the app to run in the background.",
                "# Controls Below Messages",
                "- Stop — While the AI is generating, tap Stop to abort. The partial response is kept.",
                "- Regenerate — Replace the last AI message with a fresh one.",
                "- Continue — Append more text to the last AI response without starting a new message.",
                "# Alternative Responses (Swipes)",
                "- Each AI message can hold several alternative responses. A counter such as \"1/3\" shows which one you are looking at.",
                "- Use the arrows (or Previous / Next in the message menu) to move between them. All alternatives are saved.",
                "# Message Menu",
                "Press and hold (or right-click) a message to open its menu:",
                "- Edit — Change the message text.",
                "- Copy — Copy the message to the clipboard.",
                "- Delete — Remove just that message.",
                "- Delete From Here — Remove this message and everything after it.",
                "- Play TTS / Stop TTS — Shown when Text-to-Speech is enabled.",
                "- Fork From Here — Copy the chat up to this message into a new chat and switch to it. The original chat is left as it was.",
                "- Regenerate — On the last AI message; the old reply is kept as a swipe.",
                "- Save Image / Delete Image — On generated images. Saved images go to Pictures\\PocketTavern.",
                "- Extensions can add their own actions here, such as Scene Painter's image options.",
                "# Reasoning (Thinking)",
                "- When Show Reasoning Tokens is on for your API and the model sends its reasoning, it appears in a collapsible block above the reply. It is open while the model thinks and closes when the reply starts; tap it to open it again.",
                "- Hide Reasoning / Show Reasoning in the top bar menu hides or shows these blocks. The reasoning is saved with the chat either way.",
                "# Images and Avatars",
                "- Tap the character's avatar in the top bar, or any generated image, to view it full screen. Pinch or double-tap to zoom; Back closes it.",
                "# Top Bar Menu",
                "- Chat History — View and switch between saved chats for this character. The pencil button renames a chat.",
                "- Export Chat — Save the current chat as a .jsonl file in a place you choose.",
                "- New Chat — Start a fresh conversation. If the character has alternate greetings, you can pick the opening message.",
                "- Character Settings / Edit Character — Per-character options and the card editor.",
                "- Upload Background / Clear Background — Set or remove this character's chat background.",
                "- Change Model — Pick another model from your current API without leaving the chat.",
                "- Image Gallery — Every image generated in this character's chats.",
                "- Memory — View, edit, or clear the long-term memory of this chat (see below).",
                "- Debug Log — The app's log, for troubleshooting.",
                "- Clear Chat, Delete Chat, Delete Character — Destructive actions, each with a confirmation.",
                "# Also in Chat",
                "- Author's Note — A note injected near the end of the context to steer the reply.",
                "- Message search — Find text in the current chat.",
                "- Status line — Shows the current API and model above the input box.",
                "- Quick Reply — When the Quick Reply extension is on, preset buttons appear above the input box.",
                "- Long-term memory — Old messages are summarized into a memory block so the AI remembers earlier sessions. When the block grows too long it is condensed automatically. Turn it on or off under Settings → Context Settings.",
                "- Memory editor — Top bar menu → Memory shows that summary. Edit it to correct anything the summarizer got wrong, or clear it to start fresh.",
                "- No opening message? When a card has no greeting, a new chat offers to generate one from the card info. You can use it, generate again, or skip.",
                "- Auto-Continue — Automatically asks for more when a reply stops short of the minimum length (up to 3 times per message). Set it under Settings → Context Settings."),

            new GuideSection("Characters & Cards", false,
                "# Character List",
                "- Tap a character to start or resume a chat.",
                "- Press and hold a character for its menu: Chat, Edit, Toggle Favorite, and more.",
                "- Tap + to create a new character, or the import button to import a .png or .charx card.",
                "- Switch between Characters and Groups with the title dropdown.",
                "- If an imported card is not in English, PocketTavern offers to translate its fields using your connected LLM.",
                "# Creating / Editing a Character",
                "The character editor has these tabs:",
                "- Basic — Name (required) and avatar. Pick an image or use Generate with AI.",
                "- Personality — Description, Personality, and Scenario.",
                "- Messages — First Message, Alternate Greetings, and Example Dialogue.",
                "- Advanced — Character System Prompt, Post-History Instructions, and the embedded Character Lorebook.",
                "- Meta — Tags and Creator Notes.",
                "# Character Settings (Per-Character)",
                "Open from the chat's top bar menu:",
                "- World Info / Lorebook — Attach a lorebook to this character.",
                "- System Prompt and Post-History Instructions — Override the global prompts for this character only.",
                "- Author's Note — Per-character note with depth and role.",
                "- Talkativeness — How often this character speaks in group chats.",
                "- TTS Voice — A voice override for this character. \"Default\" uses the global TTS settings.",
                "- Personal Notes — Private notes that are never sent to the AI or embedded in the card."),

            new GuideSection("Group Chats", false,
                "Chat with several AI characters at once.",
                "# Creating a Group",
                "- Go to Characters, switch to Groups with the title dropdown, and tap +.",
                "- Enter a group name, select the members, and tap Create.",
                "# Group Settings",
                "Open Group Settings inside a group chat to change how characters take turns:",
                "- Natural — Characters respond in a natural conversational order.",
                "- List (all respond) — Every character responds in list order.",
                "- Pooled (random) — Characters are drawn from a pool.",
                "- Manual — You choose which character responds each turn.",
                "- You can also set a group system prompt, let characters respond to themselves, and choose whether regenerating swaps or appends.",
                "# Group Commands",
                "- /sysauto [hint] — Have the AI write a narrator line for the scene, optionally steered by your hint.",
                "- /addlore text — Add a dated entry to the group's shared world book.",
                "- /scanlore [N] — Have the AI suggest world book entries from the last N messages (30 by default); review them before adding.",
                "The group's World Book (top bar menu) is shared by all members and is also used when you chat with a member one-on-one."),

            new GuideSection("LLM Backends", false,
                "# API Configuration",
                "- Go to Settings → API Configuration.",
                "- Select the API type (Text Completion or Chat Completion) and the backend or provider.",
                "- Enter the server URL and API key (if required).",
                "- Refresh the model list, select your model, then tap Test Connection.",
                "# Text Completion Backends",
                "For servers that take a raw text prompt:",
                "- KoboldCpp — http://[YOUR-IP]:5001 (start with --host 0.0.0.0)",
                "- llama.cpp — http://[YOUR-IP]:8080",
                "- Ollama — http://[YOUR-IP]:11434 (set OLLAMA_HOST=0.0.0.0)",
                "- Text Gen WebUI, vLLM, Aphrodite, TabbyAPI",
                "- Cloud: Together AI, OpenRouter, Infermatic AI, Featherless, Mancer, DreamGen, HuggingFace",
                "# Chat Completion Backends",
                "For APIs that use the chat message format:",
                "- OpenAI, Claude, Google AI Studio (Gemini), Vertex AI",
                "- DeepSeek, Mistral AI, Groq, Cohere, Perplexity",
                "- OpenRouter, NanoGPT, xAI (Grok), Fireworks, AI21, Pollinations, and more",
                "- Custom — any OpenAI-compatible endpoint via a custom URL",
                "# Vertex AI",
                "- Vertex AI signs in with a Google Cloud service account instead of a plain API key.",
                "- In the Google Cloud console, create a service account with access to Vertex AI and download its JSON key file.",
                "- In Settings → API Configuration choose Chat Completion → Google Vertex AI, then load that JSON file under Service Account. The key is stored on this device only.",
                "- Refresh the model list and pick a model. Remove the key from the same place at any time.",
                "# Connection Profiles",
                "Settings → Connection Profiles saves several API configurations so you can switch between them instantly, for example between a local model and a cloud one."),

            new GuideSection("Image Generation", false,
                "# Supported Backends",
                "- SD WebUI / Forge — Local server (start it with the --api flag). Enter its URL in settings.",
                "- ComfyUI — Local node-graph server. Enter its URL in settings.",
                "- DALL-E (OpenAI), Stability AI, HuggingFace, NanoGPT — Cloud APIs. Enter your API key.",
                "- Pollinations — Pay-as-you-go cloud API. Enter your API key.",
                "# Generating from Chat",
                "- Tap the Generate image button in the chat.",
                "- Your LLM writes an image prompt from the conversation. Edit it if you like, then generate.",
                "- Finished images are added to the chat and collected in the Image Gallery.",
                "- Turn on \"Enable Image Generation\" under Settings → Image Generation first.",
                "- The bundled Scene Painter extension adds \"Send background image\", \"Send a picture of yourself\", and \"Send this scene\" to the message menu.",
                "# Avatar Generation",
                "When creating or editing a character, use Generate with AI on the Basic tab to make an avatar with your image backend.",
                "# Settings",
                "Settings → Image Generation: backend, URL / API key, model and sampler, steps, CFG scale, seed (-1 = random), resolution, and negative prompt. Use Test Connection to check that the backend is reachable."),

            new GuideSection("Text-to-Speech (TTS)", false,
                "# Providers",
                "- System TTS — Uses the speech voices installed in Windows. Works offline.",
                "- OpenAI-Compatible — Sends text to any server implementing POST /v1/audio/speech. Works with OpenAI, Kokoro, AllTalk, XTTS, and others.",
                "# Configuration",
                "Go to Settings → Text-to-Speech:",
                "- Provider — System or OpenAI-Compatible.",
                "- Auto-play — Speak new AI messages as they arrive.",
                "- Speed — Playback rate.",
                "- Voice — Pick from the available voices.",
                "- Filter mode — What gets spoken: all text, quotes only, or everything except *actions*.",
                "# Per-Character Voices",
                "Each character can have its own voice. Set it in Character Settings under TTS Voice.",
                "# Manual Playback",
                "Press and hold any message and choose Play TTS or Stop TTS, whatever the auto-play setting."),

            new GuideSection("World Info & Lorebooks", false,
                "Lorebooks inject relevant lore into the AI's context automatically, based on what is being discussed.",
                "# How It Works",
                "- Each entry has keywords. When they appear in recent messages, the entry's content is added to the prompt.",
                "- Secondary keys act as an AND-filter: both primary and secondary keywords must match.",
                "- Constant entries are always active.",
                "- Recursive scanning checks activated entries for further keyword matches.",
                "- Regex keys (/pattern/flags) allow advanced matching.",
                "# Entry Settings",
                "- Insertion position and depth.",
                "- Probability — Activation chance (0–100%).",
                "- Token budget — Stops injecting once the budget is used up.",
                "# Attaching Lorebooks",
                "- Globally — Settings → World Info / Lorebooks.",
                "- Per-character — Character Settings → World Info / Lorebook.",
                "- Embedded — Cards with an embedded character book are loaded automatically; view it from the character editor."),

            new GuideSection("User Personas", false,
                "A persona tells the AI who it is talking to.",
                "Go to Settings → Personas to set:",
                "- Avatar and Display Name.",
                "- Description — Injected into the prompt so characters know who you are.",
                "- Injection Position, Depth, and Role — Where and how the description is placed in the prompt.",
                "The page also shows your stats: characters, total chats, and messages sent."),

            new GuideSection("Prompt Building & Templates", false,
                "PocketTavern ships with bundled templates from SillyTavern's open-source library, and you can save your own.",
                "# Instruct Templates",
                "Wrap each message in the correct tokens for your model family — ChatML, Llama 3, Mistral, DeepSeek, Alpaca, and many more. Select one under Settings → Formatting.",
                "# Context Templates",
                "Control how the character description, persona, scenario, world info, and chat history are assembled into the final prompt.",
                "# System Prompt Presets",
                "Ready-to-use system prompts, selected under Settings → Formatting.",
                "# TextGen Presets",
                "Sampler parameter sets for text completion backends. Load and save them under Settings → Text Generation.",
                "# Chat Completion Presets",
                "For chat completion APIs, Settings → Chat Completion Presets holds the sampler settings and the prompt order editor, where you reorder and toggle the prompt blocks."),

            new GuideSection("Generation Settings", false,
                "# Text Completion (Local Backends)",
                "Settings → Text Generation:",
                "- Temperature — Randomness of the output (higher = more creative).",
                "- Top-P, Top-K, Min-P, Top-A — Sampling filters.",
                "- Repetition Penalty — Discourages repetition.",
                "- Max New Tokens — Maximum response length.",
                "- Context Size — How much chat history fits in the prompt.",
                "# Chat Completion (Cloud APIs)",
                "Settings → Chat Completion Presets:",
                "- Temperature, Top-P, Top-K.",
                "- Max Tokens — Maximum response length.",
                "- Frequency Penalty, Presence Penalty.",
                "- Prompt order editor.",
                "# Context Settings",
                "Settings → Context Settings:",
                "- Author's Note — Text injected into every conversation, with depth, interval, position, and role.",
                "- Auto-Continue and Long-Term Memory.",
                "- Don't speak or act for user — Tells the AI never to write your character's dialogue or actions.",
                "- Response language — The AI narrates and speaks in the chosen language, whatever language the card is written in."),

            new GuideSection("Card Search", false,
                "Browse and import community characters from within the app.",
                "- CharaVault — Search the public catalog at charavault.net, or enter the URL of your own self-hosted server. Log in for full access; the NSFW filter is a toggle.",
                "- Chub, RisuRealm, and BotBooru — Pick one as the source in Search Cards to open that site inside the app. Browse it as you would in a web browser; when you download a card there, PocketTavern imports it. Back goes back within the site first.",
                "- Upload to CharaVault — In Characters, press and hold a character and choose Upload to CharaVault to share the card on the server you are logged in to.",
                "- Tap a card to preview it, then Download to save it to your character list.",
                "Cards come from third-party sites. PocketTavern does not host or moderate them."),

            new GuideSection("Extensions", false,
                "# Built-in Extensions",
                "Go to Settings → Extensions to turn these on or off:",
                "- Quick Reply — Preset buttons above the chat input. Buttons can also fire automatically on events such as a new chat or a received message. Configure presets in Quick Reply Settings.",
                "- Regex — Find-and-replace rules applied to AI output or your messages. Supports full regular expressions with capture groups.",
                "- Token Counter — Shows a live estimated token count while you type.",
                "# JavaScript Extensions",
                "Third-party extensions run in a sandboxed web view:",
                "- Tap + in the JavaScript Extensions section.",
                "- Install from URL — Enter the URL of the extension's index.js or its parent folder.",
                "- Browse File — Pick a .js file or a .zip bundle.",
                "- Toggle an extension with the switch on its card. Extensions with settings show them on the card.",
                "- Uninstall removes an installed extension. Bundled extensions such as Scene Painter can only be switched off.",
                "Extensions can react to chat events, inject text into the prompt, add buttons and message actions, generate images, and keep per-chat variables that travel with the chat."),

            new GuideSection("Themes & Appearance", false,
                "# Applying a Theme",
                "Go to Settings → Appearance and tap a theme. Changes apply instantly.",
                "# Built-in Themes",
                "- PocketTavern (default) — Fire & Ice with animated particles.",
                "- Midnight Plum — Purple stars rising with slow-falling diamonds.",
                "- Ember — Warm embers with bright spark accents.",
                "- Sand and Sea — Sandy tones with ocean-blue accents, its own background, logo, and music.",
                "# Importing and Creating Themes",
                "- Import — SillyTavern theme exports (.json) and PocketTavern theme files. ZIP bundles can include theme.json plus a background image, logo, and music.",
                "- Create — The theme builder lets you pick each color and a particle effect and save the result as your own theme.",
                "# Theme Features",
                "- Backgrounds and logos on the home screen.",
                "- Background music while the theme is active.",
                "- Particle effects — embers, snow, bubbles, rain, sparkles, or custom."),

            new GuideSection("Import, Backup & Restore", false,
                "# Import from SillyTavern",
                "- From Server — Settings → Import from SillyTavern. Enter your SillyTavern server URL (and username / password if it uses them) and import. An interrupted import can be resumed.",
                "- From Folder — Copy your SillyTavern data folder (containing characters, worlds, and chats) to the device, then choose Import from Local Folder.",
                "After import, PocketTavern works completely independently.",
                "# Backup",
                "Settings → Export Data saves your characters, lorebooks, and chat history as a SillyTavern-compatible ZIP archive in a location you choose.",
                "# Restore",
                "- Settings → Export Data → Restore from ZIP brings a backup back: characters, chats, group chats, lorebooks, backgrounds, and extensions.",
                "- Backups made by the Android app can be restored here, and backups made here can be restored on Android.",
                "- Restoring overwrites existing data with what is in the backup.",
                "Export a fresh backup first if you are not sure."),

            new GuideSection("Settings Overview", false,
                "# Connection",
                "- API Configuration — Backend type, URL, API key, and model.",
                "- Connection Profiles — Save and switch between API configurations.",
                "- Image Generation — Image backends and their options.",
                "# Generation",
                "- Text Generation — Sampler settings and presets for text completion backends.",
                "- Chat Completion Presets — Sampling presets and the prompt order editor.",
                "- Formatting — Instruct templates, context templates, and system prompts.",
                "# World & Characters",
                "- World Info / Lorebooks, Context Settings, and Personas.",
                "# Appearance & Audio",
                "- Appearance — Themes, colors, and particle effects.",
                "- Text-to-Speech — Voice provider, speed, and filter mode.",
                "- Language — The app language. The AI can be told to respond in the selected language.",
                "# Utilities",
                "- Extensions, Card Search, Import from SillyTavern, and Export Data.",
                "- Debug Log — Turn logging on, then copy or share the log when reporting a problem.",
                "- Storage Browser — Character files on disk versus the index (with Rescan), plus a browser for all app files.",
                "- Help & Setup Guide — This screen."),

            new GuideSection("Frequently Asked Questions", false,
                "? How do I connect to KoboldCpp on my PC?",
                "1) Start KoboldCpp with --host 0.0.0.0 so it listens on the network. 2) Find your PC's local IP (e.g. 192.168.1.100). 3) In PocketTavern: Settings → API Configuration → enter http://192.168.1.100:5001. 4) Your device must be on the same Wi-Fi network.",
                "? Why can't I connect to my local backend?",
                "- The backend isn't listening on the network (use --host 0.0.0.0 for KoboldCpp, OLLAMA_HOST=0.0.0.0 for Ollama).",
                "- You used \"localhost\" or \"127.0.0.1\" instead of the PC's real IP address.",
                "- The device and the PC are on different networks, or a firewall is blocking the port.",
                "? How do I use OpenAI / Claude / Groq?",
                "Settings → API Configuration → select Chat Completion. Choose your provider, enter your API key, refresh the model list, select a model, and tap Test Connection.",
                "? What's the difference between Text Completion and Chat Completion?",
                "Text Completion backends (KoboldCpp, llama.cpp, etc.) take a single text prompt, so they need instruct and context templates to format the conversation. Chat Completion backends (OpenAI, Claude, etc.) take a list of messages and do the formatting themselves; you shape the prompt in Chat Completion Presets.",
                "? How do I get the AI to follow my instructions better?",
                "- Put key instructions in the character's System Prompt (Character Settings).",
                "- Use the Author's Note (Settings → Context Settings) at a low depth for persistent steering.",
                "- For text completion, make sure the instruct template matches your model.",
                "? Can I use multiple AI models?",
                "Yes. Save each configuration under Settings → Connection Profiles and switch between them instantly.",
                "? What are swipes?",
                "Swipes are alternative AI responses to the same message. Move between them with the arrows; all of them are saved.",
                "? Where are my files stored?",
                "Characters, chats, lorebooks, themes, and settings are stored in PocketTavern's private app storage on your device. Chats use the SillyTavern-compatible .jsonl format. Settings → Storage Browser shows what is there.",
                "? How do I back up my data?",
                "Settings → Export Data writes a SillyTavern-compatible ZIP of your characters, lorebooks, and chats.",
                "? Can I use SillyTavern themes?",
                "Yes. Export a theme from SillyTavern as a .json file, copy it to your device, and import it under Settings → Appearance. PocketTavern reads the color fields; web-only CSS fields are ignored."),

            new GuideSection("Troubleshooting", false,
                "? Can't connect to local backend",
                "- Make sure the backend is running and listening on the network.",
                "- Use your PC's local IP address (e.g. 192.168.1.x), not localhost or 127.0.0.1.",
                "- The device and the PC must be on the same Wi-Fi network.",
                "- Check that your firewall allows the port (5001, 11434, etc.).",
                "- Make sure the URL does not have a trailing slash.",
                "? Cloud API not working",
                "- Double-check that your API key is correct and has credits or quota remaining.",
                "- Refresh the model list after entering the key.",
                "- Turn on logging in Settings → Debug Log, try again, and read the error there.",
                "? AI gives short or empty responses",
                "- Increase Max Tokens / Max New Tokens in the generation settings.",
                "- Check that the context size isn't too small for the conversation history.",
                "- Some models need a specific instruct template — select the right one in Formatting.",
                "- Reasoning models can spend the whole token budget thinking. Raise the limit or use a non-reasoning model.",
                "? AI ignores instructions / Author's Note",
                "- Try putting key instructions in the character's System Prompt instead.",
                "- Reduce the Author's Note depth (lower = closer to the end = more influential).",
                "- For chat completion, edit the Main Prompt in Chat Completion Presets.",
                "? Characters not loading or showing errors",
                "- Check that the file is a valid character card (exported from SillyTavern or similar).",
                "- Try importing it again.",
                "- Open Settings → Storage Browser and tap Rescan to rebuild the character index.",
                "- Check the Debug Log for parse errors.",
                "? Image generation fails",
                "- Use Test Connection in Settings → Image Generation.",
                "- For SD WebUI / Forge, make sure it was started with the --api flag.",
                "- For cloud backends, check that your API key is valid and has credits.",
                "- Check the Debug Log for detailed error messages.",
                "? A reply stops when I leave the app",
                "- Windows decides how long an app may keep running in the background. With battery saver on, or when memory is low, it can suspend PocketTavern before a long reply finishes.",
                "- Keep the app open for very long generations, or use Continue to finish a reply that was cut off.")
        };

        public SetupGuidePage()
        {
            InitializeComponent();
            BuildSections();
        }

        private void BuildSections()
        {
            var surface   = (Brush)Application.Current.Resources["BackgroundSurfaceBrush"];
            var primary   = (Brush)Application.Current.Resources["TextPrimaryBrush"];
            var secondary = (Brush)Application.Current.Resources["TextSecondaryBrush"];
            var accent    = (Brush)Application.Current.Resources["AccentPrimaryBrush"];
            var mdl2      = new FontFamily("Segoe MDL2 Assets");

            foreach (var section in GuideSections)
            {
                var body = new StackPanel
                {
                    Margin = new Thickness(12, 0, 12, 12),
                    Visibility = section.Expanded ? Visibility.Visible : Visibility.Collapsed
                };
                foreach (var line in section.Lines)
                    body.Children.Add(BuildLine(line, primary, secondary, accent));

                var chevron = new TextBlock
                {
                    Text = section.Expanded ? "\uE70E" : "\uE70D",
                    FontFamily = mdl2,
                    FontSize = 12,
                    Foreground = secondary,
                    VerticalAlignment = VerticalAlignment.Center
                };

                var headerGrid = new Grid();
                headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var title = new TextBlock
                {
                    Text = section.Title,
                    FontSize = 15,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = primary,
                    TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Center
                };
                headerGrid.Children.Add(title);
                Grid.SetColumn(chevron, 1);
                headerGrid.Children.Add(chevron);

                var headerButton = new Button
                {
                    Content = headerGrid,
                    Background = new SolidColorBrush(Colors.Transparent),
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(12, 12, 12, 12),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch
                };
                headerButton.Click += (s, e) =>
                {
                    var show = body.Visibility == Visibility.Collapsed;
                    body.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                    chevron.Text = show ? "\uE70E" : "\uE70D";
                };

                var stack = new StackPanel();
                stack.Children.Add(headerButton);
                stack.Children.Add(body);

                SectionsHost.Children.Add(new Border
                {
                    Background = surface,
                    CornerRadius = new CornerRadius(8),
                    Margin = new Thickness(0, 0, 0, 8),
                    Child = stack
                });
            }
        }

        private static UIElement BuildLine(string line, Brush primary, Brush secondary, Brush accent)
        {
            if (line.StartsWith("# "))
            {
                return new TextBlock
                {
                    Text = line.Substring(2),
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = accent,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 10, 0, 4)
                };
            }

            if (line.StartsWith("? "))
            {
                return new TextBlock
                {
                    Text = line.Substring(2),
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = primary,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 10, 0, 4)
                };
            }

            if (line.StartsWith("- "))
            {
                var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.Children.Add(new TextBlock
                {
                    Text = "\u2022",
                    FontSize = 13,
                    Foreground = accent
                });
                var text = new TextBlock
                {
                    Text = line.Substring(2),
                    FontSize = 13,
                    Foreground = secondary,
                    TextWrapping = TextWrapping.Wrap
                };
                Grid.SetColumn(text, 1);
                grid.Children.Add(text);
                return grid;
            }

            return new TextBlock
            {
                Text = line,
                FontSize = 13,
                Foreground = secondary,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 4)
            };
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            if (Frame.CanGoBack) Frame.GoBack();
        }
    }
}
