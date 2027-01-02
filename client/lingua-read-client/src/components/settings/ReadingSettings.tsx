import SharedDeepLSettings from './SharedDeepLSettings';
import { canBulkTranslate } from '../../utils/bulkTranslation';
import { accountSession, isOfflineAccountSession, isMultiUser } from '../../utils/accountSession';
import React from 'react';
import { Form } from 'react-bootstrap';
import type { Settings } from '../../contexts/SettingsContext';
import type { SettingsChangeHandler } from './AppearanceSettings';
import SecretKeyField from './SecretKeyField';
import TtsVoiceSettings from './TtsVoiceSettings';
import { isSpeechSynthesisSupported } from '../../utils/browserTts';
import { WORD_STATUS_LABELS, WORD_STATUS_VALUES } from '../../types/wordStatus';

interface LanguageOption {
  languageId: number;
  name: string;
  code?: string | null;
}

interface ReadingSettingsProps {
  settings: Settings;
  handleChange: SettingsChangeHandler;
  languages: LanguageOption[];
  loadingLanguages: boolean;
  onSaveProviderKey: (field: string, value: string) => Promise<void> | void;
  onClearProviderKey: (field: string) => Promise<void> | void;
}

const ReadingSettings = ({
  settings,
  handleChange,
  languages,
  loadingLanguages,
  onSaveProviderKey,
  onClearProviderKey
}: ReadingSettingsProps) => {
  const bulk = canBulkTranslate(settings);
  return (
    <>
      <div className="settings-control-group">
        <h3 className="h6 mb-3">Word lookup</h3>
        <Form.Group className="mb-3" controlId="autoTranslateWords">
          <Form.Check
            type="switch"
            name="autoTranslateWords"
            label="Automatically translate words when clicked"
            checked={settings.autoTranslateWords}
            onChange={handleChange}
          />
        </Form.Group>

        <Form.Group className="mb-3" controlId="highlightKnownWords">
          <Form.Check
            type="switch"
            name="highlightKnownWords"
            label="Highlight words based on knowledge level"
            checked={settings.highlightKnownWords}
            onChange={handleChange}
          />
        </Form.Group>

        <Form.Group controlId="tooltipOnlyForSavedWords">
          <Form.Check
            type="switch"
            name="tooltipOnlyForSavedWords"
            label="Use only hover tooltips for saved words"
            checked={settings.tooltipOnlyForSavedWords}
            onChange={handleChange}
            aria-describedby="tooltipOnlyForSavedWordsHelp"
          />
          <Form.Text id="tooltipOnlyForSavedWordsHelp" className="d-block text-muted">
            Clicks open Word Info for unsaved words and phrases. Hover to look up a saved word.
          </Form.Text>
        </Form.Group>
      </div>

      <div className="settings-control-group">
        <h3 className="h6 mb-3">Translation &amp; languages</h3>
        <Form.Group className="mb-3" controlId="defaultLanguageId">
          <Form.Label>Default study language</Form.Label>
          <Form.Select
            name="defaultLanguageId"
            aria-describedby="study-language-help"
            value={settings.defaultLanguageId}
            onChange={handleChange}
            disabled={loadingLanguages}
          >
            <option value={0}>No default (ask each time)</option>
            {languages.map((language: LanguageOption) => (
              <option key={language.languageId} value={language.languageId}>
                {language.name}
              </option>
            ))}
          </Form.Select>
          <Form.Text id="study-language-help" className="d-block text-muted">
            You can choose a different language for each new book, text or audio lesson.
          </Form.Text>
        </Form.Group>

        <Form.Group className="mb-3" controlId="translationTargetLanguageCode">
          <Form.Label>Translation target language</Form.Label>
          <Form.Select
            name="translationTargetLanguageCode"
            value={settings.translationTargetLanguageCode}
            onChange={handleChange}
            disabled={loadingLanguages}
            aria-describedby="translationTargetLanguageHelp"
          >
            <option value="EN">English</option>
            {languages
              .filter((language: LanguageOption) => language.code && language.code.toLowerCase() !== 'en')
              .map((language: LanguageOption) => (
                <option key={`target-${language.languageId}`} value={(language.code as string).toUpperCase()}>
                  {language.name}
                </option>
              ))}
          </Form.Select>
          <Form.Text id="translationTargetLanguageHelp" className="d-block text-muted">
            The reader translates words and sentences into this language.
          </Form.Text>
        </Form.Group>

        <Form.Group className="mb-3" controlId="autoTranslateOnOpen">
          <Form.Check
            type="switch"
            name="autoTranslateOnOpen"
            label="Translate all unknown words when opening a text"
            checked={bulk && settings.autoTranslateOnOpen}
            disabled={!bulk}
            onChange={handleChange}
          />
        </Form.Group>

        <Form.Group className="mb-3" controlId="autoTranslateWordStatus">
          <Form.Label>Save automatically translated words as</Form.Label>
          <Form.Select
            name="autoTranslateWordStatus"
            disabled={!bulk}
            value={settings.autoTranslateWordStatus}
            onChange={handleChange}
            aria-describedby="autoTranslateWordStatusHelp"
          >
            {WORD_STATUS_VALUES.map(status => (
              <option key={status} value={status}>
                {status} – {WORD_STATUS_LABELS[status]}
              </option>
            ))}
          </Form.Select>
          <Form.Text id="autoTranslateWordStatusHelp" className="d-block text-muted">
            {bulk ? <>Applies to new words saved by the reader&apos;s Auto ? button or when translating on open.
              Saved words keep their status. Statuses 1–4 can also create flashcards.</>
              : 'Bulk translation is unavailable for Wiktionary and shared DeepL. Select a provider with a personal key.'}
          </Form.Text>
        </Form.Group>

        <Form.Group className={settings.wordTranslationProvider === 'deepl' ? 'mb-0' : 'mb-3'} controlId="wordTranslationProvider">
          <Form.Label>Word translation provider</Form.Label>
          <Form.Select
            name="wordTranslationProvider"
            value={settings.wordTranslationProvider}
            onChange={handleChange}
            aria-describedby="wordTranslationProviderHelp"
          >
            <option value="deepl">DeepL</option>
            <option value="wiktionary">Wiktionary (free, no API key)</option>
            <option value="azure">Azure Translator</option>
            <option value="google">Google Translate</option>
          </Form.Select>
          <Form.Text id="wordTranslationProviderHelp" className="d-block text-muted">
            Used for single-word lookups. Wiktionary gives English dictionary definitions.
            Your AI provider handles sentence and full-text translation.
          </Form.Text>
        </Form.Group>

        {settings.wordTranslationProvider === 'wiktionary' && (
          <>
            <Form.Group className="mb-3" controlId="wiktionaryRichDisplay">
              <Form.Check
                type="switch"
                name="wiktionaryRichDisplay"
                label="Show rich Wiktionary definitions (part of speech + multiple senses)"
                checked={settings.wiktionaryRichDisplay}
                onChange={handleChange}
                aria-describedby="wiktionaryRichDisplayHelp"
              />
              <Form.Text id="wiktionaryRichDisplayHelp" className="d-block text-muted">
                Turn this off to show a single combined definition.
              </Form.Text>
            </Form.Group>

            <SecretKeyField
              controlId="wiktionaryAccessToken"
              label="Wiktionary Access Token (optional)"
              field="wiktionaryAccessToken"
              hasValue={settings.hasWiktionaryAccessToken}
              onSave={onSaveProviderKey}
              onClear={onClearProviderKey}
              placeholder="Leave blank to use Wiktionary anonymously"
              className="mb-0"
              helpText={
                <>
                  Wiktionary supports individual lookups only. Create an optional access token at{' '}
                  <a href="https://api.wikimedia.org/wiki/Authentication" target="_blank" rel="noopener noreferrer">
                    api.wikimedia.org
                  </a>{' '}
                  (an owner-only client is enough). Leave blank to stay anonymous.
                </>
              }
            />
          </>
        )}

        {isMultiUser() && settings.wordTranslationProvider === 'deepl' && (
          <SecretKeyField
            controlId="deepLApiKey"
            label="DeepL API key"
            field="deepLApiKey"
            hasValue={settings.hasDeepLApiKey}
            onSave={onSaveProviderKey}
            onClear={onClearProviderKey}
            placeholder="Your DeepL Free or Pro key"
            helpText="Your personal key takes priority. Choose Wiktionary for individual lookups without a key."
          />
        )}

        {settings.wordTranslationProvider === 'deepl' && (<>
          <small>Translation by <a href="https://www.deepl.com/" target="_blank" rel="noopener noreferrer">DeepL</a>.
            Avoid submitting personal information.</small>
          {accountSession()?.accountMode === 'online' && !isOfflineAccountSession() &&
            <SharedDeepLSettings key={String(settings.hasDeepLApiKey)} personal={settings.hasDeepLApiKey} />}
        </>
        )}

        {settings.wordTranslationProvider === 'azure' && (
          <>
            <SecretKeyField
              controlId="azureTranslatorKey"
              label="Azure Translator Key"
              field="azureTranslatorKey"
              hasValue={settings.hasAzureTranslatorKey}
              onSave={onSaveProviderKey}
              onClear={onClearProviderKey}
              placeholder="Your Azure Translator subscription key"
              helpText={
                <>
                  A key from an Azure AI Translator resource. Create one in the{' '}
                  <a href="https://portal.azure.com/" target="_blank" rel="noopener noreferrer">
                    Azure portal
                  </a>{' '}
                  (a free tier is available).{!isMultiUser() && ' Leave blank to use the server-configured key, if any.'}
                </>
              }
            />

            <Form.Group className="mb-0" controlId="azureTranslatorRegion">
              <Form.Label>Azure Translator Region (optional)</Form.Label>
              <Form.Control
                type="text"
                name="azureTranslatorRegion"
                value={settings.azureTranslatorRegion}
                onChange={handleChange}
                placeholder="e.g. westeurope"
                autoComplete="off"
                aria-describedby="azureTranslatorRegionHelp"
              />
              <Form.Text id="azureTranslatorRegionHelp" className="d-block text-muted">
                Required for a regional Azure resource. For a global resource, leave this blank.
              </Form.Text>
            </Form.Group>
          </>
        )}

        {settings.wordTranslationProvider === 'google' && (
          <SecretKeyField
            controlId="googleTranslateApiKey"
            label="Google Translate API Key"
            field="googleTranslateApiKey"
            hasValue={settings.hasGoogleTranslateApiKey}
            onSave={onSaveProviderKey}
            onClear={onClearProviderKey}
            placeholder="Your Google Cloud Translation API key"
            className="mb-0"
            helpText={
              <>
                A Google Cloud Translation (v2) API key. Create one in the{' '}
                <a href="https://console.cloud.google.com/apis/credentials" target="_blank" rel="noopener noreferrer">
                  Google Cloud console
                </a>{' '}
                with the Cloud Translation API enabled.{!isMultiUser() && ' Leave blank to use the server-configured key, if any.'}
              </>
            }
          />
        )}
      </div>

      <div className="settings-control-group">
        <h3 className="h6 mb-3">Flashcards</h3>
        <Form.Group controlId="srsAutoCreateCards">
          <Form.Label>Create flashcards when saving words</Form.Label>
          <Form.Select
            name="srsAutoCreateCards"
            value={settings.srsAutoCreateCards || 'always'}
            onChange={handleChange}
            aria-describedby="srsAutoCreateCardsHelp"
          >
            <option value="always">Always (statuses 1–4)</option>
            <option value="with_sentence">Only with a saved sentence</option>
            <option value="never">Off</option>
          </Form.Select>
          <Form.Text id="srsAutoCreateCardsHelp" className="d-block text-muted">
            With automatic flashcards off, you can still save words and examples and review existing cards.
            The reader hides reading credit.
          </Form.Text>
        </Form.Group>
      </div>

      <div className="settings-control-group">
        <h3 className="h6 mb-3">Audio &amp; speech</h3>
        <Form.Group className="mb-3" controlId="pauseOnWordClick">
          <Form.Check
            type="switch"
            name="pauseOnWordClick"
            label="Pause audio when opening a word or phrase"
            checked={settings.pauseOnWordClick}
            onChange={handleChange}
          />
        </Form.Group>

        <Form.Group className="mb-3" controlId="autoAdvanceAudiobookTracks">
          <Form.Check
            type="switch"
            name="autoAdvanceAudiobookTracks"
            label="Play the next audiobook track automatically"
            checked={settings.autoAdvanceAudiobookTracks}
            onChange={handleChange}
          />
        </Form.Group>

        <Form.Group controlId="sentenceTtsEnabled">
          <Form.Check
            type="switch"
            name="sentenceTtsEnabled"
            label="Show text-to-speech controls in the reader"
            checked={settings.sentenceTtsEnabled}
            onChange={handleChange}
          />
        </Form.Group>
        {settings.sentenceTtsEnabled && isSpeechSynthesisSupported() && (
          <TtsVoiceSettings languages={languages} />
        )}
      </div>

      <div className="settings-control-group">
        <h3 className="h6 mb-3">Keyboard shortcuts</h3>
        <Form.Group controlId="readerCharacterShortcutsEnabled">
          <Form.Check
            type="switch"
            name="readerCharacterShortcutsEnabled"
            label="Enable single-character reader shortcuts"
            checked={settings.readerCharacterShortcutsEnabled}
            onChange={handleChange}
            aria-describedby="readerCharacterShortcutsHelp"
          />
          <Form.Text id="readerCharacterShortcutsHelp" className="d-block text-muted">
            Press 1–5 or I to change the status of the word under the pointer. You can also use the status buttons.
          </Form.Text>
        </Form.Group>
      </div>
    </>
  );
};

export default ReadingSettings;
