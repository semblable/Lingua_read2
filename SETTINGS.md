# LinguaRead Configuration & Settings Guide

> 📖 Related: **[README](README.md)** (installation) · **[Features Guide](FEATURES.md)** (what each feature does) · **[Adding Languages Guide](LANGUAGES_GUIDE.md)** (language configuration)

This document provides a comprehensive reference for configuring **LinguaRead**. It covers system environment variables (for Docker Compose and local hosting) and the in-app database-driven user preferences.

---

## 🗺️ Quick Navigation
*   [Environment Variables (`.env`)](#-environment-variables-env)
    *   [Database Settings](#1-database-settings)
    *   [Security & Authentication](#2-security--authentication)
    *   [Translation & AI Provider Keys](#3-translation--ai-provider-keys)
    *   [Networking & Integration](#4-networking--integration)
    *   [Docker Image Tags](#5-docker-image-tags)
*   [In-App User Settings](#-in-app-user-settings)
    *   [UI Preferences](#1-ui-preferences)
    *   [Reading Preferences](#2-reading-preferences)
    *   [Weekly Discord Reports](#3-weekly-discord-reports)
    *   [Hardcover Integration](#4-hardcover-integration)
    *   [Advanced AI Translation & Overrides](#5-advanced-ai-translation--overrides)
    *   [Spaced Repetition System (SRS) / Anki Settings](#6-spaced-repetition-system-srs--anki-settings)
    *   [News Feeds](#7-news-feeds)

---

## ⚙️ Environment Variables (`.env`)

Before starting LinguaRead via Docker Compose, you must create a `.env` file in the root directory (where `docker-compose.yml` resides). Below are all environment variables that can be set.

### 1. Database Settings
These variables configure the PostgreSQL database container (`db` service) and how the backend API (`api` service) connects to it.

| Variable Name | Default Value | Description |
| :--- | :--- | :--- |
| `POSTGRES_DB` | `linguaread_db` | Name of the PostgreSQL database created on initialization. |
| `POSTGRES_USER` | `linguaread_user` | Username of the PostgreSQL superuser. |
| `POSTGRES_PASSWORD` | *None* | **Required.** The password for the database superuser. Make it long and secure. |

---

### 2. Security & Authentication
Configure JSON Web Tokens (JWT) for secure authentication and authorize initial accounts.

| Variable Name | Default Value | Description |
| :--- | :--- | :--- |
| `LINGUAREAD_LOCAL_MODE` | `false` | Password-free personal use on the same computer. Uses the existing default owner, skips setup/login, and keeps existing passwords. The production Compose override always disables it. |
| `JWT_KEY` | *None* | **Required for password login.** Private cryptographic key for signing tokens. Must be a secure random string of **at least 32 characters** (256-bit). Not used in local mode. |
| `JWT_ISSUER` | `LinguaReadApi` | The token issuer identifier verified by the backend API. |
| `JWT_AUDIENCE` | `LinguaReadClient` | The intended recipient identifier for backend tokens. |
| `JWT_EXPIRY_HOURS` | `2160` | Duration (in hours) before a JWT token expires (defaults to 90 days). |
| `LINGUAREAD_PASSWORD`| *None* | **Optional.** Sets an initial administrator/default user password on the first startup. |
| `LINGUAREAD_SETUP_TOKEN` | *None* | Required for first-time in-app password setup outside Development. Not needed in local mode. Remove after setup. |

For a personal Docker install, set `LINGUAREAD_LOCAL_MODE=true` in `.env` and run
`docker compose up --build -d`. Open `http://localhost` (or `http://127.0.0.1`).
The base Compose stack publishes nginx only on `127.0.0.1`; `HTTP_PORT` changes
its host port without changing this boundary. Keep Docker Engine 28 or later for
its localhost publishing fixes. [Docker documents this boundary](https://docs.docker.com/engine/network/port-publishing/).

Local mode accepts only local hostnames, rejects nonlocal browser origins and
requires the usual mutation header even without a session cookie. It keeps the
normal authorization and media ownership checks using the existing owner. Other
processes and containers on the same computer are trusted. It is not intended for
LAN access, a public hostname, a tunnel, or an external reverse proxy.

Native hosts use `Auth__LocalMode=true`; the API binds loopback in that mode.
`Auth__LocalProxy=true` is for the bundled Docker nginx path only: it permits the
configured trusted proxy peer while preserving local Host/origin checks. Compose
sets both values from `LINGUAREAD_LOCAL_MODE`; native direct hosting needs only
`Auth__LocalMode`.

The Vite development server also binds `127.0.0.1` by default because it proxies
the API. Keep it local when password-free mode is enabled. Use password mode for
any development server deliberately exposed to another device.

To restore password login, set `LINGUAREAD_LOCAL_MODE=false`, configure a valid
`JWT_KEY`, and recreate the API with `docker compose up -d --force-recreate api`.
An existing password still works. If none was set, configure an initial password
or setup token before switching. Local mode never erases or replaces credentials.
The production overlay forces both local flags off and replaces the localhost
port binding with its HTTPS server ports (Compose 2.24.4 or later is required).

> [!NOTE]
> Behind the bundled nginx, login and first-time setup accept 5 password attempts a minute per address (plus a burst of 5); further attempts get "Too many password attempts" until the minute passes.

> [!CAUTION]
> **Keep `JWT_KEY` and `POSTGRES_PASSWORD` private!** Never commit your `.env` file containing these values to public version control systems.

---

### 3. Translation & AI Provider Keys
The server-level DeepL variable applies to legacy owner mode. In online mode, open **Settings → Reading → Translation & languages** and choose **DeepL**. The operator can save a key, enable sharing and select **Save shared limits**. Sharing starts off. It does not open registration or learner access.

The defaults are 50,000 source characters per learner and 250,000 across all learners per UTC calendar month. All study languages count together. A shared lookup sends just the selected term (up to 100 Unicode code points). Failed lookups, including timeouts, restore both local allowances. DeepL may still bill an interrupted request. Clearing the operator key turns sharing off. Saving a replacement after clearing requires opting in again. Changing limits or toggling sharing keeps the current month's usage. These local limits do not track the provider's billing cycle, operator activity or other applications.

Personal keys take priority, including when a request fails. Shared DeepL and Wiktionary allow individual lookups only. AI generation and sentence translation always use personal AI settings. [AI provider setup](#5-advanced-ai-translation--overrides)

| Variable Name | Default Value | Description |
| :--- | :--- | :--- |
| `DEEPL_API_KEY` | *None* | DeepL API Key for word and phrase translation. High quality, free tier is recommended. |

---

### 4. Networking & Integration
Adjust security bounds and Discord scheduler configurations.

| Variable Name | Default Value | Description |
| :--- | :--- | :--- |
| `HTTP_PORT` | `80` | Localhost-only nginx HTTP port in the base Compose stack. The production override uses its own 80/443 ports. |
| `CORS_ALLOWED_ORIGINS` | *None* | Comma-separated origins allowed to call the API **cross-origin**. The app itself is served same-origin by nginx and needs no entry, so this normally stays blank (= deny cross-origin in production; dev always allows localhost). |
| `DISCORD_REPORTS_ENABLED` | `false` | Opt-in flag (`true`/`false`) that enables the in-app Discord Settings section, manual send endpoint, and background weekly report scheduler. |
| `DISCORD_WEEKLY_REPORT_DRY_RUN` | `false` | If `true`, runs the background service without sending actual Discord HTTP calls. |
| `DISCORD_WEEKLY_REPORT_POLL_MINUTES` | `30` | Interval in minutes for checking the scheduling queue. |
| `DISCORD_ALLOWED_REPORT_RELAY_HOSTS` | *None* | Optional comma-separated allowlist of custom HTTPS report relay hostnames for `/webhook/report/...` endpoints; direct `discord.com` webhooks do not need to be listed. |
| `HEALTHCHECK_URL` | *None* | **Optional.** Private HTTPS ping URL without a query or fragment. Configure the external monitor for midnight UTC daily with a grace period longer than a normal run (e.g. two hours). Enable missed-run and failure alerts there. The worker sends `/start`, the base URL on success, or `/fail` on failure. |
| `BACKUP_WEBHOOK_URL` | *None* | **Optional.** Trusted HTTPS Discord/report webhook URL (`POST {"content": "..."}`) for the backup sidecar; `backup.sh`, staging's `refresh-from-prod.sh`, and the 5-minute `health-watch.sh` check ping it on backup failure, degraded log collection, stale production dump (>36 h), host disk/RAM pressure, external HTTPS/TLS issues, or stopped/unhealthy/OOM-killed containers (plus recovery). Require a 2xx response. The five-minute watcher retries undelivered backup failures from a single persistent marker. Leaving this URL empty disables the watcher. |
| `EXTERNAL_HEALTH_URL` | *None* | Optional HTTPS probe for independent monitoring. Managed staging clears this setting. |
| `ACCOUNT_MEDIA_QUOTA_GIB` | 16 | Per-account audio allowance in whole GiB. |
| `PERSONAL_BACKUP_MAX_BYTES` | 8589934592 | Positive archive size in bytes, at most 8 GiB. Size both limits against measured disk headroom before admitting learners. |
| `BACKUP_ENV` | *None* | **Set by the deploy workflow** to the GitHub environment name. Selects the backup sidecar's Drive folder (`lingua-read-backups/<BACKUP_ENV>/`); `backup.sh` refuses to run without it so two environments can never share (and overwrite) one folder. |
| `MONITORING` | *unset* | **GitHub environment variable**, not `.env`. `true` makes the deploy start the Beszel + Dozzle dashboard (production). |
| `POSTGRES_SHARED_BUFFERS` | `1GB` | Postgres cache, sized for a ~4 GB host (about 25% of RAM). Deployed hosts set it as a GitHub environment variable, which the deploy appends to `.env`. |
| `POSTGRES_EFFECTIVE_CACHE_SIZE` | `2GB` | Postgres planner hint for the OS cache (about 50% of RAM); not an allocation. Set like `POSTGRES_SHARED_BUFFERS`. |
| `API_MEMSWAP_LIMIT` | `1500M` | API container memory **plus** swap (production overlay). Equal to the API's 1500M memory limit means it never swaps and is restarted instead; a host with less RAM than that limit sets it higher (staging: `3000M`). Set like `POSTGRES_SHARED_BUFFERS`. |

---

### 5. Docker Image Tags
Used when fetching pre-built images from GitHub Container Registry (GHCR) instead of building them locally. The deploy workflows set these automatically to the immutable `sha-<short7>` tag of the commit being deployed.

| Variable Name | Default Value | Description |
| :--- | :--- | :--- |
| `API_IMAGE_TAG` | `latest` | Tag/version of the API container image to pull. |
| `NGINX_IMAGE_TAG` | `latest` | Tag/version of the Nginx frontend container image to pull. |
| `BACKUP_IMAGE_TAG` | `latest` | Tag/version of the backup container image to pull. |

---
---

## 👤 In-App User Settings

These parameters are configured directly through the user profile interface in the web application and are stored on a per-user basis in the database.

Use the sidebar on desktop or the **Settings section** picker and **Go** on mobile. Changes save automatically. Switches and dropdowns save right away, and text saves when you pause typing or leave the field. The Settings header shows *Saving…*, *All changes saved*, or an error with **Retry**. API keys, the Discord webhook, and the Hardcover token require their own **Save** button or Enter.

### 1. UI Preferences
Tailor the look, theme, size, and layout of the reader.

**Upgrading from Inter.** If your font was set to Default, lessons now use Literata. Your saved size, spacing and column width stay the same. To return to the previous font, choose **Aa → Font family → Inter**. To try the new size and spacing too, choose **Reset reading appearance**. Comic Sans and OpenDyslexic rely on fonts installed on your device. If a font is missing, your browser will use a fallback.

| Setting Field | Default Value | Allowed Values | Description |
| :--- | :---: | :--- | :--- |
| `Theme` | `"light"` | `"light"`, `"dark"`, `"classic-dark"`, `"high-contrast-light"`, `"high-contrast-dark"`, `"system"` | Light, Dark, Classic Dark, High Contrast Light, High Contrast Dark, or System Default. The High Contrast themes are optional. |
| `TextSize` | `19` | 10 to 36 px in the reader | Base font size for reading lessons. |
| `TextFont` | `"default"` | Reader font key | Change the font in **Aa → Font family** or **Settings → Appearance**. `default` uses Literata. Other choices are `source-serif-4`, `eb-garamond`, `merriweather`, `serif` (Lora), `roboto-slab`, `inter`, `atkinson`, `open-sans`, `lato`, `monospace`, `comic-sans` and `dyslexic`. |
| `ReadingUiMode` | `"classic"` | `"classic"`, `"modern"` | Layout structure for reading interface. |
| `ReaderContentWidth` | `680` | Pixels | Text column width from 520 to 2560 pixels. A value of `0` (Full width) fills the available reading area. |
| `ReadingDensity` | `"balanced"` | `"compact"`, `"balanced"`, `"spacious"` | Block padding and sentence grouping in mobile text, and padding in audio transcripts. Available under **Aa → Advanced layout** in those layouts. |
| `LineSpacing` | `1.75` | `1.0` to `3.0` | Line-height multiplier for desktop/mobile reading, sentence mode, and audio transcripts. |
| `ParagraphSpacing` | `1.0` | `0.2` to `3.0` (em) | Gap between paragraphs; **Aa** offers Tight (0.6), Normal (1.0) and Relaxed (1.6). |
| `ShowWordInfoPanel` | `true` | `true` / `false` | Automatically show/hide the word information sidebar. |
| `TooltipOnlyForSavedWords` | `false` | `true` / `false` | If `true`, single-clicking a word already saved only shows a tooltip instead of loading sidebar. |
| `ReaderParagraphIndent` | `false` | `true` / `false` | Indents the first line of each body paragraph in classic and modern text lessons, including mobile. |
| `ReaderTextAlignment` | `"left"` | `"left"`, `"justify"` | Text alignment property of body text. |
| `LeftPanelWidth` | `85` | `10` to `100` | Preferred reading-area percentage under **Aa → Advanced layout**. The desktop word panel retains a readable minimum width. |
| `ReaderStatusMarkersEnabled` | `false` | `true` / `false` | **Experimental word-status markers** in Appearance. Adds non-color cues independently of the selected theme; Known and Ignored words stay plain. The styles await multilingual and user review. |

The server's default theme for a new settings record remains Light. Before settings load, the browser uses its cached theme, with Dark as the existing fallback when no preference is available. Login and initial setup use the same cached preference. **System Default** follows the device's Light/Dark appearance and responds when it changes. Choosing a High Contrast theme does not turn experimental markers on; that switch remains off until you enable it separately.

The live preview in **Appearance → Reading comfort** shows font, text size, column width, spacing, alignment, indentation, and optional status markers. Theme and marker styling follow the applied preferences after a successful save. **Reset reading appearance** restores the defaults for text styling and pane sizing.

Applied preferences are cached in this browser for reloads and offline reading, then refreshed from the server when available. Settings-page changes still require a successful server save: a rejected write stays visibly unsaved with **Retry**. The cache does not add an offline settings-write queue.

The reader's **Aa** menu shows the appearance controls for the current layout. On narrow phones, the column-width preference is available under **Settings → Appearance**. On desktop, **Advanced layout** shows the applied reading-pane percentage when Word Info is open. Drag the divider or focus it and use the arrow keys to resize the pane. **Panel** toggles the sidebar. Each change applies at once and is kept in this browser. The server gets it after a short pause, one request at a time. A failed save is retried with the next change or when you leave the page. Audio transcript **Flowing text** and per-layout alignment also live in **Aa** and are stored in this browser.

---

### 2. Reading Preferences
Controls language parser, default behavior during clicks, and playback sync.

| Setting Field | Default Value | Allowed / Type | Description |
| :--- | :---: | :--- | :--- |
| `AutoTranslateWords` | `true` | `true` / `false` | Auto-translate words instantly upon clicking them. |
| `AutoTranslateOnOpen` | `false` | `true` / `false` | Automatically fetch machine translations for all unknown words on loading. |
| `AutoTranslateWordStatus` | `5` | `1` to `5` | Status given to words not saved yet when translating a text's unknown words saves them (the reader's **Auto ?** button and `AutoTranslateOnOpen`). Words already tracked keep their status and only get the missing translation. Statuses 1-4 create flashcards when `SrsAutoCreateCards` allows it. |
| `PauseOnWordClick` | `false` | `true` / `false` | Automatically pauses active media playing before showing word details. |
| `HighlightKnownWords` | `true` | `true` / `false` | Color-code words based on acquaintance status. |
| `ReaderCharacterShortcutsEnabled` | `true` | `true` / `false` | **Enable character-only reader shortcuts** in Reading. Keeps the existing hover + `1`–`5` and `I` status shortcuts enabled by default. Turn off to prevent character keys from changing word status; status buttons remain available. |
| `SentenceMode` | `false` | `true` / `false` | Enter sentence-by-sentence view by default. |
| `SentenceAudioRepeats` | `1` | Positive Integer | Repeating frequency for audio loop clips in sentence mode. |
| `SentenceTtsEnabled` | `false` | `true` / `false` | Enable browser Text-to-Speech synthesizers in sentence mode. |
| `SentenceTtsRate` | `1.0` | `0.5` to `2.0` | Speed of browser Text-to-Speech playback. |
| `DefaultLanguageId` | `0` | Database ID | Pre-selected language for newly imported texts. |
| `TranslationTargetLanguageCode` | `"EN"` | Language ISO | Primary target language for translating foreign terms. |
| `AutoAdvanceToNextLesson` | `false` | `true` / `false` | Move to next split lesson when clicking "Complete Lesson". |
| `ShowProgressStats` | `true` | `true` / `false` | Toggle visibility of progress meters on the homepage. |
| `AutoMoveFinishedLessons` | `false` | `true` / `false` | Auto-archive finished lessons by moving them into an archive folder. |
| `ShowDesktopLessonControls` | `true` | `true` / `false` | Keep standard desktop buttons visible. |
| `AutoAdvanceAudiobookTracks` | `true` | `true` / `false` | Play next audiobook track automatically when current one ends. |

---

### 3. Weekly Discord Reports
Allows the application to send automated weekly summaries of your reading, listening, vocabulary, SRS, and goal progress to a Discord channel.

> **Note:** This section is hidden in Settings and disabled by default unless `DISCORD_REPORTS_ENABLED=true` is configured on the server.

| Setting Field | Default Value | Allowed / Type | Description |
| :--- | :---: | :--- | :--- |
| `DiscordWeeklyReportEnabled` | `false` | `true` / `false` | Toggles the active background weekly stats publisher. |
| `DiscordWebhookUrl` | *None* | Webhook URL | Unique HTTP webhook target generated by Discord. |
| `DiscordWeeklyReportDayOfWeek` | `"Monday"` | Day Name | Day of the week to issue local user progress reports. |
| `DiscordWeeklyReportHourLocal` | `8` | `0` to `23` | Hour of the day (local time) to run the notification. |
| `DiscordTimezoneOffsetMinutes` | `0` | `-840` to `840` | Timezone offset in minutes relative to UTC, used to calculate your local target hour. |

---

### 4. Hardcover Integration
Synchronize book metadata, shelf progress, and reviews to [Hardcover.app](https://hardcover.app).

Automatic sync sends changes to **Currently Reading** and **Read** immediately. Between those milestones, completing a book part syncs the latest position after at least 5 percentage points of progress and 24 hours since the last sync. **Sync Progress** sends the current position immediately. During a reread, progress sync resumes when you finish the book.

| Setting Field | Default Value | Allowed / Type | Description |
| :--- | :---: | :--- | :--- |
| `HardcoverSyncEnabled` | `false` | `true` / `false` | Enable automatic reading progress and completion sync. |
| `HardcoverApiToken` | *None* | API Token string | Personal API Token generated from Hardcover developer profile settings. |

---

### 5. Advanced AI Translation & Overrides
Choose a provider under **Settings → AI Provider** for sentence and selection translation, sentence explanations, story generation, and summaries. Google Gemini is selected by default. Each provider keeps its own key and model choices. AI features require the selected provider's key, a model, and a server URL for Custom. Custom can connect without a key.

If your account used the shared `GEMINI_API_KEY`, choose **Settings → AI Provider → Google Gemini** and save your Gemini API key. Keys already saved in Google Gemini settings can be used after selecting the provider.

| Provider | Default model | Notes |
| :--- | :--- | :--- |
| OpenRouter | *choose one* | Hundreds of models behind one key. Reasoning is sent as `reasoning.effort`. |
| DeepSeek | `deepseek-flash` | Thinks by default; with reasoning off, LinguaRead asks it not to (faster, cheaper). Efforts map to DeepSeek's `low` / `high` / `max`. |
| OpenAI | *choose one* | |
| Google Gemini | `gemini-3.5-flash-lite` | Use a Google AI Studio key. Standard text requests are available on eligible free-tier projects within their limits. [Gemini API pricing](https://aistudio.google.com/docs/pricing#gemini-3.5-flash-lite) · [Rate limits](https://aistudio.google.com/docs/rate-limits) |
| Mistral | *choose one* | |
| Groq | *choose one* | |
| Custom (OpenAI-compatible) | *choose one* | Any server with an OpenAI chat-completions API: Ollama (`http://host:11434/v1`), LM Studio, vLLM, LiteLLM, Together, Fireworks... The key is optional. The server calls it, so it must be reachable from the server. |

Custom AI URLs must resolve to public addresses. To use a local model, the server operator must allow its exact base URL: set `AI_PRIVATE_BASE_URL=http://host.docker.internal:11434/v1` in the Compose `.env`, or configure the `Ai:AllowedPrivateBaseUrls` array for a native installation. Enter the same base URL in provider settings. AI requests do not follow redirects.

Settings fetches the selected provider's current model list when a saved connection is available. Custom endpoints fetch model IDs when you select **Refresh models**. You can also use that button to refresh any other provider. This lookup reads model IDs and preserves your model choices. **Test Connection** sends a short prompt to the saved translation model and uses that model's quota or billing. AI requests use the model's sampling defaults.

Open a default template under **AI prompts** to see what the app sends. **Edit a copy** fills the custom prompt field and saves an override when you edit the text. **Reset to default** clears your override. The translation override applies to sentences and highlighted selections. The story override applies to vocabulary practice when it includes `{wordList}` and should keep the JSON format shown in the vocabulary practice template. Full-text translation uses the sentence-pair template shown in Settings.

| Setting Field | Default Value | Allowed / Type | Description |
| :--- | :---: | :--- | :--- |
| `AiProvider` | `"google"` | `none`, `google`, `openrouter`, `deepseek`, `openai`, `mistral`, `groq`, `custom` | The provider used for AI tasks. Choose `none` to turn off AI features. |
| `AiApiKeys` | *None* | Provider → API key | Write-only per-provider keys, encrypted at rest; the API only reports which providers have one. An empty string removes a key. |
| `AiProviders.{provider}.Model` | Provider's default | Model id | The provider's model for every AI task. |
| `AiProviders.{provider}.BaseUrl` | *None* | `http(s)://` URL | Custom provider only: the base URL that `/chat/completions` is appended to. |
| `AiProviders.{provider}.TranslationModel` | *None* | Model id | Override for sentence and selection translation. |
| `AiProviders.{provider}.ExplanationModel` | *None* | Model id | Override for sentence explanations. |
| `AiProviders.{provider}.StoryModel` | *None* | Model id | Override for story generation. |
| `AiProviders.{provider}.SummarizationModel` | *None* | Model id | Override for summaries. |
| `OpenRouterReasoningEnabled` | `false` | `true` / `false` | Reasoning for translations and explanations (OpenRouter and DeepSeek). |
| `OpenRouterReasoningEffort` | `"medium"` | `"xhigh"`, `"high"`, `"medium"`, `"low"`, `"minimal"`, `"none"` | Reasoning effort for translations. |
| `OpenRouterStoryReasoningEnabled` | `false` | `true` / `false` | Reasoning for story generation and summaries (OpenRouter and DeepSeek). |
| `OpenRouterStoryReasoningEffort` | `"medium"` | `"xhigh"`, `"high"`, `"medium"`, `"low"`, `"minimal"`, `"none"` | Reasoning effort for stories and summaries. |
| `CustomTranslationPrompt` | *None* | System prompt text | Replaces the built-in system prompt used during word/phrase translations. |
| `CustomExplanationPrompt` | *None* | System prompt text | Replaces the built-in system prompt used during paragraph grammar analysis. |
| `CustomStoryPrompt` | *None* | System prompt text | Replaces the built-in system prompt used during story generation. |
| `CustomSummarizationPrompt` | *None* | System prompt text | Replaces the built-in system prompt used during text summaries. |

---

### 6. Spaced Repetition System (SRS) / Anki Settings
Configure flashcard reviews. Cards are scheduled with **FSRS-6** (the algorithm Anki uses by default): each card has a stability (days until recall probability falls to 90%) and a difficulty, and its next interval is chosen so you have the desired chance of remembering it when it comes due. Changing the retention, maximum interval or FSRS weights reschedules existing cards.

| Setting Field | Default Value | Allowed / Type | Description |
| :--- | :---: | :--- | :--- |
| `SrsMaxNewCards` | `20` | Non-negative Integer (`0`–`9999`) | Daily limit of new terms to introduce into study decks. Set to `0` to pause new cards while catching up on scheduled reviews. |
| `SrsMaxReviews` | `200` | Positive Integer (`1`–`9999`) | Maximum number of existing flashcards scheduled for review in a single day. |
| `SrsReviewOrder` | `"mix"` | `"mix"`, `"new_first"`, `"reviews_first"` | Determines the queue ordering of card presentation. |
| `SrsNewCardOrder` | `"recent_frequent"` | `"recent_frequent"`, `"frequent"`, `"newest"`, `"oldest"` | Determines which untouched new cards enter study first: frequent words from recently opened texts or recent saves (`"recent_frequent"`), most frequent across your library (`"frequent"`), most recently seen (`"newest"`), or oldest added (`"oldest"`). |
| `SrsNewCardsIgnoreReviewLimit` | `false` | `true` / `false` | When `false` (default), scheduled reviews in a language deck have first claim on that deck's `SrsMaxReviews` limit. New cards use any remaining slots when a session is built. |
| `SrsLearningStepMinutes` | `"1,10"` | Comma-separated minutes | Steps a new card goes through (shown again after each, within the same session) before its first day-long interval. |
| `SrsRelearningStepMinutes` | `"10"` | Comma-separated minutes | Steps a forgotten (lapsed) card goes through before it returns to review. |
| `SrsDesiredRetention` | `0.9` | `0.70` - `0.97` | Target probability of recalling a card when it comes due. Higher means shorter intervals and more reviews. |
| `SrsDayStartHour` | `4` | `0` - `23` | Local hour a new SRS day starts. Review cards are due for the whole day; daily limits, streaks and bury roll over at this hour. |
| `SrsMaxIntervalDays` | `36500` | Positive Integer | Maximum possible spacing interval between card reviews (defaults to ~100 years). |
| `SrsLapseMinimumIntervalDays`| `1` | Positive Integer | Minimum interval in days a forgotten card returns to review with. |
| `SrsFsrsWeights` | *None* | 21 comma-separated numbers | Custom FSRS model weights (e.g. from an FSRS optimizer). Empty uses the FSRS-6 defaults. |
| `SrsCardType` | `"translation"` | `"translation"`, `"cloze"`, `"mixed"` | Card presentation style: recall meaning from context (`"translation"`), fill in the missing word in a mined sentence with meaning cues and progressive letter hints (`"cloze"`), or alternate between both (`"mixed"`). Cards without a matching mined sentence fall back to translation. |
| `SrsAutoCaptureExampleSentence` | `true` | `true` / `false` | Automatically saves a mined sentence example when saving or updating words in the reader (when available). |
| `SrsExampleSentenceDisplay` | `"front"` | `"front"`, `"answer"`, `"hidden"` | Where example sentences appear on Translation cards: on the prompt (`"front"`), only after reveal (`"answer"`), or hidden (`"hidden"`). Can be overridden per language in **Deck options**. |
| `SrsAutoCreateCards` | `"always"` | `"always"`, `"with_sentence"`, `"never"` | **Create flashcards when saving words** in Reading settings (also available in review settings). Saving a word at status 1-4 creates its card by default. `"with_sentence"` requires a saved sentence example; `"never"` disables automatic card creation and hides the reader's Reading credit action while vocabulary and examples can still be saved. Existing cards remain available for review. |
| `SrsStatusSyncMode` | `"promote"` | `"off"`, `"promote"`, `"promote_demote"` | Whether reviews change the word's reader status: raise it as the card gets stronger, and with `"promote_demote"` also lower it when the card is forgotten. |
| `SrsStatusLevel3Days` / `SrsStatusLevel4Days` | `7` / `21` | Days of stability | Card stability at which the word reaches status 3 and 4. A card that leaves the learning steps makes the word at least status 2. |
| `SrsAutoKnownDays` | `0` | Days of stability, `0` = never | Card stability at which a review marks the word Known (5). |
| `SrsKnownCardAction` | `"keep"` | `"keep"`, `"suspend"` | What happens to a card when its word becomes Known (from the reader, a batch import or auto-Known). Ignored words always have their card suspended. Switching from `"suspend"` back to `"keep"` lets previously Known-suspended cards appear in the Suspended Cards list and be resumed (in Review or Flashcard decks); adding or suspending an active card for a Known term while `"suspend"` is active retires it as Known-suspended. |
| `SrsLeechThreshold` | `8` | `0` - `100` | Times forgotten that make a card a leech (and again every half as many after). `0` turns leech detection off. |
| `SrsLeechAction` | `"tag"` | `"tag"`, `"suspend"` | Whether a leech is only tagged `leech` or also suspended. Suspended leeches are listed on the review page and can be filtered and unsuspended there or in **Flashcard decks**. |

**Per-language Deck options** (`SrsDeckSettings`, accessible from **Card Review** and **Flashcard decks**): each language inherits account defaults unless overridden with saved per-deck limits (`MaxNewCards`, `MaxReviews`, `NewCardsIgnoreReviewLimit`), a per-deck `ExampleSentenceDisplay`, or **Today only** new/review limits that automatically expire at the next `SrsDayStartHour` rollover.

---

### 7. News Feeds
Import articles from RSS or Atom news feeds as texts. The feeds themselves are managed in the same Settings section (add, **Fetch now**, **Browse articles**, remove, and an **Auto-import** switch per feed); adding one checks it right away and imports its first articles. A web page can be given instead of a feed address if the page links to its feed.

**Browse articles** (also at the top of a feed's folder in the Library) lists the feed's current articles with a short summary and what became of each (imported, skipped before, or new). It opens on the ones still **To import**; **Imported** and **All** show the rest, and the search box narrows the list by title or summary, accents or not. The length is shown for articles the feed carries whole. Click anywhere on an article to tick it (or **Select all**), up to 20, and press **Import**: they're imported at once, whatever the daily limit, and an article skipped before is tried again. Imported articles stay in the list with an **Open** button until you close it. With a feed's **Auto-import** off, the background import leaves it alone and you get only the articles you pick. An article a feed lists twice (as BBC News Brasil does) is listed and imported once.

| Setting Field | Default Value | Allowed / Type | Description |
| :--- | :---: | :--- | :--- |
| `NewsImportEnabled` | `false` | `true` / `false` | Checks your feeds in the background, about every two hours (less often after failed checks), and imports new articles into **Library › News › *feed name***. |
| `NewsArticlesPerFeedPerDay` | `3` | `1` - `20` | The newest articles, at most this many per feed in any 24 hours. **Fetch now** keeps to the same limit. |
| `NewsDeleteUnreadAfterDays` | `14` | `0` - `365`, `0` = never | Imported articles you never opened are deleted after this many days. Opened or finished ones stay, and so do articles of a feed you removed. |

Each article is fetched from the site and reduced to its text (no inline photos, captions, bylines or link lists). Its **lead photo** is shown above the text: the picture the page names for sharing (`og:image`), else the one the feed gives, else the first one in the article. The same photo is shown across the top of the article's card in the Library. The server downloads and stores it with your EPUB images, so reading an article never contacts the news site; only JPEG, PNG, WebP, GIF and AVIF pictures up to 2 MB are kept, and an article whose photo can't be had is imported without one. The photo is deleted with its article. Articles imported before photos were added have none. Articles shorter than about 120 words are skipped, which also skips most paywalled teasers and video pages, and an article you delete is not imported again. An article whose page can't be loaded right now (the site is slow, down or rate-limiting) isn't skipped: the next check tries it again, and in **Browse articles** it stays ticked with a *Couldn't load, try again* mark. After two such failures in a row, the rest of that site's pages wait for the next try instead of each timing out; one broken page doesn't hold back the others. The server only fetches public internet addresses, so a feed can't point it at its own network.
