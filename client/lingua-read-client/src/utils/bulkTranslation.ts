import type { Settings } from '../contexts/SettingsContext';
import { isMultiUser } from './accountSession';

export function canBulkTranslate(settings: Pick<Settings, 'wordTranslationProvider' | 'hasDeepLApiKey'> &
  Partial<Pick<Settings, 'hasAzureTranslatorKey' | 'hasGoogleTranslateApiKey'>>) {
  const provider = settings.wordTranslationProvider?.trim().toLowerCase() || 'deepl';
  if (provider === 'wiktionary') return false;
  if (!isMultiUser()) return true;
  if (provider === 'google') return !!settings.hasGoogleTranslateApiKey;
  if (provider === 'azure') return !!settings.hasAzureTranslatorKey;
  return !!settings.hasDeepLApiKey;
}
