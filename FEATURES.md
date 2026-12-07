# LinguaRead Features Guide

A concise tour of what LinguaRead can do. This is an overview — for every configurable knob behind these features, see the **[Configuration & Settings Guide](SETTINGS.md)**. For language configuration and seeding, see the **[Adding Languages Guide](LANGUAGES_GUIDE.md)**. For installation, see the **[README](README.md)**.

---

## 🗺️ Quick Navigation
*   [Reading & Vocabulary](#reading--vocabulary)
*   [Books & Import](#books--import)
*   [Audio & Audiobooks](#audio--audiobooks)
*   [AI Generation & Translation](#ai-generation--translation)
*   [Spaced Repetition (SRS)](#spaced-repetition-srs)
*   [Terms Management](#terms-management)
*   [Statistics](#statistics)
*   [Languages](#languages)
*   [Integrations](#integrations)

---

## Reading & Vocabulary

The core of LinguaRead is the reader. Every word in a text is colour-coded by how well you know it, from **New** through intermediate levels to **Known**, so you can see your comprehension at a glance. Click or hover a word to see its translation and a side panel with details; clicking lets you set or change its learning status, which updates the colour everywhere that word appears.

Hover plus **1–5** or **I** still changes familiarity. Settings can turn these
character shortcuts off. Status saves show pending, saved, queued-offline and
retry feedback. Optional **High Contrast Light/Dark** themes and an independent
experimental marker toggle are available in UI preferences. Passage navigation
with arrow keys remains an isolated experiment pending screen-reader testing;
see [accessibility evidence and limits](docs/ACCESSIBILITY_VERIFICATION.md).

You can select a single word or drag across several words to capture a **multi-word phrase** as one term. **Bookmark** any sentence (right-click it, double-tap it on mobile, or use the word panel's bookmark button). Bookmarks sync across your devices, even when you bookmark offline, and a text reopens at your most recent one. **Sentence mode** breaks the text into one sentence at a time for focused study, optionally with browser text-to-speech (TTS) reading each sentence aloud. TTS uses the voices already on your device, with no API key: it picks the most natural one for the language (such as Edge's "Natural" voices), switches to one stored on the device while you're offline, and you can choose a voice per language in Settings → Reading. Most reading behaviour — auto-translate on click, highlighting, the info panel, TTS rate — is tunable in [SETTINGS.md → Reading Preferences](SETTINGS.md#2-reading-preferences) and [UI Preferences](SETTINGS.md#1-ui-preferences).

The reader's **Read** and **Listened** totals support partial passes and rereads. Open either total to enter a value such as **2.5×** or use the **−0.1× / +0.1×** buttons, then press Enter or **Save total**. Reading edits adjust words-read statistics and goals; corrections are recorded on the day you save them and preserve separately earned sentence credit. Changing a total does not finish or reopen the lesson. Listening totals do not alter tracked playback time; **Record a listen** can separately add time spent listening outside the app. Editing requires an online connection, and a total changed elsewhere must be refreshed before saving.

See [fractional lesson totals](docs/FRACTIONAL_STUDY_TOTALS.md) for examples, sentence-credit rules, corrections after content/language changes, and upgrade requirements.

## Books & Import

Import longer texts by **pasting content** or uploading **`.txt`** or **`.epub`** files. Books are automatically split into bite-sized **lessons**, and your reading progress is tracked per book and per lesson. Add multiple **tags** to organize your library by topic, difficulty, or source.

**News feeds** bring in fresh reading every day: follow RSS or Atom feeds (or paste a news site's address) and LinguaRead imports a few new articles per feed each day into **Library › News**, as texts ready to read and word-link, with the article's lead photo on top (and on its Library card) when it has one. Browse a feed's current articles to pick the ones you want, or switch a feed's automatic import off and only take your picks. Articles you never open can be cleared out automatically. See [SETTINGS.md → News Feeds](SETTINGS.md#7-news-feeds).

As you finish lessons, LinguaRead can **auto-advance** to the next one and optionally **auto-archive** completed lessons into a "Finished" folder to keep your active list tidy. These behaviours are controlled in [SETTINGS.md → Reading Preferences](SETTINGS.md#2-reading-preferences).

## Audio & Audiobooks

Turn lessons into **karaoke-style** listening practice: upload an audio file (e.g. MP3) plus a matching **SRT subtitle** file, and the text highlights in sync as the audio plays. You can import many at once using a naming convention — `lesson1.mp3` paired with `lesson1_fr.srt`, and so on.

For whole books, upload a set of MP3s to build a persistent **audiobook playlist** that remembers your playback position per book and can auto-advance between tracks. All time spent actively listening — to lessons and audiobooks alike — is recorded and rolled up into your [Statistics](#statistics).

## AI Generation & Translation

LinguaRead uses your AI provider to write lessons or stories at your requested level, summarize imported texts, and translate or explain sentences.

Choose **Google Gemini**, **OpenRouter**, **DeepSeek**, **OpenAI**, **Mistral**, **Groq**, or an OpenAI-compatible server such as Ollama or LM Studio under **Settings → AI Provider**. Save your provider key there, then optionally select a model or customize the prompt for each task. [AI provider setup](SETTINGS.md#5-advanced-ai-translation--overrides)

## Spaced Repetition (SRS)

Saved terms feed an **Anki-style flashcard** system scheduled with **FSRS**: intervals follow your recall, with configurable target retention and short learning/relearning steps. Review cards are due for your whole local day, and per-language **Deck options** let each language inherit account defaults or set saved per-deck daily limits, **Today only** overrides that expire at `SrsDayStartHour`, and per-deck example sentence display (`front`, `answer`, or `hidden`). You can choose **Translation** cards (see a term in context and recall its meaning), **Cloze** cards (fill in the blank in a mined sentence using its translation as a meaning cue, with progressive letter-by-letter hint unlocking), or **Mixed** mode (deterministic per-session alternation between translation and cloze). Cards without a matching mined sentence automatically fall back to translation style.

Cards and the reader's word statuses stay in step: as a card grows stronger the word's status rises (optionally up to Known, which can retire the card), Ignored words never come up for review, and a word you meet while reading can count as a review from the word panel ("reading credit", once a day). Cards you keep forgetting are flagged as leeches. During review, you can remember your preferred session size, open back-of-card **Re-translate** (with context-aware suggestions and dictionary lookup links), find, generate, or save **multiple example sentences** per card (or hide examples), auto-replace suspended new cards, and inspect review history and FSRS state in the **Card info** modal. The review page also shows a 14-day forecast, heatmap, struggling cards, and cards you or the leech rule suspended, each of which can be put back into review.

Open **SRS → Flashcard decks** (or **Browse cards** from Card Review setup) to search, filter, sort, and inspect every card in a language deck—including cards due later, buried cards, and suspended cards—without starting a review session. You can add flashcards directly from saved terms (or create a new term and card together, opening an existing card if one already exists); select multiple cards across pages for bulk tagging or bulk suspend/resume with **Undo**; filter by scheduling stage, availability, tags, flags, leeches, missing translations, or example sentence status; flip a live read-only **Preview** of your draft prompt and answer; manage flags, tags, and manual/leech suspension; or edit translations and example sentences directly. Saving a card's translation also updates that term's translation in the reader. Full FSRS-6 charts and analytics live in the **SRS / Flashcards** tab under [Statistics](#statistics), and review behaviour is configurable in [SETTINGS.md → Spaced Repetition System (SRS)](SETTINGS.md#6-spaced-repetition-system-srs--anki-settings).

## Terms Management

The Terms page is the home for everything you've saved. View all terms for a language, **filter** by learning status (1–5), **search** by term or translation, and **sort** by term, status, or date added (newest first by default). You can **export** all or filtered terms to CSV, and **import** terms from a CSV (`Term, Translation [optional], Status [optional]`). The page remembers your last selected language.

## Statistics

Track your progress over time: words learned, reading activity, and listening time — broken down **per language and per day**. Filter any view by time period (Today, last 7/30/90/180 days, or All Time) to see trends. Switch to the **SRS / Flashcards** tab (`/statistics?tab=srs`) for FSRS-6 analytics: a true retention matrix, stacked review history, future due forecast, intervals, hourly breakdown, calendar heatmap, FSRS memory and memorized-card metrics, review time tracking, and a workload/retention simulator. The homepage can also show at-a-glance progress meters, toggleable in [SETTINGS.md → Reading Preferences](SETTINGS.md#2-reading-preferences).

## Languages

LinguaRead supports a wide range of languages, each with its own settings managed through the **Manage Languages** UI. Per-language options include the **parser type** (space-delimited; MeCab and Jieba can be chosen for Japanese and Chinese, but their word segmentation is not implemented yet, so those languages split only at spaces and punctuation), **right-to-left (RTL)** layout, **character sets** and substitutions for normalization, **sentence-splitting rules**, and **dictionary / translation sources**. These settings drive how text is parsed, how sentences are split, and how lookups behave. Words stay whole even when an ebook hides hyphenation points inside them or stores accents as separate characters, and a language you add accepts any letter with its accents by default (`\p{L}\p{M}`), so Polish, Czech, Greek and the like work without editing the character set. You can add, edit, enable, or disable languages at any time. For step-by-step instructions on setting up or seeding languages, see the **[Adding Languages Guide](LANGUAGES_GUIDE.md)**.

## Integrations

*   **Hardcover** — sync reading status, progress, and reviews to your [Hardcover.app](https://hardcover.app) account. Automatic progress updates are spaced out between starting and finishing a book. See [Hardcover integration settings](SETTINGS.md#4-hardcover-integration) for the thresholds and manual sync.
