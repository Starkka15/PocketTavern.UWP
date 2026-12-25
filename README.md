# PocketTavern UWP

> **Early software.** Version 1.2.0 brought a large batch of features over from the Android app in one go, and much of it has had little testing on a real phone yet. Expect bugs and rough edges, and please report them.

A Windows 10 UWP port of [PocketTavern](https://github.com/Starkka15/PocketTavern), an AI character chat app originally built for Android. It is made for Windows 10 Mobile (ARM) and tracks the Android app: 1.2.0 corresponds to PocketTavern for Android 2.3.8.

Targets Windows 10 SDK 10.0.16299.0 (Fall Creators Update); the minimum is 10.0.15063, the last Windows 10 Mobile feature release.

---

## Installing

Download `PocketTavern_ARM.appx` from the [latest release](https://github.com/Starkka15/PocketTavern.UWP/releases/latest) and install it through the Windows Device Portal on the phone (Settings > Update & security > For developers), or with any other sideloading tool. The app checks GitHub for newer releases and tells you when there is one.

---

## What it does

**Chat**
- Streaming chat with KoboldAI, text-generation-webui, OpenAI-compatible backends (including a custom chat completions URL) and Vertex AI with service-account sign-in
- Swipes, fork a chat from any message, rename and export chats, chat history switcher
- Reasoning ("thinking") display on every backend
- Slash commands: `/sys`, `/ooc`, `/addlore`, `/scanlore`, `/persona`, `/sysauto`
- Long-term memory with an editor and compaction, history summaries
- Voice input, text to speech (system voices or an OpenAI-compatible service), first-message generation
- Markdown in messages, inline images including WebP, tap-to-zoom image viewer
- Group chats

**Characters and content**
- Character list, create and edit, PNG and CharX card import, sprites, card translation
- Card browsers: CharaVault (hosted or self-hosted), Chub, RisuRealm, BotBooru
- Lorebooks: create from scratch, import without overwriting an existing one, entry editor, lore tracking
- Multiple personas
- SillyTavern batch import, and backup and restore in the same archive layout as the Android app

**Prompting**
- TextGen and OpenAI presets with the full prompt order editor; Context, Instruct and system prompt templates
- World Info and context-size trimming that follow the Android app
- Author's Note, Quick Reply (with auto-triggers), Regex scripts, connection profiles

**Images**
- Image generation through Stable Diffusion WebUI, ComfyUI, DALL-E, NanoGPT, Pollinations, Hugging Face and Stability, including img2img

**Look and extensions**
- Themes with animated backgrounds, particles and music; theme builder; SillyTavern theme import
- JavaScript extensions with the same API as the Android app, extension variables and extension panels
- Language setting for replies, debug log, storage browser, setup guide

---

## Not ported from Android

| Feature | Status |
|---|---|
| On-device models | Not ported |
| Stories | Not ported |
| Interface translation | Not ported: the interface is English only (about 1,000 strings) |
| SillyTavern endpoint emulation inside extension panels | Not ported |

### Platform limitations

- JavaScript extensions run in the EdgeHTML WebView, so they are limited to what that engine supports (ES5-era JavaScript).
- `RadialGradientBrush` is not available below Windows 10 1903; icon glows are simulated with stacked ellipses.
- Lossy WebP images with an alpha channel are shown without transparency.

---

## Building

Requires Visual Studio 2017 or later with the Universal Windows Platform workload and Windows 10 SDK 10.0.16299.0.

**x64 debug (local):**
1. Open `PocketTavern.UWP.sln`
2. Set configuration to `Debug | x64`
3. Build and deploy

**ARM release (Windows 10 Mobile):**
1. Build `Release | ARM`. The build ends with five logo-size errors (APPX1619) after the .NET Native step; that is expected, and the output is complete.
2. Run `PackAndInstallARM.ps1`. It produces a signed `PocketTavern_ARM.appx` and creates a self-signed certificate the first time.
3. Install the package through the Windows Device Portal.

---

## AI use

See [AI.md](AI.md).

## License

MIT with the Commons Clause; see [LICENSE](LICENSE).
