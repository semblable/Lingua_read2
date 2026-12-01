// Exact read dependencies only; never cache activity writes or admin endpoints.
export const readerTextUrlPattern = /^.*\/api\/texts\/\d+(?:\/(?:content|srt))?(?:\?.*)?$/i;
export const readerVocabularyUrlPattern = /^.*\/api\/texts\/\d+\/reader-vocabulary\?(?:[^#]*&)?revision=[^&#]+/i;
export const readerLanguageUrlPattern = /^.*\/api\/(?:languages\/\d+|words\/language\/\d+)(?:\?.*)?$/i;
