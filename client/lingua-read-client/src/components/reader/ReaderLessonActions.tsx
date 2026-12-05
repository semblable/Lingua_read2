import React from 'react';
import { Button, Spinner } from 'react-bootstrap';
import type { NavigateFunction } from 'react-router-dom';
import './ReaderToolbar.css';

interface ReaderLessonActionsProps {
  text: { bookId?: number | null } | null | undefined;
  isAudioLesson: boolean;
  previousTextId?: number | null;
  nextTextId?: number | null;
  /** Offer "Finish Book" instead of "Complete Lesson" (see useReaderState). */
  isLastBookPart?: boolean;
  completing: boolean;
  navigate: NavigateFunction;
  handleCompleteLesson: () => void;
  handleCompleteWithoutReading?: () => void;
}

const ReaderLessonActions = React.memo(({
  text,
  previousTextId,
  nextTextId,
  isLastBookPart = false,
  completing,
  navigate,
  handleCompleteLesson,
  handleCompleteWithoutReading
}: ReaderLessonActionsProps) => {
  if (!text) return null;
  const showBookNav = !!text.bookId;

  return (
    <div className="d-flex flex-wrap align-items-center gap-1 reader-lesson-actions">
      {showBookNav && (
        <>
          <Button
            variant="outline-secondary"
            size="sm"
            onClick={() => navigate(`/texts/${previousTextId}`)}
            disabled={!previousTextId}
          >
            Previous Text
          </Button>
          <Button
            variant="outline-secondary"
            size="sm"
            onClick={() => navigate(`/texts/${nextTextId}`)}
            disabled={!nextTextId}
          >
            Next Text
          </Button>
        </>
      )}
      {(
        <Button
          variant="primary"
          onClick={handleCompleteLesson}
          disabled={completing}
          size="sm"
          className={`reader-complete-action${showBookNav ? ' ms-1' : ''}`}
        >
          {completing ? <Spinner animation="border" size="sm" /> : (isLastBookPart ? 'Finish Book' : 'Complete Lesson')}
        </Button>
      )}
      {handleCompleteWithoutReading && (
        <Button variant="outline-secondary" size="sm" className="reader-complete-without-credit" onClick={handleCompleteWithoutReading} disabled={completing}>
          Complete without reading credit
        </Button>
      )}
    </div>
  );
});

ReaderLessonActions.displayName = 'ReaderLessonActions';

export default ReaderLessonActions;
