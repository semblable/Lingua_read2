import { Fragment, useEffect, useRef, useState } from 'react';
import { Dropdown } from 'react-bootstrap';
import { ApiError } from '../../utils/api/client';
import { getSrsCardExamples, saveSrsCardContent, type SrsCardContent } from '../../utils/api/srsCardContent';
import { buildTermDictionaryLinks, type ReaderDictionary } from '../../utils/dictionaries';
import { hasModalKeyboardOwner } from '../../utils/keyboard';
import { can, isMultiUser } from '../../utils/accountSession';
import SrsRetranslateTray from './SrsRetranslateTray';

export type SrsAnswerToolsProps = {
  cardId: number;
  term: string;
  currentTranslation: string;
  sourceLanguageCode?: string;
  targetLanguageCode: string;
  wordTranslationProvider?: string;
  sentenceContext?: string;
  dictionaries?: readonly ReaderDictionary[] | null;
  disabled?: boolean;
  onTrayOpenChange?: (open: boolean) => void;
  onSavingChange?: (saving: boolean) => void;
  onRefreshTranslation?: (latestTranslation: string) => void;
  onTranslationSaved: (content: SrsCardContent) => void;
};

const isConflictError = (err: unknown): boolean =>
  (err instanceof ApiError && err.status === 409)
  || (typeof err === 'object' && err !== null && 'status' in err && (err as { status?: number }).status === 409);

