import type { Settings } from '../contexts/SettingsContext';
import { isMultiUser } from './accountSession';

export function canBulkTranslate(settings: Pick<Settings, 'wordTranslationProvider' | 'hasDeepLApiKey'>) {
  const provider = settings.wordTranslationProvider?.trim().toLowerCase() || 'deepl';
  return provider !== 'wiktionary' && (provider !== 'deepl' || !isMultiUser() || settings.hasDeepLApiKey);
}