export default function SrsAnswerTools({
  cardId,
  term,
  currentTranslation,
  sourceLanguageCode,
  targetLanguageCode,
  wordTranslationProvider,
  sentenceContext,
  dictionaries,
  disabled = false,
  onTrayOpenChange,
  onSavingChange,
  onRefreshTranslation,
  onTranslationSaved,
}: SrsAnswerToolsProps) {
  const [trayOpen, setTrayOpen] = useState(false);
  const [saving, setSaving] = useState(false);
  const [saveError, setSaveError] = useState<string | null>(null);
  const retranslateTriggerRef = useRef<HTMLButtonElement | null>(null);
  const restoreFocusAfterSaveRef = useRef(false);
  const mountedRef = useRef(true);
  const refreshAbortRef = useRef<AbortController | null>(null);
  const onTrayOpenChangeRef = useRef(onTrayOpenChange);
  const onSavingChangeRef = useRef(onSavingChange);

  useEffect(() => {
    onTrayOpenChangeRef.current = onTrayOpenChange;
  }, [onTrayOpenChange]);

  useEffect(() => {
    onSavingChangeRef.current = onSavingChange;
  }, [onSavingChange]);

  useEffect(() => {
    if (!restoreFocusAfterSaveRef.current || trayOpen || saving || disabled) return;
    restoreFocusAfterSaveRef.current = false;
    if (document.activeElement === document.body) retranslateTriggerRef.current?.focus();
  }, [trayOpen, saving, disabled]);

  useEffect(() => {
    mountedRef.current = true;
    return () => {
      mountedRef.current = false;
      refreshAbortRef.current?.abort();
      refreshAbortRef.current = null;
      onTrayOpenChangeRef.current?.(false);
      onSavingChangeRef.current?.(false);
    };
  }, []);

  const updateTrayOpen = (open: boolean) => {
    setTrayOpen(open);
    onTrayOpenChangeRef.current?.(open);
  };

  const updateSaving = (nextSaving: boolean) => {
    setSaving(nextSaving);
    onSavingChangeRef.current?.(nextSaving);
  };

  const closeTrayAndRestoreFocus = () => {
    updateTrayOpen(false);
    setSaveError(null);
    retranslateTriggerRef.current?.focus();
  };

  useEffect(() => {
    if (!trayOpen) return;
    const handleKeyDown = (e: KeyboardEvent) => {
      if (e.defaultPrevented || e.isComposing || hasModalKeyboardOwner()) return;
      if (e.key === 'Escape' && !saving) {
        e.preventDefault();
        e.stopPropagation();
        updateTrayOpen(false);
        setSaveError(null);
        retranslateTriggerRef.current?.focus();
      }
    };
    window.addEventListener('keydown', handleKeyDown);
    return () => window.removeEventListener('keydown', handleKeyDown);
  }, [trayOpen, saving]);

  const providerActionsAvailable = !isMultiUser() || can('providers');
  const links = providerActionsAvailable ? buildTermDictionaryLinks(dictionaries, term) : [];
  const canRetranslate = providerActionsAvailable && Boolean(sourceLanguageCode?.trim() && term.trim());
  if (!canRetranslate && links.length === 0) return null;

  const handleApply = async (nextTranslation: string) => {
    if (saving || disabled) return;
    updateSaving(true);
    setSaveError(null);
    try {
      const content = await saveSrsCardContent(cardId, {
        translation: nextTranslation,
        expectedTranslation: currentTranslation,
      });
      if (!mountedRef.current) return;
      restoreFocusAfterSaveRef.current = true;
      updateTrayOpen(false);
      onTranslationSaved(content);
    } catch (err) {
      if (!mountedRef.current) return;
      if (isConflictError(err)) {
        refreshAbortRef.current?.abort();
        const controller = new AbortController();
        refreshAbortRef.current = controller;
        try {
          const fresh = await getSrsCardExamples(cardId, false, controller.signal);
          if (!mountedRef.current || controller.signal.aborted) return;
          onRefreshTranslation?.(fresh.translation ?? '');
          setSaveError('Translation changed elsewhere — refreshed to the latest value. Pick an option again to apply.');
        } catch (refreshErr) {
          if (
            !mountedRef.current
            || controller.signal.aborted
            || (refreshErr instanceof Error && refreshErr.name === 'AbortError')
          ) {
            return;
          }
          setSaveError('Translation changed elsewhere. Reopen Edit or refresh the session to load it.');
        } finally {
          if (refreshAbortRef.current === controller) {
            refreshAbortRef.current = null;
          }
        }
      } else {
        setSaveError(err instanceof Error && err.message.trim() ? err.message : 'Could not save translation.');
      }
    } finally {
      if (mountedRef.current) {
        updateSaving(false);
      }
    }
  };

  return (
    <div className="srs-answer-tools-wrap mb-2">
      <div className="srs-answer-tools">
        {canRetranslate && (
          <button
            ref={retranslateTriggerRef}
            type="button"
            className="btn btn-link btn-sm srs-answer-tool-link"
            aria-expanded={trayOpen}
            disabled={disabled || saving}
            onClick={() => {
              setSaveError(null);
              updateTrayOpen(!trayOpen);
            }}
          >
            ↻ Re-translate
          </button>
        )}

        {canRetranslate && links.length > 0 && (
          <span className="text-muted" aria-hidden="true">·</span>
        )}

        {links.length > 0 && links.length <= 2 && links.map((link, idx) => (
          <Fragment key={link.key}>
            {idx > 0 && <span className="text-muted" aria-hidden="true">·</span>}
            <a
              className="srs-answer-tool-link"
              href={link.href}
              target="_blank"
              rel="noopener noreferrer"
            >
              {link.label}<span aria-hidden="true"> ↗</span>
            </a>
          </Fragment>
        ))}

        {links.length >= 3 && (
          <Dropdown align="end" className="srs-dict-dropdown">
            <Dropdown.Toggle
              as="button"
              type="button"
              id={`srs-dict-dropdown-${cardId}`}
              className="btn btn-link btn-sm srs-answer-tool-link"
              disabled={disabled || saving}
            >
              Dictionary
            </Dropdown.Toggle>
            <Dropdown.Menu className="srs-dict-dropdown-menu">
              {links.map(link => (
                <Dropdown.Item
                  key={link.key}
                  as="a"
                  href={link.href}
                  target="_blank"
                  rel="noopener noreferrer"
                >
                  {link.label}<span aria-hidden="true"> ↗</span>
                </Dropdown.Item>
              ))}
            </Dropdown.Menu>
          </Dropdown>
        )}
      </div>

      {trayOpen && sourceLanguageCode && (
        <SrsRetranslateTray
          cardId={cardId}
          term={term}
          currentTranslation={currentTranslation}
          sourceLanguageCode={sourceLanguageCode}
          targetLanguageCode={targetLanguageCode}
          wordTranslationProvider={wordTranslationProvider}
          sentenceContext={sentenceContext}
          savesImmediately
          busy={disabled || saving}
          error={saveError}
          onReplace={handleApply}
          onAppend={handleApply}
          onClose={closeTrayAndRestoreFocus}
        />
      )}
    </div>
  );
}
